using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Screens;

public partial class BrainSetupView : ContentView
{
    public BrainSetupView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
