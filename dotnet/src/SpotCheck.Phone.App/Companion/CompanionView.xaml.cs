using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Companion;

public partial class CompanionView : ContentView
{
    private const float DimBrightness = 0.08f, SystemBrightness = -1f;
    private readonly CompanionViewModel _viewModel;
    private readonly IDispatcherTimer _batteryTimer;

    public CompanionView(CompanionViewModel viewModel, AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = this._viewModel = viewModel;
        this.MenuButton.Command = app.OpenMenuCommand;
        this._batteryTimer = this.Dispatcher.CreateTimer();
        this._batteryTimer.Interval = TimeSpan.FromSeconds(10);
        this._batteryTimer.Tick += (_, _) => this._viewModel.ReadBattery();
        this.Loaded += this.OnLoaded;
        this.Unloaded += this.OnUnloaded;
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        SetBrightness(DimBrightness);
        this._batteryTimer.Start();
        await this.AskForPermissionsAsync();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        this._batteryTimer.Stop();
        SetBrightness(SystemBrightness);
    }

    private async void OnAllowClicked(object? sender, EventArgs e)
    {
        await this.AskForPermissionsAsync();
        if (this._viewModel.NeedsPermission)
        {
            // Android stops asking after two refusals, so the settings page is the only way left.
            AppInfo.Current.ShowSettingsUI();
        }
    }

    private async Task AskForPermissionsAsync()
    {
        bool hasCamera = await IsGranted<Permissions.Camera>();
        bool hasBluetooth = await IsGranted<Permissions.Bluetooth>();
        this._viewModel.OnPermissionsAnswered(hasCamera && hasBluetooth);

        static async Task<bool> IsGranted<TPermission>()
            where TPermission : Permissions.BasePermission, new()
        {
            return await Permissions.RequestAsync<TPermission>().ConfigureAwait(false) == PermissionStatus.Granted;
        }
    }

    private static void SetBrightness(float brightness)
    {
        if (Platform.CurrentActivity?.Window is { Attributes: { } attributes } window)
        {
            attributes.ScreenBrightness = brightness;
            window.Attributes = attributes;
        }
    }
}
