using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Binary reader and atomic writer for <c>.twr</c> replay files (R4.4, Appendix A).
    /// All integers are little-endian and all strings are UTF-8 without BOM.
    /// </summary>
    public static class TwrFormat
    {
        public const ushort FormatVersion = 1;
        public const ushort DefaultFlags = 0;
        public const int PreambleLength = 12; // 4 magic + 2 version + 2 flags + 4 manifestLength

        private static readonly byte[] MagicBytes = { (byte)'T', (byte)'W', (byte)'R', (byte)'1' };
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private const int MaxManifestBytes = 16 * 1024 * 1024;

        /// <summary>
        /// Writes a complete .twr file atomically to <paramref name="path"/>.
        /// Updates <c>payloadOffset</c> and <c>payloadCompressedLength</c> on each segment manifest.
        /// </summary>
        public static bool Write(string path, ReplayManifest manifest, IList<SegmentPayload> payloads, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(path))
            {
                error = "Output path is empty.";
                return false;
            }
            if (manifest == null)
            {
                error = "Manifest is null.";
                return false;
            }
            if (payloads == null)
            {
                error = "Payloads collection is null.";
                return false;
            }

            manifest.Normalize();
            if (manifest.segments.Count != payloads.Count)
            {
                error = "Segment count mismatch between manifest and payloads.";
                return false;
            }

            manifest.formatVersion = FormatVersion;

            bool debug = ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;
            long totalRawBytes = 0L;
            long totalCompressedBytes = 0L;
            int totalFrames = 0;

            byte[][] compressedBlobs = new byte[payloads.Count][];
            try
            {
                for (int i = 0; i < payloads.Count; i++)
                {
                    SegmentPayload payload = payloads[i] ?? new SegmentPayload();
                    SegmentManifest seg = manifest.segments[i];
                    seg.playableFrameCount = payload.PlayableFrameCount;
                    seg.transitionFrameCount = payload.TransitionFrameCount;
                    long segRawBytes;
                    compressedBlobs[i] = SerializeAndCompressPayload(payload, out segRawBytes);
                    seg.payloadCompressedLength = compressedBlobs[i].Length;
                    totalRawBytes += segRawBytes;
                    totalCompressedBytes += compressedBlobs[i].Length;
                    if (payload.Frames != null)
                        totalFrames += payload.Frames.Count;
                }
            }
            catch (Exception ex)
            {
                error = "Failed to compress replay payload: " + ex.Message;
                return false;
            }

            long tAfterCompress = debug ? Stopwatch.GetTimestamp() : 0L;
            byte[] manifestBytes = StabilizeManifestBytes(manifest, compressedBlobs);
            long tAfterManifest = debug ? Stopwatch.GetTimestamp() : 0L;

            string tmpPath = path + ".tmp";
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var bw = new BinaryWriter(fs, Utf8NoBom))
                {
                    bw.Write(MagicBytes);
                    bw.Write(FormatVersion);
                    bw.Write(DefaultFlags);
                    bw.Write((uint)manifestBytes.Length);
                    bw.Write(manifestBytes);

                    for (int i = 0; i < compressedBlobs.Length; i++)
                    {
                        byte[] blob = compressedBlobs[i];
                        bw.Write(blob, 0, blob.Length);
                    }

                    bw.Flush();
                    fs.Flush();
                }

                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmpPath, path, null);
                    }
                    catch
                    {
                        File.Delete(path);
                        File.Move(tmpPath, path);
                    }
                }
                else
                {
                    File.Move(tmpPath, path);
                }

                if (debug)
                {
                    long tEnd = Stopwatch.GetTimestamp();
                    double totalMs = ReplayLog.TicksToMs(tEnd - tStart);
                    double compressMs = ReplayLog.TicksToMs(tAfterCompress - tStart);
                    double manifestMs = ReplayLog.TicksToMs(tAfterManifest - tAfterCompress);
                    double ioMs = ReplayLog.TicksToMs(tEnd - tAfterManifest);
                    long fileBytes = PreambleLength + manifestBytes.Length + totalCompressedBytes;
                    double ratio = totalRawBytes > 0L ? (100.0 * totalCompressedBytes / totalRawBytes) : 0.0;
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Perf[TwrWrite] file={0} segs={1} frames={2} raw={3:F1}KB gz={4:F1}KB ({5:F1}%) manifest={6}B file={7:F1}KB | total={8:F2}ms (compress={9:F2}ms manifest={10:F2}ms io={11:F2}ms)",
                        Path.GetFileName(path), payloads.Count, totalFrames,
                        totalRawBytes / 1024.0, totalCompressedBytes / 1024.0, ratio,
                        manifestBytes.Length, fileBytes / 1024.0,
                        totalMs, compressMs, manifestMs, ioMs));
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to write .twr file: " + ex.Message;
                TryDeleteFile(tmpPath);
                return false;
            }
        }

        /// <summary>
        /// Reads only the fixed preamble and JSON manifest without decompressing segment payloads.
        /// </summary>
        public static bool TryReadManifest(string path, out ReplayManifest manifest, out string error)
        {
            manifest = null;
            error = null;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                error = "Replay file does not exist.";
                return false;
            }

            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var br = new BinaryReader(fs, Utf8NoBom))
                {
                    if (fs.Length < PreambleLength)
                    {
                        error = "File is smaller than .twr preamble.";
                        return false;
                    }

                    byte[] magic = br.ReadBytes(4);
                    if (magic.Length != 4 ||
                        magic[0] != MagicBytes[0] ||
                        magic[1] != MagicBytes[1] ||
                        magic[2] != MagicBytes[2] ||
                        magic[3] != MagicBytes[3])
                    {
                        error = "Invalid .twr magic header.";
                        return false;
                    }

                    ushort version = br.ReadUInt16();
                    if (version != FormatVersion)
                    {
                        error = "Unsupported .twr format version: " + version;
                        return false;
                    }

                    br.ReadUInt16(); // reserved flags
                    uint manifestLen = br.ReadUInt32();
                    if (manifestLen == 0 || manifestLen > MaxManifestBytes)
                    {
                        error = "Invalid manifest length: " + manifestLen;
                        return false;
                    }

                    if (fs.Length < PreambleLength + (long)manifestLen)
                    {
                        error = "File is truncated inside manifest.";
                        return false;
                    }

                    byte[] manifestBytes = br.ReadBytes((int)manifestLen);
                    string json = Utf8NoBom.GetString(manifestBytes);
                    ReplayManifest parsed = ManifestJson.Parse(json);
                    if (parsed == null)
                    {
                        error = "Failed to deserialize JSON manifest.";
                        return false;
                    }

                    parsed.Normalize();
                    manifest = parsed;
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = "Failed to read .twr manifest: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Seeks directly to a single segment's compressed blob, decompresses it, and deserializes its frames.
        /// </summary>
        public static bool TryReadSegmentPayload(string path, SegmentManifest seg, out SegmentPayload payload, out string error)
        {
            return TryReadSegmentPayload(path, seg, false, out payload, out error);
        }

        /// <summary>
        /// Seeks directly to a single segment's compressed blob, decompresses it, and deserializes its frames.
        /// When <paramref name="suppressDebugLog"/> is true, skips BepInEx logging so this method can run safely on a worker thread.
        /// </summary>
        public static bool TryReadSegmentPayload(string path, SegmentManifest seg, bool suppressDebugLog, out SegmentPayload payload, out string error)
        {
            payload = null;
            error = null;

            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                error = "Replay file does not exist.";
                return false;
            }
            if (seg == null)
            {
                error = "Segment manifest is null.";
                return false;
            }
            if (seg.payloadOffset < PreambleLength || seg.payloadCompressedLength <= 0)
            {
                error = "Segment payload locator is invalid.";
                return false;
            }

            bool debug = !suppressDebugLog && ReplayLog.IsDebugEnabled;
            long tStart = debug ? Stopwatch.GetTimestamp() : 0L;

            try
            {
                long rawBytesRead;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
                {
                    if (seg.payloadOffset + seg.payloadCompressedLength > fs.Length)
                    {
                        error = "Segment payload extends past end of file.";
                        return false;
                    }

                    fs.Seek(seg.payloadOffset, SeekOrigin.Begin);

                    // Stream directly through GZip -> buffered reader to avoid allocating whole
                    // compressed and uncompressed contiguous byte arrays on 32-bit Mono heaps.
                    using (var bounded = new BoundedReadStream(fs, seg.payloadCompressedLength))
                    using (var gzip = new GZipStream(bounded, CompressionMode.Decompress, true))
                    using (var buffered = new BufferedCountingReadStream(gzip, 65536))
                    using (var br = new BinaryReader(buffered, Utf8NoBom))
                    {
                        payload = DeserializePayload(br);
                        rawBytesRead = buffered.TotalBytesRead;
                    }
                }

                if (debug)
                {
                    long tEnd = Stopwatch.GetTimestamp();
                    double totalMs = ReplayLog.TicksToMs(tEnd - tStart);
                    int frameCount = payload != null && payload.Frames != null ? payload.Frames.Count : 0;
                    ReplayLog.Debug(string.Format(CultureInfo.InvariantCulture,
                        "Perf[TwrRead] file={0} level={1} frames={2} gz={3:F1}KB raw={4:F1}KB | total={5:F2}ms",
                        Path.GetFileName(path), seg.levelKey ?? "?", frameCount,
                        seg.payloadCompressedLength / 1024.0, rawBytesRead / 1024.0,
                        totalMs));
                }

                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to read segment payload: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Formats a millisecond duration as <c>MM:SS.mmm</c> or <c>H:MM:SS.mmm</c>.
        /// </summary>
        public static string FormatDurationMs(long ms)
        {
            if (ms < 0) ms = 0;
            long totalSeconds = ms / 1000L;
            long millis = ms % 1000L;
            long seconds = totalSeconds % 60L;
            long totalMinutes = totalSeconds / 60L;
            long minutes = totalMinutes % 60L;
            long hours = totalMinutes / 60L;

            if (hours > 0)
                return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:D2}.{3:D3}", hours, minutes, seconds, millis);
            return string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}.{2:D3}", minutes, seconds, millis);
        }

        /// <summary>
        /// Generates a readable sanitized <c>.twr</c> filename from manifest metadata.
        /// </summary>
        public static string GenerateFileName(ReplayManifest manifest)
        {
            return GenerateFileName(manifest, null);
        }

        /// <summary>
        /// Generates a unique readable sanitized <c>.twr</c> filename inside <paramref name="outputDirectory"/>.
        /// Appends a numeric suffix (<c>_2</c>, <c>_3</c>, ...) if a collision exists.
        /// </summary>
        public static string GenerateFileName(ReplayManifest manifest, string outputDirectory)
        {
            string timestamp = FormatFileTimestamp(manifest != null ? manifest.createdUtc : null);
            string player = SanitizeFileNamePart(manifest != null ? manifest.playerName : "Player", "Player", 24);
            string scope = SanitizeFileNamePart(DescribeRunScope(manifest), "Run", 24);
            string category = SanitizeFileNamePart(
                HSRTimer.TagDisplay.FormatCategoryKeyShort(manifest != null ? manifest.categoryKey : "Any"),
                "Any",
                20);
            string duration = FormatCompactDuration(manifest != null ? manifest.totalDurationMs : 0L);

            string stem = timestamp + "_" + player + "_" + scope + "_" + category + "_" + duration;
            string candidate = stem + ".twr";

            if (string.IsNullOrEmpty(outputDirectory))
                return candidate;

            int suffix = 2;
            while (File.Exists(Path.Combine(outputDirectory, candidate)) && suffix < 10000)
            {
                candidate = stem + "_" + suffix.ToString(CultureInfo.InvariantCulture) + ".twr";
                suffix++;
            }

            return candidate;
        }

        /// <summary>
        /// Explicit net35-compatible stream copy (avoids <c>Stream.CopyTo</c>).
        /// </summary>
        public static void CopyStream(Stream source, Stream destination)
        {
            byte[] buffer = new byte[8192];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                destination.Write(buffer, 0, read);
            }
        }

        private static byte[] StabilizeManifestBytes(ReplayManifest manifest, byte[][] compressedBlobs)
        {
            byte[] manifestBytes = Utf8NoBom.GetBytes(ManifestJson.Write(manifest));
            int maxLen = manifestBytes.Length;

            // Two-pass (up to 5 passes) offset stabilization because decimal digit counts
            // of payloadOffset can expand the serialized JSON by a few bytes.
            for (int pass = 0; pass < 5; pass++)
            {
                long cursor = PreambleLength + manifestBytes.Length;
                for (int i = 0; i < manifest.segments.Count; i++)
                {
                    manifest.segments[i].payloadOffset = cursor;
                    cursor += compressedBlobs[i].Length;
                }

                byte[] updated = Utf8NoBom.GetBytes(ManifestJson.Write(manifest));
                if (updated.Length == manifestBytes.Length)
                    return updated;

                manifestBytes = updated;
                if (updated.Length > maxLen)
                    maxLen = updated.Length;
            }

            // Fallback: pad trailing ASCII spaces (valid JSON whitespace) to keep offsets exact.
            long finalCursor = PreambleLength + maxLen;
            for (int i = 0; i < manifest.segments.Count; i++)
            {
                manifest.segments[i].payloadOffset = finalCursor;
                finalCursor += compressedBlobs[i].Length;
            }

            byte[] finalBytes = Utf8NoBom.GetBytes(ManifestJson.Write(manifest));
            if (finalBytes.Length < maxLen)
            {
                byte[] padded = new byte[maxLen];
                Array.Copy(finalBytes, 0, padded, 0, finalBytes.Length);
                for (int i = finalBytes.Length; i < maxLen; i++)
                    padded[i] = (byte)' ';
                return padded;
            }

            return finalBytes;
        }

        private static byte[] SerializeAndCompressPayload(SegmentPayload payload, out long uncompressedBytes)
        {
            using (var compressedStream = new MemoryStream())
            {
                using (var gzip = new GZipStream(compressedStream, CompressionMode.Compress, true))
                using (var buffered = new BufferedCountingWriteStream(gzip, 65536))
                using (var bw = new BinaryWriter(buffered, Utf8NoBom))
                {
                    TwrPayloadCodec.Serialize(bw, payload);
                    bw.Flush();
                    buffered.Flush();
                    uncompressedBytes = buffered.TotalBytesWritten;
                }

                return compressedStream.ToArray();
            }
        }

        private static SegmentPayload DeserializePayload(BinaryReader br)
        {
            return TwrPayloadCodec.Deserialize(br);
        }

        private static string FormatFileTimestamp(string createdUtc)
        {
            DateTime dt;
            if (!string.IsNullOrEmpty(createdUtc) &&
                DateTime.TryParse(createdUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return dt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            }
            return DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        }

        private static string DescribeRunScope(ReplayManifest manifest)
        {
            if (manifest == null)
                return "Run";

            if (manifest.isMansionRun && manifest.segments != null && manifest.segments.Count >= 2)
            {
                if (manifest.maxMansionEndLevel == 12) return "AnyPct";
                if (manifest.maxMansionEndLevel == 10) return "SteamPct";
                if (manifest.maxMansionEndLevel == 9) return "DarkPct";
                if (manifest.maxMansionEndLevel == 8) return "AztecPct";
                return "MansionToB" + manifest.maxMansionEndLevel.ToString(CultureInfo.InvariantCulture);
            }

            if (manifest.segments != null && manifest.segments.Count == 1)
            {
                SegmentManifest seg = manifest.segments[0];
                if (!string.IsNullOrEmpty(seg.displayName))
                    return seg.displayName;
                if (!string.IsNullOrEmpty(seg.machineLevelId))
                    return seg.machineLevelId;
                if (!string.IsNullOrEmpty(seg.levelKey))
                    return seg.levelKey;
            }

            return "Multi";
        }

        private static string FormatCompactDuration(long ms)
        {
            if (ms < 0) ms = 0;
            long totalSeconds = ms / 1000L;
            long hours = totalSeconds / 3600L;
            long minutes = (totalSeconds % 3600L) / 60L;
            long seconds = totalSeconds % 60L;

            if (hours > 0)
                return string.Format(CultureInfo.InvariantCulture, "{0}h{1:D2}m{2:D2}s", hours, minutes, seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0}m{1:D2}s", minutes, seconds);
        }

        private static string SanitizeFileNamePart(string value, string fallback, int maxLen)
        {
            if (string.IsNullOrEmpty(value))
                return fallback;

            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(value.Length);
            bool lastUnderscore = false;

            for (int i = 0; i < value.Length && sb.Length < maxLen; i++)
            {
                char c = value[i];
                if (char.IsWhiteSpace(c) || c == '%' || c == '+' || c == '/' || c == '\\' || c == ':' || Array.IndexOf(invalid, c) >= 0)
                {
                    if (sb.Length > 0 && !lastUnderscore)
                    {
                        sb.Append('_');
                        lastUnderscore = true;
                    }
                    continue;
                }

                if (c < 32)
                    continue;

                sb.Append(c);
                lastUnderscore = (c == '_');
            }

            string result = sb.ToString().Trim('_', '.');
            return result.Length > 0 ? result : fallback;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }
        }

        /// <summary>
        /// Read-only stream wrapper that caps reads to a fixed byte budget without closing the inner stream.
        /// </summary>
        private sealed class BoundedReadStream : Stream
        {
            private readonly Stream _inner;
            private long _remaining;

            public BoundedReadStream(Stream inner, long maxBytes)
            {
                _inner = inner;
                _remaining = maxBytes > 0L ? maxBytes : 0L;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count <= 0 || _remaining <= 0L)
                    return 0;

                int toRead = count < _remaining ? count : (int)_remaining;
                int read = _inner.Read(buffer, offset, toRead);
                if (read > 0)
                    _remaining -= read;
                return read;
            }

            public override int ReadByte()
            {
                if (_remaining <= 0L)
                    return -1;

                int b = _inner.ReadByte();
                if (b >= 0)
                    _remaining--;
                return b;
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        /// <summary>
        /// Read-only buffered stream wrapper that avoids per-primitive calls into <see cref="GZipStream"/>
        /// and counts total uncompressed bytes consumed. Does not close the inner stream.
        /// </summary>
        private sealed class BufferedCountingReadStream : Stream
        {
            private readonly Stream _inner;
            private readonly byte[] _buffer;
            private int _pos;
            private int _len;
            private long _totalBytesRead;

            public BufferedCountingReadStream(Stream inner, int bufferSize)
            {
                _inner = inner;
                _buffer = new byte[bufferSize > 0 ? bufferSize : 65536];
            }

            public long TotalBytesRead { get { return _totalBytesRead; } }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count <= 0)
                    return 0;

                if (_pos >= _len)
                {
                    if (count >= _buffer.Length)
                    {
                        int direct = _inner.Read(buffer, offset, count);
                        if (direct > 0)
                            _totalBytesRead += direct;
                        return direct;
                    }

                    _len = _inner.Read(_buffer, 0, _buffer.Length);
                    _pos = 0;
                    if (_len <= 0)
                        return 0;
                }

                int available = _len - _pos;
                int take = count < available ? count : available;
                Buffer.BlockCopy(_buffer, _pos, buffer, offset, take);
                _pos += take;
                _totalBytesRead += take;
                return take;
            }

            public override int ReadByte()
            {
                if (_pos >= _len)
                {
                    _len = _inner.Read(_buffer, 0, _buffer.Length);
                    _pos = 0;
                    if (_len <= 0)
                        return -1;
                }

                _totalBytesRead++;
                return _buffer[_pos++];
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }

        /// <summary>
        /// Write-only buffered stream wrapper that avoids per-primitive calls into <see cref="GZipStream"/>
        /// and counts total uncompressed bytes written. Does not close the inner stream.
        /// </summary>
        private sealed class BufferedCountingWriteStream : Stream
        {
            private readonly Stream _inner;
            private readonly byte[] _buffer;
            private int _pos;
            private long _totalBytesWritten;

            public BufferedCountingWriteStream(Stream inner, int bufferSize)
            {
                _inner = inner;
                _buffer = new byte[bufferSize > 0 ? bufferSize : 65536];
            }

            public long TotalBytesWritten { get { return _totalBytesWritten; } }

            public override bool CanRead { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position
            {
                get { throw new NotSupportedException(); }
                set { throw new NotSupportedException(); }
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (count <= 0)
                    return;

                _totalBytesWritten += count;

                if (count >= _buffer.Length)
                {
                    if (_pos > 0)
                    {
                        _inner.Write(_buffer, 0, _pos);
                        _pos = 0;
                    }
                    _inner.Write(buffer, offset, count);
                    return;
                }

                int space = _buffer.Length - _pos;
                if (count > space)
                {
                    _inner.Write(_buffer, 0, _pos);
                    _pos = 0;
                }

                Buffer.BlockCopy(buffer, offset, _buffer, _pos, count);
                _pos += count;
            }

            public override void WriteByte(byte value)
            {
                if (_pos >= _buffer.Length)
                {
                    _inner.Write(_buffer, 0, _pos);
                    _pos = 0;
                }
                _buffer[_pos++] = value;
                _totalBytesWritten++;
            }

            public override void Flush()
            {
                if (_pos > 0)
                {
                    _inner.Write(_buffer, 0, _pos);
                    _pos = 0;
                }
                _inner.Flush();
            }

            public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
        }
    }
}
