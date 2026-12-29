using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Workout;

public partial class LiveSetView : ContentView
{
    public LiveSetView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
