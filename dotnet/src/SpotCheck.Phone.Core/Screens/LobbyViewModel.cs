using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.Core.Screens;

/// <summary>The account's gyms and usual duration, and whether the Brain answers. Never opens a workout.</summary>
public sealed partial class LobbyViewModel : ObservableObject
{
    private const string NoGym = "No gym selected";
    private const int UsualDurationMin = 60;
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(10);
    private static readonly (int? Minutes, string Text)[] DurationOptions = [(30, "30m"), (45, "45m"), (60, "60m"), (90, "90m"), (120, "2h"), (null, "Open")];

    private readonly DeviceSettings _settings;
    private readonly BrainApi _api;
    private readonly SignInSession _session;
    private readonly ILocalNetworkAccess _network;
    private readonly TimeProvider _time;
    private CancellationTokenSource? _watch;
    private IReadOnlyList<Gym> _knownGyms = [];
    private Gym? _gym;
    private bool _isLoading;

    /// <summary>Goes up when the account's data is cleared, so a late answer isn't shown to the next person.</summary>
    private int _visit;

    public LobbyViewModel(DeviceSettings settings, BrainApi api, SignInSession session, ILocalNetworkAccess network, TimeProvider time)
    {
        this._settings = settings;
        this._api = api;
        this._session = session;
        this._network = network;
        this._time = time;
        this.Durations = this.ListDurations();
    }

    public event Action? InviteNeeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsBrainMissing))]
    public partial BrainStatus Status { get; private set; } = BrainStatus.Checking;

    [ObservableProperty]
    public partial AccountProfile? Profile { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<Choice> Gyms { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasNoGyms { get; private set; }

    [ObservableProperty]
    public partial string GymName { get; private set; } = NoGym;

    [ObservableProperty]
    public partial int? DurationMin { get; private set; } = UsualDurationMin;

    [ObservableProperty]
    public partial IReadOnlyList<Choice> Durations { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    [ObservableProperty]
    public partial bool NeedsInvite { get; private set; }

    public bool IsBrainMissing => this.Status.Light == BrainLight.Bad;
    public string StatusText => this.IsBrainMissing ? $"{this.Status.Title} · Retry" : this.Status.Title;

    /// <summary>Gets the account's profile and gyms from the Brain.</summary>
    /// <param name="offerInvite">Whether to go to the invite page if this account isn't a member yet.</param>
    public async Task LoadAsync(bool offerInvite = true)
    {
        if (this._settings.Brain is not { } brain || this._isLoading)
        {
            return;
        }
        int visit = this._visit;
        this._isLoading = true;
        try
        {
            string token = await this._session.GetAccessTokenAsync().ConfigureAwait(true);
            (AccountAnswer answer, AccountProfile? profile) = await this._api.GetAccountAsync(brain, token).ConfigureAwait(true);
            IReadOnlyList<Gym>? gyms = answer == AccountAnswer.Enrolled ? await this._api.GetGymsAsync(brain, token).ConfigureAwait(true) : null;
            if (visit == this._visit)
            {
                this.Show(answer, profile, gyms, offerInvite);
            }
        }
        catch (Exception)
        {
            if (visit == this._visit)
            {
                this.Problem = "Can't renew your sign-in right now. Check the internet connection.";
            }
        }
        finally
        {
            if (visit == this._visit)
            {
                this._isLoading = false;
            }
        }
    }

    /// <summary>Forgets everything that belongs to the account.</summary>
    public void Clear()
    {
        this._visit++;
        this._isLoading = false;
        this._gym = null;
        this.Profile = null;
        this.Problem = null;
        this.NeedsInvite = false;
        this.ShowGyms([]);
        this.HasNoGyms = false;
        this.ChooseDuration(UsualDurationMin);
    }

    public void StartWatching()
    {
        if (this._watch is null)
        {
            this._watch = new();
            this.Status = BrainStatus.Checking;
            _ = this.WatchAsync(this._watch.Token);
        }
    }

    public void StopWatching()
    {
        this._watch?.Cancel();
        this._watch = null;
    }

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        if (this._settings.Brain is { IsLocalNetwork: true })
        {
            await this._network.RequestAsync().ConfigureAwait(true);
        }
        if (this._watch is not null)
        {
            this.StopWatching();
            this.StartWatching();
        }
    }

    [RelayCommand]
    private void Join() => this.InviteNeeded?.Invoke();

    private async Task WatchAsync(CancellationToken cancel)
    {
        try
        {
            while (true)
            {
                bool isReachable = this._settings.Brain is { } brain && await this._api.IsReachableAsync(brain, cancel).ConfigureAwait(true);
                cancel.ThrowIfCancellationRequested();
                this.Status = isReachable ? BrainStatus.Ready : BrainStatus.Unreachable;
                if (isReachable && this._session.IsSignedIn && !this.NeedsInvite && (this.Profile is null || this.Problem is not null))
                {
                    await this.LoadAsync().ConfigureAwait(true);
                }
                await Task.Delay(CheckEvery, this._time, cancel).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Another screen is showing.
        }
    }

    private void Show(AccountAnswer answer, AccountProfile? profile, IReadOnlyList<Gym>? gyms, bool offerInvite)
    {
        this.NeedsInvite = answer == AccountAnswer.NeedsInvite;
        this.Problem = answer switch
        {
            AccountAnswer.NeedsInvite => "This account hasn't joined this Brain yet.",
            AccountAnswer.Refused => "The Brain didn't accept your sign-in. Sign out and sign in again.",
            AccountAnswer.Unreachable => "Couldn't load your account from the Brain.",
            _ => gyms is null ? "Couldn't load your gyms from the Brain." : null,
        };
        if (profile is not null)
        {
            // Only the first time, so coming back from a web page keeps today's choice unless the usual one was changed there.
            if (this.Profile?.DefaultDurationMin != profile.DefaultDurationMin || this.Profile is null)
            {
                this.ChooseDuration(profile.DefaultDurationMin);
            }
            this.Profile = profile;
        }
        if (gyms is not null)
        {
            this._gym = gyms.FirstOrDefault(g => g.GymId == this._gym?.GymId) ?? gyms.FirstOrDefault();
            this.ShowGyms(gyms);
        }
        if (this.NeedsInvite && offerInvite)
        {
            this.InviteNeeded?.Invoke();
        }
    }

    private void ShowGyms(IReadOnlyList<Gym> gyms)
    {
        this._knownGyms = gyms;
        this.HasNoGyms = gyms.Count == 0;
        this.GymName = this._gym?.Name ?? NoGym;
        this.Gyms = [.. gyms.Select(g => new Choice(g.Name, g.GymId == this._gym?.GymId, new RelayCommand(() => this.ChooseGym(g))))];
    }

    private void ChooseGym(Gym gym)
    {
        this._gym = gym;
        this.ShowGyms(this._knownGyms);
    }

    private void ChooseDuration(int? minutes)
    {
        this.DurationMin = minutes;
        this.Durations = this.ListDurations();
    }

    private IReadOnlyList<Choice> ListDurations() =>
        [.. DurationOptions.Select(d => new Choice(d.Text, d.Minutes == this.DurationMin, new RelayCommand(() => this.ChooseDuration(d.Minutes))))];
}
