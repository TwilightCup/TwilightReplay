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
    /// Bit-packed state and event streams captured from a single <c>NetScope</c> (R4.3).
    /// </summary>
    public sealed class ScopeFrameData
    {
        public ScopeKind Kind;
        public uint OriginalNetId;
        public int StateBitLength;
        public byte[] StateBytes;
        public int EventBitLength;
        public byte[] EventBytes;
    }

    /// <summary>
    /// Complete per-physics-tick replay sample inside a segment payload (Appendix A).
    /// </summary>
    public sealed class ReplayFrame
    {
        public int FrameIndex;
        public PlayerPoseSnapshot Pose;
        public RunnerCameraSnapshot Camera;
        public PlayerInputSnapshot Input;
        public List<ScopeFrameData> Scopes = new List<ScopeFrameData>();
    }

    /// <summary>
    /// Decompressed frame payload belonging to one recorded level segment (Appendix A).
    /// </summary>
    public sealed class SegmentPayload
    {
        public int PlayableFrameCount;
        public int TransitionFrameCount;
        public List<ReplayFrame> Frames = new List<ReplayFrame>();
    }
}
