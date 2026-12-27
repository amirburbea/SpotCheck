using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

public sealed class CoachLlmOptions
{
    public const string SectionName = "Llm";

    /// <summary>
    /// "local" (llama-server / Ollama), "cloud" (OpenAI-compatible), or "disabled" (deterministic only).
    /// </summary>
    public string Mode { get; set; } = "disabled";
    public string BaseUrl { get; set; } = "http://localhost:8080/v1";
    public string Model { get; set; } = "Qwen4-35B-A3B";
    public string? ApiKey { get; set; }
    public int TimeoutSeconds { get; set; } = 15;
    public int MaxConcurrency { get; set; } = 1;
}

public sealed class DisabledCoachClient : ICoachLlmClient
{
    public bool IsEnabled => false;

    public Task<CoachDebriefResponse?> GenerateSetDebriefAsync(CoachDebriefRequest request, CancellationToken ct = default) =>
        Task.FromResult<CoachDebriefResponse?>(null);

    public Task<string?> AnswerVoiceQueryAsync(string transcript, string sessionContextJson, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

/// <summary>
/// OpenAI-compatible chat completions client for local llama-server (Qwen4-35B-A3B) or cloud APIs.
/// Serializes GPU requests cleanly across concurrent lifters and degrades gracefully if unreachable.
/// </summary>
public sealed class OpenAiCompatibleCoachClient : ICoachLlmClient, IDisposable
{
    private const string SystemPrompt =
        "You are SpotCheck, a concise, supportive personal training coach speaking into headphones between gym sets. " +
        "Keep responses to 1-2 short spoken sentences. Never lecture. Focus on actionable next-set cues and rest timing.";

    private readonly HttpClient _http;
    private readonly CoachLlmOptions _options;
    private readonly ILogger<OpenAiCompatibleCoachClient> _logger;
    private readonly SemaphoreSlim _gpuGate;

    public OpenAiCompatibleCoachClient(
        HttpClient http,
        CoachLlmOptions options,
        ILogger<OpenAiCompatibleCoachClient> logger)
    {
        _http = http;
        _options = options;
        _logger = logger;
        _gpuGate = new SemaphoreSlim(Math.Max(1, options.MaxConcurrency));
    }

    public bool IsEnabled => !string.Equals(_options.Mode, "disabled", StringComparison.OrdinalIgnoreCase);

    public async Task<CoachDebriefResponse?> GenerateSetDebriefAsync(CoachDebriefRequest request, CancellationToken ct = default)
    {
        if (!IsEnabled)
            return null;

        string userPrompt =
            $"Completed set of {request.ExerciseId}: {request.CompletedReps} reps" +
            (request.WeightKg is not null ? $" at {request.WeightKg:0.#} kg" : "") +
            (request.Rpe is not null ? $", RPE {request.Rpe:0.#}" : "") +
            (request.ActualRestSec is not null ? $", rest before set was {request.ActualRestSec}s" : "") +
            (request.HighFatigue ? ", high concentric fatigue detected" : "") +
            (request.FormFlags.Count > 0 ? $", form flags: {string.Join(", ", request.FormFlags)}" : ", clean form") +
            (request.RemainingSessionMinutes is not null ? $", {request.RemainingSessionMinutes} min left in session" : "") +
            ". Give a brief spoken debrief and suggested rest.";

        string? reply = await SendChatAsync(userPrompt, ct);
        return string.IsNullOrWhiteSpace(reply) ? null : new CoachDebriefResponse(reply.Trim());
    }

    public async Task<string?> AnswerVoiceQueryAsync(string transcript, string sessionContextJson, CancellationToken ct = default)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(transcript))
            return null;

        string userPrompt = $"Session context: {sessionContextJson}\nLifter asked: {transcript}";
        return await SendChatAsync(userPrompt, ct);
    }

    private async Task<string?> SendChatAsync(string userPrompt, CancellationToken ct)
    {
        await _gpuGate.WaitAsync(ct);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(2, _options.TimeoutSeconds)));

            string url = $"{_options.BaseUrl.TrimEnd('/')}/chat/completions";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

            req.Content = JsonContent.Create(new
            {
                model = _options.Model,
                temperature = 0.4,
                max_tokens = 120,
                messages = new[]
                {
                    new { role = "system", content = SystemPrompt },
                    new { role = "user", content = userPrompt },
                },
            });

            using HttpResponseMessage resp = await _http.SendAsync(req, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("LLM endpoint {Url} returned HTTP {Status}; falling back to deterministic cues.", url, (int)resp.StatusCode);
                return null;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(timeoutCts.Token),
                cancellationToken: timeoutCts.Token);

            if (doc.RootElement.TryGetProperty("choices", out JsonElement choices) &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out JsonElement msg) &&
                msg.TryGetProperty("content", out JsonElement content))
            {
                return content.GetString();
            }

            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "LLM request failed; degrading cleanly to deterministic mode.");
            return null;
        }
        finally
        {
            _gpuGate.Release();
        }
    }

    public void Dispose() => _gpuGate.Dispose();
}
