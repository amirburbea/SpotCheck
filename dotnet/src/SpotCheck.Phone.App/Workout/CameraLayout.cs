namespace SpotCheck.Phone.App.Workout;

/// <summary>
/// Places three children, in this order: the skeleton, what goes above it, and what goes below it.
/// On a phone lying on its side the skeleton takes the left half, or it would be too small to see.
/// </summary>
public sealed class CameraLayout : Grid
{
    private bool? _isWide;

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        bool isWide = width > height;
        if (width > 0 && height > 0 && isWide != this._isWide && this.Children.Count == 3)
        {
            this._isWide = isWide;
            // Not while it is being measured.
            this.Dispatcher.Dispatch(this.Arrange);
        }
    }

    private void Arrange()
    {
        bool isWide = this._isWide == true;
        this.RowDefinitions = isWide ? [new(GridLength.Auto), new(GridLength.Star)] : [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)];
        this.ColumnDefinitions = isWide ? [new(GridLength.Star), new(GridLength.Star)] : [new(GridLength.Star)];
        Place(this.Children[0], isWide ? 0 : 1, 0, isWide ? 2 : 1);
        Place(this.Children[1], 0, isWide ? 1 : 0, 1);
        Place(this.Children[2], isWide ? 1 : 2, isWide ? 1 : 0, 1);

        void Place(IView child, int row, int column, int rowSpan)
        {
            this.SetRow(child, row);
            this.SetColumn(child, column);
            this.SetRowSpan(child, rowSpan);
        }
    }
}
