using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.Core.Screens;

/// <summary>Asks for the Brain's address, and saves it only once a Brain has answered there.</summary>
public sealed partial class BrainSetupViewModel(DeviceSettings settings, BrainApi api, SignInSession session, ILocalNetworkAccess network) : ObservableObject
{
    private const string NetworkRefused = "Allow Nearby devices for SpotCheck in Android settings, so it can reach a Brain on your network.";

    public event Action? Connected;
    public event Action? Cancelled;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial string Address { get; set; } = settings.Brain?.BaseUrl ?? "";

    [ObservableProperty]
    public partial string? Problem { get; private set; }

    /// <summary>There is already a Brain to go back to.</summary>
    [ObservableProperty]
    public partial bool CanCancel { get; private set; }

    private bool CanConnect => !string.IsNullOrWhiteSpace(this.Address);

    public void Open()
    {
        this.Address = settings.Brain?.BaseUrl ?? "";
        this.CanCancel = settings.Brain is not null;
        this.Problem = null;
    }

    [RelayCommand]
    private void Cancel() => this.Cancelled?.Invoke();

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        this.Problem = null;
        if (BrainAddress.TryParse(this.Address) is not { } brain)
        {
            this.Problem = "That isn't an address. Try something like 192.168.1.20:5000.";
            return;
        }
        if (brain.IsLocalNetwork && !await network.RequestAsync().ConfigureAwait(true))
        {
            this.Problem = NetworkRefused;
            return;
        }
        try
        {
            SignInProvider provider = await api.DiscoverAsync(brain).ConfigureAwait(true);
            settings.Brain = brain;
            session.UseProvider(provider);
            this.Connected?.Invoke();
        }
        catch (BrainException e)
        {
            this.Problem = e.Message;
        }
    }
}
