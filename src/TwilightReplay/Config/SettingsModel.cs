using System;
using System.Collections.Generic;
using System.Globalization;
using Steamworks;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Controls when a completed recording session is persisted to a .twr file (R3.2).
    /// </summary>
    public enum SavePolicy
    {
        SaveOnAnyPass = 0,
        SaveOnPb = 1
    }

    /// <summary>
    /// User-configurable settings persisted to <c>settings.ini</c> (R8.2).
    /// </summary>
    public sealed class SettingsModel
    {
        public const float MinFreecamSpeed = 1f;
        public const float MaxFreecamSpeed = 60f;
        public const float MinOrbitSensitivity = 0.2f;
        public const float MaxOrbitSensitivity = 10f;

        public bool RecordingEnabled = true;
        public SavePolicy SavePolicy = SavePolicy.SaveOnPb;
        public string PlayerNameOverride = "";
        public string ReplaysDirectory = "replays";
        public float FreecamSpeed = 12f;
        public float OrbitSensitivity = 2.5f;
        public bool DebugLogging = false;

        public KeyCode KeyPlayPause = KeyCode.Space;
        public KeyCode KeyToggleHud = KeyCode.H;
        public KeyCode KeyRewind = KeyCode.LeftArrow;
        public KeyCode KeyFastForward = KeyCode.RightArrow;
        public KeyCode KeyFramePrev = KeyCode.Comma;
        public KeyCode KeyFrameNext = KeyCode.Period;
        public KeyCode KeyCycleCamera = KeyCode.C;
        public KeyCode KeySpeedDown = KeyCode.LeftBracket;
        public KeyCode KeySpeedUp = KeyCode.RightBracket;
        public KeyCode KeySpeedFineDown = KeyCode.DownArrow;
        public KeyCode KeySpeedFineUp = KeyCode.UpArrow;
        public KeyCode KeySpeedReset = KeyCode.Delete;

        /// <summary>
        /// Canonical key order used for INI serialization and console inspection.
        /// </summary>
        public static readonly string[] AllKeys =
        {
            "RecordingEnabled",
            "SavePolicy",
            "PlayerNameOverride",
            "ReplaysDirectory",
            "FreecamSpeed",
            "OrbitSensitivity",
            "KeyPlayPause",
            "KeyToggleHud",
            "KeyRewind",
            "KeyFastForward",
            "KeyFramePrev",
            "KeyFrameNext",
            "KeyCycleCamera",
            "KeySpeedDown",
            "KeySpeedUp",
            "KeySpeedFineDown",
            "KeySpeedFineUp",
            "KeySpeedReset",
            "DebugLogging"
        };

        /// <summary>
        /// Resolves the runner name recorded into new .twr files (R4.2).
        /// </summary>
        public string ResolvePlayerName()
        {
            if (!string.IsNullOrEmpty(PlayerNameOverride))
            {
                string trimmed = PlayerNameOverride.Trim();
                if (trimmed.Length > 0)
                    return trimmed;
            }

            try
            {
                if (SteamManager.Initialized)
                {
                    string persona = SteamFriends.GetPersonaName();
                    if (!string.IsNullOrEmpty(persona))
                    {
                        string trimmed = persona.Trim();
                        if (trimmed.Length > 0)
                            return trimmed;
                    }
                }
            }
            catch
            {
                // Ignore Steam API failures when running without a live Steam context.
            }

            return "Player";
        }

        /// <summary>
        /// Looks up a setting value by name (case-insensitive) for INI/console use.
        /// </summary>
        public bool GetKey(string key, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(key)) return false;

            switch (key.Trim().ToLowerInvariant())
            {
                case "recordingenabled":
                    value = RecordingEnabled ? "true" : "false";
                    return true;
                case "savepolicy":
                    value = SavePolicy.ToString();
                    return true;
                case "playernameoverride":
                    value = PlayerNameOverride ?? "";
                    return true;
                case "replaysdirectory":
                    value = ReplaysDirectory ?? "replays";
                    return true;
                case "freecamspeed":
                    value = FreecamSpeed.ToString("0.###", CultureInfo.InvariantCulture);
                    return true;
                case "orbitsensitivity":
                    value = OrbitSensitivity.ToString("0.###", CultureInfo.InvariantCulture);
                    return true;
                case "keyplaypause":
                    value = KeyPlayPause.ToString();
                    return true;
                case "keytogglehud":
                    value = KeyToggleHud.ToString();
                    return true;
                case "keyrewind":
                    value = KeyRewind.ToString();
                    return true;
                case "keyfastforward":
                    value = KeyFastForward.ToString();
                    return true;
                case "keyframeprev":
                    value = KeyFramePrev.ToString();
                    return true;
                case "keyframenext":
                    value = KeyFrameNext.ToString();
                    return true;
                case "keycyclecamera":
                    value = KeyCycleCamera.ToString();
                    return true;
                case "keyspeeddown":
                    value = KeySpeedDown.ToString();
                    return true;
                case "keyspeedup":
                    value = KeySpeedUp.ToString();
                    return true;
                case "keyspeedfinedown":
                    value = KeySpeedFineDown.ToString();
                    return true;
                case "keyspeedfineup":
                    value = KeySpeedFineUp.ToString();
                    return true;
                case "keyspeedreset":
                    value = KeySpeedReset.ToString();
                    return true;
                case "debuglogging":
                    value = DebugLogging ? "true" : "false";
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Parses and applies a setting value by name (case-insensitive).
        /// Returns false with an explanatory English error string on invalid input.
        /// </summary>
        public bool SetKey(string key, string rawValue, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(key))
            {
                error = "Setting key is empty.";
                return false;
            }

            string normalizedKey = key.Trim().ToLowerInvariant();
            string val = rawValue != null ? rawValue.Trim() : "";

            switch (normalizedKey)
            {
                case "recordingenabled":
                    {
                        bool parsed;
                        if (!TryParseBool(val, out parsed))
                        {
                            error = "Expected boolean (true/false/1/0/on/off).";
                            return false;
                        }
                        RecordingEnabled = parsed;
                        return true;
                    }
                case "savepolicy":
                    {
                        SavePolicy policy;
                        if (!TryParseSavePolicy(val, out policy))
                        {
                            error = "Expected SaveOnAnyPass or SaveOnPb.";
                            return false;
                        }
                        SavePolicy = policy;
                        return true;
                    }
                case "playernameoverride":
                    PlayerNameOverride = val;
                    return true;
                case "replaysdirectory":
                    ReplaysDirectory = string.IsNullOrEmpty(val) ? "replays" : val;
                    return true;
                case "freecamspeed":
                    {
                        float f;
                        if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ||
                            float.IsNaN(f) || float.IsInfinity(f))
                        {
                            error = "Expected float value.";
                            return false;
                        }
                        FreecamSpeed = Mathf.Clamp(f, MinFreecamSpeed, MaxFreecamSpeed);
                        return true;
                    }
                case "orbitsensitivity":
                    {
                        float f;
                        if (!float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out f) ||
                            float.IsNaN(f) || float.IsInfinity(f))
                        {
                            error = "Expected float value.";
                            return false;
                        }
                        OrbitSensitivity = Mathf.Clamp(f, MinOrbitSensitivity, MaxOrbitSensitivity);
                        return true;
                    }
                case "keyplaypause":
                    return TryAssignKey(val, ref KeyPlayPause, out error);
                case "keytogglehud":
                    return TryAssignKey(val, ref KeyToggleHud, out error);
                case "keyrewind":
                    return TryAssignKey(val, ref KeyRewind, out error);
                case "keyfastforward":
                    return TryAssignKey(val, ref KeyFastForward, out error);
                case "keyframeprev":
                    return TryAssignKey(val, ref KeyFramePrev, out error);
                case "keyframenext":
                    return TryAssignKey(val, ref KeyFrameNext, out error);
                case "keycyclecamera":
                    return TryAssignKey(val, ref KeyCycleCamera, out error);
                case "keyspeeddown":
                    return TryAssignKey(val, ref KeySpeedDown, out error);
                case "keyspeedup":
                    return TryAssignKey(val, ref KeySpeedUp, out error);
                case "keyspeedfinedown":
                    return TryAssignKey(val, ref KeySpeedFineDown, out error);
                case "keyspeedfineup":
                    return TryAssignKey(val, ref KeySpeedFineUp, out error);
                case "keyspeedreset":
                    return TryAssignKey(val, ref KeySpeedReset, out error);
                case "debuglogging":
                    {
                        bool parsed;
                        if (!TryParseBool(val, out parsed))
                        {
                            error = "Expected boolean (true/false/1/0/on/off).";
                            return false;
                        }
                        DebugLogging = parsed;
                        return true;
                    }
                default:
                    error = "Unknown setting key: " + key;
                    return false;
            }
        }

        /// <summary>
        /// Exports all current settings as ordered key/value pairs for INI persistence.
        /// </summary>
        public List<KeyValuePair<string, string>> ToPairs()
        {
            var pairs = new List<KeyValuePair<string, string>>(AllKeys.Length);
            for (int i = 0; i < AllKeys.Length; i++)
            {
                string key = AllKeys[i];
                string val;
                if (GetKey(key, out val))
                    pairs.Add(new KeyValuePair<string, string>(key, val));
            }
            return pairs;
        }

        /// <summary>
        /// Resets all settings back to specification defaults.
        /// </summary>
        public void ResetDefaults()
        {
            RecordingEnabled = true;
            SavePolicy = SavePolicy.SaveOnPb;
            PlayerNameOverride = "";
            ReplaysDirectory = "replays";
            FreecamSpeed = 12f;
            OrbitSensitivity = 2.5f;
            KeyPlayPause = KeyCode.Space;
            KeyToggleHud = KeyCode.H;
            KeyRewind = KeyCode.LeftArrow;
            KeyFastForward = KeyCode.RightArrow;
            KeyFramePrev = KeyCode.Comma;
            KeyFrameNext = KeyCode.Period;
            KeyCycleCamera = KeyCode.C;
            KeySpeedDown = KeyCode.LeftBracket;
            KeySpeedUp = KeyCode.RightBracket;
            KeySpeedFineDown = KeyCode.DownArrow;
            KeySpeedFineUp = KeyCode.UpArrow;
            KeySpeedReset = KeyCode.Delete;
            DebugLogging = false;
        }

        private static bool TryParseBool(string value, out bool result)
        {
            result = false;
            if (string.IsNullOrEmpty(value)) return false;

            switch (value.Trim().ToLowerInvariant())
            {
                case "true":
                case "1":
                case "yes":
                case "on":
                    result = true;
                    return true;
                case "false":
                case "0":
                case "no":
                case "off":
                    result = false;
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryParseSavePolicy(string value, out SavePolicy result)
        {
            result = SavePolicy.SaveOnPb;
            if (string.IsNullOrEmpty(value)) return false;

            string lower = value.Trim().ToLowerInvariant();
            if (lower == "saveonanypass" || lower == "anypass" || lower == "any" || lower == "0")
            {
                result = SavePolicy.SaveOnAnyPass;
                return true;
            }
            if (lower == "saveonpb" || lower == "pb" || lower == "1")
            {
                result = SavePolicy.SaveOnPb;
                return true;
            }
            return false;
        }

        private static bool TryAssignKey(string value, ref KeyCode target, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(value))
            {
                error = "Expected Unity KeyCode name.";
                return false;
            }

            try
            {
                object parsed = Enum.Parse(typeof(KeyCode), value.Trim(), true);
                if (parsed is KeyCode)
                {
                    target = (KeyCode)parsed;
                    return true;
                }
            }
            catch
            {
                // Fall through to error message.
            }

            error = "Invalid KeyCode: " + value;
            return false;
        }
    }
}
