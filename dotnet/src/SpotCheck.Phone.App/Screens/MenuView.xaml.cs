namespace SpotCheck.Phone.App.Screens;

public partial class MenuView : ContentView
{
    public static readonly BindableProperty IsOpenProperty = BindableProperty.Create(nameof(IsOpen), typeof(bool), typeof(MenuView), false, propertyChanged: (view, _, _) => ((MenuView)view).Slide());
    private const double ContentWidth = 320;
    private double _shown;

    public MenuView()
    {
        this.InitializeComponent();
        this.Show(0);
        this.IsVisible = false;
    }

    /// <summary>It has finished sliding away.</summary>
    public event Action? Closed;

    public bool IsOpen
    {
        get => (bool)this.GetValue(IsOpenProperty);
        set => this.SetValue(IsOpenProperty, value);
    }

    /// <summary>Starts from wherever the menu is, so closing it halfway through opening doesn't jump.</summary>
    private void Slide()
    {
        bool isOpen = this.IsOpen;
        this.Everything.InputTransparent = !isOpen;
        if (isOpen)
        {
            this.IsVisible = true;
        }
        new Animation(this.Show, this._shown, isOpen ? 1 : 0).Commit(this, nameof(this.Slide), 8, isOpen ? 260u : 200u, Easing.CubicOut, (_, wasReplaced) =>
        {
            if (!wasReplaced && !isOpen)
            {
                this.IsVisible = false;
                this.Closed?.Invoke();
            }
        });
    }

    /// <summary>0 is closed and 1 is open.</summary>
    private void Show(double shown)
    {
        this._shown = shown;
        // Not its opacity: Android draws the first frame at full strength.
        this.Shade.Color = Colors.Black.WithAlpha((float)(0.6 * shown));
        this.Panel.TranslationX = (shown - 1) * Math.Max(this.Panel.Width, ContentWidth);
    }
}
