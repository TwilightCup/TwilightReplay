using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;

namespace TwilightReplay
{
    /// <summary>
    /// Manages TwilightReplay's config directory, tolerant <c>settings.ini</c>
    /// load/save with atomic writes, and resolved replays directory (R8.2).
    /// </summary>
    public sealed class ConfigService
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static ConfigService _instance;

        public static ConfigService Instance
        {
            get
            {
                if (_instance == null)
                    _instance = new ConfigService();
                return _instance;
            }
        }

        public readonly SettingsModel Settings = new SettingsModel();

        public string PluginDir
        {
            get { return Path.Combine(Paths.ConfigPath, PluginInfo.PLUGIN_GUID); }
        }

        public string LangDir
        {
            get { return Path.Combine(PluginDir, "lang"); }
        }

        public string SettingsPath
        {
            get { return Path.Combine(PluginDir, "settings.ini"); }
        }

        /// <summary>
        /// Resolves the configured replays directory relative to <see cref="PluginDir"/>
        /// unless an absolute path is configured.
        /// </summary>
        public string ResolveReplaysDirectory()
        {
            string raw = Settings.ReplaysDirectory;
            if (string.IsNullOrEmpty(raw) || raw.Trim().Length == 0)
                raw = "replays";
            else
                raw = raw.Trim();

            try
            {
                if (Path.IsPathRooted(raw))
                    return raw;
                return Path.Combine(PluginDir, raw);
            }
            catch
            {
                return Path.Combine(PluginDir, "replays");
            }
        }

        /// <summary>
        /// Ensures plugin config, lang, and replays directories exist.
        /// </summary>
        public void EnsureDirs()
        {
            TryCreateDirectory(PluginDir);
            TryCreateDirectory(LangDir);
            TryCreateDirectory(ResolveReplaysDirectory());
        }

        /// <summary>
        /// Loads <c>settings.ini</c> tolerantly; creates a default file if missing.
        /// Never throws on malformed lines or unreadable files.
        /// </summary>
        public void Load()
        {
            EnsureDirs();
            Settings.ResetDefaults();

            string path = SettingsPath;
            if (!File.Exists(path))
            {
                Save();
                return;
            }

            string shortName = Path.GetFileName(path);
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path, Utf8NoBom);
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to read " + shortName + ": " + ex.Message);
                return;
            }

            for (int i = 0; i < lines.Length; i++)
            {
                int lineNo = i + 1;
                string line = lines[i] != null ? lines[i].Trim() : "";
                if (line.Length == 0 || line[0] == '#' || line[0] == ';')
                    continue;

                // Ignore optional [section] headers for forward compatibility.
                if (line[0] == '[' && line[line.Length - 1] == ']')
                    continue;

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    ReplayLog.Warn("TwilightReplay: " + shortName + "(" + lineNo + "): expected 'key = value', skipping line.");
                    continue;
                }

                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1).Trim();
                if (key.Length == 0)
                {
                    ReplayLog.Warn("TwilightReplay: " + shortName + "(" + lineNo + "): empty key, skipping line.");
                    continue;
                }

                string err;
                if (!Settings.SetKey(key, value, out err))
                {
                    ReplayLog.Warn("TwilightReplay: " + shortName + "(" + lineNo + "): " + err);
                }
            }

            TryCreateDirectory(ResolveReplaysDirectory());
        }

        /// <summary>
        /// Writes <c>settings.ini</c> atomically via a temporary file.
        /// </summary>
        public bool Save()
        {
            EnsureDirs();

            var sb = new StringBuilder();
            sb.Append("# TwilightReplay settings\n");
            sb.Append("# Format: key = value\n\n");

            List<KeyValuePair<string, string>> pairs = Settings.ToPairs();
            for (int i = 0; i < pairs.Count; i++)
            {
                sb.Append(pairs[i].Key).Append(" = ").Append(pairs[i].Value).Append('\n');
            }

            return WriteTextAtomic(SettingsPath, sb.ToString());
        }

        private static bool WriteTextAtomic(string path, string content)
        {
            string tmpPath = path + ".tmp";
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                byte[] bytes = Utf8NoBom.GetBytes(content);
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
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

                return true;
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to save " + Path.GetFileName(path) + ": " + ex.Message);
                TryDeleteFile(tmpPath);
                return false;
            }
        }

        private static void TryCreateDirectory(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try
            {
                if (!Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to create directory '" + dir + "': " + ex.Message);
            }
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
    }
}
