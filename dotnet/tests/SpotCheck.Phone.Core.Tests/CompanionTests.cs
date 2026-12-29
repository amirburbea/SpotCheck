using System.Buffers.Binary;
using Microsoft.Extensions.Time.Testing;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Protocol;
using Xunit;

namespace SpotCheck.Phone.Core.Tests;

public sealed class CompanionTests
{
    private static readonly SensorControl InSet = new(SensorMode.Active, 18);
    private readonly FakeTimeProvider _time = new();
    private readonly FakeLink _link = new();
    private readonly FakeCamera _camera = new();
    private readonly CompanionSession _session;

    public CompanionTests()
    {
        this._session = new CompanionSession(this._link, this._camera, this._time);
        this._session.Start();
        this._link.Become(LinkState.Connected);
    }

    [Fact]
    public void Pairing_alone_does_not_turn_the_camera_on()
    {
        Assert.True(this._camera.IsLoaded);
        Assert.False(this._camera.IsOn);
        Assert.False(this._camera.WantsFrame!(1_000));
    }

    [Fact]
    public void The_camera_turns_off_some_time_after_the_set()
    {
        this._link.Ask(InSet);
        Assert.True(this._camera.IsOn);

        this._link.Ask(SensorControl.Resting);
        Assert.True(this._camera.IsOn);
        Assert.False(this._camera.WantsFrame!(1_000));

        this._time.Advance(CompanionSession.CameraLinger);
        Assert.False(this._camera.IsOn);
        Assert.True(this._camera.IsLoaded);
    }

    [Fact]
    public void A_rest_during_the_countdown_does_not_restart_the_camera()
    {
        this._link.Ask(InSet);
        this._link.Ask(SensorControl.Resting);
        this._time.Advance(TimeSpan.FromSeconds(3));
        this._link.Ask(InSet);
        this._time.Advance(TimeSpan.FromMinutes(2));

        Assert.True(this._camera.IsOn);
        Assert.Equal(1, this._camera.TimesTurnedOn);
    }

    [Fact]
    public void Being_asked_again_during_a_set_does_not_restart_the_camera()
    {
        this._link.Ask(InSet);
        this._link.Ask(InSet);
        Assert.Equal(1, this._camera.TimesTurnedOn);
    }

    [Fact]
    public void A_link_lost_during_a_set_keeps_the_camera_ready_for_a_while()
    {
        this._link.Ask(InSet);
        this._link.Become(LinkState.ReadyToPair);
        this._time.Advance(CompanionSession.LostLinkGrace - TimeSpan.FromSeconds(1));
        Assert.True(this._camera.IsOn);

        this._link.Become(LinkState.Connected);
        this._link.Ask(InSet);
        this._time.Advance(CompanionSession.LostLinkGrace);
        Assert.True(this._camera.IsOn);
        Assert.Equal(1, this._camera.TimesTurnedOn);
    }

    [Fact]
    public void A_main_phone_that_never_returns_does_not_leave_the_camera_on()
    {
        this._link.Ask(InSet);
        this._link.Become(LinkState.BluetoothOff);
        this._time.Advance(CompanionSession.LostLinkGrace);
        Assert.False(this._camera.IsOn);
    }

    [Fact]
    public void Losing_the_link_after_a_set_does_not_keep_the_camera_on_longer()
    {
        this._link.Ask(InSet);
        this._link.Ask(SensorControl.Resting);
        this._link.Become(LinkState.ReadyToPair);
        this._time.Advance(CompanionSession.CameraLinger);
        Assert.False(this._camera.IsOn);
    }

    [Fact]
    public void Stopping_turns_everything_off_and_ignores_late_messages()
    {
        this._link.Ask(InSet);
        this._session.Stop();
        this._link.Ask(InSet);
        Assert.False(this._camera.IsOn);
        Assert.False(this._camera.IsLoaded);
    }

    [Fact]
    public void Frames_are_limited_to_the_rate_the_main_phone_asked_for()
    {
        this._link.Ask(InSet);
        long[] cameraAt30Fps = [.. Enumerable.Range(1, 30).Select(i => 1_000 + (i * 1_000L / 30))];
        Assert.Equal(15, cameraAt30Fps.Count(at => this._camera.WantsFrame!(at)));
    }

    [Fact]
    public void Poses_are_sent_during_a_set_only()
    {
        this._camera.See(FrameSeeing(11, 23, 25, 27));
        Assert.Empty(this._link.Sent);

        this._link.Ask(InSet);
        this._camera.See(FrameSeeing(11, 23, 25, 27));
        this._camera.See(null);
        Assert.Single(this._link.Sent);

        this._link.Ask(SensorControl.Resting);
        this._camera.See(FrameSeeing(11, 23, 25, 27));
        Assert.Single(this._link.Sent);
    }

    [Fact]
    public void The_screen_says_what_the_camera_is_doing()
    {
        SynchronizationContext.SetSynchronizationContext(new ImmediateUiThread());
        CompanionViewModel screen = new(this._session, new FakeBattery());
        Assert.Equal("Bluetooth: Connected", screen.LinkText);
        Assert.Equal("Camera: Off until the next set", screen.CameraText);

        this._link.Ask(InSet);
        for (int i = 0; i <= 15; i++)
        {
            this._camera.See(FrameSeeing(11, 23, 25, 27));
            this._time.Advance(TimeSpan.FromMilliseconds(67));
        }

        this._camera.See(FrameSeeing(11, 12));
        Assert.Equal("Camera: On · 15 fps", screen.CameraText);
        Assert.Equal("Tracking: Step back, need shoulders to ankles", screen.TrackingText);
        Assert.Equal("Upload: 4.5 KB/s", screen.UploadText);

        this._link.Ask(SensorControl.Resting);
        Assert.Equal("Camera: Turning off soon", screen.CameraText);
        Assert.Equal("Tracking: Standby", screen.TrackingText);
        Assert.Equal("Upload: 0.0 KB/s", screen.UploadText);
        Assert.Equal("Battery: 82% · 31.5°C", screen.BatteryText);
    }

    [Theory]
    [InlineData(BodyView.Partial, 0, 11, 12)]
    [InlineData(BodyView.Partial, 0, 11, 12, 23, 24, 25, 26)]
    [InlineData(BodyView.Full, 11, 23, 25, 27)]
    [InlineData(BodyView.Full, 12, 24, 26, 28)]
    [InlineData(BodyView.Partial, 11, 23, 26, 28)]
    public void A_full_body_is_one_side_from_shoulder_to_ankle(BodyView expected, params int[] visibleJoints) =>
        Assert.Equal(expected, BodyViews.Of(FrameSeeing(visibleJoints)));

    [Fact]
    public void Without_a_locked_person_it_is_never_a_full_body() =>
        Assert.Equal(BodyView.Partial, BodyViews.Of(FrameSeeing(PoseFrameFlags.None, 11, 23, 25, 27)));

    [Fact]
    public void Control_messages_match_the_kotlin_main_phone()
    {
        Assert.Equal(InSet, SensorControl.Decode([1, 18]));
        Assert.Equal(new SensorControl(SensorMode.Aligning, 15), SensorControl.Decode([2, 15]));
        Assert.Equal(SensorControl.Resting, SensorControl.Decode([0, 0]));
        Assert.Equal(SensorControl.Resting, SensorControl.Decode([1]));
        Assert.Equal(SensorControl.Resting, SensorControl.Decode([9, 18]));
    }

    [Fact]
    public void A_clock_ping_is_repeated_with_this_phones_time_added()
    {
        byte[] ping = [7, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        byte[] pong = CompanionService.AnswerClockPing(ping, 123_456_789_012)!;
        Assert.Equal(20, pong.Length);
        Assert.Equal(ping, pong[..12]);
        Assert.Equal(123_456_789_012, BinaryPrimitives.ReadInt64LittleEndian(pong.AsSpan(12)));
        Assert.Null(CompanionService.AnswerClockPing(ping.AsSpan(0, 11), 1));
    }

    private static PoseFrame FrameSeeing(params int[] joints) => FrameSeeing(PoseFrameFlags.TargetLocked, joints);

    private static PoseFrame FrameSeeing(PoseFrameFlags flags, params int[] joints) => new()
    {
        Flags = flags,
        ImageLandmarks = [.. Enumerable.Range(0, PoseFrame.LandmarkCount).Select(i => new ImageLandmark(0.5f, 0.5f, joints.Contains(i) ? 0.9f : 0.1f))],
    };

    private sealed class FakeLink : ICompanionLink
    {
        public LinkState State { get; private set; } = LinkState.Starting;
        public int BytesPerSecond => 4_608;
        public List<PoseFrame> Sent { get; } = [];
        public event Action? Changed;
        public event Action<SensorControl>? ControlReceived;

        public void Start() => this.Become(LinkState.ReadyToPair);
        public void Stop() => this.Become(LinkState.Starting);

        public bool Send(PoseFrame frame)
        {
            this.Sent.Add(frame);
            return true;
        }

        public void Ask(SensorControl control) => this.ControlReceived?.Invoke(control);

        public void Become(LinkState state)
        {
            this.State = state;
            this.Changed?.Invoke();
        }
    }

    private sealed class FakeCamera : IPoseCamera
    {
        public Func<long, bool>? WantsFrame { get; set; }
        public bool IsLoaded { get; private set; }
        public bool IsOn { get; private set; }
        public int TimesTurnedOn { get; private set; }
        public event Action<PoseFrame?>? Looked;

        public void Load() => this.IsLoaded = true;
        public void Unload() => this.IsLoaded = false;
        public void TurnOff() => this.IsOn = false;
        public void See(PoseFrame? frame) => this.Looked?.Invoke(frame);

        public void TurnOn()
        {
            this.IsOn = true;
            this.TimesTurnedOn++;
        }
    }

    /// <summary>The test runner has its own context, which would run screen updates after the check.</summary>
    private sealed class ImmediateUiThread : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class FakeBattery : IBatteryReader
    {
        public BatteryReading Read() => new(82, 31.5);
    }
}
