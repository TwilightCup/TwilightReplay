using System;
using System.Collections.Generic;
using System.IO;

namespace TwilightReplay
{
    /// <summary>
    /// Extracts a single level segment from a multi-level .twr replay into a standalone
    /// single-level .twr file, stripping transition frames (R5.3).
    /// </summary>
    public static class ReplayExporter
    {
        public static bool ExportSingleLevel(
            string sourcePath,
            ReplayManifest sourceManifest,
            int segmentIndex,
            string outputDirectory,
            out string exportedPath,
            out string error)
        {
            ReplayManifest exportedManifest;
            return ExportSingleLevel(
                sourcePath,
                sourceManifest,
                segmentIndex,
                outputDirectory,
                out exportedPath,
                out exportedManifest,
                out error);
        }

        public static bool ExportSingleLevel(
            string sourcePath,
            ReplayManifest sourceManifest,
            int segmentIndex,
            string outputDirectory,
            out string exportedPath,
            out ReplayManifest exportedManifest,
            out string error)
        {
            exportedPath = null;
            exportedManifest = null;
            error = null;

            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
            {
                error = "Source replay file not found.";
                return false;
            }
            if (sourceManifest == null || sourceManifest.segments == null)
            {
                error = "Source replay manifest is invalid.";
                return false;
            }
            if (segmentIndex < 0 || segmentIndex >= sourceManifest.segments.Count)
            {
                error = "Segment index out of range: " + segmentIndex;
                return false;
            }
            if (string.IsNullOrEmpty(outputDirectory))
            {
                outputDirectory = ConfigService.Instance.ResolveReplaysDirectory();
            }

            SegmentManifest srcSeg = sourceManifest.segments[segmentIndex];
            SegmentPayload srcPayload;
            if (!TwrFormat.TryReadSegmentPayload(sourcePath, srcSeg, out srcPayload, out error))
                return false;

            List<ReplayFrame> srcFrames = srcPayload.Frames ?? new List<ReplayFrame>();
            int keepCount = srcSeg.playableFrameCount;
            if (keepCount <= 0 && srcPayload.PlayableFrameCount > 0)
                keepCount = srcPayload.PlayableFrameCount;
            if (keepCount > srcFrames.Count)
                keepCount = srcFrames.Count;
            if (keepCount < 0)
                keepCount = 0;

            SegmentPayload outPayload = srcPayload.CreateTrimmedCopy(keepCount);

            SegmentManifest outSeg = srcSeg.Clone();
            outSeg.cumulativeDurationMs = srcSeg.segmentDurationMs;
            outSeg.playableFrameCount = outPayload.PlayableFrameCount;
            outSeg.transitionFrameCount = 0;
            outSeg.payloadOffset = 0;
            outSeg.payloadCompressedLength = 0;

            var outManifest = new ReplayManifest
            {
                formatVersion = TwrFormat.FormatVersion,
                pluginVersion = PluginInfo.PLUGIN_VERSION,
                hsrTimerVersion = sourceManifest.hsrTimerVersion ?? "",
                replayId = Guid.NewGuid().ToString("N"),
                createdUtc = !string.IsNullOrEmpty(sourceManifest.createdUtc)
                    ? sourceManifest.createdUtc
                    : DateTime.UtcNow.ToString("o"),
                playerName = !string.IsNullOrEmpty(sourceManifest.playerName) ? sourceManifest.playerName : "Player",
                categoryKey = !string.IsNullOrEmpty(sourceManifest.categoryKey) ? sourceManifest.categoryKey : "Any",
                enabledTags = SegmentManifest.CloneStrings(sourceManifest.enabledTags),
                isValid = srcSeg.isValid,
                invalidReasons = SegmentManifest.CloneStrings(srcSeg.invalidReasons),
                isMansionRun = false,
                maxMansionEndLevel = -1,
                totalPlayableTicks = srcSeg.segmentDurationTicks,
                totalDurationMs = srcSeg.segmentDurationMs,
                fixedDeltaTime = sourceManifest.fixedDeltaTime > 0f ? sourceManifest.fixedDeltaTime : (1f / 60f),
                segments = new List<SegmentManifest> { outSeg }
            };

            try
            {
                if (!Directory.Exists(outputDirectory))
                    Directory.CreateDirectory(outputDirectory);
            }
            catch (Exception ex)
            {
                error = "Failed to create output directory: " + ex.Message;
                return false;
            }

            string fileName = TwrFormat.GenerateFileName(outManifest, outputDirectory);
            string targetPath = Path.Combine(outputDirectory, fileName);

            if (!TwrFormat.Write(targetPath, outManifest, new[] { outPayload }, out error))
                return false;

            exportedPath = targetPath;
            exportedManifest = outManifest;
            ReplayLog.Info("TwilightReplay: exported single-level replay to " + targetPath);
            return true;
        }
    }
}
