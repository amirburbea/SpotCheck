using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SpotCheck.Phone.Core.Screens;

/// <summary>One question at a time, drawn on top of whichever screen is showing.</summary>
public sealed partial class DialogViewModel : ObservableObject, IDialogs
{
    private TaskCompletionSource<bool>? _answer;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string Title { get; private set; } = "";

    [ObservableProperty]
    public partial string Text { get; private set; } = "";

    [ObservableProperty]
    public partial string YesText { get; private set; } = "";

    /// <summary>Null when there is only something to read, not to decide.</summary>
    [ObservableProperty]
    public partial string? NoText { get; private set; }

    public Task<bool> AskAsync(string title, string text, string yes, string? no = null)
    {
        // A newer question replaces one that is still open.
        this.No();
        this._answer = new();
        this.Title = title;
        this.Text = text;
        this.YesText = yes;
        this.NoText = no;
        this.IsOpen = true;
        return this._answer.Task;
    }

    [RelayCommand]
    private void Yes() => this.Close(true);

    [RelayCommand]
    private void No() => this.Close(false);

    private void Close(bool answer)
    {
        TaskCompletionSource<bool>? waiting = this._answer;
        this._answer = null;
        this.IsOpen = false;
        waiting?.SetResult(answer);
    }
}
