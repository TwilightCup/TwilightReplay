using System;
using System.Collections.Generic;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Classifies recorded <c>NetScope</c> entries so <c>NetPlayer</c> never collides
    /// with dynamic scopes across sessions (R4.3, Appendix C.2).
    /// </summary>
    public enum ScopeKind : byte
    {
        Player = 1,
        Scene = 2,
        Dynamic = 3
    }

    /// <summary>
    /// Bitmask of recorded player discrete actions stored per frame (R4.3).
    /// </summary>
    [Flags]
    public enum ReplayActionBits : ushort
    {
        None = 0,
        Jump = 1,
        LeftGrab = 2,
        RightGrab = 4,
        Unconscious = 8,
        ShootFirework = 16,
        MoveForward = 32,
        MoveBack = 64,
        MoveLeft = 128,
        MoveRight = 256
    }

    /// <summary>
    /// World-space transform sample for one ragdoll segment.
    /// </summary>
    public struct SegmentPose
    {
        public Vector3 Position;
        public Quaternion Rotation;

        public SegmentPose(Vector3 position, Quaternion rotation)
        {
            Position = position;
            Rotation = rotation;
        }
    }

    /// <summary>
    /// Dedicated 17-segment player ragdoll pose track (R1.5, R4.3).
    /// Ordered matching HFF's Ragdoll segments:
    /// Ball, Hips, Waist, Chest, Head,
    /// LeftArm, LeftForearm, LeftHand,
    /// RightArm, RightForearm, RightHand,
    /// LeftThigh, LeftLeg, LeftFoot,
    /// RightThigh, RightLeg, RightFoot.
    /// </summary>
    public sealed class PlayerPoseSnapshot
    {
        public const int RagdollSegmentCount = 17;

        public SegmentPose[] Segments = new SegmentPose[RagdollSegmentCount];
    }

    /// <summary>
    /// Recorded runner camera transform and lens settings (R4.3).
    /// </summary>
    public sealed class RunnerCameraSnapshot
    {
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.identity;
        public float FieldOfView = 60f;
        public byte CameraMode;
        public float Offset;
    }

    /// <summary>
    /// Recorded semantic controls and raw mouse deltas for overlay playback (R4.3, R6.7).
    /// </summary>
    public sealed class PlayerInputSnapshot
    {
        public float WalkForward;
        public float WalkRight;
        public float CameraPitch;
        public float CameraYaw;
        public float LeftExtend;
        public float RightExtend;
        public ReplayActionBits ActionBits;
        public float MouseDeltaX;
        public float MouseDeltaY;
    }

    /// <summary>
    /// Run-length-encoded full-state sample for a Scene or Dynamic <c>NetScope</c>.
    /// Represents identical state across frames <c>[StartFrame .. StartFrame + HoldFrames]</c>.
    /// </summary>
    public sealed class ScopeStateRun
    {
        public int StartFrame;
        public int HoldFrames;
        public int StateBitLength;
        public byte[] StateBytes;
    }

    /// <summary>
    /// Columnar state track for a single Scene or Dynamic <c>NetScope</c> (R4.3, Appendix A).
    /// <c>ScopeKind.Player</c> state is omitted because Pose + UnderwaterState replaces it.
    /// </summary>
    public sealed class ScopeStateTrack
    {
        public ScopeKind Kind;
        public uint OriginalNetId;
        public List<ScopeStateRun> Runs = new List<ScopeStateRun>();
    }

    /// <summary>
    /// Discrete event stream emitted by a <c>NetScope</c> on a specific frame.
    /// </summary>
    public sealed class ScopeEventRecord
    {
        public int FrameIndex;
        public int EventBitLength;
        public byte[] EventBytes;
    }

    /// <summary>
    /// Columnar event track for a single <c>NetScope</c> across all kinds
    /// (<c>Player</c>, <c>Scene</c>, and <c>Dynamic</c>).
    /// </summary>
    public sealed class ScopeEventTrack
    {
        public ScopeKind Kind;
        public uint OriginalNetId;
        public List<ScopeEventRecord> Events = new List<ScopeEventRecord>();
    }

    /// <summary>
    /// Per-physics-tick player, camera, and input sample inside a segment payload (Appendix A).
    /// </summary>
    public sealed class ReplayFrame
    {
        public int FrameIndex;
        public PlayerPoseSnapshot Pose;
        public byte UnderwaterState;
        public RunnerCameraSnapshot Camera;
        public PlayerInputSnapshot Input;
    }

    /// <summary>
    /// Decompressed columnar payload belonging to one recorded level segment (Appendix A).
    /// </summary>
    public sealed class SegmentPayload
    {
        public int PlayableFrameCount;
        public int TransitionFrameCount;
        public List<ReplayFrame> Frames = new List<ReplayFrame>();
        public List<ScopeStateTrack> ScopeTracks = new List<ScopeStateTrack>();
        public List<ScopeEventTrack> EventTracks = new List<ScopeEventTrack>();

        /// <summary>
        /// Trims frames, scope state runs, and scope events in-place to <c>[0 .. keepCount - 1]</c>,
        /// resetting <see cref="TransitionFrameCount"/> to <c>0</c>.
        /// </summary>
        public void TrimToFrameCount(int keepCount)
        {
            if (Frames == null)
                Frames = new List<ReplayFrame>();

            if (keepCount < 0)
                keepCount = 0;
            if (keepCount > Frames.Count)
                keepCount = Frames.Count;

            if (keepCount < Frames.Count)
                Frames.RemoveRange(keepCount, Frames.Count - keepCount);

            if (ScopeTracks != null)
            {
                for (int t = ScopeTracks.Count - 1; t >= 0; t--)
                {
                    ScopeStateTrack track = ScopeTracks[t];
                    if (track == null || track.Runs == null || track.Runs.Count == 0)
                    {
                        ScopeTracks.RemoveAt(t);
                        continue;
                    }

                    List<ScopeStateRun> runs = track.Runs;
                    for (int r = runs.Count - 1; r >= 0; r--)
                    {
                        ScopeStateRun run = runs[r];
                        if (run == null || run.StartFrame < 0 || run.StartFrame >= keepCount)
                        {
                            runs.RemoveAt(r);
                            continue;
                        }

                        int maxHold = keepCount - 1 - run.StartFrame;
                        if (run.HoldFrames > maxHold)
                            run.HoldFrames = maxHold;
                        if (run.HoldFrames < 0)
                            run.HoldFrames = 0;
                    }

                    if (runs.Count == 0)
                        ScopeTracks.RemoveAt(t);
                }
            }

            if (EventTracks != null)
            {
                for (int t = EventTracks.Count - 1; t >= 0; t--)
                {
                    ScopeEventTrack track = EventTracks[t];
                    if (track == null || track.Events == null || track.Events.Count == 0)
                    {
                        EventTracks.RemoveAt(t);
                        continue;
                    }

                    List<ScopeEventRecord> events = track.Events;
                    for (int e = events.Count - 1; e >= 0; e--)
                    {
                        ScopeEventRecord ev = events[e];
                        if (ev == null || ev.FrameIndex < 0 || ev.FrameIndex >= keepCount)
                            events.RemoveAt(e);
                    }

                    if (events.Count == 0)
                        EventTracks.RemoveAt(t);
                }
            }

            PlayableFrameCount = Frames.Count;
            TransitionFrameCount = 0;
        }

        /// <summary>
        /// Creates a new payload containing frames, runs, and events trimmed to <c>[0 .. keepCount - 1]</c>
        /// without mutating this instance.
        /// </summary>
        public SegmentPayload CreateTrimmedCopy(int keepCount)
        {
            int frameTotal = Frames != null ? Frames.Count : 0;
            if (keepCount < 0)
                keepCount = 0;
            if (keepCount > frameTotal)
                keepCount = frameTotal;

            var copy = new SegmentPayload
            {
                PlayableFrameCount = keepCount,
                TransitionFrameCount = 0,
                Frames = new List<ReplayFrame>(keepCount),
                ScopeTracks = new List<ScopeStateTrack>(),
                EventTracks = new List<ScopeEventTrack>()
            };

            for (int i = 0; i < keepCount; i++)
                copy.Frames.Add(Frames[i]);

            if (ScopeTracks != null)
            {
                for (int t = 0; t < ScopeTracks.Count; t++)
                {
                    ScopeStateTrack track = ScopeTracks[t];
                    if (track == null || track.Runs == null || track.Runs.Count == 0)
                        continue;

                    ScopeStateTrack trackCopy = null;
                    for (int r = 0; r < track.Runs.Count; r++)
                    {
                        ScopeStateRun run = track.Runs[r];
                        if (run == null || run.StartFrame < 0 || run.StartFrame >= keepCount)
                            continue;

                        int hold = run.HoldFrames;
                        int maxHold = keepCount - 1 - run.StartFrame;
                        if (hold > maxHold)
                            hold = maxHold;
                        if (hold < 0)
                            hold = 0;

                        if (trackCopy == null)
                        {
                            trackCopy = new ScopeStateTrack
                            {
                                Kind = track.Kind,
                                OriginalNetId = track.OriginalNetId,
                                Runs = new List<ScopeStateRun>()
                            };
                        }

                        trackCopy.Runs.Add(new ScopeStateRun
                        {
                            StartFrame = run.StartFrame,
                            HoldFrames = hold,
                            StateBitLength = run.StateBitLength,
                            StateBytes = run.StateBytes
                        });
                    }

                    if (trackCopy != null)
                        copy.ScopeTracks.Add(trackCopy);
                }
            }

            if (EventTracks != null)
            {
                for (int t = 0; t < EventTracks.Count; t++)
                {
                    ScopeEventTrack track = EventTracks[t];
                    if (track == null || track.Events == null || track.Events.Count == 0)
                        continue;

                    ScopeEventTrack trackCopy = null;
                    for (int e = 0; e < track.Events.Count; e++)
                    {
                        ScopeEventRecord ev = track.Events[e];
                        if (ev == null || ev.FrameIndex < 0 || ev.FrameIndex >= keepCount)
                            continue;

                        if (trackCopy == null)
                        {
                            trackCopy = new ScopeEventTrack
                            {
                                Kind = track.Kind,
                                OriginalNetId = track.OriginalNetId,
                                Events = new List<ScopeEventRecord>()
                            };
                        }

                        trackCopy.Events.Add(new ScopeEventRecord
                        {
                            FrameIndex = ev.FrameIndex,
                            EventBitLength = ev.EventBitLength,
                            EventBytes = ev.EventBytes
                        });
                    }

                    if (trackCopy != null)
                        copy.EventTracks.Add(trackCopy);
                }
            }

            return copy;
        }
    }
}
