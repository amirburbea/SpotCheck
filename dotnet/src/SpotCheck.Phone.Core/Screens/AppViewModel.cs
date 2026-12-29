using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Settings;
using SpotCheck.Phone.Core.Workout;

namespace SpotCheck.Phone.Core.Screens;

/// <summary>Decides which screen shows, and holds the menu. Create it on the UI thread.</summary>
public sealed partial class AppViewModel : ObservableObject
{
    private readonly DeviceSettings _settings;
    private readonly SignInSession _session;
    private readonly CompanionSession _companion;
    private readonly IWebData _webData;
    private bool _isChangingBrain;
    private bool _isVisible;

    public AppViewModel(DeviceSettings settings, SignInSession session, CompanionSession companion, IWebData webData, BrainSetupViewModel brainSetup, SignInViewModel signIn, LobbyViewModel lobby, WorkoutViewModel workout, DialogViewModel dialog)
    {
        this._settings = settings;
        this._session = session;
        this._companion = companion;
        this._webData = webData;
        this.BrainSetup = brainSetup;
        this.SignIn = signIn;
        this.Lobby = lobby;
        this.Workout = workout;
        this.Dialog = dialog;
        this.Mode = settings.Mode;
        this.Theme = settings.Theme;
        this.Themes = this.ListThemes();
        SynchronizationContext? ui = SynchronizationContext.Current;
        brainSetup.Connected += this.OnBrainConnected;
        brainSetup.Cancelled += this.OnBrainSetupCancelled;
        signIn.SignedIn += this.OnSignedIn;
        lobby.InviteNeeded += () => this.OpenPage(WebRoute.Join);
        lobby.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LobbyViewModel.Profile))
            {
                this.OnPropertyChanged(nameof(this.UserName));
                this.OnPropertyChanged(nameof(this.CanManageHub));
            }
            this.OnStatusChanged(e.PropertyName == nameof(LobbyViewModel.Status));
        };
        workout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkoutViewModel.Step))
            {
                this.OnPropertyChanged(nameof(this.BackText));
                this.Refresh();
            }
            this.OnStatusChanged(e.PropertyName is nameof(WorkoutViewModel.Status) or nameof(WorkoutViewModel.Step));
        };
        session.Ended += reason =>
        {
            if (ui is null)
            {
                this.LeaveAccount(reason);
            }
            else
            {
                ui.Post(_ => this.LeaveAccount(reason), null);
            }
        };
        this.Screen = this.PickScreen();
    }

    public BrainSetupViewModel BrainSetup { get; }
    public SignInViewModel SignIn { get; }
    public LobbyViewModel Lobby { get; }
    public WorkoutViewModel Workout { get; }
    public DialogViewModel Dialog { get; }

    [ObservableProperty]
    public partial Screen Screen { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSpotter))]
    [NotifyPropertyChangedFor(nameof(ModeText))]
    [NotifyPropertyChangedFor(nameof(OtherModeText))]
    public partial AppMode Mode { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPage))]
    public partial WebRoute? Page { get; private set; }

    [ObservableProperty]
    public partial bool IsMenuOpen { get; private set; }

    [ObservableProperty]
    public partial ThemeChoice Theme { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<Choice> Themes { get; private set; }

    private bool IsInWorkout => this.Screen is Screen.UpNext or Screen.Alignment or Screen.LiveSet or Screen.Rest;
    public bool IsSpotter => this.Mode == AppMode.Spotter;
    public bool HasPage => this.Page is not null;
    public BrainStatus Status => this.Workout.IsOn ? this.Workout.Status : this.Lobby.Status;
    public bool IsBrainMissing => this.Status.Light == BrainLight.Bad;
    public string BackText => this.Workout.IsOn ? "← Back to workout" : "← Back to lobby";
    public string ModeText => this.IsSpotter ? "Spotter Mode" : "Companion Mode";
    public string OtherModeText => this.IsSpotter ? "Switch to Companion Mode" : "Switch to Spotter Mode";
    public string UserName => this.Lobby.Profile?.DisplayName ?? this._session.Name;
    public string BrainText => this._settings.Brain is { } brain ? brain.IsOverUsb ? $"{brain} (through the USB cable)" : brain.BaseUrl : "";

    /// <summary>The Brain checks this again. It only keeps a page that would refuse them out of the menu.</summary>
    public bool CanManageHub => this.Lobby.Profile?.CanManageHub == true;

    /// <summary>The app came to the front.</summary>
    public async Task OnShownAsync()
    {
        this._isVisible = true;
        this.WatchBrain();
        // The camera may have been allowed on the settings page.
        this.Workout.OnShown(this.IsInWorkout);
        if (this.Screen == Screen.SignIn && this.SignIn.IsIdle)
        {
            await this.SignIn.OpenAsync(this.SignIn.Problem).ConfigureAwait(true);
        }
    }

    public void OnHidden()
    {
        this._isVisible = false;
        this.WatchBrain();
    }

    /// <summary>The phone's Back button. False if there is nothing to go back to, so the app should close.</summary>
    public bool GoBack()
    {
        if (this.Dialog.IsOpen)
        {
            this.Dialog.NoCommand.Execute(null);
            return true;
        }
        if (this.IsMenuOpen)
        {
            this.IsMenuOpen = false;
            return true;
        }
        if (this.Screen == Screen.WebPage)
        {
            this.ClosePage();
            return true;
        }
        if (this.Screen == Screen.BrainSetup && this._isChangingBrain)
        {
            this.OnBrainSetupCancelled();
            return true;
        }
        if (this.IsInWorkout)
        {
            this.Workout.GoBack();
            return true;
        }
        return false;
    }

    /// <summary>A volume button, or a remote that acts as one. False if it should change the volume.</summary>
    public bool PressRemote() => this.IsInWorkout && !this.IsMenuOpen && !this.Dialog.IsOpen && this.Workout.PressRemote();

    /// <summary>The app is closing for good.</summary>
    public void Close() => this.Workout.Leave(isFinished: false);

    [RelayCommand]
    private void StartWorkout()
    {
        if (this._settings.Brain is { } brain)
        {
            this.Workout.Start(brain, this.Lobby.DurationMin, this.Lobby.Profile?.DefaultWeightUnit ?? WeightUnit.Lb);
        }
    }

    [RelayCommand]
    private Task CheckBrainAsync()
    {
        this.Workout.RetryNow();
        return this.Lobby.CheckNowCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private void OpenMenu() => this.IsMenuOpen = true;

    [RelayCommand]
    private void CloseMenu() => this.IsMenuOpen = false;

    [RelayCommand]
    private void UseAsSpotter() => this.ChangeMode(AppMode.Spotter);

    [RelayCommand]
    private void UseAsCompanion() => this.ChangeMode(AppMode.Companion);

    [RelayCommand]
    private void SwitchMode() => this.ChangeMode(this.IsSpotter ? AppMode.Companion : AppMode.Spotter);

    [RelayCommand]
    private void ChooseMode() => this.ChangeMode(AppMode.Unset);

    [RelayCommand]
    private void ChangeBrain()
    {
        this._isChangingBrain = true;
        this.BrainSetup.Open();
        this.Refresh();
    }

    [RelayCommand]
    private void OpenGymBuilder() => this.OpenPage(WebRoute.GymBuilder);

    [RelayCommand]
    private void OpenProfile() => this.OpenPage(WebRoute.Profile);

    [RelayCommand]
    private void OpenHubAdmin() => this.OpenPage(WebRoute.HubAdmin);

    [RelayCommand]
    private void ClosePage()
    {
        this.Page = null;
        this.Refresh();
        // Gyms or the profile may have changed there.
        _ = this.Lobby.LoadAsync(offerInvite: false);
    }

    [RelayCommand]
    private void SignOut()
    {
        // While there is still a sign-in to save the set with.
        this.Workout.Leave(isFinished: true);
        this._session.SignOut();
        this.LeaveAccount(null);
    }

    private void ChangeMode(AppMode mode)
    {
        if (this.Mode == AppMode.Companion && mode != AppMode.Companion)
        {
            this._companion.Stop();
        }
        this.Workout.Leave(isFinished: false);
        this._settings.Mode = this.Mode = mode;
        this.Page = null;
        this._isChangingBrain = false;
        this.Refresh();
    }

    private void OpenPage(WebRoute page)
    {
        this.Page = page;
        this.Refresh();
    }

    private void OnBrainConnected()
    {
        this._isChangingBrain = false;
        this.Page = null;
        if (this._session.IsSignedIn && this._settings.Brain is { } brain)
        {
            this.Workout.MoveTo(brain);
        }
        else
        {
            this.Workout.Leave(isFinished: false);
        }
        // The gyms and profile belong to the previous Brain.
        this.Lobby.Clear();
        this.OnPropertyChanged(nameof(this.BrainText));
        this.Refresh();
        if (this._session.IsSignedIn)
        {
            _ = this.Lobby.LoadAsync();
        }
    }

    private void OnBrainSetupCancelled()
    {
        this._isChangingBrain = false;
        this.Refresh();
    }

    private void OnSignedIn()
    {
        this.OnPropertyChanged(nameof(this.UserName));
        this.Refresh();
        _ = this.Lobby.LoadAsync();
    }

    private void LeaveAccount(string? reason)
    {
        this.Workout.Leave(isFinished: false);
        this.Lobby.Clear();
        this._webData.Clear();
        this.Page = null;
        this._isChangingBrain = false;
        this.OnPropertyChanged(nameof(this.UserName));
        this.Refresh(reason);
    }

    private void Refresh(string? signInProblem = null)
    {
        this.IsMenuOpen = false;
        Screen next = this.PickScreen();
        if (next == Screen.BrainSetup && this.Screen != Screen.BrainSetup)
        {
            this.BrainSetup.Open();
        }
        bool isNewSignIn = next == Screen.SignIn && this.Screen != Screen.SignIn;
        this.Screen = next;
        this.Workout.OnShown(this.IsInWorkout);
        this.WatchBrain();
        if (isNewSignIn)
        {
            _ = this.SignIn.OpenAsync(signInProblem);
        }
    }

    private Screen PickScreen() => this.Mode switch
    {
        AppMode.Unset => Screen.ModePicker,
        AppMode.Companion => Screen.Companion,
        _ when this._settings.Brain is null || this._isChangingBrain => Screen.BrainSetup,
        _ when !this._session.IsSignedIn => Screen.SignIn,
        _ when this.HasPage => Screen.WebPage,
        _ => this.Workout.Step switch
        {
            WorkoutStep.UpNext => Screen.UpNext,
            WorkoutStep.Alignment => Screen.Alignment,
            WorkoutStep.LiveSet => Screen.LiveSet,
            WorkoutStep.Rest => Screen.Rest,
            _ => Screen.Lobby,
        },
    };

    private void OnStatusChanged(bool hasChanged)
    {
        if (hasChanged)
        {
            this.OnPropertyChanged(nameof(this.Status));
            this.OnPropertyChanged(nameof(this.IsBrainMissing));
        }
    }

    private void WatchBrain()
    {
        if (this._isVisible && !this.Workout.IsOn && this.Screen is (Screen.Lobby or Screen.WebPage))
        {
            this.Lobby.StartWatching();
        }
        else
        {
            this.Lobby.StopWatching();
        }
    }

    private void ChooseTheme(ThemeChoice theme)
    {
        this._settings.Theme = this.Theme = theme;
        this.Themes = this.ListThemes();
    }

    private IReadOnlyList<Choice> ListThemes() =>
        [.. new[] { ThemeChoice.Light, ThemeChoice.System, ThemeChoice.Dark }.Select(t => new Choice(t.ToString(), t == this.Theme, new RelayCommand(() => this.ChooseTheme(t))))];
}
