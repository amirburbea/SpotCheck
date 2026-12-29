using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Screens;

public partial class SignInView : ContentView
{
    public SignInView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
