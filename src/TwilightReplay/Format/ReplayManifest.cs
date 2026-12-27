using System;
using System.Collections.Generic;

namespace TwilightReplay
{
    /// <summary>
    /// Top-level uncompressed JSON manifest stored at the start of every .twr file (R4.2, Appendix A).
    /// All numeric fields use Unity 2017 JsonUtility-safe types (no ulong/uint fields).
    /// </summary>
    [Serializable]
    public sealed class ReplayManifest
    {
        public int formatVersion = TwrFormat.FormatVersion;
        public string pluginVersion = PluginInfo.PLUGIN_VERSION;
        public string hsrTimerVersion = "";
        public string replayId = "";
        public string createdUtc = "";
        public string playerName = "Player";
        public string categoryKey = "Any";
        public string[] enabledTags = new string[0];
        public bool isValid = true;
        public string[] invalidReasons = new string[0];
        public bool isMansionRun;
        public int maxMansionEndLevel = -1;
        public long totalPlayableTicks;
        public long totalDurationMs;
        public float fixedDeltaTime = 1f / 60f;
        public List<SegmentManifest> segments = new List<SegmentManifest>();

        /// <summary>
        /// Ensures reference-type fields are non-null after JSON deserialization.
        /// </summary>
        public void Normalize()
        {
            if (pluginVersion == null) pluginVersion = "";
            if (hsrTimerVersion == null) hsrTimerVersion = "";
            if (replayId == null) replayId = "";
            if (createdUtc == null) createdUtc = "";
            if (string.IsNullOrEmpty(playerName)) playerName = "Player";
            if (string.IsNullOrEmpty(categoryKey)) categoryKey = "Any";
            if (enabledTags == null) enabledTags = new string[0];
            if (invalidReasons == null) invalidReasons = new string[0];
            if (fixedDeltaTime <= 0f || float.IsNaN(fixedDeltaTime) || float.IsInfinity(fixedDeltaTime))
                fixedDeltaTime = 1f / 60f;
            if (segments == null) segments = new List<SegmentManifest>();

            for (int i = 0; i < segments.Count; i++)
            {
                if (segments[i] == null)
                    segments[i] = new SegmentManifest();
                else
                    segments[i].Normalize();
            }
        }
    }

    /// <summary>
    /// Recorded wake-up measurement interval within a segment for HSRTimer HUD playback sync (R6.8).
    /// </summary>
    [Serializable]
    public sealed class WakeUpRecord
    {
        public int startFrame;
        public int wakeFrame = -1;
        public long wakeTicks;
        public long wakePauseMs;

        public WakeUpRecord Clone()
        {
            return new WakeUpRecord
            {
                startFrame = startFrame,
                wakeFrame = wakeFrame,
                wakeTicks = wakeTicks,
                wakePauseMs = wakePauseMs
            };
        }
    }

    /// <summary>
    /// Per-segment metadata and payload byte locator inside a .twr manifest (R4.2, Appendix A).
    /// </summary>
    [Serializable]
    public sealed class SegmentManifest
    {
        public string levelKey = "";
        public string machineLevelId = "";
        public int levelType;
        public int levelNumber;
        public string workshopId = "0";
        public string levelFolder = "";
        public string displayName = "";
        public long levelNetHash;
        public long segmentDurationTicks;
        public long segmentDurationMs;
        public long cumulativeDurationMs;
        public bool isValid = true;
        public string[] invalidReasons = new string[0];
        public int playableFrameCount;
        public int transitionFrameCount;
        public long payloadOffset;
        public int payloadCompressedLength;
        public List<WakeUpRecord> wakeUps = new List<WakeUpRecord>();

        public void Normalize()
        {
            if (levelKey == null) levelKey = "";
            if (machineLevelId == null) machineLevelId = "";
            if (string.IsNullOrEmpty(workshopId)) workshopId = "0";
            if (levelFolder == null) levelFolder = "";
            if (displayName == null) displayName = "";
            if (invalidReasons == null) invalidReasons = new string[0];
            if (playableFrameCount < 0) playableFrameCount = 0;
            if (transitionFrameCount < 0) transitionFrameCount = 0;
            if (wakeUps == null) wakeUps = new List<WakeUpRecord>();
        }

        /// <summary>
        /// Parses <see cref="workshopId"/> safely to <see cref="ulong"/>.
        /// </summary>
        public ulong GetWorkshopId()
        {
            ulong value;
            if (!string.IsNullOrEmpty(workshopId) && ulong.TryParse(workshopId, out value))
                return value;
            return 0UL;
        }

        /// <summary>
        /// Returns <see cref="levelNetHash"/> as an unsigned 32-bit level hash.
        /// </summary>
        public uint GetLevelNetHash()
        {
            return unchecked((uint)levelNetHash);
        }

        /// <summary>
        /// Creates a shallow field copy with cloned <see cref="invalidReasons"/>.
        /// </summary>
        public SegmentManifest Clone()
        {
            var copy = new SegmentManifest
            {
                levelKey = levelKey,
                machineLevelId = machineLevelId,
                levelType = levelType,
                levelNumber = levelNumber,
                workshopId = workshopId,
                levelFolder = levelFolder,
                displayName = displayName,
                levelNetHash = levelNetHash,
                segmentDurationTicks = segmentDurationTicks,
                segmentDurationMs = segmentDurationMs,
                cumulativeDurationMs = cumulativeDurationMs,
                isValid = isValid,
                invalidReasons = CloneStrings(invalidReasons),
                playableFrameCount = playableFrameCount,
                transitionFrameCount = transitionFrameCount,
                payloadOffset = payloadOffset,
                payloadCompressedLength = payloadCompressedLength,
                wakeUps = CloneWakeUps(wakeUps)
            };
            copy.Normalize();
            return copy;
        }

        internal static List<WakeUpRecord> CloneWakeUps(List<WakeUpRecord> source)
        {
            var copy = new List<WakeUpRecord>();
            if (source == null)
                return copy;
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i] != null)
                    copy.Add(source[i].Clone());
            }
            return copy;
        }

        internal static string[] CloneStrings(string[] source)
        {
            if (source == null || source.Length == 0)
                return new string[0];
            var copy = new string[source.Length];
            Array.Copy(source, copy, source.Length);
            return copy;
        }
    }
}
