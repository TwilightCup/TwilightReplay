using System.Reflection;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Captures and applies the deterministic 17-segment HFF ragdoll pose track (R1.5, R4.3)
    /// and the 2-bit <c>HumanHead.underwaterState</c> field.
    /// </summary>
    public static class RagdollPoseUtil
    {
        // Indices of the four segments NOT registered as NetBody in NetPlayer.SetupBodies().
        private static readonly int[] NonNetworkedSegmentIndices = { 7, 10, 13, 16 };

        private static readonly FieldInfo UnderwaterStateField =
            typeof(HumanHead).GetField("underwaterState", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo ApplyUnderwaterStateMethod =
            typeof(HumanHead).GetMethod("ApplyUnderwaterState", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(uint) }, null);

        private static Human _cachedHuman;
        private static HumanHead _cachedHead;
        private static readonly object[] ApplyUnderwaterArgs = new object[1];

        /// <summary>
        /// Captures world-space position and rotation of all 17 ragdoll segments.
        /// Returns null if the human or ragdoll is unavailable.
        /// </summary>
        public static PlayerPoseSnapshot CapturePose(Human human)
        {
            if (human == null || human.ragdoll == null)
                return null;

            Ragdoll r = human.ragdoll;
            var snapshot = new PlayerPoseSnapshot();
            for (int i = 0; i < PlayerPoseSnapshot.RagdollSegmentCount; i++)
            {
                HumanSegment seg = GetSegment(r, i);
                if (seg != null && seg.transform != null)
                {
                    snapshot.Segments[i] = new SegmentPose(seg.transform.position, seg.transform.rotation);
                }
                else
                {
                    snapshot.Segments[i] = new SegmentPose(Vector3.zero, Quaternion.identity);
                }
            }
            return snapshot;
        }

        /// <summary>
        /// Applies interpolated ragdoll poses to <paramref name="human"/>.
        /// When <paramref name="fullOverride"/> is false, applies only the 4 non-NetBody
        /// segments (hands and feet) so they never lag or droop during NetScope playback.
        /// When <paramref name="fullOverride"/> is true, applies all 17 segments.
        /// </summary>
        public static void ApplyPose(
            Human human,
            PlayerPoseSnapshot pose0,
            PlayerPoseSnapshot pose1,
            float mix,
            bool fullOverride)
        {
            if (human == null || human.ragdoll == null)
                return;

            PlayerPoseSnapshot src0 = pose0 ?? pose1;
            PlayerPoseSnapshot src1 = pose1 ?? pose0;
            if (src0 == null || src0.Segments == null || src0.Segments.Length < PlayerPoseSnapshot.RagdollSegmentCount)
                return;
            if (src1 == null || src1.Segments == null || src1.Segments.Length < PlayerPoseSnapshot.RagdollSegmentCount)
                src1 = src0;

            float t = Mathf.Clamp01(mix);
            Ragdoll r = human.ragdoll;

            if (fullOverride)
            {
                for (int i = 0; i < PlayerPoseSnapshot.RagdollSegmentCount; i++)
                {
                    ApplySegment(GetSegment(r, i), src0.Segments[i], src1.Segments[i], t);
                }
            }
            else
            {
                for (int k = 0; k < NonNetworkedSegmentIndices.Length; k++)
                {
                    int idx = NonNetworkedSegmentIndices[k];
                    ApplySegment(GetSegment(r, idx), src0.Segments[idx], src1.Segments[idx], t);
                }
            }
        }

        /// <summary>
        /// Returns the preferred world-space target point for orbit camera follow.
        /// </summary>
        public static Vector3 GetFollowTargetPosition(Human human)
        {
            if (human == null)
                return Vector3.zero;

            if (human.ragdoll != null)
            {
                if (human.ragdoll.partHead != null && human.ragdoll.partHead.transform != null)
                    return human.ragdoll.partHead.transform.position;
                if (human.ragdoll.partHips != null && human.ragdoll.partHips.transform != null)
                    return human.ragdoll.partHips.transform.position;
            }

            return human.transform.position;
        }

        /// <summary>
        /// Captures the 2-bit <c>HumanHead.underwaterState</c> (0 = above, 1 = underwater, 2 = drowned).
        /// </summary>
        public static byte CaptureUnderwaterState(Human human)
        {
            HumanHead head = ResolveHumanHead(human);
            if (head == null || UnderwaterStateField == null)
                return 0;

            try
            {
                uint val = (uint)UnderwaterStateField.GetValue(head);
                return val > 2u ? (byte)2 : (byte)val;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Applies the 2-bit <c>HumanHead.underwaterState</c> via <c>HumanHead.ApplyUnderwaterState(uint)</c>.
        /// </summary>
        public static void ApplyUnderwaterState(Human human, byte state)
        {
            HumanHead head = ResolveHumanHead(human);
            if (head == null || ApplyUnderwaterStateMethod == null)
                return;

            try
            {
                uint clamped = state > 2 ? 2u : (uint)state;
                ApplyUnderwaterArgs[0] = clamped;
                ApplyUnderwaterStateMethod.Invoke(head, ApplyUnderwaterArgs);
            }
            catch
            {
                // Best-effort audio/state sync.
            }
        }

        private static HumanHead ResolveHumanHead(Human human)
        {
            if (human == null || human.ragdoll == null || human.ragdoll.partHead == null ||
                human.ragdoll.partHead.transform == null)
            {
                return null;
            }

            if (ReferenceEquals(human, _cachedHuman) && _cachedHead != null)
                return _cachedHead;

            HumanHead head = human.ragdoll.partHead.transform.GetComponent<HumanHead>();
            _cachedHuman = human;
            _cachedHead = head;
            return head;
        }

        private static void ApplySegment(HumanSegment seg, SegmentPose a, SegmentPose b, float t)
        {
            if (seg == null || seg.transform == null)
                return;

            if (t <= 0f)
            {
                seg.transform.position = a.Position;
                seg.transform.rotation = a.Rotation;
            }
            else if (t >= 1f)
            {
                seg.transform.position = b.Position;
                seg.transform.rotation = b.Rotation;
            }
            else
            {
                seg.transform.position = Vector3.Lerp(a.Position, b.Position, t);
                seg.transform.rotation = Quaternion.Slerp(a.Rotation, b.Rotation, t);
            }

            if (seg.rigidbody != null && !seg.rigidbody.isKinematic)
            {
                seg.rigidbody.velocity = Vector3.zero;
                seg.rigidbody.angularVelocity = Vector3.zero;
            }
        }

        /// <summary>
        /// Maps deterministic index 0..16 to HFF's 17 ragdoll segments.
        /// </summary>
        public static HumanSegment GetSegment(Ragdoll r, int index)
        {
            if (r == null)
                return null;

            switch (index)
            {
                case 0: return r.partBall;
                case 1: return r.partHips;
                case 2: return r.partWaist;
                case 3: return r.partChest;
                case 4: return r.partHead;
                case 5: return r.partLeftArm;
                case 6: return r.partLeftForearm;
                case 7: return r.partLeftHand;
                case 8: return r.partRightArm;
                case 9: return r.partRightForearm;
                case 10: return r.partRightHand;
                case 11: return r.partLeftThigh;
                case 12: return r.partLeftLeg;
                case 13: return r.partLeftFoot;
                case 14: return r.partRightThigh;
                case 15: return r.partRightLeg;
                case 16: return r.partRightFoot;
                default: return null;
            }
        }
    }
}
