using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Camera;

/// <summary>A camera that turns pictures into poses. Pictures never leave it.</summary>
public interface IPoseCamera
{
    /// <summary>Asked for every camera picture, with its time in milliseconds. False skips it.</summary>
    public Func<long, bool>? WantsFrame { get; set; }

    /// <summary>Raised for each picture that was looked at, with null if nobody was in it. Arrives on any thread.</summary>
    public event Action<PoseFrame?>? Looked;

    /// <summary>Loads the pose model, which takes longer than starting the camera, so it stays loaded while the camera is off.</summary>
    public void Load();
    public void Unload();
    public void TurnOn();
    public void TurnOff();
}
