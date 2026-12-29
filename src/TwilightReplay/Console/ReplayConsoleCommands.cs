using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using HSRTimer;

namespace TwilightReplay
{
    /// <summary>
    /// Registers <c>replay</c> (and alias <c>twr</c>) dev console commands with
    /// HFF's built-in <see cref="Shell"/> (<c>~</c> / <c>F1</c>) (R9).
    /// </summary>
    public static class ReplayConsoleCommands
    {
        private static bool _registered;

        public static void Register()
        {
            if (_registered)
                return;
            _registered = true;

            try
            {
                Shell.RegisterCommand("replay", new Action<string>(OnCommand), "TwilightReplay commands. Type 'replay help'.");
                Shell.RegisterCommand("twr", new Action<string>(OnCommand), "Alias for 'replay'. Type 'twr help'.");
                ReplayLog.Info("TwilightReplay: dev-console commands registered ('replay' / 'twr').");
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to register console commands: " + ex.Message);
                _registered = false;
            }
        }

        private static void OnCommand(string args)
        {
            try
            {
                ReplayLog.Info("TwilightReplay[console]: > replay" + (string.IsNullOrEmpty(args) ? "" : " " + args));

                List<string> parts = SplitArgs(args);
                if (parts.Count == 0)
                {
                    CmdStatus();
                    return;
                }

                string sub = parts[0].ToLowerInvariant();
                List<string> rest = parts.GetRange(1, parts.Count - 1);

                switch (sub)
                {
                    case "help": CmdHelp(); break;
                    case "status": CmdStatus(); break;
                    case "list": CmdList(rest); break;
                    case "play": CmdPlay(rest); break;
                    case "stop": CmdStop(); break;
                    case "pause": CmdPause(); break;
                    case "seek": CmdSeek(rest); break;
                    case "step": CmdStep(rest); break;
                    case "speed": CmdSpeed(rest); break;
                    case "camera": CmdCamera(rest); break;
                    case "hud": CmdHud(rest); break;
                    case "export": CmdExport(rest); break;
                    case "delete": CmdDelete(rest); break;
                    case "refresh": CmdRefresh(); break;
                    case "get": CmdGet(rest); break;
                    case "set": CmdSet(rest); break;
                    default:
                        Print("Unknown replay subcommand: " + sub + ". Type 'replay help'.");
                        break;
                }
            }
            catch (Exception ex)
            {
                Print("TwilightReplay command error: " + ex.Message);
                ReplayLog.Warn("TwilightReplay console command error: " + ex);
            }
        }

        private static void CmdHelp()
        {
            var sb = new StringBuilder();
            sb.AppendLine("TwilightReplay commands (alias: twr):");
            sb.AppendLine("  replay help");
            sb.AppendLine("  replay status");
            sb.AppendLine("  replay list [all|any|steam|dark|aztec|misc|invalid|<levelKey>]");
            sb.AppendLine("  replay play <indexOrId> [segmentIndex]");
            sb.AppendLine("  replay stop");
            sb.AppendLine("  replay pause");
            sb.AppendLine("  replay seek <frame|ms|Xs>");
            sb.AppendLine("  replay step <delta>");
            sb.AppendLine("  replay speed <0.1-4|reset>");
            sb.AppendLine("  replay camera <original|orbit|freecam>");
            sb.AppendLine("  replay hud <on|off|toggle>");
            sb.AppendLine("  replay export <indexOrId> <segmentIndex>");
            sb.AppendLine("  replay delete <indexOrId>");
            sb.AppendLine("  replay refresh");
            sb.AppendLine("  replay get [key]");
            sb.Append("  replay set <key> <value>");
            Print(sb.ToString());
        }

        private static void CmdStatus()
        {
            var sb = new StringBuilder();
            sb.AppendLine("TwilightReplay v" + PluginInfo.PLUGIN_VERSION +
                          " | overlay=" + (TwilightInputOverlayBridge.IsIntegrated ? "integrated" : "absent") +
                          " | debug=" + (ReplayLog.IsDebugEnabled ? "on" : "off") +
                          " | library=" + ReplayLibrary.Instance.AllEntries.Count + " file(s)");

            ReplayRecorderManager rec = ReplayRecorderManager.Instance;
            if (rec != null)
            {
                sb.AppendLine("recorder: active=" + rec.IsRecording +
                              " transition=" + rec.IsInTransitionCapture +
                              " sessionSegs=" + rec.ActiveSessionSegmentCount +
                              " frames=" + rec.ActiveSegmentFrameCount +
                              " level=\"" + rec.ActiveLevelDisplayName + "\"");
            }
            else
            {
                sb.AppendLine("recorder: null");
            }

            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm != null && ReplayPlaybackManager.IsPlaying)
            {
                string id = pm.ActiveEntry != null ? pm.ActiveEntry.ShortId : "?";
                sb.Append("playback: playing id=" + id +
                          " multi=" + pm.IsMultiLevelPlayback +
                          " seg=" + pm.CurrentSegmentIndex +
                          " frame=" + pm.GlobalFrameInt + "/" + pm.TotalGlobalFrames +
                          " time=" + TwrFormat.FormatDurationMs(pm.CurrentElapsedMs) + "/" + TwrFormat.FormatDurationMs(pm.TotalDurationMs) +
                          " segTime=" + TwrFormat.FormatDurationMs(pm.CurrentSegmentElapsedMs) +
                          " hsrHudSync=" + (string.Equals(HudDisplayOverride.ActiveSourceId, ReplayPlaybackManager.SuppressionSourceId, StringComparison.Ordinal) ? "on" : "off") +
                          " paused=" + pm.IsPaused +
                          " speed=" + pm.PlaybackSpeed.ToString("0.##", CultureInfo.InvariantCulture) + "x" +
                          " cam=" + pm.CameraMode +
                          " hud=" + pm.HudVisible +
                          " levelTransition=" + pm.IsInLevelTransition +
                          " transitionLoading=" + pm.IsTransitionLoading +
                          " tailWait=" + pm.IsWaitingAtTransitionTail +
                          " exitConfirm=" + pm.ExitConfirmOpen);
            }
            else
            {
                sb.Append("playback: idle");
            }

            Print(sb.ToString());
        }

        private static void CmdList(List<string> args)
        {
            ReplayLibrary lib = ReplayLibrary.Instance;
            string filter = args.Count > 0 ? args[0].Trim() : "all";
            string lower = filter.ToLowerInvariant();

            if (lower == "all")
            {
                IList<ReplayFileEntry> all = lib.AllEntries;
                if (all.Count == 0)
                {
                    Print("No replays indexed.");
                    return;
                }

                var sb = new StringBuilder();
                sb.AppendLine("Replays (" + all.Count + "):");
                for (int i = 0; i < all.Count; i++)
                {
                    ReplayFileEntry e = all[i];
                    ReplayManifest m = e.Manifest;
                    int segs = (m != null && m.segments != null) ? m.segments.Count : 0;
                    sb.Append("  [").Append(i + 1).Append("] ")
                      .Append(e.ShortId).Append(" | ")
                      .Append(m != null ? m.playerName : "?").Append(" | ")
                      .Append(TwrFormat.FormatDurationMs(m != null ? m.totalDurationMs : 0L)).Append(" | ")
                      .Append(m != null ? UiUtil.FormatCategoryTagsShort(m.categoryKey) : "?").Append(" | ")
                      .Append(segs).Append(" seg");
                    if (m != null && !m.isValid)
                        sb.Append(" [INVALID]");
                    sb.AppendLine();
                }
                Print(sb.ToString().TrimEnd());
                return;
            }

            ReplayBrowseCategory cat;
            List<ReplayProjectedItem> items;
            if (TryParseCategory(lower, out cat))
                items = lib.GetCategoryItems(cat, null, ReplaySortMode.FastestTime);
            else
                items = lib.GetSingleLevelItems(filter, null, ReplaySortMode.FastestTime);

            if (items.Count == 0)
            {
                Print("No replays found for filter '" + filter + "'.");
                return;
            }

            var outSb = new StringBuilder();
            outSb.AppendLine("Replays [" + filter + "] (" + items.Count + "):");
            for (int i = 0; i < items.Count; i++)
            {
                ReplayProjectedItem it = items[i];
                outSb.Append("  ")
                     .Append(it.Source != null ? it.Source.ShortId : "?")
                     .Append(it.SegmentIndex >= 0 ? " seg=" + it.SegmentIndex : " (ML)")
                     .Append(" | ").Append(it.PlayerName)
                     .Append(" | ").Append(TwrFormat.FormatDurationMs(it.DisplayDurationMs))
                     .Append(" | ").Append(UiUtil.FormatCategoryTagsShort(it.CategoryKey));
                if (!it.IsValid) outSb.Append(" [INVALID]");
                outSb.AppendLine();
            }
            Print(outSb.ToString().TrimEnd());
        }

        private static void CmdPlay(List<string> args)
        {
            if (args.Count < 1)
            {
                Print("Usage: replay play <indexOrId> [segmentIndex]");
                return;
            }

            ReplayFileEntry entry = ReplayLibrary.Instance.FindByIdOrIndex(args[0]);
            if (entry == null)
            {
                Print("Replay not found: " + args[0]);
                return;
            }

            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null)
            {
                Print("ReplayPlaybackManager is not ready.");
                return;
            }

            string err;
            bool ok;
            if (args.Count >= 2)
            {
                int segIdx;
                if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out segIdx))
                {
                    Print("Invalid segmentIndex: " + args[1]);
                    return;
                }
                ok = pm.StartSingleLevel(entry, segIdx, out err);
            }
            else
            {
                ok = pm.StartMultiLevel(entry, out err);
            }

            if (ok)
                Print("Launching replay " + entry.ShortId + (args.Count >= 2 ? " segment " + args[1] : "") + ".");
            else
                Print("Failed to launch replay: " + err);
        }

        private static void CmdStop()
        {
            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null || !ReplayPlaybackManager.IsPlaying)
            {
                Print("No replay is currently playing.");
                return;
            }
            pm.Stop(true);
            Print("Replay playback stopped.");
        }

        private static void CmdPause()
        {
            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null || !ReplayPlaybackManager.IsPlaying)
            {
                Print("No replay is currently playing.");
                return;
            }
            pm.TogglePause();
            Print("Replay paused = " + pm.IsPaused);
        }

        private static void CmdSeek(List<string> args)
        {
            if (args.Count < 1)
            {
                Print("Usage: replay seek <frame|ms|Xs>");
                return;
            }

            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null || !ReplayPlaybackManager.IsPlaying)
            {
                Print("No replay is currently playing.");
                return;
            }

            string token = args[0].Trim().ToLowerInvariant();
            int targetFrame;
            if (token.EndsWith("ms", StringComparison.Ordinal))
            {
                double ms;
                if (!double.TryParse(token.Substring(0, token.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out ms))
                {
                    Print("Invalid ms value: " + args[0]);
                    return;
                }
                float dt = pm.FixedDeltaTime > 0f ? pm.FixedDeltaTime : (1f / 60f);
                targetFrame = (int)Math.Round((ms / 1000.0) / dt);
            }
            else if (token.EndsWith("s", StringComparison.Ordinal))
            {
                double sec;
                if (!double.TryParse(token.Substring(0, token.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out sec))
                {
                    Print("Invalid seconds value: " + args[0]);
                    return;
                }
                float dt = pm.FixedDeltaTime > 0f ? pm.FixedDeltaTime : (1f / 60f);
                targetFrame = (int)Math.Round(sec / dt);
            }
            else
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out targetFrame))
                {
                    Print("Invalid seek value: " + args[0]);
                    return;
                }
            }

            if (pm.IsSeekLocked)
            {
                Print("Cannot seek while a level is loading.");
                return;
            }

            pm.SeekGlobalFrame(targetFrame);
            Print("Seeked to frame " + pm.GlobalFrameInt + "/" + pm.TotalGlobalFrames);
        }

        private static void CmdStep(List<string> args)
        {
            if (args.Count < 1)
            {
                Print("Usage: replay step <delta>");
                return;
            }

            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null || !ReplayPlaybackManager.IsPlaying)
            {
                Print("No replay is currently playing.");
                return;
            }

            int delta;
            if (!int.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out delta))
            {
                Print("Invalid integer delta: " + args[0]);
                return;
            }

            if (pm.IsSeekLocked)
            {
                Print("Cannot step while a level is loading.");
                return;
            }

            pm.StepFrames(delta);
            Print("Stepped to frame " + pm.GlobalFrameInt + "/" + pm.TotalGlobalFrames + " (paused).");
        }

        private static void CmdSpeed(List<string> args)
        {
            if (args.Count < 1)
            {
                Print("Usage: replay speed <0.1-4|reset>");
                return;
            }

            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null || !ReplayPlaybackManager.IsPlaying)
            {
                Print("No replay is currently playing.");
                return;
            }

            string raw = args[0].Trim();
            if (string.Equals(raw, "reset", StringComparison.OrdinalIgnoreCase))
            {
                pm.ResetSpeed();
                Print("Playback speed = " + pm.PlaybackSpeed.ToString("0.##", CultureInfo.InvariantCulture) + "x");
                return;
            }

            string token = raw.TrimEnd('x', 'X');
            float speed;
            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out speed) || speed <= 0f)
            {
                Print("Invalid speed: " + args[0]);
                return;
            }

            pm.SetSpeed(speed);
            Print("Playback speed = " + pm.PlaybackSpeed.ToString("0.##", CultureInfo.InvariantCulture) + "x");
        }

        private static void CmdCamera(List<string> args)
        {
            if (args.Count < 1)
            {
                Print("Usage: replay camera <original|orbit|freecam>");
                return;
            }

            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null || !ReplayPlaybackManager.IsPlaying)
            {
                Print("No replay is currently playing.");
                return;
            }

            switch (args[0].Trim().ToLowerInvariant())
            {
                case "original":
                case "orig":
                    pm.SetCameraMode(ReplayCameraMode.Original);
                    break;
                case "orbit":
                case "freeorbit":
                    pm.SetCameraMode(ReplayCameraMode.FreeOrbit);
                    break;
                case "freecam":
                case "free":
                case "fly":
                    pm.SetCameraMode(ReplayCameraMode.Freecam);
                    break;
                default:
                    Print("Unknown camera mode: " + args[0] + ". Expected original, orbit, or freecam.");
                    return;
            }

            Print("Camera mode = " + pm.CameraMode);
        }

        private static void CmdHud(List<string> args)
        {
            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (pm == null)
            {
                Print("ReplayPlaybackManager is not ready.");
                return;
            }

            string mode = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "toggle";
            switch (mode)
            {
                case "on":
                case "show":
                    pm.HudVisible = true;
                    break;
                case "off":
                case "hide":
                    pm.HudVisible = false;
                    break;
                case "toggle":
                    pm.HudVisible = !pm.HudVisible;
                    break;
                default:
                    Print("Usage: replay hud <on|off|toggle>");
                    return;
            }

            Print("Replay HUD visible = " + pm.HudVisible);
        }

        private static void CmdExport(List<string> args)
        {
            if (args.Count < 2)
            {
                Print("Usage: replay export <indexOrId> <segmentIndex>");
                return;
            }

            ReplayFileEntry entry = ReplayLibrary.Instance.FindByIdOrIndex(args[0]);
            if (entry == null)
            {
                Print("Replay not found: " + args[0]);
                return;
            }

            int segIdx;
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out segIdx))
            {
                Print("Invalid segmentIndex: " + args[1]);
                return;
            }

            var item = new ReplayProjectedItem { Source = entry, SegmentIndex = segIdx };
            string exportedPath;
            string err;
            if (ReplayLibrary.Instance.ExportSingleLevel(item, out exportedPath, out err))
                Print("Exported: " + Path.GetFileName(exportedPath));
            else
                Print("Export failed: " + err);
        }

        private static void CmdDelete(List<string> args)
        {
            if (args.Count < 1)
            {
                Print("Usage: replay delete <indexOrId>");
                return;
            }

            ReplayFileEntry entry = ReplayLibrary.Instance.FindByIdOrIndex(args[0]);
            if (entry == null)
            {
                Print("Replay not found: " + args[0]);
                return;
            }

            string err;
            if (ReplayLibrary.Instance.DeleteReplay(entry, out err))
                Print("Deleted replay " + entry.ShortId + ".");
            else
                Print("Delete failed: " + err);
        }

        private static void CmdRefresh()
        {
            ReplayLibrary.Instance.Refresh();
            Print("Refreshed replay library: " + ReplayLibrary.Instance.AllEntries.Count + " file(s).");
        }

        private static void CmdGet(List<string> args)
        {
            SettingsModel s = ConfigService.Instance.Settings;
            if (args.Count == 0 || string.Equals(args[0], "all", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new StringBuilder();
                List<KeyValuePair<string, string>> pairs = s.ToPairs();
                for (int i = 0; i < pairs.Count; i++)
                {
                    if (i > 0) sb.AppendLine();
                    sb.Append(pairs[i].Key).Append(" = ").Append(pairs[i].Value);
                }
                Print(sb.ToString());
                return;
            }

            string val;
            if (s.GetKey(args[0], out val))
                Print(args[0] + " = " + val);
            else
                Print("Unknown setting key: " + args[0]);
        }

        private static void CmdSet(List<string> args)
        {
            if (args.Count < 2)
            {
                Print("Usage: replay set <key> <value>");
                return;
            }

            string key = args[0];
            string value = string.Join(" ", args.GetRange(1, args.Count - 1).ToArray());

            string err;
            if (!ConfigService.Instance.Settings.SetKey(key, value, out err))
            {
                Print("Cannot set '" + key + "': " + err);
                return;
            }

            ConfigService.Instance.Save();
            string stored;
            ConfigService.Instance.Settings.GetKey(key, out stored);
            Print("set " + key + " = " + stored);
        }

        private static bool TryParseCategory(string lower, out ReplayBrowseCategory cat)
        {
            switch (lower)
            {
                case "any":
                case "any%":
                    cat = ReplayBrowseCategory.AnyPercent;
                    return true;
                case "steam":
                case "steam%":
                    cat = ReplayBrowseCategory.SteamPercent;
                    return true;
                case "dark":
                case "dark%":
                    cat = ReplayBrowseCategory.DarkPercent;
                    return true;
                case "aztec":
                case "aztec%":
                    cat = ReplayBrowseCategory.AztecPercent;
                    return true;
                case "misc":
                    cat = ReplayBrowseCategory.Misc;
                    return true;
                case "invalid":
                    cat = ReplayBrowseCategory.Invalid;
                    return true;
                default:
                    cat = ReplayBrowseCategory.SingleLevel;
                    return false;
            }
        }

        private static List<string> SplitArgs(string raw)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(raw))
                return result;

            var sb = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                    continue;
                }
                if (!inQuotes && char.IsWhiteSpace(c))
                {
                    if (sb.Length > 0)
                    {
                        result.Add(sb.ToString());
                        sb.Length = 0;
                    }
                    continue;
                }
                sb.Append(c);
            }

            if (sb.Length > 0)
                result.Add(sb.ToString());

            return result;
        }

        private static void Print(string text)
        {
            ReplayLog.Info("TwilightReplay[console]: " + text);
            try
            {
                Shell.Print(text);
            }
            catch
            {
                // Ignore if Shell UI is not initialized yet.
            }
        }
    }
}
