using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Columnar predictive binary codec for <c>.twr</c> segment payloads (Appendix A).
    /// All vector and quaternion math uses pure C# <c>double</c> arithmetic (no Unity
    /// <c>InternalCall</c> methods) so encoder and decoder remain bit-identical across
    /// platforms and support offline round-trip verification outside Unity.
    /// </summary>
    internal static class TwrPayloadCodec
    {
        public const uint PayloadMagic = 0x53505754u; // "TWPS" (little-endian)

        private const int MaxFramesPerSegment = 2 * 1024 * 1024;
        private const int MaxStreamBytes = 64 * 1024 * 1024;
        private const int SegmentCount = PlayerPoseSnapshot.RagdollSegmentCount; // 17

        private const float DefaultRootPosScale = 1000f;   // 1.0 mm
        private const float DefaultChildPosScale = 500f;   // 2.0 mm
        private const float DefaultRotStepDeg = 0.05f;     // <= 0.043 deg max error
        private const float DefaultCamPosScale = 1000f;    // 1.0 mm
        private const float DefaultCamAngleScale = 100f;   // 0.01 deg
        private const float DefaultCamFovScale = 100f;     // 0.01 deg
        private const float DefaultInpAxisScale = 127f;
        private const float DefaultInpAngleScale = 100f;
        private const float DefaultInpMouseScale = 10f;

        private const double DegToRad = Math.PI / 180.0;
        private const double RadToDeg = 180.0 / Math.PI;
        private const double MaxQuantCoord = 2000000000.0;

        // Topological traversal order matching HFF Ragdoll segment indices (0..16):
        // Root: 1 (Hips) -> 0 (Ball), 2 (Waist) -> 3 (Chest) -> 4..10, 11..13, 14..16.
        private static readonly int[] TopoOrder =
        {
            1, 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16
        };

        private static readonly int[] ParentOf =
        {
            1,  // 0: Ball -> Hips
            -1, // 1: Hips (root)
            1,  // 2: Waist -> Hips
            2,  // 3: Chest -> Waist
            3,  // 4: Head -> Chest
            3,  // 5: LeftArm -> Chest
            5,  // 6: LeftForearm -> LeftArm
            6,  // 7: LeftHand -> LeftForearm
            3,  // 8: RightArm -> Chest
            8,  // 9: RightForearm -> RightArm
            9,  // 10: RightHand -> RightForearm
            1,  // 11: LeftThigh -> Hips
            11, // 12: LeftLeg -> LeftThigh
            12, // 13: LeftFoot -> LeftLeg
            1,  // 14: RightThigh -> Hips
            14, // 15: RightLeg -> RightThigh
            15  // 16: RightFoot -> RightLeg
        };

        public static void Serialize(BinaryWriter bw, SegmentPayload payload)
        {
            if (payload == null)
                payload = new SegmentPayload();

            List<ReplayFrame> frames = payload.Frames ?? new List<ReplayFrame>();
            int totalCount = frames.Count;
            if (totalCount < 0 || totalCount > MaxFramesPerSegment)
                throw new InvalidDataException("Invalid frame count for serialization: " + totalCount);

            int playableCount = payload.PlayableFrameCount >= 0 ? payload.PlayableFrameCount : 0;
            int transitionCount = payload.TransitionFrameCount >= 0 ? payload.TransitionFrameCount : 0;

            // Payload header
            bw.Write(PayloadMagic);
            bw.Write(playableCount);
            bw.Write(transitionCount);
            bw.Write(totalCount);

            // Section 1: Player Pose + UnderwaterState
            EncodePoseAndUnderwater(bw, frames, totalCount);

            // Section 2: Runner Camera (returns reconstructed yaw per frame for Section 3)
            double[] camYawByFrame = EncodeCamera(bw, frames, totalCount);

            // Section 3: Player Input
            EncodeInput(bw, frames, totalCount, camYawByFrame);

            // Section 4: Scene & Dynamic NetScope state tracks (lossless columnar)
            EncodeScopeStateTracks(bw, payload.ScopeTracks);

            // Section 5: NetScope event tracks (all ScopeKinds)
            EncodeEventTracks(bw, payload.EventTracks);
        }

        public static SegmentPayload Deserialize(BinaryReader br)
        {
            uint magic = br.ReadUInt32();
            if (magic != PayloadMagic)
                throw new InvalidDataException("Invalid or legacy segment payload magic: 0x" + magic.ToString("X8"));

            int playableCount = br.ReadInt32();
            int transitionCount = br.ReadInt32();
            int totalCount = br.ReadInt32();

            if (playableCount < 0 || transitionCount < 0 || totalCount < 0 || totalCount > MaxFramesPerSegment)
                throw new InvalidDataException("Invalid frame counts in segment payload.");

            var frames = new List<ReplayFrame>(totalCount);
            for (int i = 0; i < totalCount; i++)
            {
                frames.Add(new ReplayFrame { FrameIndex = i });
            }

            // Section 1: Player Pose + UnderwaterState
            DecodePoseAndUnderwater(br, frames, totalCount);

            // Section 2: Runner Camera
            double[] camYawByFrame = DecodeCamera(br, frames, totalCount);

            // Section 3: Player Input
            DecodeInput(br, frames, totalCount, camYawByFrame);

            // Section 4: Scene & Dynamic NetScope state tracks
            List<ScopeStateTrack> scopeTracks = DecodeScopeStateTracks(br);

            // Section 5: NetScope event tracks
            List<ScopeEventTrack> eventTracks = DecodeEventTracks(br);

            return new SegmentPayload
            {
                PlayableFrameCount = playableCount,
                TransitionFrameCount = transitionCount,
                Frames = frames,
                ScopeTracks = scopeTracks,
                EventTracks = eventTracks
            };
        }

        // ====================================================================
        // Section 1: Player Pose + UnderwaterState
        // ====================================================================

        private static void EncodePoseAndUnderwater(BinaryWriter bw, List<ReplayFrame> frames, int totalCount)
        {
            var present = new bool[totalCount];
            int presentCount = 0;
            bool hasUnderwater = false;

            for (int i = 0; i < totalCount; i++)
            {
                ReplayFrame f = frames[i];
                if (f == null)
                    continue;

                if (IsValidPose(f.Pose))
                {
                    present[i] = true;
                    presentCount++;
                }

                if (f.UnderwaterState != 0)
                    hasUnderwater = true;
            }

            WritePresenceMask(bw, present, totalCount, presentCount);

            if (presentCount > 0)
            {
                float rootPosScale = DefaultRootPosScale;
                float childPosScale = DefaultChildPosScale;
                float rotStepDeg = DefaultRotStepDeg;
                const byte poseFlags = 0;

                bw.Write(rootPosScale);
                bw.Write(childPosScale);
                bw.Write(rotStepDeg);
                bw.Write(poseFlags);

                // Compute mean local rest offsets for child segments 2..16.
                var rest = new Vec3d[SegmentCount];
                for (int i = 0; i < totalCount; i++)
                {
                    if (!present[i])
                        continue;
                    SegmentPose[] segs = frames[i].Pose.Segments;
                    for (int s = 2; s < SegmentCount; s++)
                    {
                        int par = ParentOf[s];
                        Quatd parRot = ToQuatd(segs[par].Rotation).Sanitize();
                        Vec3d parPos = ToVec3d(segs[par].Position).Sanitize();
                        Vec3d segPos = ToVec3d(segs[s].Position).Sanitize();
                        Vec3d localOffset = Quatd.RotateVector(parRot.Conjugate(), segPos - parPos);
                        rest[s] = rest[s] + localOffset;
                    }
                }

                double invN = 1.0 / presentCount;
                for (int s = 2; s < SegmentCount; s++)
                {
                    float rx = (float)(rest[s].X * invN);
                    float ry = (float)(rest[s].Y * invN);
                    float rz = (float)(rest[s].Z * invN);
                    if (!IsFinite(rx)) rx = 0f;
                    if (!IsFinite(ry)) ry = 0f;
                    if (!IsFinite(rz)) rz = 0f;
                    bw.Write(rx);
                    bw.Write(ry);
                    bw.Write(rz);
                    // Reuse exact float-rounded values so encoder and decoder match bit-for-bit.
                    rest[s] = new Vec3d(rx, ry, rz);
                }

                double radStep = rotStepDeg * DegToRad;
                double invRadStep = 1.0 / radStep;
                double dRootScale = rootPosScale;
                double invRootScale = 1.0 / dRootScale;
                double dChildScale = childPosScale;
                double invChildScale = 1.0 / dChildScale;

                long[][] posChan = AllocChannels(SegmentCount * 3, presentCount);
                long[][] rotChan = AllocChannels(SegmentCount * 3, presentCount);

                var recRot1 = new Quatd[SegmentCount];
                var recRot2 = new Quatd[SegmentCount];
                var currWorldRot = new Quatd[SegmentCount];
                var currWorldPos = new Vec3d[SegmentCount];

                for (int s = 0; s < SegmentCount; s++)
                {
                    recRot1[s] = Quatd.Identity;
                    recRot2[s] = Quatd.Identity;
                    currWorldRot[s] = Quatd.Identity;
                }

                long recRootX1 = 0L, recRootY1 = 0L, recRootZ1 = 0L;
                long recRootX2 = 0L, recRootY2 = 0L, recRootZ2 = 0L;
                long recBallX1 = 0L, recBallY1 = 0L, recBallZ1 = 0L;
                long recBallX2 = 0L, recBallY2 = 0L, recBallZ2 = 0L;

                int t = 0;
                for (int i = 0; i < totalCount; i++)
                {
                    if (!present[i])
                        continue;

                    SegmentPose[] segs = frames[i].Pose.Segments;
                    for (int ti = 0; ti < SegmentCount; ti++)
                    {
                        int s = TopoOrder[ti];
                        Vec3d origP = ToVec3d(segs[s].Position).Sanitize();
                        Quatd origQ = ToQuatd(segs[s].Rotation).Sanitize();

                        // Rotation: world-space 2nd-order angular-velocity prediction + Log-Map.
                        Quatd predQ;
                        if (t == 0)
                        {
                            predQ = Quatd.Identity;
                        }
                        else if (t == 1)
                        {
                            predQ = recRot1[s];
                        }
                        else
                        {
                            Quatd dq = Quatd.Multiply(recRot2[s].Conjugate(), recRot1[s]);
                            predQ = Quatd.Multiply(recRot1[s], dq).Normalize();
                        }

                        Quatd errQ = Quatd.Multiply(predQ.Conjugate(), origQ).Normalize();
                        Vec3d rv = Quatd.LogMap(errQ);

                        long rix = ClampRound(rv.X * invRadStep);
                        long riy = ClampRound(rv.Y * invRadStep);
                        long riz = ClampRound(rv.Z * invRadStep);

                        int rBase = s * 3;
                        rotChan[rBase][t] = rix;
                        rotChan[rBase + 1][t] = riy;
                        rotChan[rBase + 2][t] = riz;

                        Quatd recDelta = Quatd.ExpMap(rix * radStep, riy * radStep, riz * radStep);
                        Quatd recQ = Quatd.Multiply(predQ, recDelta).Normalize();
                        recRot2[s] = recRot1[s];
                        recRot1[s] = recQ;
                        currWorldRot[s] = recQ;

                        // Position
                        int pBase = s * 3;
                        if (s == 1)
                        {
                            // Root (Hips): world-space 2nd-order delta
                            long qx = ClampRound(origP.X * dRootScale);
                            long qy = ClampRound(origP.Y * dRootScale);
                            long qz = ClampRound(origP.Z * dRootScale);

                            long predX = t == 0 ? 0L : (t == 1 ? recRootX1 : (2L * recRootX1 - recRootX2));
                            long predY = t == 0 ? 0L : (t == 1 ? recRootY1 : (2L * recRootY1 - recRootY2));
                            long predZ = t == 0 ? 0L : (t == 1 ? recRootZ1 : (2L * recRootZ1 - recRootZ2));

                            posChan[pBase][t] = qx - predX;
                            posChan[pBase + 1][t] = qy - predY;
                            posChan[pBase + 2][t] = qz - predZ;

                            recRootX2 = recRootX1; recRootX1 = qx;
                            recRootY2 = recRootY1; recRootY1 = qy;
                            recRootZ2 = recRootZ1; recRootZ1 = qz;

                            currWorldPos[1] = new Vec3d(qx * invRootScale, qy * invRootScale, qz * invRootScale);
                        }
                        else if (s == 0)
                        {
                            // Ball: Hips-local 2nd-order delta at rootPosScale
                            Vec3d lp = Quatd.RotateVector(currWorldRot[1].Conjugate(), origP - currWorldPos[1]);
                            long qx = ClampRound(lp.X * dRootScale);
                            long qy = ClampRound(lp.Y * dRootScale);
                            long qz = ClampRound(lp.Z * dRootScale);

                            long predX = t == 0 ? 0L : (t == 1 ? recBallX1 : (2L * recBallX1 - recBallX2));
                            long predY = t == 0 ? 0L : (t == 1 ? recBallY1 : (2L * recBallY1 - recBallY2));
                            long predZ = t == 0 ? 0L : (t == 1 ? recBallZ1 : (2L * recBallZ1 - recBallZ2));

                            posChan[pBase][t] = qx - predX;
                            posChan[pBase + 1][t] = qy - predY;
                            posChan[pBase + 2][t] = qz - predZ;

                            recBallX2 = recBallX1; recBallX1 = qx;
                            recBallY2 = recBallY1; recBallY1 = qy;
                            recBallZ2 = recBallZ1; recBallZ1 = qz;

                            Vec3d recLocal = new Vec3d(qx * invRootScale, qy * invRootScale, qz * invRootScale);
                            currWorldPos[0] = currWorldPos[1] + Quatd.RotateVector(currWorldRot[1], recLocal);
                        }
                        else
                        {
                            // Child segments 2..16: parent-local residual from rest offset, 0th-order
                            int par = ParentOf[s];
                            Vec3d lp = Quatd.RotateVector(currWorldRot[par].Conjugate(), origP - currWorldPos[par]);
                            Vec3d diff = lp - rest[s];

                            long qx = ClampRound(diff.X * dChildScale);
                            long qy = ClampRound(diff.Y * dChildScale);
                            long qz = ClampRound(diff.Z * dChildScale);

                            posChan[pBase][t] = qx;
                            posChan[pBase + 1][t] = qy;
                            posChan[pBase + 2][t] = qz;

                            Vec3d recLocal = new Vec3d(
                                rest[s].X + qx * invChildScale,
                                rest[s].Y + qy * invChildScale,
                                rest[s].Z + qz * invChildScale);
                            currWorldPos[s] = currWorldPos[par] + Quatd.RotateVector(currWorldRot[par], recLocal);
                        }
                    }

                    t++;
                }

                // Write SoA: 51 position channels, then 51 rotation channels.
                for (int c = 0; c < SegmentCount * 3; c++)
                    WriteSignedChannel(bw, posChan[c], presentCount);
                for (int c = 0; c < SegmentCount * 3; c++)
                    WriteSignedChannel(bw, rotChan[c], presentCount);
            }

            // UnderwaterState sub-track
            bw.Write(hasUnderwater ? (byte)1 : (byte)0);
            if (hasUnderwater)
            {
                var states = new byte[totalCount];
                for (int i = 0; i < totalCount; i++)
                {
                    ReplayFrame f = frames[i];
                    byte st = f != null ? f.UnderwaterState : (byte)0;
                    states[i] = st > 2 ? (byte)2 : st;
                }
                bw.Write(states, 0, totalCount);
            }
        }

        private static void DecodePoseAndUnderwater(BinaryReader br, List<ReplayFrame> frames, int totalCount)
        {
            int presentCount;
            bool[] present = ReadPresenceMask(br, totalCount, out presentCount);

            if (presentCount > 0)
            {
                float rootPosScale = br.ReadSingle();
                float childPosScale = br.ReadSingle();
                float rotStepDeg = br.ReadSingle();
                br.ReadByte(); // poseFlags

                if (!IsFinite(rootPosScale) || rootPosScale <= 0f ||
                    !IsFinite(childPosScale) || childPosScale <= 0f ||
                    !IsFinite(rotStepDeg) || rotStepDeg <= 0f)
                {
                    throw new InvalidDataException("Invalid pose quantization parameters.");
                }

                var rest = new Vec3d[SegmentCount];
                for (int s = 2; s < SegmentCount; s++)
                {
                    float rx = br.ReadSingle();
                    float ry = br.ReadSingle();
                    float rz = br.ReadSingle();
                    rest[s] = new Vec3d(rx, ry, rz);
                }

                long[][] posChan = ReadChannels(br, SegmentCount * 3, presentCount);
                long[][] rotChan = ReadChannels(br, SegmentCount * 3, presentCount);

                double radStep = rotStepDeg * DegToRad;
                double invRootScale = 1.0 / rootPosScale;
                double invChildScale = 1.0 / childPosScale;

                var recRot1 = new Quatd[SegmentCount];
                var recRot2 = new Quatd[SegmentCount];
                var currWorldRot = new Quatd[SegmentCount];
                var currWorldPos = new Vec3d[SegmentCount];

                for (int s = 0; s < SegmentCount; s++)
                {
                    recRot1[s] = Quatd.Identity;
                    recRot2[s] = Quatd.Identity;
                    currWorldRot[s] = Quatd.Identity;
                }

                long recRootX1 = 0L, recRootY1 = 0L, recRootZ1 = 0L;
                long recRootX2 = 0L, recRootY2 = 0L, recRootZ2 = 0L;
                long recBallX1 = 0L, recBallY1 = 0L, recBallZ1 = 0L;
                long recBallX2 = 0L, recBallY2 = 0L, recBallZ2 = 0L;

                int t = 0;
                for (int i = 0; i < totalCount; i++)
                {
                    if (!present[i])
                        continue;

                    var pose = new PlayerPoseSnapshot();
                    for (int ti = 0; ti < SegmentCount; ti++)
                    {
                        int s = TopoOrder[ti];

                        Quatd predQ;
                        if (t == 0)
                        {
                            predQ = Quatd.Identity;
                        }
                        else if (t == 1)
                        {
                            predQ = recRot1[s];
                        }
                        else
                        {
                            Quatd dq = Quatd.Multiply(recRot2[s].Conjugate(), recRot1[s]);
                            predQ = Quatd.Multiply(recRot1[s], dq).Normalize();
                        }

                        int rBase = s * 3;
                        long rix = rotChan[rBase][t];
                        long riy = rotChan[rBase + 1][t];
                        long riz = rotChan[rBase + 2][t];

                        Quatd recDelta = Quatd.ExpMap(rix * radStep, riy * radStep, riz * radStep);
                        Quatd recQ = Quatd.Multiply(predQ, recDelta).Normalize();
                        recRot2[s] = recRot1[s];
                        recRot1[s] = recQ;
                        currWorldRot[s] = recQ;

                        int pBase = s * 3;
                        if (s == 1)
                        {
                            long predX = t == 0 ? 0L : (t == 1 ? recRootX1 : (2L * recRootX1 - recRootX2));
                            long predY = t == 0 ? 0L : (t == 1 ? recRootY1 : (2L * recRootY1 - recRootY2));
                            long predZ = t == 0 ? 0L : (t == 1 ? recRootZ1 : (2L * recRootZ1 - recRootZ2));

                            long qx = predX + posChan[pBase][t];
                            long qy = predY + posChan[pBase + 1][t];
                            long qz = predZ + posChan[pBase + 2][t];

                            recRootX2 = recRootX1; recRootX1 = qx;
                            recRootY2 = recRootY1; recRootY1 = qy;
                            recRootZ2 = recRootZ1; recRootZ1 = qz;

                            currWorldPos[1] = new Vec3d(qx * invRootScale, qy * invRootScale, qz * invRootScale);
                        }
                        else if (s == 0)
                        {
                            long predX = t == 0 ? 0L : (t == 1 ? recBallX1 : (2L * recBallX1 - recBallX2));
                            long predY = t == 0 ? 0L : (t == 1 ? recBallY1 : (2L * recBallY1 - recBallY2));
                            long predZ = t == 0 ? 0L : (t == 1 ? recBallZ1 : (2L * recBallZ1 - recBallZ2));

                            long qx = predX + posChan[pBase][t];
                            long qy = predY + posChan[pBase + 1][t];
                            long qz = predZ + posChan[pBase + 2][t];

                            recBallX2 = recBallX1; recBallX1 = qx;
                            recBallY2 = recBallY1; recBallY1 = qy;
                            recBallZ2 = recBallZ1; recBallZ1 = qz;

                            Vec3d recLocal = new Vec3d(qx * invRootScale, qy * invRootScale, qz * invRootScale);
                            currWorldPos[0] = currWorldPos[1] + Quatd.RotateVector(currWorldRot[1], recLocal);
                        }
                        else
                        {
                            int par = ParentOf[s];
                            Vec3d recLocal = new Vec3d(
                                rest[s].X + posChan[pBase][t] * invChildScale,
                                rest[s].Y + posChan[pBase + 1][t] * invChildScale,
                                rest[s].Z + posChan[pBase + 2][t] * invChildScale);
                            currWorldPos[s] = currWorldPos[par] + Quatd.RotateVector(currWorldRot[par], recLocal);
                        }

                        pose.Segments[s] = new SegmentPose(
                            new Vector3((float)currWorldPos[s].X, (float)currWorldPos[s].Y, (float)currWorldPos[s].Z),
                            new Quaternion((float)currWorldRot[s].X, (float)currWorldRot[s].Y, (float)currWorldRot[s].Z, (float)currWorldRot[s].W));
                    }

                    frames[i].Pose = pose;
                    t++;
                }
            }

            byte hasUnderwater = br.ReadByte();
            if (hasUnderwater != 0)
            {
                byte[] states = br.ReadBytes(totalCount);
                if (states.Length != totalCount)
                    throw new EndOfStreamException("Unexpected end of stream reading underwater states.");
                for (int i = 0; i < totalCount; i++)
                {
                    byte st = states[i];
                    frames[i].UnderwaterState = st > 2 ? (byte)2 : st;
                }
            }
        }

        // ====================================================================
        // Section 2: Runner Camera Track
        // ====================================================================

        private static double[] EncodeCamera(BinaryWriter bw, List<ReplayFrame> frames, int totalCount)
        {
            var camYawByFrame = new double[totalCount];
            var present = new bool[totalCount];
            int presentCount = 0;

            for (int i = 0; i < totalCount; i++)
            {
                if (frames[i] != null && frames[i].Camera != null)
                {
                    present[i] = true;
                    presentCount++;
                }
            }

            WritePresenceMask(bw, present, totalCount, presentCount);
            if (presentCount == 0)
                return camYawByFrame;

            float camPosScale = DefaultCamPosScale;
            float camAngleScale = DefaultCamAngleScale;
            float camFovScale = DefaultCamFovScale;

            // Choose 2-DOF Pitch/Yaw mode when all frames have negligible roll and avoid gimbal lock.
            byte camRotMode = 0;
            for (int i = 0; i < totalCount; i++)
            {
                if (!present[i])
                    continue;
                Quatd q = ToQuatd(frames[i].Camera.Rotation).Sanitize();
                double pitch, yaw;
                Quatd.ToPitchYawDeg(q, out pitch, out yaw);
                if (Math.Abs(pitch) > 89.0)
                {
                    camRotMode = 1;
                    break;
                }
                Quatd rebuilt = Quatd.FromPitchYawDeg(pitch, yaw);
                if (Quatd.AngleDeg(rebuilt, q) > 0.05)
                {
                    camRotMode = 1;
                    break;
                }
            }

            bw.Write(camRotMode);
            bw.Write(camPosScale);
            bw.Write(camAngleScale);
            bw.Write(camFovScale);

            double dPosScale = camPosScale;
            double dAngleScale = camAngleScale;
            double invAngleScale = 1.0 / dAngleScale;
            double dFovScale = camFovScale;
            double radStep = invAngleScale * DegToRad;
            double invRadStep = 1.0 / radStep;
            long yawPeriod = (long)Math.Round(360.0 * dAngleScale);

            var px = new long[presentCount];
            var py = new long[presentCount];
            var pz = new long[presentCount];
            var r0 = new long[presentCount];
            var r1 = new long[presentCount];
            var r2 = camRotMode == 1 ? new long[presentCount] : null;
            var fovChan = new long[presentCount];
            var modes = new byte[presentCount];

            long px1 = 0L, py1 = 0L, pz1 = 0L;
            long px2 = 0L, py2 = 0L, pz2 = 0L;
            long pitch1 = 0L, pitch2 = 0L;
            long yaw1 = 0L, yaw2 = 0L;
            long fov1 = 0L, fov2 = 0L;
            Quatd recQ1 = Quatd.Identity;
            Quatd recQ2 = Quatd.Identity;

            int t = 0;
            for (int i = 0; i < totalCount; i++)
            {
                if (!present[i])
                    continue;

                RunnerCameraSnapshot cam = frames[i].Camera;
                Vec3d pos = ToVec3d(cam.Position).Sanitize();
                long qx = ClampRound(pos.X * dPosScale);
                long qy = ClampRound(pos.Y * dPosScale);
                long qz = ClampRound(pos.Z * dPosScale);

                long predX = t == 0 ? 0L : (t == 1 ? px1 : (2L * px1 - px2));
                long predY = t == 0 ? 0L : (t == 1 ? py1 : (2L * py1 - py2));
                long predZ = t == 0 ? 0L : (t == 1 ? pz1 : (2L * pz1 - pz2));

                px[t] = qx - predX;
                py[t] = qy - predY;
                pz[t] = qz - predZ;
                px2 = px1; px1 = qx;
                py2 = py1; py1 = qy;
                pz2 = pz1; pz1 = qz;

                Quatd origQ = ToQuatd(cam.Rotation).Sanitize();
                if (camRotMode == 0)
                {
                    double pitchDeg, yawDeg;
                    Quatd.ToPitchYawDeg(origQ, out pitchDeg, out yawDeg);

                    long qPitch = ClampRound(pitchDeg * dAngleScale);
                    long rawYaw = ClampRound(yawDeg * dAngleScale);
                    long qYaw = t == 0 ? rawYaw : UnwrapNearest(yaw1, rawYaw, yawPeriod);

                    long predPitch = t == 0 ? 0L : (t == 1 ? pitch1 : (2L * pitch1 - pitch2));
                    long predYaw = t == 0 ? 0L : (t == 1 ? yaw1 : (2L * yaw1 - yaw2));

                    r0[t] = qPitch - predPitch;
                    r1[t] = qYaw - predYaw;

                    pitch2 = pitch1; pitch1 = qPitch;
                    yaw2 = yaw1; yaw1 = qYaw;

                    camYawByFrame[i] = qYaw * invAngleScale;
                }
                else
                {
                    Quatd predQ;
                    if (t == 0)
                        predQ = Quatd.Identity;
                    else if (t == 1)
                        predQ = recQ1;
                    else
                    {
                        Quatd dq = Quatd.Multiply(recQ2.Conjugate(), recQ1);
                        predQ = Quatd.Multiply(recQ1, dq).Normalize();
                    }

                    Quatd errQ = Quatd.Multiply(predQ.Conjugate(), origQ).Normalize();
                    Vec3d rv = Quatd.LogMap(errQ);

                    long rix = ClampRound(rv.X * invRadStep);
                    long riy = ClampRound(rv.Y * invRadStep);
                    long riz = ClampRound(rv.Z * invRadStep);

                    r0[t] = rix;
                    r1[t] = riy;
                    r2[t] = riz;

                    Quatd recQ = Quatd.Multiply(predQ, Quatd.ExpMap(rix * radStep, riy * radStep, riz * radStep)).Normalize();
                    recQ2 = recQ1;
                    recQ1 = recQ;

                    double recPitch, recYaw;
                    Quatd.ToPitchYawDeg(recQ, out recPitch, out recYaw);
                    camYawByFrame[i] = recYaw;
                }

                float fov = cam.FieldOfView;
                if (!IsFinite(fov) || fov <= 0f)
                    fov = 70f;
                long qFov = ClampRound(fov * dFovScale);
                long predFov = t == 0 ? 0L : (t == 1 ? fov1 : (2L * fov1 - fov2));
                fovChan[t] = qFov - predFov;
                fov2 = fov1; fov1 = qFov;

                modes[t] = cam.CameraMode;
                t++;
            }

            WriteSignedChannel(bw, px, presentCount);
            WriteSignedChannel(bw, py, presentCount);
            WriteSignedChannel(bw, pz, presentCount);
            WriteSignedChannel(bw, r0, presentCount);
            WriteSignedChannel(bw, r1, presentCount);
            if (camRotMode == 1)
                WriteSignedChannel(bw, r2, presentCount);
            WriteSignedChannel(bw, fovChan, presentCount);
            bw.Write(modes, 0, presentCount);

            return camYawByFrame;
        }

        private static double[] DecodeCamera(BinaryReader br, List<ReplayFrame> frames, int totalCount)
        {
            var camYawByFrame = new double[totalCount];
            int presentCount;
            bool[] present = ReadPresenceMask(br, totalCount, out presentCount);
            if (presentCount == 0)
                return camYawByFrame;

            byte camRotMode = br.ReadByte();
            if (camRotMode != 0 && camRotMode != 1)
                throw new InvalidDataException("Invalid camera rotation mode: " + camRotMode);

            float camPosScale = br.ReadSingle();
            float camAngleScale = br.ReadSingle();
            float camFovScale = br.ReadSingle();

            if (!IsFinite(camPosScale) || camPosScale <= 0f ||
                !IsFinite(camAngleScale) || camAngleScale <= 0f ||
                !IsFinite(camFovScale) || camFovScale <= 0f)
            {
                throw new InvalidDataException("Invalid camera quantization parameters.");
            }

            long[] px = ReadSignedChannel(br, presentCount);
            long[] py = ReadSignedChannel(br, presentCount);
            long[] pz = ReadSignedChannel(br, presentCount);
            long[] r0 = ReadSignedChannel(br, presentCount);
            long[] r1 = ReadSignedChannel(br, presentCount);
            long[] r2 = camRotMode == 1 ? ReadSignedChannel(br, presentCount) : null;
            long[] fovChan = ReadSignedChannel(br, presentCount);
            byte[] modes = br.ReadBytes(presentCount);
            if (modes.Length != presentCount)
                throw new EndOfStreamException("Unexpected end of stream reading camera modes.");

            double invPosScale = 1.0 / camPosScale;
            double invAngleScale = 1.0 / camAngleScale;
            double invFovScale = 1.0 / camFovScale;
            double radStep = invAngleScale * DegToRad;

            long px1 = 0L, py1 = 0L, pz1 = 0L;
            long px2 = 0L, py2 = 0L, pz2 = 0L;
            long pitch1 = 0L, pitch2 = 0L;
            long yaw1 = 0L, yaw2 = 0L;
            long fov1 = 0L, fov2 = 0L;
            Quatd recQ1 = Quatd.Identity;
            Quatd recQ2 = Quatd.Identity;

            int t = 0;
            for (int i = 0; i < totalCount; i++)
            {
                if (!present[i])
                    continue;

                long predX = t == 0 ? 0L : (t == 1 ? px1 : (2L * px1 - px2));
                long predY = t == 0 ? 0L : (t == 1 ? py1 : (2L * py1 - py2));
                long predZ = t == 0 ? 0L : (t == 1 ? pz1 : (2L * pz1 - pz2));

                long qx = predX + px[t];
                long qy = predY + py[t];
                long qz = predZ + pz[t];
                px2 = px1; px1 = qx;
                py2 = py1; py1 = qy;
                pz2 = pz1; pz1 = qz;

                Vec3d pos = new Vec3d(qx * invPosScale, qy * invPosScale, qz * invPosScale);
                Quatd recQ;
                if (camRotMode == 0)
                {
                    long predPitch = t == 0 ? 0L : (t == 1 ? pitch1 : (2L * pitch1 - pitch2));
                    long predYaw = t == 0 ? 0L : (t == 1 ? yaw1 : (2L * yaw1 - yaw2));

                    long qPitch = predPitch + r0[t];
                    long qYaw = predYaw + r1[t];
                    pitch2 = pitch1; pitch1 = qPitch;
                    yaw2 = yaw1; yaw1 = qYaw;

                    double pitchDeg = qPitch * invAngleScale;
                    double yawDeg = qYaw * invAngleScale;
                    camYawByFrame[i] = yawDeg;
                    recQ = Quatd.FromPitchYawDeg(pitchDeg, yawDeg);
                }
                else
                {
                    Quatd predQ;
                    if (t == 0)
                        predQ = Quatd.Identity;
                    else if (t == 1)
                        predQ = recQ1;
                    else
                    {
                        Quatd dq = Quatd.Multiply(recQ2.Conjugate(), recQ1);
                        predQ = Quatd.Multiply(recQ1, dq).Normalize();
                    }

                    recQ = Quatd.Multiply(predQ, Quatd.ExpMap(r0[t] * radStep, r1[t] * radStep, r2[t] * radStep)).Normalize();
                    recQ2 = recQ1;
                    recQ1 = recQ;

                    double recPitch, recYaw;
                    Quatd.ToPitchYawDeg(recQ, out recPitch, out recYaw);
                    camYawByFrame[i] = recYaw;
                }

                long predFov = t == 0 ? 0L : (t == 1 ? fov1 : (2L * fov1 - fov2));
                long qFov = predFov + fovChan[t];
                fov2 = fov1; fov1 = qFov;

                float offset = 6f;
                PlayerPoseSnapshot pose = frames[i].Pose;
                if (pose != null && pose.Segments != null && pose.Segments.Length > 4)
                {
                    Vec3d headPos = ToVec3d(pose.Segments[4].Position);
                    offset = (float)Vec3d.Distance(pos, headPos);
                }

                frames[i].Camera = new RunnerCameraSnapshot
                {
                    Position = new Vector3((float)pos.X, (float)pos.Y, (float)pos.Z),
                    Rotation = new Quaternion((float)recQ.X, (float)recQ.Y, (float)recQ.Z, (float)recQ.W),
                    FieldOfView = (float)(qFov * invFovScale),
                    CameraMode = modes[t],
                    Offset = offset
                };
                t++;
            }

            return camYawByFrame;
        }

        // ====================================================================
        // Section 3: Player Input Track
        // ====================================================================

        private static void EncodeInput(BinaryWriter bw, List<ReplayFrame> frames, int totalCount, double[] camYawByFrame)
        {
            var present = new bool[totalCount];
            int presentCount = 0;

            for (int i = 0; i < totalCount; i++)
            {
                if (frames[i] != null && frames[i].Input != null)
                {
                    present[i] = true;
                    presentCount++;
                }
            }

            WritePresenceMask(bw, present, totalCount, presentCount);
            if (presentCount == 0)
                return;

            float axisScale = DefaultInpAxisScale;
            float angleScale = DefaultInpAngleScale;
            float mouseScale = DefaultInpMouseScale;

            bw.Write(axisScale);
            bw.Write(angleScale);
            bw.Write(mouseScale);

            double dAxisScale = axisScale;
            double dAngleScale = angleScale;
            double dMouseScale = mouseScale;
            long yawPeriod = (long)Math.Round(360.0 * dAngleScale);

            var walkF = new long[presentCount];
            var walkR = new long[presentCount];
            var leftE = new long[presentCount];
            var rightE = new long[presentCount];
            var pitch = new long[presentCount];
            var yawRes = new long[presentCount];
            var actions = new ulong[presentCount];
            var mouseX = new long[presentCount];
            var mouseY = new long[presentCount];

            long prevWF = 0L, prevWR = 0L, prevLE = 0L, prevRE = 0L;
            long prevPitch = 0L, prevYawRes = 0L;
            ushort prevBits = 0;

            int t = 0;
            for (int i = 0; i < totalCount; i++)
            {
                if (!present[i])
                    continue;

                PlayerInputSnapshot inp = frames[i].Input;

                long qWF = ClampRound(SanitizeDouble(inp.WalkForward) * dAxisScale);
                long qWR = ClampRound(SanitizeDouble(inp.WalkRight) * dAxisScale);
                long qLE = ClampRound(SanitizeDouble(inp.LeftExtend) * dAxisScale);
                long qRE = ClampRound(SanitizeDouble(inp.RightExtend) * dAxisScale);
                long qPitch = ClampRound(SanitizeDouble(inp.CameraPitch) * dAngleScale);

                double baseYaw = camYawByFrame != null ? camYawByFrame[i] : 0.0;
                double wrappedRes = WrapDeg180(SanitizeDouble(inp.CameraYaw) - baseYaw);
                long rawYawRes = ClampRound(wrappedRes * dAngleScale);
                long qYawRes = t == 0 ? rawYawRes : UnwrapNearest(prevYawRes, rawYawRes, yawPeriod);

                walkF[t] = qWF - prevWF; prevWF = qWF;
                walkR[t] = qWR - prevWR; prevWR = qWR;
                leftE[t] = qLE - prevLE; prevLE = qLE;
                rightE[t] = qRE - prevRE; prevRE = qRE;
                pitch[t] = qPitch - prevPitch; prevPitch = qPitch;
                yawRes[t] = qYawRes - prevYawRes; prevYawRes = qYawRes;

                ushort bits = (ushort)inp.ActionBits;
                actions[t] = (ulong)(ushort)(bits ^ prevBits);
                prevBits = bits;

                mouseX[t] = ClampRound(SanitizeDouble(inp.MouseDeltaX) * dMouseScale);
                mouseY[t] = ClampRound(SanitizeDouble(inp.MouseDeltaY) * dMouseScale);
                t++;
            }

            WriteSignedChannel(bw, walkF, presentCount);
            WriteSignedChannel(bw, walkR, presentCount);
            WriteSignedChannel(bw, leftE, presentCount);
            WriteSignedChannel(bw, rightE, presentCount);
            WriteSignedChannel(bw, pitch, presentCount);
            WriteSignedChannel(bw, yawRes, presentCount);
            WriteUnsignedChannel(bw, actions, presentCount);
            WriteSignedChannel(bw, mouseX, presentCount);
            WriteSignedChannel(bw, mouseY, presentCount);
        }

        private static void DecodeInput(BinaryReader br, List<ReplayFrame> frames, int totalCount, double[] camYawByFrame)
        {
            int presentCount;
            bool[] present = ReadPresenceMask(br, totalCount, out presentCount);
            if (presentCount == 0)
                return;

            float axisScale = br.ReadSingle();
            float angleScale = br.ReadSingle();
            float mouseScale = br.ReadSingle();

            if (!IsFinite(axisScale) || axisScale <= 0f ||
                !IsFinite(angleScale) || angleScale <= 0f ||
                !IsFinite(mouseScale) || mouseScale <= 0f)
            {
                throw new InvalidDataException("Invalid input quantization parameters.");
            }

            long[] walkF = ReadSignedChannel(br, presentCount);
            long[] walkR = ReadSignedChannel(br, presentCount);
            long[] leftE = ReadSignedChannel(br, presentCount);
            long[] rightE = ReadSignedChannel(br, presentCount);
            long[] pitch = ReadSignedChannel(br, presentCount);
            long[] yawRes = ReadSignedChannel(br, presentCount);
            ulong[] actions = ReadUnsignedChannel(br, presentCount);
            long[] mouseX = ReadSignedChannel(br, presentCount);
            long[] mouseY = ReadSignedChannel(br, presentCount);

            double invAxisScale = 1.0 / axisScale;
            double invAngleScale = 1.0 / angleScale;
            double invMouseScale = 1.0 / mouseScale;

            long prevWF = 0L, prevWR = 0L, prevLE = 0L, prevRE = 0L;
            long prevPitch = 0L, prevYawRes = 0L;
            ushort prevBits = 0;

            int t = 0;
            for (int i = 0; i < totalCount; i++)
            {
                if (!present[i])
                    continue;

                prevWF += walkF[t];
                prevWR += walkR[t];
                prevLE += leftE[t];
                prevRE += rightE[t];
                prevPitch += pitch[t];
                prevYawRes += yawRes[t];
                prevBits = (ushort)(prevBits ^ (ushort)actions[t]);

                double baseYaw = camYawByFrame != null ? camYawByFrame[i] : 0.0;
                double finalYaw = WrapDeg180(baseYaw + prevYawRes * invAngleScale);

                frames[i].Input = new PlayerInputSnapshot
                {
                    WalkForward = (float)(prevWF * invAxisScale),
                    WalkRight = (float)(prevWR * invAxisScale),
                    LeftExtend = (float)(prevLE * invAxisScale),
                    RightExtend = (float)(prevRE * invAxisScale),
                    CameraPitch = (float)(prevPitch * invAngleScale),
                    CameraYaw = (float)finalYaw,
                    ActionBits = (ReplayActionBits)prevBits,
                    MouseDeltaX = (float)(mouseX[t] * invMouseScale),
                    MouseDeltaY = (float)(mouseY[t] * invMouseScale)
                };
                t++;
            }
        }

        // ====================================================================
        // Section 4: Scene & Dynamic NetScope State Tracks (Lossless Columnar)
        // ====================================================================

        private sealed class ValidStateTrack
        {
            public ScopeKind Kind;
            public uint OriginalNetId;
            public List<ScopeStateRun> Runs;
        }

        private static void EncodeScopeStateTracks(BinaryWriter bw, List<ScopeStateTrack> rawTracks)
        {
            var tracks = new List<ValidStateTrack>();
            if (rawTracks != null)
            {
                for (int i = 0; i < rawTracks.Count; i++)
                {
                    ScopeStateTrack tr = rawTracks[i];
                    if (tr == null || tr.Kind == ScopeKind.Player || tr.Runs == null || tr.Runs.Count == 0)
                        continue;

                    var validRuns = new List<ScopeStateRun>(tr.Runs.Count);
                    for (int r = 0; r < tr.Runs.Count; r++)
                    {
                        ScopeStateRun run = tr.Runs[r];
                        if (run != null && run.StateBitLength > 0 && run.StateBytes != null && run.StateBytes.Length > 0)
                            validRuns.Add(run);
                    }

                    if (validRuns.Count > 0)
                    {
                        tracks.Add(new ValidStateTrack
                        {
                            Kind = tr.Kind,
                            OriginalNetId = tr.OriginalNetId,
                            Runs = validRuns
                        });
                    }
                }
            }

            tracks.Sort((a, b) =>
            {
                int cmp = ((byte)a.Kind).CompareTo((byte)b.Kind);
                return cmp != 0 ? cmp : a.OriginalNetId.CompareTo(b.OriginalNetId);
            });

            if (tracks.Count > ushort.MaxValue)
                throw new InvalidDataException("Too many scope state tracks: " + tracks.Count);

            bw.Write((ushort)tracks.Count);
            byte[] colBuf = null;

            for (int ti = 0; ti < tracks.Count; ti++)
            {
                ValidStateTrack tr = tracks[ti];
                List<ScopeStateRun> runs = tr.Runs;
                int runCount = runs.Count;

                bw.Write((byte)tr.Kind);
                bw.Write(tr.OriginalNetId);
                bw.Write(runCount);

                int fixedBitLen = runs[0].StateBitLength;
                int fixedStride = runs[0].StateBytes.Length;
                bool isFixedSize = fixedBitLen > 0 && fixedStride > 0;
                if (isFixedSize)
                {
                    for (int r = 1; r < runCount; r++)
                    {
                        if (runs[r].StateBitLength != fixedBitLen || runs[r].StateBytes.Length != fixedStride)
                        {
                            isFixedSize = false;
                            break;
                        }
                    }
                }

                bw.Write(isFixedSize ? (byte)1 : (byte)0);

                // Frame deltas (relative to previous run's end frame)
                for (int r = 0; r < runCount; r++)
                {
                    ScopeStateRun run = runs[r];
                    long prevEnd = r == 0 ? 0L : ((long)runs[r - 1].StartFrame + runs[r - 1].HoldFrames);
                    long delta = (long)run.StartFrame - prevEnd;
                    if (delta < 0L)
                        throw new InvalidDataException("Non-monotonic scope state run frame index.");
                    WriteUVarInt64(bw, (ulong)delta);
                }

                // Hold frames
                for (int r = 0; r < runCount; r++)
                {
                    int hold = runs[r].HoldFrames;
                    if (hold < 0)
                        throw new InvalidDataException("Negative scope state run hold frames.");
                    WriteUVarInt64(bw, (ulong)hold);
                }

                if (isFixedSize)
                {
                    bw.Write(fixedBitLen);
                    bw.Write(fixedStride);

                    if (colBuf == null || colBuf.Length < runCount)
                        colBuf = new byte[runCount];

                    // Column-major transpose + consecutive byte subtraction
                    for (int col = 0; col < fixedStride; col++)
                    {
                        byte prev = 0;
                        for (int r = 0; r < runCount; r++)
                        {
                            byte cur = runs[r].StateBytes[col];
                            colBuf[r] = unchecked((byte)(cur - prev));
                            prev = cur;
                        }
                        bw.Write(colBuf, 0, runCount);
                    }
                }
                else
                {
                    for (int r = 0; r < runCount; r++)
                    {
                        ScopeStateRun run = runs[r];
                        bw.Write(run.StateBitLength);
                        bw.Write(run.StateBytes.Length);
                        bw.Write(run.StateBytes, 0, run.StateBytes.Length);
                    }
                }
            }
        }

        private static List<ScopeStateTrack> DecodeScopeStateTracks(BinaryReader br)
        {
            ushort trackCount = br.ReadUInt16();
            var tracks = new List<ScopeStateTrack>(trackCount);
            byte[] colBuf = null;

            for (int ti = 0; ti < trackCount; ti++)
            {
                var kind = (ScopeKind)br.ReadByte();
                uint netId = br.ReadUInt32();
                int runCount = br.ReadInt32();
                if (runCount < 0 || runCount > MaxFramesPerSegment)
                    throw new InvalidDataException("Invalid scope state run count: " + runCount);

                byte isFixedByte = br.ReadByte();
                bool isFixedSize = isFixedByte != 0;

                var frameDeltas = new ulong[runCount];
                for (int r = 0; r < runCount; r++)
                    frameDeltas[r] = ReadUVarInt64(br);

                var startFrames = new int[runCount];
                var holdFrames = new int[runCount];
                long prevEnd = 0L;
                for (int r = 0; r < runCount; r++)
                {
                    ulong delta = frameDeltas[r];
                    ulong hold = ReadUVarInt64(br);
                    if (delta > MaxFramesPerSegment || hold > MaxFramesPerSegment)
                        throw new InvalidDataException("Invalid scope state run timing values.");

                    long start = prevEnd + (long)delta;
                    if (start < 0L || start > int.MaxValue)
                        throw new InvalidDataException("Scope state run frame index overflow.");

                    startFrames[r] = (int)start;
                    holdFrames[r] = (int)hold;
                    prevEnd = start + (long)hold;
                }

                var runs = new List<ScopeStateRun>(runCount);
                if (isFixedSize)
                {
                    int fixedBitLen = br.ReadInt32();
                    int stride = br.ReadInt32();
                    if (fixedBitLen <= 0 || stride <= 0 || stride > MaxStreamBytes)
                        throw new InvalidDataException("Invalid fixed scope state dimensions.");

                    for (int r = 0; r < runCount; r++)
                    {
                        runs.Add(new ScopeStateRun
                        {
                            StartFrame = startFrames[r],
                            HoldFrames = holdFrames[r],
                            StateBitLength = fixedBitLen,
                            StateBytes = new byte[stride]
                        });
                    }

                    if (colBuf == null || colBuf.Length < runCount)
                        colBuf = new byte[runCount];

                    for (int col = 0; col < stride; col++)
                    {
                        int read = ReadExact(br, colBuf, runCount);
                        if (read != runCount)
                            throw new EndOfStreamException("Unexpected end of stream reading scope state column.");

                        byte prev = 0;
                        for (int r = 0; r < runCount; r++)
                        {
                            byte cur = unchecked((byte)(prev + colBuf[r]));
                            runs[r].StateBytes[col] = cur;
                            prev = cur;
                        }
                    }
                }
                else
                {
                    for (int r = 0; r < runCount; r++)
                    {
                        int bitLen = br.ReadInt32();
                        int byteLen = br.ReadInt32();
                        if (byteLen < 0 || byteLen > MaxStreamBytes)
                            throw new InvalidDataException("Invalid scope state byte length: " + byteLen);
                        byte[] bytes = br.ReadBytes(byteLen);
                        if (bytes.Length != byteLen)
                            throw new EndOfStreamException("Unexpected end of stream reading scope state bytes.");
                        runs.Add(new ScopeStateRun
                        {
                            StartFrame = startFrames[r],
                            HoldFrames = holdFrames[r],
                            StateBitLength = bitLen,
                            StateBytes = bytes
                        });
                    }
                }

                tracks.Add(new ScopeStateTrack
                {
                    Kind = kind,
                    OriginalNetId = netId,
                    Runs = runs
                });
            }

            return tracks;
        }

        // ====================================================================
        // Section 5: NetScope Event Tracks (All ScopeKinds)
        // ====================================================================

        private sealed class ValidEventTrack
        {
            public ScopeKind Kind;
            public uint OriginalNetId;
            public List<ScopeEventRecord> Events;
        }

        private static void EncodeEventTracks(BinaryWriter bw, List<ScopeEventTrack> rawTracks)
        {
            var tracks = new List<ValidEventTrack>();
            if (rawTracks != null)
            {
                for (int i = 0; i < rawTracks.Count; i++)
                {
                    ScopeEventTrack tr = rawTracks[i];
                    if (tr == null || tr.Events == null || tr.Events.Count == 0)
                        continue;

                    var validEvents = new List<ScopeEventRecord>(tr.Events.Count);
                    for (int e = 0; e < tr.Events.Count; e++)
                    {
                        ScopeEventRecord ev = tr.Events[e];
                        if (ev != null && ev.EventBitLength > 0 && ev.EventBytes != null && ev.EventBytes.Length > 0)
                            validEvents.Add(ev);
                    }

                    if (validEvents.Count > 0)
                    {
                        tracks.Add(new ValidEventTrack
                        {
                            Kind = tr.Kind,
                            OriginalNetId = tr.OriginalNetId,
                            Events = validEvents
                        });
                    }
                }
            }

            tracks.Sort((a, b) =>
            {
                int cmp = ((byte)a.Kind).CompareTo((byte)b.Kind);
                return cmp != 0 ? cmp : a.OriginalNetId.CompareTo(b.OriginalNetId);
            });

            if (tracks.Count > ushort.MaxValue)
                throw new InvalidDataException("Too many scope event tracks: " + tracks.Count);

            bw.Write((ushort)tracks.Count);

            for (int ti = 0; ti < tracks.Count; ti++)
            {
                ValidEventTrack tr = tracks[ti];
                List<ScopeEventRecord> events = tr.Events;
                int eventCount = events.Count;

                bw.Write((byte)tr.Kind);
                bw.Write(tr.OriginalNetId);
                bw.Write(eventCount);

                long prevFrame = 0L;
                for (int e = 0; e < eventCount; e++)
                {
                    long delta = (long)events[e].FrameIndex - prevFrame;
                    if (delta < 0L)
                        throw new InvalidDataException("Non-monotonic scope event frame index.");
                    WriteUVarInt64(bw, (ulong)delta);
                    prevFrame = events[e].FrameIndex;
                }

                for (int e = 0; e < eventCount; e++)
                    WriteUVarInt64(bw, (ulong)events[e].EventBitLength);

                for (int e = 0; e < eventCount; e++)
                    WriteUVarInt64(bw, (ulong)events[e].EventBytes.Length);

                for (int e = 0; e < eventCount; e++)
                {
                    byte[] bytes = events[e].EventBytes;
                    bw.Write(bytes, 0, bytes.Length);
                }
            }
        }

        private static List<ScopeEventTrack> DecodeEventTracks(BinaryReader br)
        {
            ushort trackCount = br.ReadUInt16();
            var tracks = new List<ScopeEventTrack>(trackCount);

            for (int ti = 0; ti < trackCount; ti++)
            {
                var kind = (ScopeKind)br.ReadByte();
                uint netId = br.ReadUInt32();
                int eventCount = br.ReadInt32();
                if (eventCount < 0 || eventCount > MaxFramesPerSegment)
                    throw new InvalidDataException("Invalid scope event count: " + eventCount);

                var frameIndices = new int[eventCount];
                long prevFrame = 0L;
                for (int e = 0; e < eventCount; e++)
                {
                    ulong delta = ReadUVarInt64(br);
                    long frameIdx = prevFrame + (long)delta;
                    if (frameIdx < 0L || frameIdx > int.MaxValue)
                        throw new InvalidDataException("Invalid scope event frame index.");
                    frameIndices[e] = (int)frameIdx;
                    prevFrame = frameIdx;
                }

                var bitLengths = new int[eventCount];
                for (int e = 0; e < eventCount; e++)
                {
                    ulong bits = ReadUVarInt64(br);
                    if (bits > int.MaxValue)
                        throw new InvalidDataException("Invalid scope event bit length.");
                    bitLengths[e] = (int)bits;
                }

                var byteLengths = new int[eventCount];
                for (int e = 0; e < eventCount; e++)
                {
                    ulong len = ReadUVarInt64(br);
                    if (len > MaxStreamBytes)
                        throw new InvalidDataException("Invalid scope event byte length: " + len);
                    byteLengths[e] = (int)len;
                }

                var events = new List<ScopeEventRecord>(eventCount);
                for (int e = 0; e < eventCount; e++)
                {
                    int len = byteLengths[e];
                    byte[] bytes = br.ReadBytes(len);
                    if (bytes.Length != len)
                        throw new EndOfStreamException("Unexpected end of stream reading scope event bytes.");
                    events.Add(new ScopeEventRecord
                    {
                        FrameIndex = frameIndices[e],
                        EventBitLength = bitLengths[e],
                        EventBytes = bytes
                    });
                }

                tracks.Add(new ScopeEventTrack
                {
                    Kind = kind,
                    OriginalNetId = netId,
                    Events = events
                });
            }

            return tracks;
        }

        // ====================================================================
        // Presence mask & VarInt helpers
        // ====================================================================

        private static void WritePresenceMask(BinaryWriter bw, bool[] present, int totalCount, int presentCount)
        {
            if (presentCount == 0)
            {
                bw.Write((byte)0);
                return;
            }
            if (presentCount == totalCount)
            {
                bw.Write((byte)1);
                return;
            }

            bw.Write((byte)2);
            int maskLen = (totalCount + 7) >> 3;
            var mask = new byte[maskLen];
            for (int i = 0; i < totalCount; i++)
            {
                if (present[i])
                    mask[i >> 3] |= (byte)(1 << (i & 7));
            }
            bw.Write(mask, 0, maskLen);
        }

        private static bool[] ReadPresenceMask(BinaryReader br, int totalCount, out int presentCount)
        {
            byte mode = br.ReadByte();
            var present = new bool[totalCount];
            if (mode == 0)
            {
                presentCount = 0;
                return present;
            }
            if (mode == 1)
            {
                for (int i = 0; i < totalCount; i++)
                    present[i] = true;
                presentCount = totalCount;
                return present;
            }
            if (mode == 2)
            {
                int maskLen = (totalCount + 7) >> 3;
                byte[] mask = br.ReadBytes(maskLen);
                if (mask.Length != maskLen)
                    throw new EndOfStreamException("Unexpected end of stream reading presence mask.");

                int count = 0;
                for (int i = 0; i < totalCount; i++)
                {
                    if ((mask[i >> 3] & (1 << (i & 7))) != 0)
                    {
                        present[i] = true;
                        count++;
                    }
                }
                presentCount = count;
                return present;
            }

            throw new InvalidDataException("Invalid presence mask mode: " + mode);
        }

        private static long[][] AllocChannels(int channelCount, int length)
        {
            var chans = new long[channelCount][];
            for (int c = 0; c < channelCount; c++)
                chans[c] = new long[length];
            return chans;
        }

        private static long[][] ReadChannels(BinaryReader br, int channelCount, int length)
        {
            var chans = new long[channelCount][];
            for (int c = 0; c < channelCount; c++)
                chans[c] = ReadSignedChannel(br, length);
            return chans;
        }

        private static void WriteSignedChannel(BinaryWriter bw, long[] values, int count)
        {
            for (int i = 0; i < count; i++)
                WriteUVarInt64(bw, ZigZagEncode(values[i]));
        }

        private static long[] ReadSignedChannel(BinaryReader br, int count)
        {
            var values = new long[count];
            for (int i = 0; i < count; i++)
                values[i] = ZigZagDecode(ReadUVarInt64(br));
            return values;
        }

        private static void WriteUnsignedChannel(BinaryWriter bw, ulong[] values, int count)
        {
            for (int i = 0; i < count; i++)
                WriteUVarInt64(bw, values[i]);
        }

        private static ulong[] ReadUnsignedChannel(BinaryReader br, int count)
        {
            var values = new ulong[count];
            for (int i = 0; i < count; i++)
                values[i] = ReadUVarInt64(br);
            return values;
        }

        private static ulong ZigZagEncode(long v)
        {
            return unchecked((ulong)((v << 1) ^ (v >> 63)));
        }

        private static long ZigZagDecode(ulong u)
        {
            return unchecked((long)(u >> 1) ^ -(long)(u & 1UL));
        }

        private static void WriteUVarInt64(BinaryWriter bw, ulong value)
        {
            while (value >= 0x80UL)
            {
                bw.Write((byte)((value & 0x7FUL) | 0x80UL));
                value >>= 7;
            }
            bw.Write((byte)value);
        }

        private static ulong ReadUVarInt64(BinaryReader br)
        {
            ulong result = 0UL;
            int shift = 0;
            for (int i = 0; i < 10; i++)
            {
                byte b = br.ReadByte();
                if (i == 9 && (b & 0xFE) != 0)
                    throw new InvalidDataException("VarInt64 overflow.");
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                    return result;
                shift += 7;
            }
            throw new InvalidDataException("Malformed VarInt64 (exceeded 10 bytes).");
        }

        private static int ReadExact(BinaryReader br, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = br.Read(buffer, total, count - total);
                if (read <= 0)
                    break;
                total += read;
            }
            return total;
        }

        // ====================================================================
        // Pure C# double math helpers (no Unity InternalCall dependencies)
        // ====================================================================

        private static bool IsValidPose(PlayerPoseSnapshot pose)
        {
            return pose != null && pose.Segments != null && pose.Segments.Length == SegmentCount;
        }

        private static bool IsFinite(float v)
        {
            return !float.IsNaN(v) && !float.IsInfinity(v);
        }

        private static double SanitizeDouble(double v)
        {
            return (double.IsNaN(v) || double.IsInfinity(v)) ? 0.0 : v;
        }

        private static long ClampRound(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
                return 0L;
            if (v > MaxQuantCoord)
                v = MaxQuantCoord;
            else if (v < -MaxQuantCoord)
                v = -MaxQuantCoord;
            return (long)Math.Round(v);
        }

        private static double WrapDeg180(double deg)
        {
            if (double.IsNaN(deg) || double.IsInfinity(deg))
                return 0.0;
            double r = deg % 360.0;
            if (r >= 180.0)
                r -= 360.0;
            else if (r < -180.0)
                r += 360.0;
            return r;
        }

        private static long UnwrapNearest(long prev, long rawMod, long period)
        {
            if (period <= 0L)
                return rawMod;
            long d = (rawMod - prev) % period;
            long half = period >> 1;
            if (d >= half)
                d -= period;
            else if (d < -half)
                d += period;
            return prev + d;
        }

        private static Vec3d ToVec3d(Vector3 v)
        {
            return new Vec3d(v.x, v.y, v.z);
        }

        private static Quatd ToQuatd(Quaternion q)
        {
            return new Quatd(q.x, q.y, q.z, q.w);
        }

        private struct Vec3d
        {
            public readonly double X;
            public readonly double Y;
            public readonly double Z;

            public Vec3d(double x, double y, double z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public static Vec3d operator +(Vec3d a, Vec3d b)
            {
                return new Vec3d(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            }

            public static Vec3d operator -(Vec3d a, Vec3d b)
            {
                return new Vec3d(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            }

            public Vec3d Sanitize()
            {
                return new Vec3d(SanitizeDouble(X), SanitizeDouble(Y), SanitizeDouble(Z));
            }

            public static double Distance(Vec3d a, Vec3d b)
            {
                double dx = a.X - b.X;
                double dy = a.Y - b.Y;
                double dz = a.Z - b.Z;
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
        }

        private struct Quatd
        {
            public static readonly Quatd Identity = new Quatd(0.0, 0.0, 0.0, 1.0);

            public readonly double X;
            public readonly double Y;
            public readonly double Z;
            public readonly double W;

            public Quatd(double x, double y, double z, double w)
            {
                X = x;
                Y = y;
                Z = z;
                W = w;
            }

            public Quatd Sanitize()
            {
                if (double.IsNaN(X) || double.IsInfinity(X) ||
                    double.IsNaN(Y) || double.IsInfinity(Y) ||
                    double.IsNaN(Z) || double.IsInfinity(Z) ||
                    double.IsNaN(W) || double.IsInfinity(W))
                {
                    return Identity;
                }
                return Normalize();
            }

            public Quatd Normalize()
            {
                double normSq = X * X + Y * Y + Z * Z + W * W;
                if (normSq < 1e-24 || double.IsNaN(normSq) || double.IsInfinity(normSq))
                    return Identity;
                double inv = 1.0 / Math.Sqrt(normSq);
                return new Quatd(X * inv, Y * inv, Z * inv, W * inv);
            }

            public Quatd Conjugate()
            {
                return new Quatd(-X, -Y, -Z, W);
            }

            public static Quatd Multiply(Quatd a, Quatd b)
            {
                return new Quatd(
                    a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
                    a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
                    a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
                    a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
            }

            public static Vec3d RotateVector(Quatd q, Vec3d v)
            {
                // q * (v, 0) * conj(q) using t = 2 * cross(q.xyz, v)
                double tx = 2.0 * (q.Y * v.Z - q.Z * v.Y);
                double ty = 2.0 * (q.Z * v.X - q.X * v.Z);
                double tz = 2.0 * (q.X * v.Y - q.Y * v.X);

                return new Vec3d(
                    v.X + q.W * tx + (q.Y * tz - q.Z * ty),
                    v.Y + q.W * ty + (q.Z * tx - q.X * tz),
                    v.Z + q.W * tz + (q.X * ty - q.Y * tx));
            }

            public static Vec3d LogMap(Quatd q)
            {
                double x = q.X, y = q.Y, z = q.Z, w = q.W;
                if (w < 0.0)
                {
                    x = -x; y = -y; z = -z; w = -w;
                }
                double vLen = Math.Sqrt(x * x + y * y + z * z);
                if (vLen < 1e-12)
                    return new Vec3d(2.0 * x, 2.0 * y, 2.0 * z);
                double angle = 2.0 * Math.Atan2(vLen, w);
                double scale = angle / vLen;
                return new Vec3d(x * scale, y * scale, z * scale);
            }

            public static Quatd ExpMap(double rx, double ry, double rz)
            {
                double theta = Math.Sqrt(rx * rx + ry * ry + rz * rz);
                if (theta < 1e-12)
                    return new Quatd(0.5 * rx, 0.5 * ry, 0.5 * rz, 1.0).Normalize();
                double half = 0.5 * theta;
                double s = Math.Sin(half) / theta;
                return new Quatd(rx * s, ry * s, rz * s, Math.Cos(half)).Normalize();
            }

            public static double AngleDeg(Quatd a, Quatd b)
            {
                double dot = Math.Abs(a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W);
                if (dot > 1.0) dot = 1.0;
                return 2.0 * Math.Acos(dot) * RadToDeg;
            }

            public static void ToPitchYawDeg(Quatd q, out double pitchDeg, out double yawDeg)
            {
                Vec3d fwd = RotateVector(q, new Vec3d(0.0, 0.0, 1.0));
                double sinPitch = -fwd.Y;
                if (sinPitch > 1.0) sinPitch = 1.0;
                else if (sinPitch < -1.0) sinPitch = -1.0;
                pitchDeg = Math.Asin(sinPitch) * RadToDeg;
                yawDeg = Math.Atan2(fwd.X, fwd.Z) * RadToDeg;
            }

            public static Quatd FromPitchYawDeg(double pitchDeg, double yawDeg)
            {
                double hp = pitchDeg * DegToRad * 0.5;
                double hy = yawDeg * DegToRad * 0.5;
                double cp = Math.Cos(hp);
                double sp = Math.Sin(hp);
                double cy = Math.Cos(hy);
                double sy = Math.Sin(hy);
                // qY(yaw) * qX(pitch) matching Unity Quaternion.Euler(pitch, yaw, 0)
                return new Quatd(
                    cy * sp,
                    sy * cp,
                    -sy * sp,
                    cy * cp).Normalize();
            }
        }
    }
}
