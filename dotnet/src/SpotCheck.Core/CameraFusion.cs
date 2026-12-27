using System.Numerics;
using SpotCheck.Protocol;

namespace SpotCheck.Core;

public sealed record CameraSelectionResult(
    byte? ActiveCameraSlot,
    float ActiveConfidence,
    bool SwitchedCamera);

/// <summary>
/// N-camera confidence scorer with edge-of-frame penalties, target-lock checks, and hysteresis
/// so brief occlusion or hovering near a frame border never causes camera flickering.
/// </summary>
public sealed class CameraFusion
{
    private readonly int _switchHysteresisFrames;
    private readonly float _switchMargin;
    private readonly float _minUsableConfidence;
    private readonly float _edgeMargin;

    private byte? _activeSlot;
    private byte? _challengerSlot;
    private int _challengerStreak;

    public CameraFusion(
        int switchHysteresisFrames = 5,
        float switchMargin = 0.08f,
        float minUsableConfidence = 0.35f,
        float edgeMargin = 0.05f)
    {
        _switchHysteresisFrames = Math.Max(1, switchHysteresisFrames);
        _switchMargin = switchMargin;
        _minUsableConfidence = minUsableConfidence;
        _edgeMargin = edgeMargin;
    }

    public byte? ActiveCameraSlot => _activeSlot;

    public float ScoreFrame(PoseFrame frame, IReadOnlyList<int> requiredJointIndices)
    {
        if (!frame.Flags.HasFlag(PoseFrameFlags.TargetLocked) || frame.WorldLandmarks is null)
            return 0f;

        float visSum = 0f;
        int edgePenalties = 0;

        for (int i = 0; i < requiredJointIndices.Count; i++)
        {
            ImageLandmark lm = frame.ImageLandmarks[requiredJointIndices[i]];
            visSum += lm.Visibility;

            bool nearEdge = lm.X < _edgeMargin || lm.X > 1f - _edgeMargin ||
                            lm.Y < _edgeMargin || lm.Y > 1f - _edgeMargin;
            if (nearEdge)
                edgePenalties++;
        }

        float avgVis = requiredJointIndices.Count > 0 ? visSum / requiredJointIndices.Count : 0f;
        float score = avgVis * Math.Clamp(frame.TargetScore, 0f, 1f);

        if (edgePenalties > 0)
            score *= MathF.Max(0.25f, 1f - (edgePenalties * 0.15f));

        if (frame.Flags.HasFlag(PoseFrameFlags.EdgeClipped))
            score *= 0.6f;

        if (frame.Flags.HasFlag(PoseFrameFlags.MultiPerson))
            score *= 0.9f;

        return Math.Clamp(score, 0f, 1f);
    }

    public CameraSelectionResult SelectActiveCamera(
        IReadOnlyDictionary<byte, float> candidateScores)
    {
        byte? bestSlot = null;
        float bestScore = 0f;

        foreach ((byte slot, float score) in candidateScores)
        {
            if (score > bestScore)
            {
                bestScore = score;
                bestSlot = slot;
            }
        }

        if (bestSlot is null || bestScore < _minUsableConfidence)
        {
            _activeSlot = null;
            _challengerSlot = null;
            _challengerStreak = 0;
            return new CameraSelectionResult(null, 0f, false);
        }

        if (_activeSlot is null)
        {
            _activeSlot = bestSlot;
            _challengerSlot = null;
            _challengerStreak = 0;
            return new CameraSelectionResult(bestSlot, bestScore, true);
        }

        float activeScore = candidateScores.TryGetValue(_activeSlot.Value, out float s) ? s : 0f;
        if (activeScore < _minUsableConfidence)
        {
            // Immediate failover when the active camera loses us or drops out of frame.
            _activeSlot = bestSlot;
            _challengerSlot = null;
            _challengerStreak = 0;
            return new CameraSelectionResult(bestSlot, bestScore, true);
        }

        if (bestSlot == _activeSlot || bestScore < activeScore + _switchMargin)
        {
            _challengerSlot = null;
            _challengerStreak = 0;
            return new CameraSelectionResult(_activeSlot, activeScore, false);
        }

        if (_challengerSlot == bestSlot)
            _challengerStreak++;
        else
        {
            _challengerSlot = bestSlot;
            _challengerStreak = 1;
        }

        if (_challengerStreak >= _switchHysteresisFrames)
        {
            _activeSlot = bestSlot;
            _challengerSlot = null;
            _challengerStreak = 0;
            return new CameraSelectionResult(bestSlot, bestScore, true);
        }

        return new CameraSelectionResult(_activeSlot, activeScore, false);
    }
}
