using System.Collections.Concurrent;
using System.Text.Json;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;

namespace SpotCheck.Brain;

public sealed class RecordingOptions
{
    public const string SectionName = "Recording";

    /// <summary>
    /// Opt-in raw skeleton recording (JSONL of 310-byte PoseFrame payloads + set/session markers).
    /// Under 0.5 MB per camera-minute; zero raw video is ever captured or stored.
    /// </summary>
    public bool Enabled { get; set; } = true;

    public string OutputDirectory { get; set; } = "recordings";
}

public interface ISkeletonRecorder : IDisposable
{
    bool IsEnabled { get; }
    void RecordSessionRegistered(Guid accountId, Guid sessionId, long sessionStartEpochMs, RegisterSessionRequest req);
    void RecordSetStarted(Guid sessionId, StartSetRequest req);
    void RecordRawPoseFrame(Guid sessionId, ReadOnlySpan<byte> rawFrameBody, PoseFrame decoded);
    void RecordSetEnded(Guid sessionId, EndSetRequest req, int completedReps);
    void RecordSessionEnded(Guid sessionId);
}

public sealed class JsonlSkeletonRecorder : ISkeletonRecorder
{
    private readonly RecordingOptions _options;
    private readonly ILogger<JsonlSkeletonRecorder>? _logger;
    private readonly ConcurrentDictionary<Guid, SessionFileSink> _sinks = new();

    public JsonlSkeletonRecorder(RecordingOptions options, ILogger<JsonlSkeletonRecorder>? logger = null)
    {
        this._options = options;
        this._logger = logger;
    }

    public bool IsEnabled => this._options.Enabled;

    public void RecordSessionRegistered(
        Guid accountId,
        Guid sessionId,
        long sessionStartEpochMs,
        RegisterSessionRequest req)
    {
        if (!this._options.Enabled)
        {
            return;
        }

        object payload = new
        {
            type = "session_registered",
            arrivalUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            accountId = accountId.ToString("D"),
            sessionId = sessionId.ToString("D"),
            sessionStartEpochMs,
            gymId = req.HasGymId ? req.GymId : null,
            cameras = req.Cameras.Select(c => new
            {
                slot = c.CameraSlot,
                deviceId = c.DeviceId,
                angleHint = c.AngleHint.ToString(),
            }).ToArray(),
        };
        this.WriteLine(sessionId, payload, flush: true);
    }

    public void RecordSetStarted(Guid sessionId, StartSetRequest req)
    {
        if (!this._options.Enabled)
        {
            return;
        }

        object payload = new
        {
            type = "set_started",
            arrivalUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            exerciseId = req.ExerciseId,
            weightKg = req.HasWeightKg ? (double?)req.WeightKg : null,
            targetReps = req.HasTargetReps ? (int?)req.TargetReps : null,
            clientTimestampMs = req.HasClientTimestampMs ? (long?)req.ClientTimestampMs : null,
        };
        this.WriteLine(sessionId, payload, flush: true);
    }

    public void RecordRawPoseFrame(Guid sessionId, ReadOnlySpan<byte> rawFrameBody, PoseFrame decoded)
    {
        if (!this._options.Enabled)
        {
            return;
        }

        object payload = new
        {
            type = "pose_frame",
            arrivalUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            cameraSlot = decoded.CameraSlot,
            frameSeq = decoded.FrameSeq,
            tsDeltaMs = decoded.TsDeltaMs,
            targetScore = decoded.TargetScore,
            rawBase64 = Convert.ToBase64String(rawFrameBody),
        };
        this.WriteLine(sessionId, payload, flush: false);
    }

    public void RecordSetEnded(Guid sessionId, EndSetRequest req, int completedReps)
    {
        if (!this._options.Enabled)
        {
            return;
        }

        object payload = new
        {
            type = "set_ended",
            arrivalUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            clientTimestampMs = req.HasClientTimestampMs ? (long?)req.ClientTimestampMs : null,
            completedReps,
        };
        this.WriteLine(sessionId, payload, flush: true);
    }

    public void RecordSessionEnded(Guid sessionId)
    {
        if (!this._options.Enabled)
        {
            return;
        }

        object payload = new
        {
            type = "session_ended",
            arrivalUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            sessionId = sessionId.ToString("D"),
        };
        this.WriteLine(sessionId, payload, flush: true);

        if (this._sinks.TryRemove(sessionId, out SessionFileSink? sink))
        {
            sink.Dispose();
        }
    }

    private void WriteLine(Guid sessionId, object entry, bool flush)
    {
        try
        {
            SessionFileSink sink = this._sinks.GetOrAdd(sessionId, this.CreateSink);
            string json = JsonSerializer.Serialize(entry);
            sink.WriteLine(json, flush);
        }
        catch (Exception ex)
        {
            this._logger?.LogWarning(ex, "SkeletonRecorder failed to write entry for session {SessionId}.", sessionId);
        }
    }

    private SessionFileSink CreateSink(Guid sessionId)
    {
        string dayFolder = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd");
        string dir = Path.Combine(this._options.OutputDirectory, dayFolder);
        Directory.CreateDirectory(dir);
        string filePath = Path.Combine(dir, $"{sessionId:D}.jsonl");
        return new SessionFileSink(filePath);
    }

    public void Dispose()
    {
        foreach (KeyValuePair<Guid, SessionFileSink> kvp in this._sinks)
        {
            kvp.Value.Dispose();
        }
        this._sinks.Clear();
    }

    private sealed class SessionFileSink : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly StreamWriter _writer;
        private int _framesSinceFlush;

        public SessionFileSink(string filePath)
        {
            FileStream fs = new(filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            this._writer = new StreamWriter(fs);
        }

        public void WriteLine(string line, bool forceFlush)
        {
            lock (this._gate)
            {
                this._writer.WriteLine(line);
                this._framesSinceFlush++;
                if (forceFlush || this._framesSinceFlush >= 30)
                {
                    this._writer.Flush();
                    this._framesSinceFlush = 0;
                }
            }
        }

        public void Dispose()
        {
            lock (this._gate)
            {
                this._writer.Flush();
                this._writer.Dispose();
            }
        }
    }
}
