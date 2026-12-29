using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Google.Protobuf;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;
using Xunit;

namespace SpotCheck.Phone.Core.Tests;

/// <summary>Runs the real connection against a local server that drops, refuses and forgets.</summary>
public sealed class BrainConnectionTests : IDisposable
{
    private readonly FakeBrain _brain = new();
    private readonly BrainConnection _connection = new("phone", () => Task.FromResult("test"), TimeSpan.FromMilliseconds(50));

    public void Dispose()
    {
        this._connection.Disconnect();
        this._brain.Dispose();
    }

    [Fact]
    public async Task A_dropped_workout_reconnects_and_does_not_restart_the_set()
    {
        Link first = await this.ConnectAsync(45);
        await this.StartAnsweredSetAsync(first);
        first.Cut();
        Link second = await this._brain.NextAsync();
        RegisterSessionRequest again = await second.RegisterAsync();
        Assert.Equal("phone", again.Cameras.Single().DeviceId);
        Assert.Equal(45, again.TargetDurationMin);
        await this.WaitForAsync(ConnectionState.Connected);
        await second.AssertQuietAsync();
    }

    [Fact]
    public async Task An_open_ended_workout_says_so()
    {
        this._connection.Connect(this._brain.Address, null);
        RegisterSessionRequest request = await (await this._brain.NextAsync()).RegisterAsync();
        Assert.True(request.HasTargetDurationMin);
        Assert.Equal(0, request.TargetDurationMin);
    }

    [Fact]
    public async Task Ending_a_set_while_disconnected_reaches_the_brain_later()
    {
        Link first = await this.ConnectAsync();
        await this.StartAnsweredSetAsync(first);
        this._brain.IsDown = true;
        first.Cut();
        await this.WaitForAsync(ConnectionState.Reconnecting);
        this._connection.EndSet();
        this._brain.IsDown = false;
        Link second = await this._brain.NextAsync();
        await second.RegisterAsync();
        EndSetRequest end = EndSetRequest.Parser.ParseFrom(await second.NextAsync(MessageType.EndSetRequest));
        Assert.True(end.ClientTimestampMs > 0);
        // This report is about earlier sets, so it must not show the resent one as saved.
        await second.SendAsync(MessageType.SaveStatus, new SaveStatus { PendingSets = 0 });
        await Task.Delay(200);
        Assert.Null(this._connection.SaveStatus);
        await second.SendAsync(MessageType.AckResponse, new AckResponse { CorrelationId = end.CorrelationId });
        await WaitUntilAsync("the save is reported", () => this._connection.SaveStatus is { PendingSets: 0 });
    }

    [Fact]
    public async Task Moving_to_another_address_keeps_a_set_ended_offline()
    {
        Link first = await this.ConnectAsync();
        await this.StartAnsweredSetAsync(first);
        this._brain.IsDown = true;
        first.Cut();
        await this.WaitForAsync(ConnectionState.Reconnecting);
        this._connection.EndSet();
        using FakeBrain other = new();
        this._connection.MoveTo(other.Address);
        Link second = await other.NextAsync();
        Assert.Equal("phone", (await second.RegisterAsync()).Cameras.Single().DeviceId);
        await second.NextAsync(MessageType.EndSetRequest);
    }

    [Fact]
    public async Task A_request_the_brain_never_answered_is_sent_again()
    {
        Link first = await this.ConnectAsync();
        this._connection.StartSet("back_squat", 100, 5);
        byte[] lost = await first.NextAsync(MessageType.StartSetRequest);
        first.Cut();
        Link second = await this._brain.NextAsync();
        await second.RegisterAsync();
        Assert.Equal(lost, await second.NextAsync(MessageType.StartSetRequest));
        await second.AssertQuietAsync();
    }

    [Fact]
    public async Task Poses_arrive_whole_and_are_dropped_while_disconnected()
    {
        this._connection.SendPose(Poses.Standing(1));
        Link first = await this.ConnectAsync();
        this._connection.SendPose(Poses.Standing(2));
        PoseFrame arrived = PoseFrame.DecodeBody(await first.NextAsync(MessageType.PoseFrame));
        Assert.Equal(2u, arrived.FrameSeq);
        Assert.Equal(0.6f, arrived.ImageLandmarks[11].X, 0.01f);
        Assert.Equal(PoseFrame.LandmarkCount, arrived.WorldLandmarks!.Length);
    }

    [Fact]
    public async Task A_restarted_brain_is_told_about_the_set_in_progress()
    {
        Link first = await this.ConnectAsync();
        byte[] start = await this.StartAnsweredSetAsync(first);
        await first.CloseAsync();
        Link second = await this._brain.NextAsync();
        await second.RegisterAsync("after-restart");
        Assert.Equal(start, await second.NextAsync(MessageType.StartSetRequest));
    }

    [Fact]
    public async Task Only_the_latest_set_counts_as_refused()
    {
        Link link = await this.ConnectAsync();
        this._connection.StartSet("plank", 0, 60);
        StartSetRequest first = StartSetRequest.Parser.ParseFrom(await link.NextAsync(MessageType.StartSetRequest));
        await link.SendAsync(MessageType.ErrorResponse, new ErrorResponse { CorrelationId = first.CorrelationId });
        await WaitUntilAsync("the set is refused", () => this._connection.IsSetRefused);
        this._connection.StartSet("back_squat", 100, 5);
        Assert.False(this._connection.IsSetRefused);
        await link.SendAsync(MessageType.ErrorResponse, new ErrorResponse { CorrelationId = first.CorrelationId });
        await Task.Delay(200);
        Assert.False(this._connection.IsSetRefused);
    }

    [Fact]
    public async Task A_brain_that_is_down_at_first_is_retried()
    {
        this._brain.IsDown = true;
        this._connection.Connect(this._brain.Address, 60);
        await WaitUntilAsync("it has tried twice", () => this._brain.Attempts >= 2);
        Assert.Equal(ConnectionState.Reconnecting, this._connection.State);
        this._brain.IsDown = false;
        await (await this._brain.NextAsync()).RegisterAsync();
        await this.WaitForAsync(ConnectionState.Connected);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_refused_account_is_not_retried(int status)
    {
        this._brain.RefuseWith = status;
        this._connection.Connect(this._brain.Address, 60);
        await WaitUntilAsync("it gives up", () => this._brain.Attempts == 1 && this._connection.State == ConnectionState.Disconnected);
        await Task.Delay(300);
        Assert.Equal(1, this._brain.Attempts);
    }

    [Fact]
    public async Task Leaving_delivers_the_end_of_the_set_and_the_workout_first()
    {
        Link link = await this.ConnectAsync();
        await this.StartAnsweredSetAsync(link);
        this._connection.EndSet();
        this._connection.EndWorkout();
        this._connection.Disconnect();
        Assert.Equal(ConnectionState.Disconnected, this._connection.State);
        await link.NextAsync(MessageType.EndSetRequest);
        await link.NextAsync(MessageType.EndSessionRequest);
        await Task.Delay(300);
        Assert.Equal(1, this._brain.Attempts);
    }

    [Fact]
    public async Task Cues_arrive_and_unknown_messages_are_ignored()
    {
        TaskCompletionSource<CoachCue> cue = new();
        this._connection.CueReceived += cue.SetResult;
        Link link = await this.ConnectAsync();
        await link.SendAsync((MessageType)250, new AckResponse { CorrelationId = 1 });
        await link.SendAsync(MessageType.CoachCue, new CoachCue { Text = "Knees out", RepCount = 3 });
        Assert.Equal(3, (await cue.Task.WaitAsync(TimeSpan.FromSeconds(5))).RepCount);
    }

    private static async Task WaitUntilAsync(string what, Func<bool> condition)
    {
        for (int i = 0; i < 500; i++)
        {
            if (condition())
            {
                return;
            }
            await Task.Delay(10);
        }
        Assert.Fail($"Timed out waiting until {what}.");
    }

    private Task WaitForAsync(ConnectionState state) => WaitUntilAsync($"{state}", () => this._connection.State == state);

    private async Task<Link> ConnectAsync(int minutes = 60)
    {
        this._connection.Connect(this._brain.Address, minutes);
        Link link = await this._brain.NextAsync();
        await link.RegisterAsync();
        await this.WaitForAsync(ConnectionState.Connected);
        return link;
    }

    private async Task<byte[]> StartAnsweredSetAsync(Link link)
    {
        this._connection.StartSet("back_squat", 100, 5);
        byte[] start = await link.NextAsync(MessageType.StartSetRequest);
        await link.SendAsync(MessageType.StartSetResponse, new StartSetResponse { CorrelationId = StartSetRequest.Parser.ParseFrom(start).CorrelationId });
        await Task.Delay(100);
        return start;
    }

    private sealed class FakeBrain : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly BlockingCollection<Link> _links = [];
        private int _attempts;

        public FakeBrain()
        {
            using TcpListener free = new(IPAddress.Loopback, 0);
            free.Start();
            string origin = $"http://localhost:{((IPEndPoint)free.LocalEndpoint).Port}";
            free.Stop();
            this.Address = BrainAddress.TryParse(origin)!;
            this._listener.Prefixes.Add($"{origin}/");
            this._listener.Start();
            _ = this.AcceptAsync();
        }

        public BrainAddress Address { get; }
        public int Attempts => Volatile.Read(ref this._attempts);
        public volatile bool IsDown;
        public volatile int RefuseWith;

        public Task<Link> NextAsync() => Task.Run(() => this._links.TryTake(out Link? link, 5_000) ? link : throw new TimeoutException("Nobody connected."));

        public void Dispose() => this._listener.Close();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    HttpListenerContext context = await this._listener.GetContextAsync();
                    Interlocked.Increment(ref this._attempts);
                    int refusal = this.IsDown ? 503 : this.RefuseWith;
                    if (refusal != 0)
                    {
                        context.Response.StatusCode = refusal;
                        context.Response.Close();
                        continue;
                    }
                    Assert.Equal("Bearer test", context.Request.Headers["Authorization"]);
                    this._links.Add(new((await context.AcceptWebSocketAsync(null)).WebSocket));
                }
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                // The test is over.
            }
        }
    }

    /// <summary>One accepted connection.</summary>
    private sealed class Link
    {
        private readonly WebSocket _socket;
        private readonly BlockingCollection<(MessageType Type, byte[] Body)> _received = [];

        public Link(WebSocket socket)
        {
            this._socket = socket;
            _ = this.ReceiveAsync();
        }

        /// <summary>Ends it with no goodbye, as a Wi-Fi drop would.</summary>
        public void Cut() => this._socket.Abort();

        public Task CloseAsync() => this._socket.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "shutting down", CancellationToken.None);

        public Task SendAsync(MessageType type, IMessage message) =>
            this._socket.SendAsync(FrameCodec.EncodeControl(type, message), WebSocketMessageType.Binary, true, CancellationToken.None);

        public async Task<RegisterSessionRequest> RegisterAsync(string workoutId = "workout-1")
        {
            RegisterSessionRequest request = RegisterSessionRequest.Parser.ParseFrom(await this.NextAsync(MessageType.RegisterSessionRequest));
            await this.SendAsync(MessageType.RegisterSessionResponse, new RegisterSessionResponse { CorrelationId = request.CorrelationId, SessionId = workoutId, SessionStartEpochMs = 1_000 });
            return request;
        }

        public Task<byte[]> NextAsync(MessageType type) => Task.Run(() =>
        {
            Assert.True(this._received.TryTake(out (MessageType Type, byte[] Body) message, 5_000), $"Expected {type} but nothing arrived.");
            Assert.Equal(type, message.Type);
            return message.Body;
        });

        public async Task AssertQuietAsync()
        {
            await Task.Delay(300);
            Assert.Empty(this._received);
        }

        private async Task ReceiveAsync()
        {
            byte[] buffer = new byte[4096];
            try
            {
                while (await this._socket.ReceiveAsync(buffer, CancellationToken.None) is { MessageType: WebSocketMessageType.Binary } part)
                {
                    if ((MessageType)buffer[0] != MessageType.ClockSyncPing)
                    {
                        this._received.Add(((MessageType)buffer[0], buffer[1..part.Count]));
                    }
                }
                await this._socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
            }
            catch (Exception e) when (e is WebSocketException or ObjectDisposedException or HttpListenerException or InvalidOperationException)
            {
                // Cut off.
            }
        }
    }
}
