using SpotCheck.Phone.Core.Companion;

namespace SpotCheck.Phone.App.Companion;

public partial class CompanionPage : ContentPage
{
    private const float DimBrightness = 0.08f;
    private readonly CompanionViewModel _viewModel;
    private readonly IDispatcherTimer _batteryTimer;

    public CompanionPage(CompanionViewModel viewModel)
    {
        this.InitializeComponent();
        this.BindingContext = this._viewModel = viewModel;
        this._batteryTimer = this.Dispatcher.CreateTimer();
        this._batteryTimer.Interval = TimeSpan.FromSeconds(10);
        this._batteryTimer.Tick += (_, _) => this._viewModel.ReadBattery();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        DeviceDisplay.Current.KeepScreenOn = true;
        SetBrightness(DimBrightness);
        this._batteryTimer.Start();
        await this.AskForPermissionsAsync();
    }

    protected override void OnDisappearing()
    {
        this._batteryTimer.Stop();
        base.OnDisappearing();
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
