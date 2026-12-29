using Android.Content;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Speech.Tts;
using Android.Util;
using SpotCheck.Phone.Core.Workout;
using SpotCheck.Protocol.V1;
using TextToSpeech = Android.Speech.Tts.TextToSpeech;

namespace SpotCheck.Phone.App;

/// <summary>Speaks cues with the phone's own voice, and lowers or pauses music meanwhile.</summary>
internal sealed class AndroidCueSpeaker : Java.Lang.Object, ICueSpeaker, TextToSpeech.IOnInitListener
{
    private const string Tag = "SpotCheckSpeech";

    /// <summary>Time for music to fade before the first syllable.</summary>
    private const long LeadInMs = 350;
    private readonly AudioManager _audio = (AudioManager)Platform.AppContext.GetSystemService(Context.AudioService)!;
    private readonly AudioAttributes _speech = new AudioAttributes.Builder()
        .SetUsage(AudioUsageKind.AssistanceNavigationGuidance)!
        .SetContentType(AudioContentType.Speech)!
        .Build()!;
    private readonly Lock _gate = new();
    private readonly TextToSpeech _voice;
    private volatile bool _isReady;
    private AudioFocusRequestClass? _focus;
    private string? _speaking;
    private int _count;

    /// <summary>Starts the voice right away, because the first use of it is slow.</summary>
    public AndroidCueSpeaker()
    {
        this._voice = new(Platform.AppContext, this);
        this._voice.SetOnUtteranceProgressListener(new Progress(this));
    }

    public void OnInit([GeneratedEnum] OperationResult status) => MainThread.BeginInvokeOnMainThread(() =>
    {
        if (status != OperationResult.Success)
        {
            Log.Warn(Tag, "This phone has no voice, so cues are only shown.");
            return;
        }
        this._voice.SetLanguage(Java.Util.Locale.Us);
        this._voice.SetAudioAttributes(this._speech);
        this._isReady = true;
        this._voice.PlaySilentUtterance(1, QueueMode.Add, "warm-up");
    });

    public void Speak(string text, AudioFocusMode focus)
    {
        if (!this._isReady)
        {
            return;
        }
        lock (this._gate)
        {
            string id = this._speaking = $"cue-{++this._count}";
            bool changesMusic = focus is AudioFocusMode.Duck or AudioFocusMode.Pause;
            if (changesMusic)
            {
                this._focus = new AudioFocusRequestClass.Builder(focus == AudioFocusMode.Pause ? AudioFocus.GainTransient : AudioFocus.GainTransientMayDuck)
                    .SetAudioAttributes(this._speech)!
                    .Build()!;
                this._audio.RequestAudioFocus(this._focus);
                this._voice.PlaySilentUtterance(LeadInMs, QueueMode.Flush, "lead-in");
            }
            this._voice.Speak(text, changesMusic ? QueueMode.Add : QueueMode.Flush, Bundle.Empty, id);
        }
    }

    private void OnFinished(string? id)
    {
        lock (this._gate)
        {
            // A newer cue still needs the music low.
            if (id != this._speaking || this._focus is null)
            {
                return;
            }
            this._audio.AbandonAudioFocusRequest(this._focus);
            this._focus = null;
        }
    }

    private sealed class Progress(AndroidCueSpeaker speaker) : UtteranceProgressListener
    {
        public override void OnStart(string? utteranceId)
        {
        }

        public override void OnDone(string? utteranceId) => speaker.OnFinished(utteranceId);

        [Obsolete("Android still requires it.")]
        public override void OnError(string? utteranceId) => speaker.OnFinished(utteranceId);

        public override void OnError(string? utteranceId, [GeneratedEnum] TextToSpeechError errorCode) => speaker.OnFinished(utteranceId);
    }
}
