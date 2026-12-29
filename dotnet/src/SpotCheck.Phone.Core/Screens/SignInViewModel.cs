using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.Core.Screens;

public sealed partial class SignInViewModel(DeviceSettings settings, BrainApi api, SignInSession session, IDialogs dialogs) : ObservableObject
{
    private const string Offline = "Can't reach the sign-in provider. Check the internet connection and try again.";
    private bool _hasAskedToUnlock;

    public event Action? SignedIn;

    public string Intro => $"Sign in to connect to {settings.Brain}";
    public string SignInText => settings.Provider?.SignInText ?? "Sign in";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyPropertyChangedFor(nameof(CanUnlock))]
    public partial string? BusyText { get; private set; }

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    public bool IsIdle => this.BusyText is null;
    public bool CanUnlock => this.IsIdle && session.HasSavedSignIn;

    /// <summary>Shows the screen. The first time after the app starts, it asks for the fingerprint without a tap.</summary>
    public async Task OpenAsync(string? problem = null)
    {
        this.Problem = problem;
        this.OnPropertyChanged(nameof(this.Intro));
        this.OnPropertyChanged(nameof(this.CanUnlock));
        this.OnPropertyChanged(nameof(this.SignInText));
        if (this.CanUnlock && !this._hasAskedToUnlock)
        {
            await this.UnlockAsync().ConfigureAwait(true);
        }
        if (!session.IsSignedIn)
        {
            await this.RefreshProviderNameAsync().ConfigureAwait(true);
        }
    }

    /// <summary>It may have been renamed on the Brain since this phone was set up. Another provider is only accepted in Brain setup.</summary>
    private async Task RefreshProviderNameAsync()
    {
        if (settings.Brain is not { } brain)
        {
            return;
        }
        try
        {
            SignInProvider found = await api.DiscoverAsync(brain).ConfigureAwait(true);
            if (settings.Brain == brain && settings.Provider is { } known && found.IsSameAs(known))
            {
                settings.Provider = known with { DisplayName = found.DisplayName };
                this.OnPropertyChanged(nameof(this.SignInText));
            }
        }
        catch (BrainException)
        {
            // The name it had is good enough.
        }
    }

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (!await this.TryAsync("Waiting for sign-in…", session.SignInAsync, Offline).ConfigureAwait(true))
        {
            return;
        }
        this.SignedIn?.Invoke();
        if (session.CanSave && await dialogs.AskAsync("Save sign-in?", "Use your fingerprint or screen lock to unlock SpotCheck next time without signing in again.", "Save", "Not now").ConfigureAwait(true))
        {
            try
            {
                await session.SaveAsync().ConfigureAwait(true);
            }
            catch (Exception e)
            {
                await dialogs.AskAsync("Sign-in not saved", e.Message, "OK").ConfigureAwait(true);
            }
        }
    }

    [RelayCommand]
    private async Task UnlockAsync()
    {
        this._hasAskedToUnlock = true;
        if (await this.TryAsync("Restoring session…", session.UnlockAsync, $"{Offline} Your sign-in is still saved.").ConfigureAwait(true))
        {
            this.SignedIn?.Invoke();
        }
    }

    private async Task<bool> TryAsync(string busyText, Func<Task<bool>> attempt, string offlineText)
    {
        if (!this.IsIdle)
        {
            return false;
        }
        this.Problem = null;
        this.BusyText = busyText;
        try
        {
            return await attempt().ConfigureAwait(true);
        }
        catch (SignInRefusedException e)
        {
            this.Problem = e.IsFinal ? "Your saved sign-in has expired. Sign in again." : e.Message;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            this.Problem = offlineText;
        }
        catch (Exception e)
        {
            this.Problem = e.Message;
        }
        finally
        {
            this.BusyText = null;
        }
        return false;
    }
}
