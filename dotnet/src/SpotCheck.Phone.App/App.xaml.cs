using SpotCheck.Phone.App.Companion;

namespace SpotCheck.Phone.App;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        this.InitializeComponent();
        this._services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState) =>
        new(this._services.GetRequiredService<CompanionPage>());
}
