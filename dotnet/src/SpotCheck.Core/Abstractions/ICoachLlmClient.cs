namespace SpotCheck.Core.Abstractions;

public sealed record CoachDebriefRequest(
    string ExerciseId,
    decimal? WeightKg,
    int? TargetReps,
    decimal? Rpe,
    int CompletedReps,
    int? ActualRestSec,
    bool HighFatigue,
    IReadOnlyList<string> FormFlags,
    int? RemainingSessionMinutes);

public sealed record CoachDebriefResponse(
    string Text,
    int? SuggestedRestSec = null);

/// <summary>
/// Model-agnostic coaching LLM boundary (supports local llama-server, cloud OpenAI-compatible APIs,
/// or a zero-dependency disabled/deterministic fallback).
/// </summary>
public interface ICoachLlmClient
{
    bool IsEnabled { get; }
    Task<CoachDebriefResponse?> GenerateSetDebriefAsync(CoachDebriefRequest request, CancellationToken ct = default);
    Task<string?> AnswerVoiceQueryAsync(string transcript, string sessionContextJson, CancellationToken ct = default);
}
