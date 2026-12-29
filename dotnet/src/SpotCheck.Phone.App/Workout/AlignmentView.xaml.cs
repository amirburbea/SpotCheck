using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Workout;

public partial class AlignmentView : ContentView
{
    public AlignmentView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
