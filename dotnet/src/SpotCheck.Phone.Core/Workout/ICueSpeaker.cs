using SpotCheck.Protocol.V1;

namespace SpotCheck.Phone.Core.Workout;

public interface ICueSpeaker
{
    /// <summary>Says it at once, cutting off whatever it was still saying.</summary>
    /// <param name="focus">What happens to music meanwhile.</param>
    public void Speak(string text, AudioFocusMode focus);
}
