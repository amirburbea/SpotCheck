using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Screens;

public partial class LobbyView : ContentView
{
    public LobbyView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
