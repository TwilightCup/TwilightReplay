using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using HSRTimer;

namespace TwilightReplay
{
    /// <summary>
    /// Loaded localization table metadata and key/value dictionary.
    /// </summary>
    public sealed class ReplayLanguage
    {
        public string Code;
        public string DisplayName;
        public readonly Dictionary<string, string> Map = new Dictionary<string, string>();
    }

    /// <summary>
    /// Localization manager reusing <see cref="HSRTimer.LanguageFile"/> parsing rules (R8.3).
    /// Fallback chain: active language -> "en" -> key itself.
    /// </summary>
    public sealed class LocalizationService
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly string[] EmbeddedBases = { "en", "zh-Hans" };

        private static LocalizationService _instance;

        public static LocalizationService Instance
        {
            get
            {
                if (_instance == null)
                    _instance = new LocalizationService();
                return _instance;
            }
        }

        public event Action LanguageChanged;

        private readonly Dictionary<string, ReplayLanguage> _languages = new Dictionary<string, ReplayLanguage>(StringComparer.OrdinalIgnoreCase);
        private ReplayLanguage _current;
        private ReplayLanguage _english;

        public string CurrentCode
        {
            get { return _current != null ? _current.Code : "en"; }
        }

        /// <summary>
        /// All loaded languages, with English first followed by other codes.
        /// </summary>
        public IEnumerable<ReplayLanguage> SupportedLanguages
        {
            get
            {
                if (_english != null)
                    yield return _english;

                foreach (KeyValuePair<string, ReplayLanguage> kv in _languages)
                {
                    if (kv.Value != _english)
                        yield return kv.Value;
                }
            }
        }

        /// <summary>
        /// Seeds default language files into <see cref="ConfigService.LangDir"/> if missing.
        /// Prefers side-by-side <c>lang/&lt;code&gt;.txt</c> near the plugin DLL and falls back to embedded resources.
        /// </summary>
        public void EnsureDefaultLangFiles(string pluginLocation)
        {
            string langDir = ConfigService.Instance.LangDir;
            try
            {
                if (!Directory.Exists(langDir))
                    Directory.CreateDirectory(langDir);
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to create lang directory: " + ex.Message);
                return;
            }

            string pluginDir = null;
            if (!string.IsNullOrEmpty(pluginLocation))
            {
                try
                {
                    pluginDir = Path.GetDirectoryName(pluginLocation);
                }
                catch
                {
                    pluginDir = null;
                }
            }

            for (int i = 0; i < EmbeddedBases.Length; i++)
            {
                string code = EmbeddedBases[i];
                string fileName = code + ".txt";
                string targetPath = Path.Combine(langDir, fileName);
                if (File.Exists(targetPath))
                    continue;

                try
                {
                    string sideBySide = pluginDir != null ? Path.Combine(Path.Combine(pluginDir, "lang"), fileName) : null;
                    if (!string.IsNullOrEmpty(sideBySide) && File.Exists(sideBySide))
                    {
                        File.Copy(sideBySide, targetPath, false);
                        continue;
                    }

                    Assembly asm = Assembly.GetExecutingAssembly();
                    string resourceName = "TwilightReplay.lang." + fileName;
                    using (Stream stream = asm.GetManifestResourceStream(resourceName))
                    {
                        if (stream == null) continue;
                        using (var fs = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            TwrFormat.CopyStream(stream, fs);
                            fs.Flush();
                        }
                    }
                }
                catch (Exception ex)
                {
                    ReplayLog.Warn("TwilightReplay: failed to seed lang file '" + fileName + "': " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Loads embedded base translations and overlays any on-disk <c>lang/*.txt</c> files.
        /// </summary>
        public void Reload()
        {
            string previousCode = _current != null ? _current.Code : "en";

            _languages.Clear();
            _english = null;
            _current = null;

            for (int i = 0; i < EmbeddedBases.Length; i++)
            {
                string code = EmbeddedBases[i];
                ReplayLanguage lang = LoadEmbedded("TwilightReplay.lang." + code + ".txt", code);
                if (lang != null)
                {
                    _languages[code] = lang;
                    if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase))
                        _english = lang;
                }
            }

            string dir = ConfigService.Instance.LangDir;
            if (Directory.Exists(dir))
            {
                string[] files;
                try
                {
                    files = Directory.GetFiles(dir, "*.txt");
                }
                catch (Exception ex)
                {
                    ReplayLog.Warn("TwilightReplay: failed to enumerate lang dir: " + ex.Message);
                    files = new string[0];
                }

                for (int i = 0; i < files.Length; i++)
                {
                    string path = files[i];
                    string code = Path.GetFileNameWithoutExtension(path);
                    string displayName;
                    IEnumerable<LangEntry> entries = LanguageFile.Parse(path, out displayName);
                    bool hasDisplayName = !string.IsNullOrEmpty(displayName);

                    ReplayLanguage existing;
                    if (_languages.TryGetValue(code, out existing))
                    {
                        foreach (LangEntry e in entries)
                            existing.Map[e.Key] = e.Value;
                        if (hasDisplayName)
                            existing.DisplayName = displayName;
                    }
                    else
                    {
                        var created = new ReplayLanguage
                        {
                            Code = code,
                            DisplayName = hasDisplayName ? displayName : code
                        };
                        foreach (LangEntry e in entries)
                            created.Map[e.Key] = e.Value;
                        _languages[code] = created;
                    }

                    if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase))
                        _english = _languages[code];
                }
            }

            if (!SetLanguage(previousCode))
                _current = _english;

            ReplayLog.Info("TwilightReplay: loaded " + _languages.Count + " language(s).");
        }

        /// <summary>
        /// Sets the active language by code. Falls back to keeping current (or English) if missing.
        /// </summary>
        public bool SetLanguage(string code)
        {
            if (string.IsNullOrEmpty(code))
                return false;

            ReplayLanguage lang;
            if (_languages.TryGetValue(code, out lang))
            {
                bool changed = (_current != lang);
                _current = lang;
                if (changed)
                    RaiseLanguageChanged();
                return true;
            }

            if (_current == null && _english != null)
                _current = _english;

            return false;
        }

        private void RaiseLanguageChanged()
        {
            Action handler = LanguageChanged;
            if (handler == null)
                return;
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: LanguageChanged handler threw: " + ex.Message);
            }
        }

        /// <summary>
        /// Resolves a localization key using fallback chain: active -> en -> key itself.
        /// </summary>
        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key))
                return string.Empty;

            if (_current != null)
            {
                string val;
                if (_current.Map.TryGetValue(key, out val) && !string.IsNullOrEmpty(val))
                    return val;
            }

            if (_english != null && _current != _english)
            {
                string val;
                if (_english.Map.TryGetValue(key, out val) && !string.IsNullOrEmpty(val))
                    return val;
            }

            return key;
        }

        /// <summary>
        /// Resolves a localization key and formats it with <see cref="string.Format(string, object[])"/>.
        /// </summary>
        public string Format(string key, params object[] args)
        {
            string pattern = Get(key);
            if (args == null || args.Length == 0)
                return pattern;

            try
            {
                return string.Format(pattern, args);
            }
            catch
            {
                return pattern;
            }
        }

        public string DisplayNameOf(string code)
        {
            if (string.IsNullOrEmpty(code)) return "";
            ReplayLanguage lang;
            if (_languages.TryGetValue(code, out lang) && !string.IsNullOrEmpty(lang.DisplayName))
                return lang.DisplayName;
            return code;
        }

        private static ReplayLanguage LoadEmbedded(string resourceName, string code)
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream stream = asm.GetManifestResourceStream(resourceName))
                {
                    if (stream == null)
                        return null;

                    var lines = new List<string>();
                    using (var reader = new StreamReader(stream, Utf8NoBom))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                            lines.Add(line);
                    }

                    string displayName;
                    var lang = new ReplayLanguage { Code = code };
                    foreach (LangEntry entry in LanguageFile.ParseLines(lines, "embedded:" + code, out displayName))
                        lang.Map[entry.Key] = entry.Value;
                    lang.DisplayName = !string.IsNullOrEmpty(displayName) ? displayName : code;
                    return lang;
                }
            }
            catch (Exception ex)
            {
                ReplayLog.Warn("TwilightReplay: failed to load embedded lang '" + code + "': " + ex.Message);
                return null;
            }
        }
    }
}
