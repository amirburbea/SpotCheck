using System.Net.WebSockets;
using System.Threading.Channels;
using SpotCheck.Brain;
using SpotCheck.Brain.Auth;
using SpotCheck.Core;
using SpotCheck.Core.Abstractions;
using SpotCheck.Data;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.local.json", optional: true, reloadOnChange: true);

string exercisesDir = FindExercisesDirectory(builder.Environment.ContentRootPath);
builder.Services.AddSingleton(_ => ExerciseCatalog.LoadFromDirectory(exercisesDir));
builder.Services.AddHostedService(sp => new ExerciseCatalogWatcher(
    exercisesDir,
    sp.GetRequiredService<ExerciseCatalog>(),
    sp.GetRequiredService<ILogger<ExerciseCatalogWatcher>>()));

string? pgConn = builder.Configuration.GetConnectionString("Postgres");
if (!string.IsNullOrWhiteSpace(pgConn))
{
    builder.Services.AddSpotCheckData(pgConn);
    builder.Services.AddHostedService<StaleSessionSweeper>();
}

CoachLlmOptions llmOptions = new();
builder.Configuration.GetSection(CoachLlmOptions.SectionName).Bind(llmOptions);
builder.Services.AddSingleton(llmOptions);
builder.Services.AddHttpClient("CoachLlm");

RecordingOptions recordingOptions = new();
builder.Configuration.GetSection(RecordingOptions.SectionName).Bind(recordingOptions);
builder.Services.AddSingleton(recordingOptions);
builder.Services.AddSingleton<ISkeletonRecorder, JsonlSkeletonRecorder>();
#if DEBUG
builder.Services.AddHttpClient(AngularDevProxyMiddleware.HttpClientName);
#endif

if (string.Equals(llmOptions.Mode, "disabled", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<ICoachLlmClient, DisabledCoachClient>();
}
else
{
    builder.Services.AddSingleton<ICoachLlmClient>(sp => new OpenAiCompatibleCoachClient(
        sp.GetRequiredService<IHttpClientFactory>().CreateClient("CoachLlm"),
        sp.GetRequiredService<CoachLlmOptions>(),
        sp.GetRequiredService<ILogger<OpenAiCompatibleCoachClient>>()));
}

AuthenticationOptions authOptions = new();
builder.Configuration.GetSection(AuthenticationOptions.SectionName).Bind(authOptions);
builder.Services.AddSingleton(authOptions);
builder.Services.AddSingleton<IOidcTokenValidator, OidcTokenValidator>();
builder.Services.AddSingleton<IRequestAccountResolver, OidcRequestAccountResolver>();
builder.Services.AddSingleton<SessionHub>();

WebApplication app = builder.Build();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(15),
    KeepAliveTimeout = TimeSpan.FromSeconds(7),
});

app.MapGet("/health", (SessionHub hub, ExerciseCatalog catalog, ICoachLlmClient llm) => Results.Ok(new
{
    service = "SpotCheck.Brain",
    runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    activeUsers = hub.ActiveUserCount,
    loadedExercises = catalog.ExerciseIds.Count,
    llmEnabled = llm.IsEnabled,
    status = "ok"
}));

app.MapGet("/api/auth/config", (AuthenticationOptions options) =>
{
    List<PublicOidcProviderConfig> providers = options.Providers
        .Where(p => !string.IsNullOrWhiteSpace(p.Authority))
        .Select(p => new PublicOidcProviderConfig(
            p.Scheme,
            string.IsNullOrWhiteSpace(p.DisplayName) ? p.Scheme : p.DisplayName,
            p.Authority,
            p.Issuer,
            p.ClientId ?? string.Empty,
            p.Scope ?? string.Empty,
            p.MobileRedirectUri ?? string.Empty,
            p.WebRedirectUri ?? string.Empty))
        .ToList();
    return Results.Ok(new
    {
        service = "SpotCheck.Brain",
        configured = providers.Count > 0,
        providers,
    });
});

app.MapGymEndpoints();
app.MapAccountEndpoints();
app.MapHubAdminEndpoints();

#if DEBUG
app.UseMiddleware<AngularDevProxyMiddleware>();
#endif
app.UseDefaultFiles();
app.UseStaticFiles();

app.Map("/ws", async (
    HttpContext httpContext,
    IRequestAccountResolver auth,
    SessionHub hub,
    ISkeletonRecorder recorder,
    CancellationToken ct) =>
{
    if (!httpContext.WebSockets.IsWebSocketRequest)
    {
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    AuthenticatedCaller? caller = await auth.ResolveAsync(httpContext, ct);
    if (caller is null)
    {
        httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    CancellationToken accountRemoved = hub.AccountRemoved(caller.AccountId);
    using CancellationTokenSource connectionCts = CancellationTokenSource.CreateLinkedTokenSource(ct, accountRemoved);
    ct = connectionCts.Token;
    IAccountRepository? accounts = httpContext.RequestServices.GetService<IAccountRepository>();
    if (accounts is not null)
    {
        AccountRecord? enrolled = await accounts.FindByAccountIdAsync(caller.AccountId, ct);
        if (enrolled is null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
    }
    using WebSocket ws = await httpContext.WebSockets.AcceptWebSocketAsync();
    ManagedUserSession session = hub.GetOrCreate(caller.AccountId);
    byte[] buffer = new byte[16 * 1024];
    using SocketSender sender = new(ws);
    // Holds at most one wake-up: the reader always sends the latest status, so bursts collapse into one message.
    Channel<bool> saveSignal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    WorkoutSaveQueue saves = hub.SavesFor(caller.AccountId);
    void SignalSaveStatus() => saveSignal.Writer.TryWrite(true);
    saves.StatusChanged += SignalSaveStatus;
    using CancellationTokenSource heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    Task heartbeat = RunHeartbeatAsync(() => session, heartbeatCts.Token);
    Task saveUpdates = PushSaveStatusAsync(sender, saves, saveSignal.Reader, heartbeatCts.Token);
    try
    {
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            WebSocketReceiveResult result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                break;
            }
            if (result.MessageType != WebSocketMessageType.Binary || result.Count < 1)
            {
                continue;
            }
            MessageType msgType = (MessageType)buffer[0];
            ReadOnlySpan<byte> body = buffer.AsSpan(1, result.Count - 1);
            switch (msgType)
            {
                case MessageType.RegisterSessionRequest:
                {
                    RegisterSessionRequest req = RegisterSessionRequest.Parser.ParseFrom(body);
                    ManagedUserSession previous = session;
                    session = await hub.ResumeOrCreateAsync(caller.AccountId, ct);
                    if (session != previous && !previous.IsEnded)
                    {
                        recorder.RecordSessionEnded(previous.SessionId);
                    }
                    RegisterSessionResponse resp = await session.RegisterSessionAsync(req, ct);
                    recorder.RecordSessionRegistered(caller.AccountId, session.SessionId, resp.SessionStartEpochMs, req);
                    await sender.SendAsync(FrameCodec.EncodeControl(MessageType.RegisterSessionResponse, resp), ct);
                    SignalSaveStatus();
                    break;
                }
                case MessageType.ClockSyncPing:
                {
                    long receivedMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    ClockSyncPing ping = ClockSyncPing.Parser.ParseFrom(body);
                    ClockSyncPong pong = new()
                    {
                        CorrelationId = ping.CorrelationId,
                        ClientSentMs = ping.ClientSentMs,
                        ServerReceivedMs = receivedMs,
                        ServerSentMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    };
                    await sender.SendAsync(FrameCodec.EncodeControl(MessageType.ClockSyncPong, pong), ct);
                    break;
                }
                case MessageType.StartSetRequest:
                {
                    StartSetRequest req = StartSetRequest.Parser.ParseFrom(body);
                    recorder.RecordSetStarted(session.SessionId, req);
                    (StartSetResponse? resp, ErrorResponse? err, IReadOnlyList<SensorControl> controls) = session.StartSet(req);
                    if (err is not null)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.ErrorResponse, err), ct);
                    }
                    else if (resp is not null)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.StartSetResponse, resp), ct);
                        foreach (SensorControl ctrl in controls)
                        {
                            await sender.SendAsync(FrameCodec.EncodeControl(MessageType.SensorControl, ctrl), ct);
                        }
                    }
                    break;
                }
                case MessageType.EndSetRequest:
                {
                    EndSetRequest req = EndSetRequest.Parser.ParseFrom(body);
                    int repsCompleted = session.Context.CompletedRepsInSet;
                    (AckResponse ack, IReadOnlyList<SensorControl> controls, CoachCue? debriefCue) = await session.EndSetAsync(req, ct);
                    recorder.RecordSetEnded(session.SessionId, req, repsCompleted);
                    await sender.SendAsync(FrameCodec.EncodeControl(MessageType.AckResponse, ack), ct);
                    foreach (SensorControl ctrl in controls)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.SensorControl, ctrl), ct);
                    }
                    if (debriefCue is not null)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.CoachCue, debriefCue), ct);
                    }
                    break;
                }
                case MessageType.EndSessionRequest:
                {
                    EndSessionRequest req = EndSessionRequest.Parser.ParseFrom(body);
                    (AckResponse ack, IReadOnlyList<SensorControl> controls) = await session.EndSessionAsync(req, ct);
                    recorder.RecordSessionEnded(session.SessionId);
                    hub.Remove(caller.AccountId);
                    await sender.SendAsync(FrameCodec.EncodeControl(MessageType.AckResponse, ack), ct);
                    foreach (SensorControl ctrl in controls)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.SensorControl, ctrl), ct);
                    }
                    // The next RegisterSessionRequest creates the next workout, so its clock starts when it does.
                    break;
                }
                case MessageType.VoiceQueryRequest:
                {
                    VoiceQueryRequest req = VoiceQueryRequest.Parser.ParseFrom(body);
                    CoachCue? reply = await session.HandleVoiceQueryAsync(req, ct);
                    if (reply is not null)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.CoachCue, reply), ct);
                    }
                    break;
                }
                case MessageType.PoseFrame:
                {
                    PoseFrame frame = PoseFrame.DecodeBody(body);
                    if (session.IsEnded)
                    {
                        break;
                    }
                    recorder.RecordRawPoseFrame(session.SessionId, body, frame);
                    IReadOnlyList<CoachCue> cues = session.IngestPoseFrame(frame);
                    foreach (CoachCue cue in cues)
                    {
                        await sender.SendAsync(FrameCodec.EncodeControl(MessageType.CoachCue, cue), ct);
                    }
                    break;
                }
            }
        }
    }
    catch (OperationCanceledException) when (accountRemoved.IsCancellationRequested)
    {
        // An admin deleted this account; cancelling the read has already dropped the socket.
        recorder.RecordSessionEnded(session.SessionId);
    }
    finally
    {
        saves.StatusChanged -= SignalSaveStatus;
        await heartbeatCts.CancelAsync();
        await Task.WhenAll(heartbeat, saveUpdates);
    }
    if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
    {
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None);
    }
});

await app.RunAsync();

static async Task RunHeartbeatAsync(Func<ManagedUserSession> currentSession, CancellationToken ct)
{
    using PeriodicTimer timer = new(TimeSpan.FromMinutes(1));
    try
    {
        while (await timer.WaitForNextTickAsync(ct))
        {
            await currentSession().HeartbeatAsync(ct);
        }
    }
    catch (OperationCanceledException)
    {
        // Socket closed; the workout stays resumable until the idle threshold passes.
    }
}

static async Task PushSaveStatusAsync(SocketSender sender, WorkoutSaveQueue saves, ChannelReader<bool> signals, CancellationToken ct)
{
    try
    {
        await foreach (bool _ in signals.ReadAllAsync(ct))
        {
            SaveQueueStatus status = saves.Status;
            SaveStatus message = new() { PendingSets = status.PendingSets, FailedSets = status.FailedSets };
            await sender.SendAsync(FrameCodec.EncodeControl(MessageType.SaveStatus, message), ct);
        }
    }
    catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException)
    {
        // Socket closed; saving carries on and the phone gets the status when it next registers.
    }
}

static string FindExercisesDirectory(string startPath)
{
    DirectoryInfo? dir = new(startPath);
    while (dir is not null)
    {
        string candidate = Path.Combine(dir.FullName, "exercises");
        if (Directory.Exists(candidate))
        {
            return candidate;
        }
        dir = dir.Parent;
    }
    return Path.Combine(startPath, "exercises");
}
