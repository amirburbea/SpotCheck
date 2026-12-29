using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Workout;

public partial class UpNextView : ContentView
{
    public UpNextView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
