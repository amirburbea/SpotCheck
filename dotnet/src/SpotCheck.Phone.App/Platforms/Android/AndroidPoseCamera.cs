using System.Numerics;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using AndroidX.Camera.Core;
using AndroidX.Camera.Core.ResolutionSelector;
using AndroidX.Camera.Lifecycle;
using AndroidX.Core.Content;
using AndroidX.Lifecycle;
using Java.Util.Concurrent;
using MediaPipe.Framework.Image;
using MediaPipe.Tasks.Components.Containers;
using MediaPipe.Tasks.Core;
using MediaPipe.Tasks.Vision.Core;
using MediaPipe.Tasks.Vision.PoseLandmarker;
using SpotCheck.Phone.Core.Camera;
using SpotCheck.Protocol;
using Size = Android.Util.Size;

namespace SpotCheck.Phone.App;

/// <summary>How one use of the camera differs from the other.</summary>
/// <param name="IsSmoothed">Steadies the skeleton. The main phone draws it; a companion doesn't.</param>
internal sealed record PoseCameraSetup(byte Slot, string Model, float MinConfidence, bool IsSmoothed)
{
    /// <summary>As in <c>CameraXMediaPipePoseSource.kt</c>.</summary>
    public static readonly PoseCameraSetup MainPhone = new(0, "pose_landmarker_full.task", 0.6f, true);

    /// <summary>As in <c>CompanionPosePipeline.kt</c>. The smaller model, because its phone may be older.</summary>
    public static readonly PoseCameraSetup Companion = new(1, "pose_landmarker_lite.task", 0.55f, false);
}

/// <summary>
/// The camera and pose detection.
/// Only <c>ImageAnalysis</c> is ever used: no preview, no recording. That is the promise on the privacy banner.
/// </summary>
internal sealed class AndroidPoseCamera : Java.Lang.Object, IPoseCamera, ImageAnalysis.IAnalyzer, OutputHandler.IResultListener
{
    private const string Tag = "SpotCheckPose";

    /// <summary>Two, so a passer-by doesn't replace the lifter.</summary>
    private const int MaxPeople = 2;
    private static readonly int[] TorsoJoints = [11, 12, 23, 24];

    private readonly PoseCameraSetup _setup;
    private readonly Context _context = Platform.AppContext;
    private readonly IExecutorService _worker = Executors.NewSingleThreadExecutor()!;
    private readonly Lock _modelGate = new();
    private readonly Upright _upright;
    private PoseLandmarker? _model;
    private volatile LifterTracker _tracker;
    private ProcessCameraProvider? _provider;
    private ImageAnalysis? _analysis;
    private volatile bool _isLoaded;
    private volatile bool _isOn;
    private float _aspectRatio = 0.75f;
    private int _frameSeq;
    private long _turnedOnMs;
    private bool _hasSeenPicture;
    private bool _hasSeenPerson;

    public AndroidPoseCamera(PoseCameraSetup setup)
    {
        this._setup = setup;
        this._tracker = new(setup.IsSmoothed);
        this._upright = new Upright(this._context, this);
    }

    public Func<long, bool>? WantsFrame { get; set; }
    public event Action<PoseFrame?>? Looked;
    public Size? DefaultTargetResolution => null;

    public void Load()
    {
        this._isLoaded = true;
        this._worker.Execute(new Java.Lang.Runnable(() =>
        {
            lock (this._modelGate)
            {
                if (this._isLoaded)
                {
                    this._model ??= this.CreateModel(Delegates.Gpu!) ?? this.CreateModel(Delegates.Cpu!);
                }
            }
        }));
    }

    public void Unload()
    {
        this._isLoaded = false;
        this._worker.Execute(new Java.Lang.Runnable(() =>
        {
            lock (this._modelGate)
            {
                if (!this._isLoaded)
                {
                    this._model?.Close();
                    this._model = null;
                }
            }
        }));
    }

    public void TurnOn()
    {
        this._turnedOnMs = SystemClock.ElapsedRealtime();
        this._hasSeenPicture = false;
        this._hasSeenPerson = false;
        this._tracker = new(this._setup.IsSmoothed);
        this._isOn = true;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Google.Common.Util.Concurrent.IListenableFuture ready = ProcessCameraProvider.GetInstance(this._context)!;
            ready.AddListener(new Java.Lang.Runnable(() => this.Bind(ready)), ContextCompat.GetMainExecutor(this._context)!);
        });
    }

    public void TurnOff()
    {
        this._isOn = false;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            // Turned on again before this ran.
            if (this._isOn || this._analysis is null)
            {
                return;
            }
            this._upright.Disable();
            this._analysis.ClearAnalyzer();
            this._analysis = null;
            this._provider?.UnbindAll();
            Log.Info(Tag, "Camera off");
        });
    }

    private void Bind(IFuture ready)
    {
        if (!this._isOn || this._analysis is not null)
        {
            return;
        }
        try
        {
            this._provider = (ProcessCameraProvider)ready.Get()!;
            this._analysis = new ImageAnalysis.Builder()
                .SetResolutionSelector(new ResolutionSelector.Builder()
                    .SetResolutionStrategy(new ResolutionStrategy(new Size(480, 360), ResolutionStrategy.FallbackRuleClosestHigherThenLower))
                    .Build())
                .SetOutputImageFormat(ImageAnalysis.OutputImageFormatRgba8888)
                .SetBackpressureStrategy(ImageAnalysis.StrategyKeepOnlyLatest)
                .Build();
            this._analysis.SetAnalyzer(this._worker, this);
            this._upright.Enable();
            this._provider.UnbindAll();
            // Follows the whole app rather than one screen, because Android may rebuild the screen.
            // Front camera, so the privacy banner and tracking text face the lifter.
            this._provider.BindToLifecycle(ProcessLifecycleOwner.Get(), CameraSelector.DefaultFrontCamera!, this._analysis);
            Log.Info(Tag, "Camera on");
        }
        catch (Java.Lang.Exception e)
        {
            Log.Error(Tag, $"Camera could not start: {e.Message}");
            this._analysis = null;
        }
    }

    private PoseLandmarker? CreateModel(Delegates processor)
    {
        try
        {
            PoseLandmarker.PoseLandmarkerOptions options = PoseLandmarker.PoseLandmarkerOptions.InvokeBuilder()!
                .SetBaseOptions(BaseOptions.InvokeBuilder()!.SetModelAssetPath(this._setup.Model)!.SetDelegate(processor)!.Build()!)!
                .SetRunningMode(RunningMode.LiveStream)!
                .SetNumPoses(Java.Lang.Integer.ValueOf(MaxPeople))!
                .SetMinPoseDetectionConfidence(Java.Lang.Float.ValueOf(this._setup.MinConfidence))!
                .SetMinPosePresenceConfidence(Java.Lang.Float.ValueOf(this._setup.MinConfidence))!
                .SetMinTrackingConfidence(Java.Lang.Float.ValueOf(this._setup.MinConfidence))!
                .SetResultListener(this)!
                .Build()!;
            PoseLandmarker? model = PoseLandmarker.CreateFromOptions(this._context, options);
            Log.Info(Tag, $"Pose model ready on {processor}");
            return model;
        }
        catch (Java.Lang.Throwable e)
        {
            Log.Warn(Tag, $"Pose model unavailable on {processor}: {e.Message}");
            return null;
        }
    }

    public void Analyze(IImageProxy image)
    {
        try
        {
            long now = SystemClock.ElapsedRealtime();
            if (this._isOn && !this._hasSeenPicture)
            {
                this._hasSeenPicture = true;
                Log.Info(Tag, $"First picture {now - this._turnedOnMs} ms after turning on");
            }
            if (this._isOn && this.WantsFrame?.Invoke(now) == true)
            {
                this.Look(image, now);
            }
        }
        catch (Java.Lang.Throwable e)
        {
            Log.Warn(Tag, $"Skipped a picture: {e.Message}");
        }
        finally
        {
            image.Close();
            ((Java.Lang.Object)image).Dispose();
        }
    }

    private void Look(IImageProxy image, long atMs)
    {
        // .NET can't see how much memory pictures hold, so each one is released here instead of waiting for a collection.
        using Bitmap raw = image.ToBitmap()!;
        int rotation = image.ImageInfo!.RotationDegrees;
        Bitmap upright = raw;
        if (rotation != 0)
        {
            using Matrix turn = new();
            turn.PostRotate(rotation);
            upright = Bitmap.CreateBitmap(raw, 0, 0, raw.Width, raw.Height, turn, false)!;
        }
        this._aspectRatio = (float)upright.Width / upright.Height;
        using (BitmapImageBuilder builder = new(upright))
        using (MPImage picture = builder.Build()!)
        {
            lock (this._modelGate)
            {
                this._model?.DetectAsync(picture, atMs);
            }
        }
        if (!ReferenceEquals(upright, raw))
        {
            upright.Dispose();
        }
    }

    /// <summary>MediaPipe's answer for one picture, on its own thread.</summary>
    public void Run(Java.Lang.Object? result, Java.Lang.Object? input)
    {
        using PoseLandmarkerResult? poses = result as PoseLandmarkerResult;
        input?.Dispose();
        if (poses is not null)
        {
            this.Looked?.Invoke(this.ToFrame(poses));
        }
    }

    private PoseFrame? ToFrame(PoseLandmarkerResult result)
    {
        IList<IList<NormalizedLandmark>> people = result.Landmarks()!;
        if (people.Count == 0 || people.Any(p => p.Count < PoseFrame.LandmarkCount))
        {
            return null;
        }
        LifterTracker tracker = this._tracker;
        int lifter = tracker.Pick([.. people.Select(TorsoOf)]);
        if (!this._hasSeenPerson)
        {
            this._hasSeenPerson = true;
            Log.Info(Tag, $"First person {SystemClock.ElapsedRealtime() - this._turnedOnMs} ms after turning on");
        }
        ImageLandmark[] image = new ImageLandmark[PoseFrame.LandmarkCount];
        for (int i = 0; i < image.Length; i++)
        {
            using NormalizedLandmark joint = people[lifter][i];
            float x = joint.X(), y = joint.Y();
            bool isInPicture = x is >= 0 and <= 1 && y is >= 0 and <= 1;
            image[i] = new ImageLandmark(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), isInPicture ? ValueOr(joint.Visibility(), 0.9f) : 0);
        }
        Vector3[]? world = null;
        IList<IList<Landmark>> worldPeople = result.WorldLandmarks()!;
        if (worldPeople.Count > lifter && worldPeople[lifter].Count >= PoseFrame.LandmarkCount)
        {
            world = new Vector3[PoseFrame.LandmarkCount];
            for (int i = 0; i < world.Length; i++)
            {
                using Landmark joint = worldPeople[lifter][i];
                world[i] = new Vector3(joint.X(), joint.Y(), joint.Z());
            }
        }
        return new PoseFrame
        {
            CameraSlot = this._setup.Slot,
            FrameSeq = (uint)Interlocked.Increment(ref this._frameSeq),
            TsDeltaMs = (int)(result.TimestampMs() & 0x7FFFFFFF),
            Flags = PoseFrameFlags.TargetLocked
                | (world is null ? PoseFrameFlags.None : PoseFrameFlags.HasWorld)
                | (people.Count > 1 ? PoseFrameFlags.MultiPerson : PoseFrameFlags.None),
            TargetScore = 0.9f,
            AspectRatio = this._aspectRatio,
            ImageLandmarks = tracker.Steady(image),
            WorldLandmarks = world,
        };
    }

    /// <summary>The middle of the shoulders and hips.</summary>
    private static Vector2 TorsoOf(IList<NormalizedLandmark> person)
    {
        Vector2 sum = Vector2.Zero;
        foreach (int i in TorsoJoints)
        {
            using NormalizedLandmark joint = person[i];
            sum += new Vector2(joint.X(), joint.Y());
        }
        return sum / TorsoJoints.Length;
    }

    private static float ValueOr(Java.Util.Optional? optional, float fallback)
    {
        using Java.Util.Optional? value = optional;
        if (value is not { IsPresent: true })
        {
            return fallback;
        }
        using Java.Lang.Object number = value.Get()!;
        return ((Java.Lang.Number)number).FloatValue();
    }

    /// <summary>Keeps pictures upright when the phone lies on its side, even if the screen doesn't rotate.</summary>
    private sealed class Upright(Context context, AndroidPoseCamera camera) : OrientationEventListener(context)
    {
        public override void OnOrientationChanged(int orientation)
        {
            if (orientation != OrientationUnknown && camera._analysis is { } analysis)
            {
                analysis.TargetRotation = (int)(orientation switch
                {
                    >= 45 and < 135 => SurfaceOrientation.Rotation270,
                    >= 135 and < 225 => SurfaceOrientation.Rotation180,
                    >= 225 and < 315 => SurfaceOrientation.Rotation90,
                    _ => SurfaceOrientation.Rotation0,
                });
            }
        }
    }
}
