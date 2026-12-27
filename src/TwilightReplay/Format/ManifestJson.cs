using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TwilightReplay
{
    /// <summary>
    /// Explicit BCL-only JSON serializer and parser for <see cref="ReplayManifest"/>
    /// and <see cref="SegmentManifest"/> (R4.2, Appendix A).
    /// Deliberately avoids <c>UnityEngine.JsonUtility</c>, which in Unity 2017 silently
    /// drops <c>List&lt;T&gt;</c> fields when <c>T</c> contains <c>long</c> fields.
    /// </summary>
    internal static class ManifestJson
    {
        public static string Write(ReplayManifest manifest)
        {
            if (manifest == null)
                manifest = new ReplayManifest();
            manifest.Normalize();

            var sb = new StringBuilder(1024);
            sb.Append('{');
            AppendIntField(sb, "formatVersion", manifest.formatVersion, true);
            AppendStringField(sb, "pluginVersion", manifest.pluginVersion, true);
            AppendStringField(sb, "hsrTimerVersion", manifest.hsrTimerVersion, true);
            AppendStringField(sb, "replayId", manifest.replayId, true);
            AppendStringField(sb, "createdUtc", manifest.createdUtc, true);
            AppendStringField(sb, "playerName", manifest.playerName, true);
            AppendStringField(sb, "categoryKey", manifest.categoryKey, true);
            AppendStringArrayField(sb, "enabledTags", manifest.enabledTags, true);
            AppendBoolField(sb, "isValid", manifest.isValid, true);
            AppendStringArrayField(sb, "invalidReasons", manifest.invalidReasons, true);
            AppendBoolField(sb, "isMansionRun", manifest.isMansionRun, true);
            AppendIntField(sb, "maxMansionEndLevel", manifest.maxMansionEndLevel, true);
            AppendLongField(sb, "totalPlayableTicks", manifest.totalPlayableTicks, true);
            AppendLongField(sb, "totalDurationMs", manifest.totalDurationMs, true);
            AppendFloatField(sb, "fixedDeltaTime", manifest.fixedDeltaTime, true);

            sb.Append("\"segments\":[");
            for (int i = 0; i < manifest.segments.Count; i++)
            {
                if (i > 0) sb.Append(',');
                AppendSegment(sb, manifest.segments[i]);
            }
            sb.Append("]}");
            return sb.ToString();
        }

        public static ReplayManifest Parse(string json)
        {
            if (string.IsNullOrEmpty(json))
                return null;

            int idx = 0;
            var root = ParseValue(json, ref idx) as Dictionary<string, object>;
            if (root == null)
                return null;

            var m = new ReplayManifest
            {
                formatVersion = GetInt(root, "formatVersion", TwrFormat.FormatVersion),
                pluginVersion = GetString(root, "pluginVersion", ""),
                hsrTimerVersion = GetString(root, "hsrTimerVersion", ""),
                replayId = GetString(root, "replayId", ""),
                createdUtc = GetString(root, "createdUtc", ""),
                playerName = GetString(root, "playerName", "Player"),
                categoryKey = GetString(root, "categoryKey", "Any"),
                enabledTags = GetStringArray(root, "enabledTags"),
                isValid = GetBool(root, "isValid", true),
                invalidReasons = GetStringArray(root, "invalidReasons"),
                isMansionRun = GetBool(root, "isMansionRun", false),
                maxMansionEndLevel = GetInt(root, "maxMansionEndLevel", -1),
                totalPlayableTicks = GetLong(root, "totalPlayableTicks", 0L),
                totalDurationMs = GetLong(root, "totalDurationMs", 0L),
                fixedDeltaTime = GetFloat(root, "fixedDeltaTime", 1f / 60f),
                segments = new List<SegmentManifest>()
            };

            List<object> segArr = GetArray(root, "segments");
            if (segArr != null)
            {
                for (int i = 0; i < segArr.Count; i++)
                {
                    var obj = segArr[i] as Dictionary<string, object>;
                    if (obj == null) continue;
                    m.segments.Add(ParseSegment(obj));
                }
            }

            m.Normalize();
            return m;
        }

        private static void AppendSegment(StringBuilder sb, SegmentManifest seg)
        {
            if (seg == null)
                seg = new SegmentManifest();
            seg.Normalize();

            sb.Append('{');
            AppendStringField(sb, "levelKey", seg.levelKey, true);
            AppendStringField(sb, "machineLevelId", seg.machineLevelId, true);
            AppendIntField(sb, "levelType", seg.levelType, true);
            AppendIntField(sb, "levelNumber", seg.levelNumber, true);
            AppendStringField(sb, "workshopId", seg.workshopId, true);
            AppendStringField(sb, "levelFolder", seg.levelFolder, true);
            AppendStringField(sb, "displayName", seg.displayName, true);
            AppendLongField(sb, "levelNetHash", seg.levelNetHash, true);
            AppendLongField(sb, "segmentDurationTicks", seg.segmentDurationTicks, true);
            AppendLongField(sb, "segmentDurationMs", seg.segmentDurationMs, true);
            AppendLongField(sb, "cumulativeDurationMs", seg.cumulativeDurationMs, true);
            AppendBoolField(sb, "isValid", seg.isValid, true);
            AppendStringArrayField(sb, "invalidReasons", seg.invalidReasons, true);
            AppendIntField(sb, "playableFrameCount", seg.playableFrameCount, true);
            AppendIntField(sb, "transitionFrameCount", seg.transitionFrameCount, true);
            AppendLongField(sb, "payloadOffset", seg.payloadOffset, true);
            if (seg.wakeUps != null && seg.wakeUps.Count > 0)
            {
                AppendIntField(sb, "payloadCompressedLength", seg.payloadCompressedLength, true);
                sb.Append("\"wakeUps\":[");
                for (int i = 0; i < seg.wakeUps.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WakeUpRecord w = seg.wakeUps[i];
                    sb.Append('{');
                    AppendIntField(sb, "startFrame", w != null ? w.startFrame : 0, true);
                    AppendIntField(sb, "wakeFrame", w != null ? w.wakeFrame : -1, true);
                    AppendLongField(sb, "wakeTicks", w != null ? w.wakeTicks : 0L, true);
                    AppendLongField(sb, "wakePauseMs", w != null ? w.wakePauseMs : 0L, false);
                    sb.Append('}');
                }
                sb.Append(']');
            }
            else
            {
                AppendIntField(sb, "payloadCompressedLength", seg.payloadCompressedLength, false);
            }
            sb.Append('}');
        }

        private static SegmentManifest ParseSegment(Dictionary<string, object> obj)
        {
            var seg = new SegmentManifest
            {
                levelKey = GetString(obj, "levelKey", ""),
                machineLevelId = GetString(obj, "machineLevelId", ""),
                levelType = GetInt(obj, "levelType", 0),
                levelNumber = GetInt(obj, "levelNumber", 0),
                workshopId = GetString(obj, "workshopId", "0"),
                levelFolder = GetString(obj, "levelFolder", ""),
                displayName = GetString(obj, "displayName", ""),
                levelNetHash = GetLong(obj, "levelNetHash", 0L),
                segmentDurationTicks = GetLong(obj, "segmentDurationTicks", 0L),
                segmentDurationMs = GetLong(obj, "segmentDurationMs", 0L),
                cumulativeDurationMs = GetLong(obj, "cumulativeDurationMs", 0L),
                isValid = GetBool(obj, "isValid", true),
                invalidReasons = GetStringArray(obj, "invalidReasons"),
                playableFrameCount = GetInt(obj, "playableFrameCount", 0),
                transitionFrameCount = GetInt(obj, "transitionFrameCount", 0),
                payloadOffset = GetLong(obj, "payloadOffset", 0L),
                payloadCompressedLength = GetInt(obj, "payloadCompressedLength", 0)
            };
            List<object> wakeArr = GetArray(obj, "wakeUps");
            if (wakeArr != null)
            {
                for (int i = 0; i < wakeArr.Count; i++)
                {
                    var wObj = wakeArr[i] as Dictionary<string, object>;
                    if (wObj == null) continue;
                    seg.wakeUps.Add(new WakeUpRecord
                    {
                        startFrame = GetInt(wObj, "startFrame", 0),
                        wakeFrame = GetInt(wObj, "wakeFrame", -1),
                        wakeTicks = GetLong(wObj, "wakeTicks", 0L),
                        wakePauseMs = GetLong(wObj, "wakePauseMs", 0L)
                    });
                }
            }
            seg.Normalize();
            return seg;
        }

        private static void AppendStringField(StringBuilder sb, string key, string value, bool comma)
        {
            sb.Append('"').Append(key).Append("\":");
            AppendEscapedString(sb, value);
            if (comma) sb.Append(',');
        }

        private static void AppendIntField(StringBuilder sb, string key, int value, bool comma)
        {
            sb.Append('"').Append(key).Append("\":").Append(value.ToString(CultureInfo.InvariantCulture));
            if (comma) sb.Append(',');
        }

        private static void AppendLongField(StringBuilder sb, string key, long value, bool comma)
        {
            sb.Append('"').Append(key).Append("\":").Append(value.ToString(CultureInfo.InvariantCulture));
            if (comma) sb.Append(',');
        }

        private static void AppendFloatField(StringBuilder sb, string key, float value, bool comma)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
                value = 0f;
            sb.Append('"').Append(key).Append("\":").Append(value.ToString("R", CultureInfo.InvariantCulture));
            if (comma) sb.Append(',');
        }

        private static void AppendBoolField(StringBuilder sb, string key, bool value, bool comma)
        {
            sb.Append('"').Append(key).Append("\":").Append(value ? "true" : "false");
            if (comma) sb.Append(',');
        }

        private static void AppendStringArrayField(StringBuilder sb, string key, string[] items, bool comma)
        {
            sb.Append('"').Append(key).Append("\":[");
            if (items != null)
            {
                for (int i = 0; i < items.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    AppendEscapedString(sb, items[i]);
                }
            }
            sb.Append(']');
            if (comma) sb.Append(',');
        }

        private static void AppendEscapedString(StringBuilder sb, string value)
        {
            if (value == null)
            {
                sb.Append("\"\"");
                return;
            }
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ── recursive-descent parser ───────────────────────────────────────

        private static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length)
                throw new FormatException("unexpected end of JSON");

            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't') { Expect(s, ref i, "true"); return true; }
            if (c == 'f') { Expect(s, ref i, "false"); return false; }
            if (c == 'n') { Expect(s, ref i, "null"); return null; }
            return ParseNumber(s, ref i);
        }

        private static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            i++; // '{'
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}')
            {
                i++;
                return result;
            }
            while (true)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"')
                    throw new FormatException("expected key at offset " + i);
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':')
                    throw new FormatException("expected ':' at offset " + i);
                i++;
                result[key] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length)
                    throw new FormatException("unterminated object");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return result; }
                throw new FormatException("expected ',' or '}' at offset " + i);
            }
        }

        private static List<object> ParseArray(string s, ref int i)
        {
            var result = new List<object>();
            i++; // '['
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']')
            {
                i++;
                return result;
            }
            while (true)
            {
                result.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i >= s.Length)
                    throw new FormatException("unterminated array");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return result; }
                throw new FormatException("expected ',' or ']' at offset " + i);
            }
        }

        private static string ParseString(string s, ref int i)
        {
            i++; // '"'
            var sb = new StringBuilder();
            while (true)
            {
                if (i >= s.Length)
                    throw new FormatException("unterminated string");
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length)
                    throw new FormatException("unterminated escape");
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length)
                            throw new FormatException("truncated unicode escape");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default:
                        throw new FormatException("bad escape '\\" + e + "'");
                }
            }
        }

        private static object ParseNumber(string s, ref int i)
        {
            int start = i;
            if (i < s.Length && (s[i] == '-' || s[i] == '+')) i++;
            bool isFloat = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsDigit(c)) { i++; continue; }
                if (c == '.' || c == 'e' || c == 'E') { isFloat = true; i++; continue; }
                if ((c == '+' || c == '-') && i > start && (s[i - 1] == 'e' || s[i - 1] == 'E')) { i++; continue; }
                break;
            }
            string token = s.Substring(start, i - start);
            if (!isFloat)
            {
                long lv;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                    return lv;
            }
            double dv;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                return dv;
            throw new FormatException("bad number '" + token + "'");
        }

        private static void Expect(string s, ref int i, string literal)
        {
            if (i + literal.Length > s.Length || string.CompareOrdinal(s, i, literal, 0, literal.Length) != 0)
                throw new FormatException("expected '" + literal + "' at offset " + i);
            i += literal.Length;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r'))
                i++;
        }

        private static string GetString(Dictionary<string, object> o, string key, string fallback)
        {
            object v;
            if (o.TryGetValue(key, out v) && v is string)
                return (string)v;
            return fallback;
        }

        private static int GetInt(Dictionary<string, object> o, string key, int fallback)
        {
            long v = GetLong(o, key, fallback);
            if (v < int.MinValue) return int.MinValue;
            if (v > int.MaxValue) return int.MaxValue;
            return (int)v;
        }

        private static long GetLong(Dictionary<string, object> o, string key, long fallback)
        {
            object v;
            if (!o.TryGetValue(key, out v) || v == null) return fallback;
            if (v is long) return (long)v;
            if (v is double) return (long)Math.Round((double)v);
            if (v is string)
            {
                long parsed;
                if (long.TryParse((string)v, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    return parsed;
            }
            return fallback;
        }

        private static float GetFloat(Dictionary<string, object> o, string key, float fallback)
        {
            object v;
            if (!o.TryGetValue(key, out v) || v == null) return fallback;
            if (v is double) return (float)(double)v;
            if (v is long) return (float)(long)v;
            if (v is string)
            {
                float parsed;
                if (float.TryParse((string)v, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                    return parsed;
            }
            return fallback;
        }

        private static bool GetBool(Dictionary<string, object> o, string key, bool fallback)
        {
            object v;
            if (!o.TryGetValue(key, out v) || v == null) return fallback;
            if (v is bool) return (bool)v;
            return fallback;
        }

        private static List<object> GetArray(Dictionary<string, object> o, string key)
        {
            object v;
            return o.TryGetValue(key, out v) ? v as List<object> : null;
        }

        private static string[] GetStringArray(Dictionary<string, object> o, string key)
        {
            List<object> arr = GetArray(o, key);
            if (arr == null || arr.Count == 0)
                return new string[0];
            var list = new List<string>(arr.Count);
            for (int i = 0; i < arr.Count; i++)
            {
                var str = arr[i] as string;
                if (str != null)
                    list.Add(str);
            }
            return list.ToArray();
        }
    }
}
