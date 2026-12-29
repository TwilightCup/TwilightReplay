using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// IMGUI playback theater control bar and ESC exit confirmation modal (R6.3, R6.5, R6.6).
    /// </summary>
    public sealed class PlaybackHud : MonoBehaviour
    {
        private const int ExitModalWindowId = 842109;

        private bool _stylesReady;
        private Font _font;
        private GUIStyle _infoLeft;
        private GUIStyle _infoRight;
        private GUIStyle _badge;
        private GUIStyle _tooltip;
        private GUIStyle _errorText;
        private GUIStyle _button;
        private GUIStyle _buttonActive;
        private GUIStyle _buttonCustomSpeed;
        private GUIStyle _exitButton;
        private GUIStyle _modalTitle;
        private GUIStyle _modalBody;

        private Texture2D _bgTex;
        private Texture2D _trackTex;
        private Texture2D _fillTex;
        private Texture2D _thumbTex;
        private Texture2D _markerTex;
        private Texture2D _markerHoverTex;
        private Texture2D _dimTex;
        private Texture2D _modalBgTex;
        private Texture2D _btnNormalTex;
        private Texture2D _btnActiveTex;
        private Texture2D _btnCustomSpeedTex;
        private Texture2D _btnExitTex;

        private bool _isScrubbing;

        private void OnDestroy()
        {
            DestroyTex(ref _bgTex);
            DestroyTex(ref _trackTex);
            DestroyTex(ref _fillTex);
            DestroyTex(ref _thumbTex);
            DestroyTex(ref _markerTex);
            DestroyTex(ref _markerHoverTex);
            DestroyTex(ref _dimTex);
            DestroyTex(ref _modalBgTex);
            DestroyTex(ref _btnNormalTex);
            DestroyTex(ref _btnActiveTex);
            DestroyTex(ref _btnCustomSpeedTex);
            DestroyTex(ref _btnExitTex);
        }

        private void OnGUI()
        {
            ReplayPlaybackManager pm = ReplayPlaybackManager.Instance;
            if (!ReplayPlaybackManager.IsPlaying || pm == null)
            {
                _isScrubbing = false;
                if (pm != null)
                {
                    pm.PointerOverHud = false;
                    pm.IsTimelineScrubbing = false;
                }
                return;
            }

            EnsureStyles();

            Event ev = Event.current;
            bool pointerOverHud = pm.ExitConfirmOpen;

            if (pm.ExitConfirmOpen)
            {
                _isScrubbing = false;
                pm.IsTimelineScrubbing = false;
                pm.PointerOverHud = true;
                DrawExitConfirmDialog(pm);
                return;
            }

            if (!pm.HudVisible)
            {
                _isScrubbing = false;
                pm.IsTimelineScrubbing = false;
                pm.PointerOverHud = false;
                return;
            }

            float width = Mathf.Min(Screen.width - 40f, 960f);
            if (width < 420f)
                width = Mathf.Max(320f, Screen.width - 16f);
            float height = 108f;
            float x = (Screen.width - width) * 0.5f;
            float y = Screen.height - height - 16f;
            var barRect = new Rect(x, y, width, height);

            if (barRect.Contains(ev.mousePosition) || _isScrubbing)
                pointerOverHud = true;
            pm.PointerOverHud = pointerOverHud;

            int prevDepth = GUI.depth;
            GUI.depth = -10;

            LocalizationService loc = LocalizationService.Instance;
            ReplayManifest manifest = pm.ActiveManifest;

            if (!string.IsNullOrEmpty(pm.LastLoadError))
            {
                float bannerH = 26f;
                var bannerRect = new Rect(x, y - bannerH - 6f, width, bannerH);
                GUI.DrawTexture(bannerRect, _modalBgTex);
                DrawBorder(bannerRect, new Color(1f, 0.42f, 0.42f, 0.80f));
                string errMsg = loc.Format("HUD_LOAD_ERROR", pm.LastLoadError);
                GUI.Label(new Rect(bannerRect.x + 10f, bannerRect.y, bannerRect.width - 20f, bannerRect.height), errMsg, _errorText);
            }

            GUI.DrawTexture(barRect, _bgTex);
            DrawBorder(barRect, new Color(1f, 1f, 1f, 0.16f));

            float pad = 12f;
            float innerW = width - (pad * 2f);

            // ── Top info row ─────────────────────────────────────────────
            var infoRow = new Rect(x + pad, y + 7f, innerW, 22f);
            DrawInfoRow(infoRow, pm, manifest, loc);

            // ── Timeline scrubber row ────────────────────────────────────
            var timelineRow = new Rect(x + pad, y + 34f, innerW, 26f);
            DrawTimeline(timelineRow, pm, loc, ev);

            // ── Transport & camera controls row ──────────────────────────
            var controlsRow = new Rect(x + pad, y + 66f, innerW, 32f);
            DrawControlsRow(controlsRow, pm, loc);

            GUI.depth = prevDepth;
        }

        private void DrawInfoRow(Rect rect, ReplayPlaybackManager pm, ReplayManifest manifest, LocalizationService loc)
        {
            string runner = (manifest != null && !string.IsNullOrEmpty(manifest.playerName))
                ? manifest.playerName
                : "Player";
            string levelName = ResolveCurrentLevelName(pm, manifest);
            string tagCategory = UiUtil.FormatCategoryTagsShort(manifest != null ? manifest.categoryKey : null);

            var leftParts = new List<string>(5);
            leftParts.Add(runner);
            if (!string.IsNullOrEmpty(levelName))
                leftParts.Add(levelName);
            leftParts.Add("[" + tagCategory + "]");

            if (manifest != null && manifest.segments != null && manifest.segments.Count >= 2 && pm.IsMultiLevelPlayback)
            {
                leftParts.Add(loc.Format("HUD_SEGMENT_BADGE", pm.CurrentSegmentIndex + 1, manifest.segments.Count));
            }

            if (pm.IsPaused)
                leftParts.Add("[" + loc.Get("HUD_PAUSED_BADGE") + "]");

            if (manifest != null && !manifest.isValid)
                leftParts.Add("<color=#FF6B6B>[" + loc.Get("HUD_INVALID_BADGE") + "]</color>");

            if (pm.IsLoadingSegment || pm.IsTransitionLoading)
                leftParts.Add("<color=#FFD166>" + loc.Get("HUD_LOADING_LEVEL") + "</color>");

            string leftText = string.Join("  ·  ", leftParts.ToArray());

            string curTime = TwrFormat.FormatDurationMs(pm.CurrentElapsedMs);
            string totalTime = TwrFormat.FormatDurationMs(pm.TotalDurationMs);
            string frameText = loc.Format("HUD_FRAME_COUNTER", pm.GlobalFrameInt, Math.Max(0, pm.TotalGlobalFrames));
            string rightText = curTime + " / " + totalTime + "   " + frameText;

            float rightWidth = Mathf.Min(rect.width * 0.48f, 320f);
            var leftRect = new Rect(rect.x, rect.y, rect.width - rightWidth - 8f, rect.height);
            var rightRect = new Rect(rect.xMax - rightWidth, rect.y, rightWidth, rect.height);

            GUI.Label(leftRect, leftText, _infoLeft);
            GUI.Label(rightRect, rightText, _infoRight);
        }

        private void DrawTimeline(Rect rect, ReplayPlaybackManager pm, LocalizationService loc, Event ev)
        {
            float trackHeight = 10f;
            var trackRect = new Rect(rect.x, rect.y + (rect.height - trackHeight) * 0.5f, rect.width, trackHeight);
            var hitRect = new Rect(rect.x, rect.y, rect.width, rect.height);
            bool isLoading = pm.IsSeekLocked;

            if (isLoading || (_isScrubbing && !Input.GetMouseButton(0)))
            {
                _isScrubbing = false;
                pm.IsTimelineScrubbing = false;
            }

            int totalFrames = Math.Max(1, pm.TotalGlobalFrames);
            int maxSeekFrame = Math.Max(0, pm.TotalGlobalFrames - 1);
            float progress = maxSeekFrame > 0
                ? Mathf.Clamp01((float)pm.GlobalFrameCursor / maxSeekFrame)
                : 0f;

            Color prevGuiColor = GUI.color;
            if (isLoading)
                GUI.color = new Color(1f, 1f, 1f, 0.55f);

            // Track background and elapsed fill.
            GUI.DrawTexture(trackRect, _trackTex);
            if (progress > 0f)
            {
                var fillRect = new Rect(trackRect.x, trackRect.y, trackRect.width * progress, trackRect.height);
                GUI.DrawTexture(fillRect, _fillTex);
            }

            // Multi-level boundary markers (R6.3).
            LevelBoundaryMarker hoveredMarker = null;
            Rect hoveredMarkerRect = Rect.zero;
            IList<LevelBoundaryMarker> markers = pm.LevelMarkerGlobalFrames;
            if (pm.IsMultiLevelPlayback && markers != null && maxSeekFrame > 0)
            {
                for (int i = 0; i < markers.Count; i++)
                {
                    LevelBoundaryMarker m = markers[i];
                    if (m == null)
                        continue;

                    float frac = Mathf.Clamp01((float)m.GlobalFrame / maxSeekFrame);
                    float mx = trackRect.x + (trackRect.width * frac);
                    var mRect = new Rect(mx - 2f, trackRect.y - 5f, 4f, trackRect.height + 10f);
                    var mHit = new Rect(mx - 7f, rect.y, 14f, rect.height);

                    bool hover = !isLoading && mHit.Contains(ev.mousePosition);
                    GUI.DrawTexture(mRect, hover ? _markerHoverTex : _markerTex);

                    if (hover)
                    {
                        hoveredMarker = m;
                        hoveredMarkerRect = mRect;
                    }
                }
            }

            // Scrubber playhead thumb.
            float thumbX = trackRect.x + (trackRect.width * progress);
            var thumbRect = new Rect(thumbX - 4f, trackRect.y - 4f, 8f, trackRect.height + 8f);
            GUI.DrawTexture(thumbRect, _thumbTex);

            GUI.color = prevGuiColor;

            // Block click/drag/wheel seeking while a segment level load is in progress.
            if (isLoading)
            {
                if (((ev.type == EventType.MouseDown && ev.button == 0) || ev.type == EventType.ScrollWheel) &&
                    hitRect.Contains(ev.mousePosition))
                {
                    ev.Use();
                }
                return;
            }

            // Click/drag seeking, marker jump, and paused mouse-wheel frame stepping.
            if (ev.type == EventType.MouseDown && ev.button == 0 && hitRect.Contains(ev.mousePosition))
            {
                if (hoveredMarker != null)
                {
                    _isScrubbing = false;
                    pm.IsTimelineScrubbing = false;
                    pm.SeekGlobalFrame(hoveredMarker.GlobalFrame);
                }
                else
                {
                    _isScrubbing = true;
                    pm.IsTimelineScrubbing = true;
                    SeekFromMouseX(pm, trackRect, ev.mousePosition.x, maxSeekFrame);
                }
                ev.Use();
            }
            else if (ev.type == EventType.MouseDrag && ev.button == 0 && _isScrubbing)
            {
                pm.IsTimelineScrubbing = true;
                SeekFromMouseX(pm, trackRect, ev.mousePosition.x, maxSeekFrame);
                ev.Use();
            }
            else if (ev.type == EventType.MouseUp && ev.button == 0 && _isScrubbing)
            {
                _isScrubbing = false;
                pm.IsTimelineScrubbing = false;
                ev.Use();
            }
            else if (ev.type == EventType.ScrollWheel && pm.IsPaused && !_isScrubbing && hitRect.Contains(ev.mousePosition))
            {
                // IMGUI ScrollWheel uses negative delta.y for scroll-up (next frame) and ~3 units per notch.
                float scroll = -ev.delta.y;
                if (Mathf.Abs(scroll) < 0.0001f)
                    scroll = ev.delta.x;

                if (Mathf.Abs(scroll) >= 0.0001f)
                {
                    int notches = Mathf.Max(1, Mathf.RoundToInt(Mathf.Abs(scroll) / 3f));
                    pm.StepFrames(scroll > 0f ? notches : -notches);
                    ev.Use();
                }
            }

            // Hover tooltip for level boundary marker.
            if (hoveredMarker != null && totalFrames > 1)
            {
                string timeLabel = TwrFormat.FormatDurationMs(hoveredMarker.CumulativeMs);
                string tip = loc.Format("HUD_MARKER_TOOLTIP", hoveredMarker.LevelDisplayName ?? ("Seg " + (hoveredMarker.SegmentIndex + 1)), timeLabel);
                var content = new GUIContent(tip);
                Vector2 size = _tooltip.CalcSize(content);
                float tipW = size.x + 14f;
                float tipH = size.y + 6f;
                float tipX = Mathf.Clamp(hoveredMarkerRect.center.x - (tipW * 0.5f), 8f, Screen.width - tipW - 8f);
                float tipY = rect.y - tipH - 6f;
                var tipRect = new Rect(tipX, tipY, tipW, tipH);
                GUI.DrawTexture(tipRect, _modalBgTex);
                DrawBorder(tipRect, new Color(1f, 0.82f, 0.32f, 0.65f));
                GUI.Label(tipRect, tip, _tooltip);
            }
        }

        private static void SeekFromMouseX(ReplayPlaybackManager pm, Rect trackRect, float mouseX, int maxSeekFrame)
        {
            if (trackRect.width <= 1f || maxSeekFrame <= 0)
                return;
            float frac = Mathf.Clamp01((mouseX - trackRect.x) / trackRect.width);
            int targetFrame = Mathf.RoundToInt(frac * maxSeekFrame);
            pm.SeekGlobalFrame(targetFrame);
        }

        private void DrawControlsRow(Rect rect, ReplayPlaybackManager pm, LocalizationService loc)
        {
            float curX = rect.x;
            float h = rect.height - 4f;
            float y = rect.y + 2f;
            float gap = 5f;

            // Play / Pause
            string playText = pm.IsPaused ? loc.Get("HUD_PLAY") : loc.Get("HUD_PAUSE");
            var playRect = new Rect(curX, y, 72f, h);
            if (GUI.Button(playRect, playText, _button))
                pm.TogglePause();
            curX += 72f + gap;

            // Rewind / Prev frame / Next frame / Fast-forward (disabled while a segment load or background preload is in flight)
            bool prevEnabled = GUI.enabled;
            GUI.enabled = prevEnabled && !pm.IsSeekLocked;

            string stepText = pm.SeekStepSeconds.ToString("0.##", CultureInfo.InvariantCulture) + "s";

            var rewindRect = new Rect(curX, y, 58f, h);
            if (GUI.Button(rewindRect, "-" + stepText, _button))
                pm.SeekStep(-1);
            curX += 58f + 4f;

            var prevRect = new Rect(curX, y, 36f, h);
            if (GUI.Button(prevRect, "<|", _button))
                pm.StepFrames(-1);
            curX += 36f + 4f;

            var nextRect = new Rect(curX, y, 36f, h);
            if (GUI.Button(nextRect, "|>", _button))
                pm.StepFrames(1);
            curX += 36f + 4f;

            var forwardRect = new Rect(curX, y, 58f, h);
            if (GUI.Button(forwardRect, "+" + stepText, _button))
                pm.SeekStep(1);
            curX += 58f + (gap * 2f);

            GUI.enabled = prevEnabled;

            // Speed presets (display custom non-preset speeds in the 1x slot; clicking it resets to 1x)
            float[] presets = ReplayPlaybackManager.SpeedPresets;
            bool matchesPreset = false;
            for (int i = 0; i < presets.Length; i++)
            {
                if (Mathf.Abs(pm.PlaybackSpeed - presets[i]) < 0.005f)
                {
                    matchesPreset = true;
                    break;
                }
            }

            for (int i = 0; i < presets.Length; i++)
            {
                float sp = presets[i];
                bool isOneXSlot = Mathf.Abs(sp - ReplayPlaybackManager.DefaultPlaybackSpeed) < 0.005f;
                bool showCustomInSlot = isOneXSlot && !matchesPreset;
                bool active = showCustomInSlot || Mathf.Abs(pm.PlaybackSpeed - sp) < 0.005f;
                float displayedSpeed = showCustomInSlot ? pm.PlaybackSpeed : sp;
                string spLabel = displayedSpeed.ToString("0.##", CultureInfo.InvariantCulture) + "x";
                float bw = (isOneXSlot || spLabel.Length >= 5) ? 50f : 42f;
                var spRect = new Rect(curX, y, bw, h);
                GUIStyle spStyle = showCustomInSlot
                    ? _buttonCustomSpeed
                    : (active ? _buttonActive : _button);
                if (GUI.Button(spRect, spLabel, spStyle))
                    pm.SetSpeed(sp);
                curX += bw + 3f;
            }
            curX += gap * 1.5f;

            // Camera mode toggle
            string camName = GetCameraModeLabel(pm.CameraMode, loc);
            float camW = 108f;
            var camRect = new Rect(curX, y, camW, h);
            if (GUI.Button(camRect, camName, _button))
                pm.CycleCameraMode();

            // Exit button anchored right
            float exitW = 74f;
            var exitRect = new Rect(rect.xMax - exitW, y, exitW, h);
            if (GUI.Button(exitRect, loc.Get("HUD_EXIT"), _exitButton))
                pm.OpenExitConfirm();
        }

        private void DrawExitConfirmDialog(ReplayPlaybackManager pm)
        {
            int prevDepth = GUI.depth;
            GUI.depth = -100;

            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _dimTex);

            float mw = 400f;
            float mh = 164f;
            var modalRect = new Rect((Screen.width - mw) * 0.5f, (Screen.height - mh) * 0.5f, mw, mh);

            GUI.ModalWindow(ExitModalWindowId, modalRect, delegate
            {
                LocalizationService loc = LocalizationService.Instance;
                GUI.DrawTexture(new Rect(0f, 0f, mw, mh), _modalBgTex);
                DrawBorder(new Rect(0f, 0f, mw, mh), new Color(1f, 1f, 1f, 0.28f));

                GUI.Label(new Rect(20f, 18f, mw - 40f, 28f), loc.Get("EXIT_DIALOG_TITLE"), _modalTitle);
                GUI.Label(new Rect(20f, 52f, mw - 40f, 44f), loc.Get("EXIT_DIALOG_BODY"), _modalBody);

                float bw = 152f;
                float bh = 36f;
                float by = mh - bh - 20f;
                if (GUI.Button(new Rect(mw * 0.5f - bw - 10f, by, bw, bh), loc.Get("EXIT_DIALOG_CONFIRM"), _exitButton))
                    pm.Stop(true);
                if (GUI.Button(new Rect(mw * 0.5f + 10f, by, bw, bh), loc.Get("EXIT_DIALOG_CANCEL"), _button))
                    pm.CloseExitConfirm();
            }, string.Empty, GUIStyle.none);

            GUI.depth = prevDepth;
        }

        private static string ResolveCurrentLevelName(ReplayPlaybackManager pm, ReplayManifest manifest)
        {
            if (manifest == null || manifest.segments == null)
                return "";
            int idx = pm.CurrentSegmentIndex;
            if (idx < 0 || idx >= manifest.segments.Count)
                return "";
            SegmentManifest seg = manifest.segments[idx];
            if (seg == null)
                return "";
            if (!string.IsNullOrEmpty(seg.displayName))
                return seg.displayName;
            if (!string.IsNullOrEmpty(seg.machineLevelId))
                return seg.machineLevelId;
            return seg.levelKey ?? "";
        }

        private static string GetCameraModeLabel(ReplayCameraMode mode, LocalizationService loc)
        {
            switch (mode)
            {
                case ReplayCameraMode.FreeOrbit:
                    return loc.Get("HUD_CAM_ORBIT");
                case ReplayCameraMode.Freecam:
                    return loc.Get("HUD_CAM_FREECAM");
                default:
                    return loc.Get("HUD_CAM_ORIGINAL");
            }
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

            _bgTex = MakeSolidTex(new Color(0.06f, 0.08f, 0.11f, 0.86f));
            _trackTex = MakeSolidTex(new Color(1f, 1f, 1f, 0.22f));
            _fillTex = MakeSolidTex(new Color(0.28f, 0.68f, 1f, 0.92f));
            _thumbTex = MakeSolidTex(new Color(0.95f, 0.97f, 1f, 1f));
            _markerTex = MakeSolidTex(new Color(1f, 0.78f, 0.22f, 0.92f));
            _markerHoverTex = MakeSolidTex(new Color(1f, 0.92f, 0.55f, 1f));
            _dimTex = MakeSolidTex(new Color(0f, 0f, 0f, 0.55f));
            _modalBgTex = MakeSolidTex(new Color(0.09f, 0.11f, 0.15f, 0.96f));
            _btnNormalTex = MakeSolidTex(new Color(0.18f, 0.22f, 0.29f, 0.95f));
            _btnActiveTex = MakeSolidTex(new Color(0.20f, 0.50f, 0.84f, 0.98f));
            _btnCustomSpeedTex = MakeSolidTex(new Color(0.84f, 0.44f, 0.12f, 0.98f));
            _btnExitTex = MakeSolidTex(new Color(0.62f, 0.18f, 0.18f, 0.95f));

            _infoLeft = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                richText = true,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false
            };
            _infoLeft.normal.textColor = new Color(0.95f, 0.97f, 1f, 1f);

            _infoRight = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 13,
                alignment = TextAnchor.MiddleRight,
                wordWrap = false
            };
            _infoRight.normal.textColor = new Color(0.84f, 0.90f, 0.98f, 1f);

            _badge = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };

            _tooltip = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 12,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false
            };
            _tooltip.normal.textColor = new Color(1f, 0.96f, 0.82f, 1f);

            _errorText = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false
            };
            _errorText.normal.textColor = new Color(1f, 0.56f, 0.56f, 1f);

            _button = MakeButtonStyle(_btnNormalTex, new Color(0.94f, 0.96f, 1f, 1f), false);
            _buttonActive = MakeButtonStyle(_btnActiveTex, Color.white, true);
            _buttonCustomSpeed = MakeButtonStyle(_btnCustomSpeedTex, Color.white, true);
            _exitButton = MakeButtonStyle(_btnExitTex, Color.white, true);

            _modalTitle = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            _modalTitle.normal.textColor = Color.white;

            _modalBody = new GUIStyle(GUI.skin.label)
            {
                font = _font,
                fontSize = 13,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true
            };
            _modalBody.normal.textColor = new Color(0.86f, 0.90f, 0.95f, 1f);

            _stylesReady = true;
        }

        private GUIStyle MakeButtonStyle(Texture2D bg, Color textColor, bool bold)
        {
            var st = new GUIStyle(GUI.skin.button)
            {
                font = _font,
                fontSize = 12,
                fontStyle = bold ? FontStyle.Bold : FontStyle.Normal,
                alignment = TextAnchor.MiddleCenter,
                wordWrap = false
            };
            st.normal.background = bg;
            st.hover.background = bg;
            st.active.background = bg;
            st.focused.background = bg;
            st.normal.textColor = textColor;
            st.hover.textColor = Color.white;
            st.active.textColor = Color.white;
            return st;
        }

        private static Texture2D MakeSolidTex(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private static void DrawBorder(Rect r, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), Texture2D.whiteTexture);
            GUI.color = prev;
        }

        private static void DestroyTex(ref Texture2D tex)
        {
            if (tex != null)
            {
                Destroy(tex);
                tex = null;
            }
        }
    }
}
