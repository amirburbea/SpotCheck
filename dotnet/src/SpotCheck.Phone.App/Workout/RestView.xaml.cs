using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Workout;

public partial class RestView : ContentView
{
    public RestView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
