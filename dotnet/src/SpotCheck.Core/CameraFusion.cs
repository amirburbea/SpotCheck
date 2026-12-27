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
public sealed class CameraFusion(
    int switchHysteresisFrames = 5,
    float switchMargin = 0.08f,
    float minUsableConfidence = 0.35f,
    float edgeMargin = 0.05f)
{
    private readonly int _switchHysteresisFrames = Math.Max(1, switchHysteresisFrames);
    private byte? _activeSlot;
    private byte? _challengerSlot;
    private int _challengerStreak;

    public byte? ActiveCameraSlot => this._activeSlot;

    public bool IsUsable(float score) => score >= minUsableConfidence;

    public float ScoreFrame(PoseFrame frame, IReadOnlyList<int> requiredJointIndices)
    {
        if (!frame.Flags.HasFlag(PoseFrameFlags.TargetLocked) || frame.WorldLandmarks is null)
        {
            return 0f;
        }

        float visSum = 0f;
        int edgePenalties = 0;

        for (int i = 0; i < requiredJointIndices.Count; i++)
        {
            ImageLandmark lm = frame.ImageLandmarks[requiredJointIndices[i]];
            visSum += lm.Visibility;

            bool nearEdge = lm.X < edgeMargin || lm.X > 1f - edgeMargin ||
                            lm.Y < edgeMargin || lm.Y > 1f - edgeMargin;
            if (nearEdge)
            {
                edgePenalties++;
            }
        }

        float avgVis = requiredJointIndices.Count > 0 ? visSum / requiredJointIndices.Count : 0f;
        float score = avgVis * Math.Clamp(frame.TargetScore, 0f, 1f);

        if (edgePenalties > 0)
        {
            score *= MathF.Max(0.25f, 1f - (edgePenalties * 0.15f));
        }

        if (frame.Flags.HasFlag(PoseFrameFlags.EdgeClipped))
        {
            score *= 0.6f;
        }

        if (frame.Flags.HasFlag(PoseFrameFlags.MultiPerson))
        {
            score *= 0.9f;
        }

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

        if (bestSlot is null || bestScore < minUsableConfidence)
        {
            this._activeSlot = null;
            this._challengerSlot = null;
            this._challengerStreak = 0;
            return new CameraSelectionResult(null, 0f, false);
        }

        if (this._activeSlot is null)
        {
            this._activeSlot = bestSlot;
            this._challengerSlot = null;
            this._challengerStreak = 0;
            return new CameraSelectionResult(bestSlot, bestScore, true);
        }

        float activeScore = candidateScores.TryGetValue(this._activeSlot.Value, out float s) ? s : 0f;
        if (activeScore < minUsableConfidence)
        {
            // Immediate failover when the active camera loses us or drops out of frame.
            this._activeSlot = bestSlot;
            this._challengerSlot = null;
            this._challengerStreak = 0;
            return new CameraSelectionResult(bestSlot, bestScore, true);
        }

        if (bestSlot == this._activeSlot || bestScore < activeScore + switchMargin)
        {
            this._challengerSlot = null;
            this._challengerStreak = 0;
            return new CameraSelectionResult(this._activeSlot, activeScore, false);
        }

        if (this._challengerSlot == bestSlot)
        {
            this._challengerStreak++;
        }
        else
        {
            this._challengerSlot = bestSlot;
            this._challengerStreak = 1;
        }

        if (this._challengerStreak >= this._switchHysteresisFrames)
        {
            this._activeSlot = bestSlot;
            this._challengerSlot = null;
            this._challengerStreak = 0;
            return new CameraSelectionResult(bestSlot, bestScore, true);
        }

        return new CameraSelectionResult(this._activeSlot, activeScore, false);
    }
}
