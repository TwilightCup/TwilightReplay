using System.Collections.Generic;
using HSRTimer;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// HSRTimer settings panel tab for TwilightReplay configuration, storage actions,
    /// camera tuning, and interactive playback hotkey rebinding (R8.1, R8.2).
    /// </summary>
    public sealed class ReplaySettingsTab : ILocalizableSettingsPanelTab
    {
        private bool _stylesReady;
        private Font _font;
        private GUIStyle _section;
        private GUIStyle _label;
        private GUIStyle _small;
        private GUIStyle _toggle;
        private GUIStyle _button;
        private GUIStyle _buttonActive;
        private GUIStyle _textField;

        private string _pendingRebind;
        private string _statusMessage;
        private float _statusExpireTime;

        public IEnumerable<string> SupportedLanguages
        {
            get
            {
                foreach (ReplayLanguage lang in LocalizationService.Instance.SupportedLanguages)
                {
                    if (lang != null && !string.IsNullOrEmpty(lang.Code))
                        yield return lang.Code;
                }
            }
        }

        public string Title
        {
            get { return LocalizationService.Instance.Get("TAB_TITLE"); }
        }

        public void SetLanguage(string languageCode)
        {
            LocalizationService.Instance.SetLanguage(languageCode);
        }

        public void Draw()
        {
            ConfigService cfg = ConfigService.Instance;
            if (cfg == null)
                return;

            SettingsModel s = cfg.Settings;
            LocalizationService loc = LocalizationService.Instance;

            EnsureStyles();
            HandlePendingRebindEvent(s);

            // ── Recording section ────────────────────────────────────────
            Section(loc.Get("SET_SECTION_RECORDING"));
            s.RecordingEnabled = GUILayout.Toggle(s.RecordingEnabled, loc.Get("SET_RECORDING_ENABLED"), _toggle);
            GUILayout.Label(loc.Get("SET_RECORDING_ENABLED_HINT"), _small);

            GUILayout.Space(4f);
            GUILayout.Label(loc.Get("SET_SAVE_POLICY"), _label);
            string[] savePolicies =
            {
                loc.Get("SET_POLICY_ANY_PASS"),
                loc.Get("SET_POLICY_PB_ONLY")
            };
            int policyIdx = s.SavePolicy == SavePolicy.SaveOnPb ? 1 : 0;
            int nextPolicyIdx = GUILayout.SelectionGrid(policyIdx, savePolicies, 2, _button);
            if (nextPolicyIdx != policyIdx)
                s.SavePolicy = nextPolicyIdx == 1 ? SavePolicy.SaveOnPb : SavePolicy.SaveOnAnyPass;
            GUILayout.Label(loc.Get("SET_POLICY_HINT"), _small);

            // ── Identity & Storage section ───────────────────────────────
            GUILayout.Space(6f);
            GUILayout.Label(loc.Get("SET_PLAYER_NAME"), _label);
            s.PlayerNameOverride = GUILayout.TextField(s.PlayerNameOverride ?? "", _textField);
            string resolvedName = s.ResolvePlayerName();
            GUILayout.Label(loc.Get("SET_PLAYER_NAME_HINT") + "  (" + loc.Format("SET_PLAYER_NAME_ACTIVE", resolvedName) + ")", _small);

            GUILayout.Space(4f);
            GUILayout.Label(loc.Get("SET_REPLAYS_DIR"), _label);
            s.ReplaysDirectory = GUILayout.TextField(s.ReplaysDirectory ?? "replays", _textField);
            GUILayout.Label(loc.Get("SET_REPLAYS_DIR_HINT"), _small);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(loc.Get("SET_OPEN_REPLAYS_FOLDER"), _button))
            {
                string err;
                if (UiUtil.OpenDirectory(cfg.ResolveReplaysDirectory(), out err))
                    SetStatus(loc.Get("RM_STATUS_OPENED_FOLDER"));
                else
                    SetStatus(loc.Format("RM_STATUS_OPEN_FOLDER_FAILED", err ?? "unknown"));
            }
            if (GUILayout.Button(loc.Get("SET_REFRESH_LIBRARY"), _button))
            {
                ReplayLibrary.Instance.Refresh();
                SetStatus(loc.Format("RM_STATUS_REFRESHED", ReplayLibrary.Instance.AllEntries.Count));
            }
            GUILayout.EndHorizontal();

            int count = ReplayLibrary.Instance.AllEntries.Count;
            GUILayout.Label(loc.Format("SET_LIBRARY_COUNT", count), _small);

            // ── Camera & Controls section ────────────────────────────────
            Section(loc.Get("SET_SECTION_CAMERA"));
            GUILayout.Label(loc.Get("SET_FREECAM_SPEED") + ": " + s.FreecamSpeed.ToString("0.0"), _label);
            s.FreecamSpeed = GUILayout.HorizontalSlider(s.FreecamSpeed, SettingsModel.MinFreecamSpeed, SettingsModel.MaxFreecamSpeed);

            GUILayout.Space(2f);
            GUILayout.Label(loc.Get("SET_ORBIT_SENSITIVITY") + ": " + s.OrbitSensitivity.ToString("0.0"), _label);
            s.OrbitSensitivity = GUILayout.HorizontalSlider(s.OrbitSensitivity, SettingsModel.MinOrbitSensitivity, SettingsModel.MaxOrbitSensitivity);

            // ── Playback Hotkeys section ─────────────────────────────────
            Section(loc.Get("SET_SECTION_HOTKEYS"));
            KeybindRow(loc, "KeyPlayPause", "SET_KEY_PLAY_PAUSE", s.KeyPlayPause);
            KeybindRow(loc, "KeyToggleHud", "SET_KEY_TOGGLE_HUD", s.KeyToggleHud);
            KeybindRow(loc, "KeyRewind", "SET_KEY_REWIND", s.KeyRewind);
            KeybindRow(loc, "KeyFastForward", "SET_KEY_FAST_FORWARD", s.KeyFastForward);
            KeybindRow(loc, "KeyFramePrev", "SET_KEY_FRAME_PREV", s.KeyFramePrev);
            KeybindRow(loc, "KeyFrameNext", "SET_KEY_FRAME_NEXT", s.KeyFrameNext);
            KeybindRow(loc, "KeyCycleCamera", "SET_KEY_CYCLE_CAMERA", s.KeyCycleCamera);
            KeybindRow(loc, "KeySpeedDown", "SET_KEY_SPEED_DOWN", s.KeySpeedDown);
            KeybindRow(loc, "KeySpeedUp", "SET_KEY_SPEED_UP", s.KeySpeedUp);
            KeybindRow(loc, "KeySpeedFineDown", "SET_KEY_SPEED_FINE_DOWN", s.KeySpeedFineDown);
            KeybindRow(loc, "KeySpeedFineUp", "SET_KEY_SPEED_FINE_UP", s.KeySpeedFineUp);
            KeybindRow(loc, "KeySpeedReset", "SET_KEY_SPEED_RESET", s.KeySpeedReset);

            // ── Diagnostics section ──────────────────────────────────────
            Section(loc.Get("SET_SECTION_DIAGNOSTICS"));
            s.DebugLogging = GUILayout.Toggle(s.DebugLogging, loc.Get("SET_DEBUG_LOGGING"), _toggle);
            GUILayout.Label(loc.Get("SET_DEBUG_LOGGING_HINT"), _small);

            if (!string.IsNullOrEmpty(_statusMessage) && Time.unscaledTime < _statusExpireTime)
            {
                GUILayout.Space(6f);
                GUILayout.Label(_statusMessage, _small);
            }
        }

        private void HandlePendingRebindEvent(SettingsModel s)
        {
            if (_pendingRebind == null)
                return;

            Event ev = Event.current;
            if (ev == null)
                return;

            if (ev.type == EventType.KeyDown)
            {
                KeyCode key = ev.keyCode;
                if (key == KeyCode.None)
                    return;

                if (key == KeyCode.Escape)
                {
                    _pendingRebind = null;
                    ev.Use();
                    return;
                }

                if (IsPureModifier(key))
                    return;

                ApplyRebind(s, _pendingRebind, key);
                _pendingRebind = null;
                ev.Use();
            }
            else if (ev.type == EventType.MouseDown && ev.button >= 2 && ev.button <= 6)
            {
                KeyCode mouseKey = MouseButtonToKeyCode(ev.button);
                if (mouseKey != KeyCode.None)
                {
                    ApplyRebind(s, _pendingRebind, mouseKey);
                    _pendingRebind = null;
                    ev.Use();
                }
            }
        }

        private void KeybindRow(LocalizationService loc, string fieldKey, string labelKey, KeyCode current)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(loc.Get(labelKey), _label, GUILayout.Width(185f));
            bool pending = _pendingRebind == fieldKey;
            string btnText = pending ? loc.Get("SET_REBIND_PROMPT") : current.ToString();
            if (GUILayout.Button(btnText, pending ? _buttonActive : _button))
                _pendingRebind = pending ? null : fieldKey;
            GUILayout.EndHorizontal();
        }

        private static void ApplyRebind(SettingsModel s, string fieldKey, KeyCode key)
        {
            switch (fieldKey)
            {
                case "KeyPlayPause": s.KeyPlayPause = key; break;
                case "KeyToggleHud": s.KeyToggleHud = key; break;
                case "KeyRewind": s.KeyRewind = key; break;
                case "KeyFastForward": s.KeyFastForward = key; break;
                case "KeyFramePrev": s.KeyFramePrev = key; break;
                case "KeyFrameNext": s.KeyFrameNext = key; break;
                case "KeyCycleCamera": s.KeyCycleCamera = key; break;
                case "KeySpeedDown": s.KeySpeedDown = key; break;
                case "KeySpeedUp": s.KeySpeedUp = key; break;
                case "KeySpeedFineDown": s.KeySpeedFineDown = key; break;
                case "KeySpeedFineUp": s.KeySpeedFineUp = key; break;
                case "KeySpeedReset": s.KeySpeedReset = key; break;
            }
        }

        private static bool IsPureModifier(KeyCode key)
        {
            return key == KeyCode.LeftShift || key == KeyCode.RightShift ||
                   key == KeyCode.LeftControl || key == KeyCode.RightControl ||
                   key == KeyCode.LeftAlt || key == KeyCode.RightAlt ||
                   key == KeyCode.LeftCommand || key == KeyCode.RightCommand;
        }

        private static KeyCode MouseButtonToKeyCode(int button)
        {
            switch (button)
            {
                case 2: return KeyCode.Mouse2;
                case 3: return KeyCode.Mouse3;
                case 4: return KeyCode.Mouse4;
                case 5: return KeyCode.Mouse5;
                case 6: return KeyCode.Mouse6;
                default: return KeyCode.None;
            }
        }

        private void Section(string title)
        {
            GUILayout.Space(6f);
            GUILayout.Label(title, _section);
        }

        private void SetStatus(string message)
        {
            _statusMessage = message;
            _statusExpireTime = Time.unscaledTime + 4f;
        }

        private void EnsureStyles()
        {
            if (_stylesReady)
                return;

            try
            {
                _font = Font.CreateDynamicFontFromOSFont(new[]
                {
                    "PingFang SC", "Microsoft YaHei", "Noto Sans CJK SC",
                    "Noto Sans CJK", "Heiti SC", "Arial Unicode MS", "Arial"
                }, 14);
            }
            catch
            {
                _font = null;
            }

            _section = new GUIStyle(GUI.skin.label) { font = _font, fontSize = 14, fontStyle = FontStyle.Bold };
            _label = new GUIStyle(GUI.skin.label) { font = _font, fontSize = 13, wordWrap = false };
            _small = new GUIStyle(GUI.skin.label) { font = _font, fontSize = 11, wordWrap = true };
            _toggle = new GUIStyle(GUI.skin.toggle) { font = _font, fontSize = 13, wordWrap = false };
            _button = new GUIStyle(GUI.skin.button) { font = _font, fontSize = 13, wordWrap = false };
            _buttonActive = new GUIStyle(GUI.skin.button) { font = _font, fontSize = 13, fontStyle = FontStyle.Bold, wordWrap = false };
            _buttonActive.normal.textColor = new Color(0.55f, 0.85f, 1f, 1f);
            _textField = new GUIStyle(GUI.skin.textField) { font = _font, fontSize = 13 };

            _stylesReady = true;
        }
    }
}
