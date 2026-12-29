using Microsoft.Extensions.Time.Testing;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;
using SpotCheck.Phone.Core.Workout;
using Xunit;

namespace SpotCheck.Phone.Core.Tests;

/// <summary>The whole app except its screens, against a pretend Brain and sign-in provider.</summary>
public sealed class AppTests : IDisposable
{
    private readonly FakeStore _store = new();
    private readonly FakeServers _servers = new();
    private readonly FakeBrowser _browser = new();
    private readonly FakeVault _vault = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly DialogViewModel _dialog = new();
    private readonly FakeNetworkAccess _network = new();
    private readonly FakeWebData _webData = new();
    private readonly FakeTimeProvider _time = new();
    private readonly FakeLink _link = new();
    private readonly FakeConnection _connection = new();
    private readonly FakeCamera _camera = new();
    private readonly FakeCameraAccess _cameraAccess = new();
    private readonly FakeSpeaker _speaker = new();
    private readonly SynchronizationContext? _before = SynchronizationContext.Current;
    private AppViewModel _app;

    public AppTests()
    {
        // Everything here answers at once, so each step is finished when its call returns.
        SynchronizationContext.SetSynchronizationContext(new ImmediateUiThread());
        this._app = this.StartApp();
    }

    public void Dispose() => SynchronizationContext.SetSynchronizationContext(this._before);

    [Fact]
    public void The_first_start_asks_how_the_phone_is_used_then_for_the_brain()
    {
        Assert.Equal(Screen.ModePicker, this._app.Screen);
        this._app.UseAsSpotterCommand.Execute(null);
        Assert.Equal(Screen.BrainSetup, this._app.Screen);
        Assert.False(this._app.BrainSetup.CanCancel);
    }

    [Fact]
    public void A_companion_needs_no_brain_and_no_sign_in()
    {
        this._app.UseAsCompanionCommand.Execute(null);
        Assert.Equal(Screen.Companion, this._app.Screen);
        this._app = this.StartApp();
        Assert.Equal(Screen.Companion, this._app.Screen);
        Assert.Empty(this._servers.Requests);
    }

    [Fact]
    public void Leaving_companion_mode_stops_it()
    {
        this._app.UseAsCompanionCommand.Execute(null);
        this._companion!.Start();
        this._app.ChooseModeCommand.Execute(null);
        Assert.Equal(LinkState.Starting, this._link.State);
        Assert.Equal(Screen.ModePicker, this._app.Screen);
    }

    [Fact]
    public async Task An_address_is_saved_only_when_a_brain_answers()
    {
        this._app.UseAsSpotterCommand.Execute(null);
        this._servers.Service = "Something else";
        await this.ConnectAsync();
        Assert.Contains("not a SpotCheck Brain", this._app.BrainSetup.Problem);
        this._servers.IsBrainUp = false;
        await this.ConnectAsync();
        Assert.Contains("Nothing answered", this._app.BrainSetup.Problem);
        Assert.Equal(Screen.BrainSetup, this._app.Screen);
        this._servers.IsBrainUp = true;
        this._servers.Service = "SpotCheck.Brain";
        await this.ConnectAsync();
        Assert.Equal(Screen.SignIn, this._app.Screen);
    }

    [Fact]
    public async Task Refusing_the_home_network_explains_what_to_do()
    {
        this._network.IsAllowed = false;
        this._app.UseAsSpotterCommand.Execute(null);
        await this.ConnectAsync();
        Assert.Contains("Nearby devices", this._app.BrainSetup.Problem);
        Assert.Empty(this._servers.Requests);
    }

    [Fact]
    public async Task The_button_names_the_provider_and_follows_a_rename()
    {
        this._app.UseAsSpotterCommand.Execute(null);
        await this.ConnectAsync();
        Assert.Equal("Sign in with Example ID", this._app.SignIn.SignInText);
        this._servers.ProviderName = "Google";
        this._app = this.StartApp();
        await this._app.OnShownAsync();
        Assert.Equal("Sign in with Google", this._app.SignIn.SignInText);
        this._servers.ProviderName = null;
        await this._app.OnShownAsync();
        Assert.Equal("Sign in", this._app.SignIn.SignInText);
    }

    [Fact]
    public async Task Signing_in_shows_the_accounts_gyms_and_usual_duration()
    {
        await this.SignInAsync();
        Assert.Equal(Screen.Lobby, this._app.Screen);
        Assert.Equal(["Alpha Gym", "Zeta Gym"], this._app.Lobby.Gyms.Select(g => g.Text));
        Assert.Equal("Alpha Gym", this._app.Lobby.GymName);
        Assert.Equal(90, this._app.Lobby.DurationMin);
        Assert.Equal("ann", this._app.UserName);
        Assert.True(this._app.CanManageHub);
        this._app.Lobby.Gyms[1].Choose.Execute(null);
        Assert.Equal("Zeta Gym", this._app.Lobby.GymName);
        Assert.Equal([false, true], this._app.Lobby.Gyms.Select(g => g.IsSelected));
    }

    [Fact]
    public async Task The_next_person_sees_nothing_from_the_previous_one()
    {
        await this.SignInAsync();
        this._app.OpenProfileCommand.Execute(null);
        this._app.SignOutCommand.Execute(null);
        Assert.Equal(Screen.SignIn, this._app.Screen);
        Assert.Equal(1, this._webData.Cleared);
        Assert.Empty(this._app.Lobby.Gyms);
        Assert.Equal("", this._app.UserName);
        this._browser.Person = "bob";
        await this._app.SignIn.SignInCommand.ExecuteAsync(null);
        Assert.Contains("prompt=login", this._browser.Start!.Query);
        Assert.Equal(Screen.Lobby, this._app.Screen);
        Assert.Equal("bob", this._app.UserName);
        Assert.False(this._app.CanManageHub);
        Assert.Equal(60, this._app.Lobby.DurationMin);
        Assert.Equal("No gym selected", this._app.Lobby.GymName);
        Assert.True(this._app.Lobby.HasNoGyms);
    }

    [Fact]
    public async Task A_late_answer_about_the_previous_person_is_ignored()
    {
        TaskCompletionSource slow = new();
        this._servers.AccountDelay = slow.Task;
        await this.SignInAsync();
        this._app.SignOutCommand.Execute(null);
        slow.SetResult();
        Assert.Null(this._app.Lobby.Profile);
        Assert.Empty(this._app.Lobby.Gyms);
        this._browser.Person = "bob";
        await this._app.SignIn.SignInCommand.ExecuteAsync(null);
        Assert.Equal("bob", this._app.UserName);
    }

    [Fact]
    public async Task An_account_that_is_not_a_member_goes_to_the_invite_page_once()
    {
        this._servers.NotMembers.Add("ann");
        await this.SignInAsync();
        Assert.Equal(WebRoute.Join, this._app.Page);
        Assert.True(this._app.GoBack());
        Assert.Equal(Screen.Lobby, this._app.Screen);
        Assert.True(this._app.Lobby.NeedsInvite);
        this._servers.NotMembers.Clear();
        this._app.Lobby.JoinCommand.Execute(null);
        this._app.GoBack();
        Assert.False(this._app.Lobby.NeedsInvite);
        Assert.Equal("Alpha Gym", this._app.Lobby.GymName);
    }

    [Fact]
    public async Task The_saved_sign_in_is_offered_once_at_start()
    {
        this._dialogs.Answer = true;
        await this.SignInAsync();
        Assert.Equal(["Save sign-in?"], this._dialogs.Asked);
        this._vault.BacksOut = true;
        this._app = this.StartApp();
        await this._app.OnShownAsync();
        Assert.Equal(Screen.SignIn, this._app.Screen);
        Assert.True(this._app.SignIn.CanUnlock);
        this._vault.BacksOut = false;
        // Coming back to the app doesn't ask again by itself.
        await this._app.OnShownAsync();
        Assert.Equal(Screen.SignIn, this._app.Screen);
        await this._app.SignIn.UnlockCommand.ExecuteAsync(null);
        Assert.Equal(Screen.Lobby, this._app.Screen);
    }

    [Fact]
    public async Task Unlocking_while_offline_says_so_and_can_be_tried_again()
    {
        this._dialogs.Answer = true;
        await this.SignInAsync();
        this._servers.IsProviderUp = false;
        this._app = this.StartApp();
        await this._app.OnShownAsync();
        Assert.Contains("still saved", this._app.SignIn.Problem);
        Assert.True(this._app.SignIn.CanUnlock);
        this._servers.IsProviderUp = true;
        await this._app.SignIn.UnlockCommand.ExecuteAsync(null);
        Assert.Equal(Screen.Lobby, this._app.Screen);
    }

    [Fact]
    public async Task A_sign_in_that_ends_by_itself_returns_to_the_sign_in_screen_with_a_reason()
    {
        await this.SignInAsync();
        this._servers.ValidRefreshTokens.Clear();
        this._time.Advance(TimeSpan.FromHours(2));
        await this._app.Lobby.LoadAsync();
        Assert.Equal(Screen.SignIn, this._app.Screen);
        Assert.Contains("expired", this._app.SignIn.Problem);
        Assert.Empty(this._app.Lobby.Gyms);
    }

    [Fact]
    public async Task The_lobby_watches_the_brain_only_while_it_is_showing()
    {
        await this.SignInAsync();
        await this._app.OnShownAsync();
        Assert.Equal(BrainStatus.Ready, this._app.Lobby.Status);
        this._servers.IsBrainUp = false;
        this._time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal("Can't reach Brain · Retry", this._app.Lobby.StatusText);
        this._servers.IsBrainUp = true;
        await this._app.Lobby.CheckNowCommand.ExecuteAsync(null);
        Assert.Equal(BrainStatus.Ready, this._app.Lobby.Status);
        this._app.OnHidden();
        int before = this._servers.Requests.Count;
        this._time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(before, this._servers.Requests.Count);
    }

    [Fact]
    public async Task Gyms_load_by_themselves_once_the_brain_is_back()
    {
        await this.SignInAsync();
        this._dialogs.Answer = true;
        await this._app.OnShownAsync();
        this._app.SignOutCommand.Execute(null);
        this._servers.IsBrainUp = false;
        await this._app.SignIn.SignInCommand.ExecuteAsync(null);
        Assert.NotNull(this._app.Lobby.Problem);
        Assert.False(this._app.Lobby.HasNoGyms);
        this._servers.IsBrainUp = true;
        this._time.Advance(TimeSpan.FromSeconds(10));
        Assert.Null(this._app.Lobby.Problem);
        Assert.Equal("Alpha Gym", this._app.Lobby.GymName);
    }

    [Fact]
    public async Task Changing_the_brain_can_be_cancelled()
    {
        await this.SignInAsync();
        this._app.OpenMenuCommand.Execute(null);
        this._app.ChangeBrainCommand.Execute(null);
        Assert.False(this._app.IsMenuOpen);
        Assert.Equal(Screen.BrainSetup, this._app.Screen);
        Assert.True(this._app.BrainSetup.CanCancel);
        Assert.True(this._app.GoBack());
        Assert.Equal(Screen.Lobby, this._app.Screen);
        Assert.False(this._app.GoBack());
    }

    [Fact]
    public async Task A_brain_with_another_provider_needs_a_new_sign_in()
    {
        await this.SignInAsync();
        this._app.ChangeBrainCommand.Execute(null);
        this._servers.ClientId = "another";
        await this.ConnectAsync();
        Assert.Equal(Screen.SignIn, this._app.Screen);
        Assert.Empty(this._app.Lobby.Gyms);
    }

    [Fact]
    public async Task Back_answers_an_open_question_with_no()
    {
        Task<bool> first = this._dialog.AskAsync("Save?", "", "Save", "Not now");
        Task<bool> second = this._dialog.AskAsync("Sure?", "", "Yes", "No");
        Assert.False(await first);
        Assert.True(this._app.GoBack());
        Assert.False(await second);
        Assert.False(this._dialog.IsOpen);
        Task<bool> third = this._dialog.AskAsync("Read this", "", "OK");
        this._dialog.YesCommand.Execute(null);
        Assert.True(await third);
    }

    [Fact]
    public async Task A_set_goes_from_the_lobby_to_rest()
    {
        await this.StartWorkoutAsync();
        Assert.Equal(Screen.UpNext, this._app.Screen);
        Assert.Equal(BrainStatus.Connecting, this._app.Status);
        Assert.Equal("0m / 90m", this.Workout.WorkoutClock);
        this._connection.Become(ConnectionState.Connected);
        this.Workout.BeginSetCommand.Execute(null);
        Assert.Equal(Screen.LiveSet, this._app.Screen);
        Assert.Equal("Starting in 0:03", this.Workout.Banner);
        Assert.Equal("Start Now", this.Workout.SetButtonText);
        this.Wait(2);
        Assert.Equal("Starting in 0:01", this.Workout.Banner);
        Assert.Empty(this._connection.Log);
        this.Wait(1);
        Assert.Equal(["start back_squat 102.1 kg × 5"], this._connection.Log);
        Assert.Equal("Go", this.Workout.Banner);
        this._connection.Say("Knees out", 1);
        Assert.Equal("1 / 5", this.Workout.RepsText);
        this.Wait(4);
        Assert.Null(this.Workout.Banner);
        Assert.Null(this.Workout.Cue);
        Assert.Equal("0:04", this.Workout.SetClock);
        this.Workout.ToggleSetCommand.Execute(null);
        Assert.Equal(Screen.Rest, this._app.Screen);
        Assert.Equal("1 rep · 0:04 · 225 lb", this.Workout.LastSetText);
        Assert.Equal("Saving…", this.Workout.SaveText);
        this._connection.Report(new() { PendingSets = 0 });
        Assert.Equal("Saved", this.Workout.SaveText);
        this.Wait(121);
        Assert.True(this.Workout.IsRestOver);
        Assert.Equal("Target 2:00 (+0:01 over)", this.Workout.RestText);
        this.Workout.BeginNextSetCommand.Execute(null);
        Assert.Equal("Set 2 of 4 · 225 lb", this.Workout.SetText);
    }

    [Fact]
    public async Task A_set_the_brain_turned_down_never_looks_saved()
    {
        await this.StartWorkoutAsync();
        this._connection.Become(ConnectionState.Connected);
        this.Workout.ToggleSetCommand.Execute(null);
        this._connection.Refuse();
        Assert.True(this.Workout.HasLiveProblem);
        Assert.Contains("didn't accept", this.Workout.LiveProblem);
        this.Workout.ToggleSetCommand.Execute(null);
        this._connection.Report(new() { PendingSets = 0 });
        Assert.Contains("didn't accept", this.Workout.SaveText);
        this.Workout.BeginNextSetCommand.Execute(null);
        this._connection.Become(ConnectionState.Connected);
        Assert.False(this.Workout.HasLiveProblem);
    }

    [Fact]
    public async Task Signing_out_during_a_set_saves_it_first()
    {
        await this.StartWorkoutAsync();
        this.Workout.ToggleSetCommand.Execute(null);
        this._app.SignOutCommand.Execute(null);
        Assert.Equal(["start back_squat 102.1 kg × 5", "end set", "end workout", "disconnect"], this._connection.Log);
        Assert.Equal(Screen.SignIn, this._app.Screen);
        await this._app.SignIn.SignInCommand.ExecuteAsync(null);
        Assert.Equal(Screen.Lobby, this._app.Screen);
    }

    [Fact]
    public async Task Leaving_spotter_mode_during_a_set_saves_it_but_keeps_the_workout()
    {
        await this.StartWorkoutAsync();
        this.Workout.ToggleSetCommand.Execute(null);
        this._app.SwitchModeCommand.Execute(null);
        Assert.Equal(["start back_squat 102.1 kg × 5", "end set", "disconnect"], this._connection.Log);
        this._app.SwitchModeCommand.Execute(null);
        Assert.Equal(Screen.Lobby, this._app.Screen);
    }

    [Fact]
    public async Task A_web_page_opened_during_a_workout_returns_to_it()
    {
        await this.StartWorkoutAsync();
        this._app.OpenProfileCommand.Execute(null);
        Assert.Equal(Screen.WebPage, this._app.Screen);
        Assert.Equal("← Back to workout", this._app.BackText);
        this._app.ClosePageCommand.Execute(null);
        Assert.Equal(Screen.UpNext, this._app.Screen);
        this.Workout.EndWorkoutCommand.Execute(null);
        Assert.Equal(Screen.Lobby, this._app.Screen);
        Assert.Equal("← Back to lobby", this._app.BackText);
    }

    [Fact]
    public async Task Back_never_ends_a_set_and_asks_before_ending_the_workout()
    {
        await this.StartWorkoutAsync();
        this.Workout.ToggleSetCommand.Execute(null);
        Assert.True(this._app.GoBack());
        Assert.True(this.Workout.IsSetActive);
        this.Workout.ToggleSetCommand.Execute(null);
        Assert.True(this._app.GoBack());
        Assert.Equal(Screen.Rest, this._app.Screen);
        Assert.Contains("End this workout?", this._dialogs.Asked);
        this._dialogs.Answer = true;
        Assert.True(this._app.GoBack());
        Assert.Equal(Screen.Lobby, this._app.Screen);
    }

    [Fact]
    public async Task The_remote_starts_and_ends_sets_but_only_there()
    {
        await this.StartWorkoutAsync();
        Assert.False(this._app.PressRemote());
        this.Workout.BeginSetCommand.Execute(null);
        Assert.True(this._app.PressRemote());
        Assert.True(this.Workout.IsSetActive);
        Assert.True(this._app.PressRemote());
        Assert.True(this.Workout.IsSetActive);
        this.Wait(1);
        Assert.True(this._app.PressRemote());
        Assert.Equal(Screen.Rest, this._app.Screen);
        this.Wait(1);
        Assert.True(this._app.PressRemote());
        Assert.True(this.Workout.IsSetActive);
        Assert.Equal(2, this.Workout.SetNumber);
    }

    [Fact]
    public async Task Weights_change_in_the_unit_shown_and_each_exercise_keeps_its_own()
    {
        await this.StartWorkoutAsync();
        this.Workout.HeavierCommand.Execute(null);
        Assert.Equal("230 lb", this.Workout.Exercise.WeightText);
        this.Workout.ToggleUnitCommand.Execute(null);
        Assert.Equal("104.5 kg", this.Workout.Exercise.WeightText);
        this.Workout.LighterCommand.Execute(null);
        Assert.Equal("102 kg", this.Workout.Exercise.WeightText);
        this.Workout.Exercises[2].Choose.Execute(null);
        this.Workout.LighterCommand.Execute(null);
        Assert.Equal("Bodyweight", this.Workout.Exercise.WeightText);
        this.Workout.Exercises[0].Choose.Execute(null);
        Assert.Equal("102 kg", this.Workout.Exercise.WeightText);
    }

    [Fact]
    public async Task Changing_the_brains_address_carries_the_workout_on()
    {
        await this.StartWorkoutAsync();
        this._app.ChangeBrainCommand.Execute(null);
        await this.ConnectAsync();
        Assert.Equal(["move"], this._connection.Log);
        Assert.Equal(Screen.UpNext, this._app.Screen);
        this._app.ChangeBrainCommand.Execute(null);
        this._servers.ClientId = "another";
        await this.ConnectAsync();
        Assert.Equal(["move", "disconnect"], this._connection.Log);
        Assert.Equal(Screen.SignIn, this._app.Screen);
    }

    [Fact]
    public async Task The_camera_is_on_only_while_lining_up_and_during_a_set()
    {
        await this.StartWorkoutAsync();
        Assert.True(this._camera.IsLoaded);
        Assert.False(this._camera.IsOn);
        this.Workout.AlignCameraCommand.Execute(null);
        Assert.Equal(Screen.Alignment, this._app.Screen);
        Assert.True(this._camera.IsOn);
        this.Workout.BeginSetCommand.Execute(null);
        this.Wait(3);
        Assert.True(this.Workout.IsSetActive);
        Assert.Equal(1, this._camera.TimesTurnedOn);
        this.Workout.ToggleSetCommand.Execute(null);
        Assert.False(this._camera.IsOn);
        this.Workout.BeginNextSetCommand.Execute(null);
        Assert.True(this._camera.IsOn);
        Assert.True(this._app.GoBack());
        Assert.False(this._camera.IsOn);
        this.Workout.EndWorkoutCommand.Execute(null);
        Assert.False(this._camera.IsLoaded);
    }

    [Fact]
    public async Task A_web_page_turns_the_camera_off_unless_a_set_is_on()
    {
        await this.StartWorkoutAsync();
        this.Workout.AlignCameraCommand.Execute(null);
        this._app.OpenProfileCommand.Execute(null);
        Assert.False(this._camera.IsOn);
        this._app.ClosePageCommand.Execute(null);
        Assert.True(this._camera.IsOn);
        this.Workout.BeginSetCommand.Execute(null);
        this.Workout.ToggleSetCommand.Execute(null);
        this._app.OpenProfileCommand.Execute(null);
        Assert.True(this._camera.IsOn);
        this._app.SignOutCommand.Execute(null);
        Assert.False(this._camera.IsOn);
    }

    [Fact]
    public async Task Poses_go_to_the_brain_only_during_a_set()
    {
        await this.StartWorkoutAsync();
        this.Workout.AlignCameraCommand.Execute(null);
        Assert.Equal("Starting the camera…", this.Workout.CameraText);
        this._camera.See(null);
        Assert.Equal("Looking for you…", this.Workout.CameraText);
        this._camera.See(Poses.Standing());
        Assert.True(this.Workout.IsLinedUp);
        Assert.Equal("Full body in view ✓", this.Workout.AlignmentText);
        Assert.StartsWith("Front view", this.Workout.CameraText);
        Assert.Empty(this._connection.Poses);
        this.Workout.BeginSetCommand.Execute(null);
        this._camera.See(Poses.Standing());
        Assert.Empty(this._connection.Poses);
        this.Wait(3);
        this._camera.See(Poses.Standing());
        this._camera.See(null);
        Assert.Single(this._connection.Poses);
        this.Workout.ToggleSetCommand.Execute(null);
        this._camera.See(Poses.Standing());
        Assert.Single(this._connection.Poses);
        Assert.Null(this.Workout.Lifter);
    }

    [Fact]
    public async Task A_lifter_who_left_stops_showing()
    {
        await this.StartWorkoutAsync();
        this.Workout.AlignCameraCommand.Execute(null);
        this._camera.See(Poses.Standing());
        this._camera.See(null);
        Assert.NotNull(this.Workout.Lifter);
        this.Wait(1);
        Assert.Null(this.Workout.Lifter);
        Assert.False(this.Workout.IsLinedUp);
        Assert.Equal(this.Workout.Exercise.CameraHint, this.Workout.AlignmentText);
    }

    [Fact]
    public async Task Without_the_camera_permission_it_says_so_and_can_be_fixed()
    {
        await this.StartWorkoutAsync();
        this._connection.Become(ConnectionState.Connected);
        this._cameraAccess.IsAllowed = false;
        this.Workout.AlignCameraCommand.Execute(null);
        Assert.True(this.Workout.IsCameraBlocked);
        Assert.False(this._camera.IsOn);
        Assert.Contains("isn't allowed to use the camera", this.Workout.LiveProblem);
        int asked = this._cameraAccess.Asked;
        await this._app.OnShownAsync();
        Assert.Equal(asked, this._cameraAccess.Asked);
        await this.Workout.AllowCameraCommand.ExecuteAsync(null);
        Assert.Equal(1, this._cameraAccess.TimesSettingsOpened);
        this._cameraAccess.IsAllowed = true;
        await this._app.OnShownAsync();
        Assert.False(this.Workout.HasLiveProblem);
        Assert.True(this._camera.IsOn);
    }

    [Fact]
    public async Task Cues_are_spoken_and_mark_joints_for_a_moment()
    {
        await this.StartWorkoutAsync();
        this.Workout.ToggleSetCommand.Execute(null);
        this._connection.Say("Knees out", 0, 25, 26);
        Assert.Equal([25, 26], this.Workout.RedJoints);
        this.Wait(2);
        Assert.NotEmpty(this.Workout.RedJoints);
        this.Wait(1);
        Assert.Empty(this.Workout.RedJoints);
        this._connection.Say("Knees out", 0, 25, 26);
        this._connection.CountRep(1);
        Assert.Empty(this.Workout.RedJoints);
        Assert.Equal("Knees out", this.Workout.Cue);
        this.Workout.ToggleSetCommand.Execute(null);
        this._connection.Say("Good set", 1);
        Assert.Equal(["Go (Duck)", "Knees out (Duck)", "Knees out (Duck)", "Set ended (Duck)", "Good set (Duck)"], this._speaker.Said);
    }

    [Fact]
    public void The_theme_is_remembered()
    {
        this._app.Themes.Single(t => t.Text == "Dark").Choose.Execute(null);
        this._app = this.StartApp();
        Assert.Equal(ThemeChoice.Dark, this._app.Theme);
        Assert.Equal("Dark", this._app.Themes.Single(t => t.IsSelected).Text);
    }

    private WorkoutViewModel Workout => this._app.Workout;

    private CompanionSession? _companion;

    private async Task StartWorkoutAsync()
    {
        await this.SignInAsync();
        this._app.StartWorkoutCommand.Execute(null);
        this._connection.Log.Clear();
    }

    /// <summary>One second at a time, because each tick sets up the next.</summary>
    private void Wait(int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            this._time.Advance(TimeSpan.FromSeconds(1));
        }
    }

    private AppViewModel StartApp()
    {
        HttpClient http = new(this._servers);
        DeviceSettings settings = new(this._store);
        BrainApi api = new(http);
        SignInSession session = new(http, this._browser, this._vault, settings, this._time);
        this._companion = new(this._link, new FakeCamera(), this._time);
        BrainSetupViewModel brainSetup = new(settings, api, session, this._network);
        return new(settings, session, this._companion, this._webData, brainSetup, new(settings, api, session, this._dialogs), new(settings, api, session, this._network, this._time), new(this._connection, this._dialogs, new(this._camera, this._time), this._cameraAccess, this._speaker, this._time), this._dialog);
    }

    private Task ConnectAsync()
    {
        this._app.BrainSetup.Address = "192.168.1.20:5000";
        return this._app.BrainSetup.ConnectCommand.ExecuteAsync(null);
    }

    private async Task SignInAsync()
    {
        this._app.UseAsSpotterCommand.Execute(null);
        await this.ConnectAsync();
        await this._app.SignIn.SignInCommand.ExecuteAsync(null);
    }
}
