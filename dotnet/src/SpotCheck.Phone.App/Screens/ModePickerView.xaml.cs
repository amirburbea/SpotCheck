using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App.Screens;

public partial class ModePickerView : ContentView
{
    public ModePickerView(AppViewModel app)
    {
        this.InitializeComponent();
        this.BindingContext = app;
    }
}
