using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using Google.Protobuf;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;

namespace SpotCheck.Phone.Core.Brain;

public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
}

/// <summary>The workout's live link to the Brain. Events arrive on any thread.</summary>
public interface IBrainConnection
{
    public ConnectionState State { get; }

    /// <summary>Null until the Brain reports on the set that just ended.</summary>
    public SaveStatus? SaveStatus { get; }

    /// <summary>The Brain turned the latest set down, so it is neither counted nor saved.</summary>
    public bool IsSetRefused { get; }

    /// <summary><see cref="State"/>, <see cref="SaveStatus"/> or <see cref="IsSetRefused"/> changed.</summary>
    public event Action? Changed;
    public event Action<CoachCue>? CueReceived;

    /// <summary>Starts or resumes a workout, and keeps reconnecting after drops until <see cref="Disconnect"/>.</summary>
    /// <param name="durationMin">Null for no time limit.</param>
    public void Connect(BrainAddress brain, int? durationMin);

    /// <summary>Carries on the same workout at another address, keeping the unanswered requests.</summary>
    public void MoveTo(BrainAddress brain);

    /// <summary>Skips the wait before the next attempt, for example when the network returns.</summary>
    public void RetryNow();
    public void StartSet(string exerciseId, double weightKg, int targetReps);
    public void EndSet();

    /// <summary>A pose for the set in progress. Dropped while disconnected, because a late one is no use. Call it from any thread.</summary>
    public void SendPose(PoseFrame frame);
    public void EndWorkout();

    /// <summary>Sends what is already waiting to go, then hangs up.</summary>
    public void Disconnect();
}

/// <param name="deviceName">What the Brain calls this phone's camera.</param>
/// <param name="getToken">A fresh access token for each attempt.</param>
public sealed class BrainConnection(string deviceName, Func<Task<string>> getToken, TimeSpan? firstRetry = null) : IBrainConnection
{
    /// <summary>Tells the Brain there is no time limit. Leaving the field out would mean 60 minutes.</summary>
    private const int NoTimeLimit = 0;
    private static readonly TimeSpan LongestRetry = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GoodbyeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>A dead link is noticed within twice this.</summary>
    private static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(5);
    private readonly TimeSpan _firstRetry = firstRetry ?? TimeSpan.FromMilliseconds(500);
    private readonly SemaphoreSlim _retry = new(0, 1);
    private readonly Lock _gate = new();

    // Everything below is guarded by the gate.
    /// <summary>Requests the Brain hasn't answered yet, oldest first. They are sent again after a reconnect.</summary>
    private readonly List<Request> _unanswered = [];
    private CancellationTokenSource? _running;
    private int _durationMin;
    private long _lastId;
    private string? _workoutId;
    private Request? _startedSet;

    /// <summary>An End Set sent again after a reconnect. Until it is answered, save reports are about earlier sets.</summary>
    private long _latestSetId;
    private long? _resentEndSetId;
    private SaveStatus? _heldSaveStatus;

    /// <summary>Set only while the Brain has this workout registered on a live socket.</summary>
    private Channel<byte[]>? _outbox;
    private long _brainAheadMs;
    private long _bestRoundTripMs;

    private enum Ending
    {
        Dropped,
        Refused,
    }

    public event Action? Changed;
    public event Action<CoachCue>? CueReceived;

    public ConnectionState State { get; private set; }
    public SaveStatus? SaveStatus { get; private set; }
    public bool IsSetRefused { get; private set; }

    public void Connect(BrainAddress brain, int? durationMin)
    {
        this.Disconnect();
        lock (this._gate)
        {
            this._durationMin = durationMin ?? NoTimeLimit;
            this.SaveStatus = null;
            this.IsSetRefused = false;
            this.Run(brain, ConnectionState.Connecting);
        }
        this.Changed?.Invoke();
    }

    public void MoveTo(BrainAddress brain)
    {
        lock (this._gate)
        {
            if (this._running is null)
            {
                return;
            }
            this._running.Cancel();
            this._outbox = null;
            this.Run(brain, ConnectionState.Reconnecting);
        }
        this.Changed?.Invoke();
    }

    public void RetryNow()
    {
        lock (this._gate)
        {
            if (this._retry.CurrentCount == 0)
            {
                this._retry.Release();
            }
        }
    }

    public void StartSet(string exerciseId, double weightKg, int targetReps)
    {
        lock (this._gate)
        {
            StartSetRequest request = new() { CorrelationId = ++this._lastId, ExerciseId = exerciseId, WeightKg = weightKg, TargetReps = targetReps, ClientTimestampMs = this.BrainNowMs() };
            this._startedSet = this.SendUntilAnswered(request.CorrelationId, MessageType.StartSetRequest, request);
            this._latestSetId = request.CorrelationId;
            this.IsSetRefused = false;
        }
        this.Changed?.Invoke();
    }

    public void EndSet()
    {
        lock (this._gate)
        {
            this.SaveStatus = null;
            this._startedSet = null;
            EndSetRequest request = new() { CorrelationId = ++this._lastId, ClientTimestampMs = this.BrainNowMs() };
            this.SendUntilAnswered(request.CorrelationId, MessageType.EndSetRequest, request);
        }
        this.Changed?.Invoke();
    }

    public void SendPose(PoseFrame frame)
    {
        Span<byte> buffer = stackalloc byte[PoseFrame.FrameSizeWithWorld];
        byte[] message = buffer[..PoseFrame.EncodeFrame(frame, buffer)].ToArray();
        lock (this._gate)
        {
            this._outbox?.Writer.TryWrite(message);
        }
    }

    public void EndWorkout()
    {
        lock (this._gate)
        {
            EndSessionRequest request = new() { CorrelationId = ++this._lastId, ClientTimestampMs = this.BrainNowMs() };
            this._outbox?.Writer.TryWrite(FrameCodec.EncodeControl(MessageType.EndSessionRequest, request));
        }
    }

    public void Disconnect()
    {
        lock (this._gate)
        {
            this._running?.Cancel();
            this._running = null;
            this._outbox = null;
            this._workoutId = null;
            this._unanswered.Clear();
            this._startedSet = null;
            this._resentEndSetId = null;
            this._heldSaveStatus = null;
            this.State = ConnectionState.Disconnected;
        }
        this.Changed?.Invoke();
    }

    private static async Task SendAllAsync(ClientWebSocket socket, ChannelReader<byte[]> messages)
    {
        try
        {
            await foreach (byte[] message in messages.ReadAllAsync().ConfigureAwait(false))
            {
                await socket.SendAsync(message, WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // Ends the receiving side too, which reports the drop.
            socket.Abort();
        }
    }

    /// <summary>Called with the gate held.</summary>
    private void Run(BrainAddress brain, ConnectionState state)
    {
        CancellationTokenSource running = this._running = new();
        this.State = state;
        _ = Task.Run(() => this.StayConnectedAsync(new Uri(brain.WebSocketUrl), running));
    }

    private async Task StayConnectedAsync(Uri address, CancellationTokenSource running)
    {
        int failures = 0;
        try
        {
            while (true)
            {
                (Ending ending, bool wasRegistered) = await this.UseOneSocketAsync(address, running).ConfigureAwait(false);
                running.Token.ThrowIfCancellationRequested();
                // Not a member any more, or the sign-in isn't accepted: trying again can't help.
                this.Become(ending == Ending.Refused ? ConnectionState.Disconnected : ConnectionState.Reconnecting, running);
                if (ending == Ending.Refused)
                {
                    return;
                }
                failures = wasRegistered ? 0 : failures;
                double waitMs = Math.Min(this._firstRetry.TotalMilliseconds * (1 << Math.Min(failures, 5)), LongestRetry.TotalMilliseconds);
                failures++;
                await this._retry.WaitAsync(TimeSpan.FromMilliseconds(waitMs * (0.8 + (Random.Shared.NextDouble() * 0.4))), running.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The workout ended, or moved to another address.
        }
    }

    private async Task<(Ending Ending, bool WasRegistered)> UseOneSocketAsync(Uri address, CancellationTokenSource running)
    {
        using ClientWebSocket socket = new();
        try
        {
            string token = await getToken().ConfigureAwait(false);
            socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
            socket.Options.KeepAliveInterval = PingEvery;
            socket.Options.KeepAliveTimeout = PingEvery;
            socket.Options.CollectHttpResponseDetails = true;
            using CancellationTokenSource giveUp = CancellationTokenSource.CreateLinkedTokenSource(running.Token);
            giveUp.CancelAfter(ConnectTimeout);
            await socket.ConnectAsync(address, giveUp.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Renewing the sign-in needs the network too, so a failure there is also worth another try.
            return (socket.HttpStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? Ending.Refused : Ending.Dropped, false);
        }
        Channel<byte[]> outbox = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        lock (this._gate)
        {
            this._bestRoundTripMs = long.MaxValue;
            outbox.Writer.TryWrite(this.Registration());
        }
        Task sending = SendAllAsync(socket, outbox.Reader);
        Task<bool> receiving = this.ReceiveAllAsync(socket, outbox, running);
        _ = this.SyncClocksAsync(outbox.Writer, running.Token);
        await Task.WhenAny(receiving, Task.Delay(Timeout.Infinite, running.Token)).ConfigureAwait(false);
        lock (this._gate)
        {
            if (this._outbox == outbox)
            {
                this._outbox = null;
            }
        }
        outbox.Writer.TryComplete();
        if (!receiving.IsCompleted)
        {
            await SayGoodbyeAsync().ConfigureAwait(false);
        }
        socket.Abort();
        await sending.ConfigureAwait(false);
        return (Ending.Dropped, await receiving.ConfigureAwait(false));

        async Task SayGoodbyeAsync()
        {
            try
            {
                using CancellationTokenSource giveUp = new(GoodbyeTimeout);
                await sending.WaitAsync(giveUp.Token).ConfigureAwait(false);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "user_disconnect", giveUp.Token).ConfigureAwait(false);
                await receiving.WaitAsync(giveUp.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                // It was already gone, or too slow to say goodbye to.
            }
        }
    }

    /// <summary>True if the Brain registered this workout before the socket ended.</summary>
    private async Task<bool> ReceiveAllAsync(ClientWebSocket socket, Channel<byte[]> outbox, CancellationTokenSource running)
    {
        bool isRegistered = false;
        byte[] buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                int length = 0;
                ValueWebSocketReceiveResult part;
                do
                {
                    if (length == buffer.Length)
                    {
                        Array.Resize(ref buffer, buffer.Length * 2);
                    }
                    part = await socket.ReceiveAsync(buffer.AsMemory(length), CancellationToken.None).ConfigureAwait(false);
                    length += part.Count;
                }
                while (!part.EndOfMessage);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return isRegistered;
                }
                if (length > 0)
                {
                    isRegistered |= this.Handle((MessageType)buffer[0], buffer.AsSpan(1, length - 1), outbox, isRegistered, running);
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            return isRegistered;
        }
    }

    /// <summary>True if this was the answer that registered the workout.</summary>
    private bool Handle(MessageType type, ReadOnlySpan<byte> body, Channel<byte[]> outbox, bool isRegistered, CancellationTokenSource running)
    {
        try
        {
            switch (type)
            {
                case MessageType.RegisterSessionResponse when !isRegistered:
                    this.OnRegistered(RegisterSessionResponse.Parser.ParseFrom(body), outbox, running);
                    return true;
                case MessageType.StartSetResponse:
                    this.OnAnswered(StartSetResponse.Parser.ParseFrom(body).CorrelationId, running);
                    break;
                case MessageType.AckResponse:
                    this.OnAnswered(AckResponse.Parser.ParseFrom(body).CorrelationId, running);
                    break;
                case MessageType.ErrorResponse:
                    long refusedId = ErrorResponse.Parser.ParseFrom(body).CorrelationId;
                    this.OnRefused(refusedId, running);
                    this.OnAnswered(refusedId, running);
                    break;
                case MessageType.ClockSyncPong:
                    this.OnClockAnswer(ClockSyncPong.Parser.ParseFrom(body));
                    break;
                case MessageType.SaveStatus:
                    this.OnSaveStatus(SaveStatus.Parser.ParseFrom(body), running);
                    break;
                case MessageType.CoachCue when !running.IsCancellationRequested:
                    this.CueReceived?.Invoke(CoachCue.Parser.ParseFrom(body));
                    break;
            }
        }
        catch (InvalidProtocolBufferException)
        {
            // A newer Brain may send something this version can't read.
        }
        return false;
    }

    private void OnRegistered(RegisterSessionResponse answer, Channel<byte[]> outbox, CancellationTokenSource running)
    {
        lock (this._gate)
        {
            if (this._running != running)
            {
                return;
            }
            // Another ID means the Brain restarted and forgot the set in progress, so it is started there again.
            bool isForgotten = this._workoutId is not null && this._workoutId != answer.SessionId;
            if (isForgotten && this._startedSet is { } started && !this._unanswered.Contains(started))
            {
                this._unanswered.Insert(0, started);
            }
            this._workoutId = answer.SessionId;
            foreach (Request request in this._unanswered)
            {
                this._resentEndSetId = request.Type == MessageType.EndSetRequest ? request.Id : this._resentEndSetId;
                outbox.Writer.TryWrite(request.Bytes);
            }
            this._outbox = outbox;
        }
        this.Become(ConnectionState.Connected, running);
    }

    private void OnRefused(long id, CancellationTokenSource running)
    {
        lock (this._gate)
        {
            // An earlier set's refusal says nothing about the latest one.
            if (this._running != running || id != this._latestSetId)
            {
                return;
            }
            this.IsSetRefused = true;
            this._startedSet = null;
        }
        this.Changed?.Invoke();
    }

    private void OnAnswered(long id, CancellationTokenSource running)
    {
        lock (this._gate)
        {
            if (this._running != running)
            {
                return;
            }
            this._unanswered.RemoveAll(r => r.Id == id);
            if (this._resentEndSetId != id)
            {
                return;
            }
            this._resentEndSetId = null;
            this.SaveStatus = this._heldSaveStatus ?? this.SaveStatus;
            this._heldSaveStatus = null;
        }
        this.Changed?.Invoke();
    }

    private void OnSaveStatus(SaveStatus status, CancellationTokenSource running)
    {
        lock (this._gate)
        {
            if (this._running != running)
            {
                return;
            }
            if (this._resentEndSetId is not null)
            {
                this._heldSaveStatus = status;
                return;
            }
            this.SaveStatus = status;
        }
        this.Changed?.Invoke();
    }

    private void OnClockAnswer(ClockSyncPong pong)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (this._gate)
        {
            long roundTrip = Math.Max(0, now - pong.ClientSentMs);
            if (roundTrip < this._bestRoundTripMs)
            {
                this._bestRoundTripMs = roundTrip;
                this._brainAheadMs = ((pong.ServerReceivedMs + pong.ServerSentMs) / 2) - ((pong.ClientSentMs + now) / 2);
            }
        }
    }

    private async Task SyncClocksAsync(ChannelWriter<byte[]> outbox, CancellationToken cancel)
    {
        for (int i = 0; i < 3 && !cancel.IsCancellationRequested; i++)
        {
            lock (this._gate)
            {
                ClockSyncPing ping = new() { CorrelationId = ++this._lastId, ClientSentMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
                outbox.TryWrite(FrameCodec.EncodeControl(MessageType.ClockSyncPing, ping));
            }
            await Task.Delay(150, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void Become(ConnectionState state, CancellationTokenSource running)
    {
        lock (this._gate)
        {
            if (this._running != running)
            {
                return;
            }
            this.State = state;
        }
        this.Changed?.Invoke();
    }

    private byte[] Registration()
    {
        RegisterSessionRequest request = new() { CorrelationId = ++this._lastId, TargetDurationMin = this._durationMin };
        request.Cameras.Add(new CameraInfo { CameraSlot = 0, DeviceId = deviceName, AngleHint = CameraAngleHint.Front });
        return FrameCodec.EncodeControl(MessageType.RegisterSessionRequest, request);
    }

    /// <summary>Sends it now if connected. Either way it is kept until the Brain answers, so a drop can't lose it.</summary>
    private Request SendUntilAnswered(long id, MessageType type, IMessage message)
    {
        Request request = new(id, type, FrameCodec.EncodeControl(type, message));
        this._unanswered.Add(request);
        this._outbox?.Writer.TryWrite(request.Bytes);
        return request;
    }

    private long BrainNowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + this._brainAheadMs;

    private sealed record Request(long Id, MessageType Type, byte[] Bytes);
}
