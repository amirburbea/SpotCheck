using System.Windows.Input;

namespace SpotCheck.Phone.Core.Screens;

public enum Screen
{
    ModePicker,
    BrainSetup,
    SignIn,
    Lobby,
    UpNext,
    Alignment,
    LiveSet,
    Rest,
    WebPage,
    Companion,
}

/// <summary>One of the Brain's own web pages, shown inside the app.</summary>
public sealed record WebRoute(string Title, string Path)
{
    public static readonly WebRoute GymBuilder = new("Gym Builder", "/gyms");
    public static readonly WebRoute Profile = new("Profile & Goals", "/profile");
    public static readonly WebRoute HubAdmin = new("Hub Admin", "/admin");
    public static readonly WebRoute Join = new("Join SpotCheck Hub", "/enroll");
}

/// <summary>One option in a row or list where a single one is chosen.</summary>
public sealed record Choice(string Text, bool IsSelected, ICommand Choose);

/// <summary>Android 17 blocks home-network addresses until the user allows them, and connections just time out.</summary>
public interface ILocalNetworkAccess
{
    /// <summary>Asks if it has to. True if home-network addresses can be reached.</summary>
    public Task<bool> RequestAsync();
}

public interface IDialogs
{
    /// <summary>True for <paramref name="yes"/>. False for <paramref name="no"/> or the Back button.</summary>
    public Task<bool> AskAsync(string title, string text, string yes, string? no = null);
}

/// <summary>What the Brain's web pages stored on this phone.</summary>
public interface IWebData
{
    public void Clear();
}
