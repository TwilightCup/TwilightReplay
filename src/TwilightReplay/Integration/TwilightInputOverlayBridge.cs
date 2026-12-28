using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Optional runtime soft integration with <c>TwilightInputOverlay</c> (R1.3, R6.7).
    /// Has no compile-time reference to TwilightInputOverlay.dll.
    /// </summary>
    public static class TwilightInputOverlayBridge
    {
        private static bool _applied;

        public static bool IsIntegrated { get; private set; }

        /// <summary>
        /// Scans loaded assemblies for <c>TwilightInputOverlay</c> and patches its
        /// input polling hooks if present. Clean no-op when absent.
        /// </summary>
        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
                return;
            _applied = true;

            Type inputStateType = FindType("TwilightInputOverlay.InputState");
            Type cursorOverlayType = FindType("TwilightInputOverlay.MouseCursorOverlay");

            if (inputStateType == null && cursorOverlayType == null)
            {
                ReplayLog.Info("TwilightReplay: TwilightInputOverlay not detected; overlay sync inactive.");
                return;
            }

            int patched = 0;

            if (inputStateType != null)
            {
                MethodInfo isHeld = AccessTools.Method(inputStateType, "IsHeld", new[] { typeof(KeyCode) });
                if (isHeld != null)
                {
                    harmony.Patch(isHeld, prefix: new HarmonyMethod(typeof(TwilightInputOverlayBridge), nameof(IsHeldPrefix)));
                    patched++;
                }
                else
                {
                    ReplayLog.Warn("TwilightReplay: TwilightInputOverlay.InputState.IsHeld(KeyCode) not found.");
                }
            }

            if (cursorOverlayType != null)
            {
                MethodInfo readMouseDelta = FindSingleParamMethod(cursorOverlayType, "ReadMouseDelta");
                if (readMouseDelta != null)
                {
                    harmony.Patch(readMouseDelta, prefix: new HarmonyMethod(typeof(TwilightInputOverlayBridge), nameof(ReadMouseDeltaPrefix)));
                    patched++;
                }
                else
                {
                    ReplayLog.Warn("TwilightReplay: TwilightInputOverlay.MouseCursorOverlay.ReadMouseDelta not found.");
                }
            }

            IsIntegrated = patched > 0;
            if (IsIntegrated)
                ReplayLog.Info("TwilightReplay: TwilightInputOverlay runtime bridge active (" + patched + " hook(s)).");
        }

        private static Type FindType(string fullName)
        {
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    Type t = assemblies[i].GetType(fullName, false);
                    if (t != null)
                        return t;
                }
                catch
                {
                    // Skip dynamic/uninspectable assemblies.
                }
            }
            return null;
        }

        private static MethodInfo FindSingleParamMethod(Type type, string name)
        {
            MethodInfo[] methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < methods.Length; i++)
            {
                if (methods[i].Name == name && methods[i].GetParameters().Length == 1)
                    return methods[i];
            }
            return null;
        }

        private static bool IsHeldPrefix(KeyCode key, ref bool __result)
        {
            if (!ReplayPlaybackManager.IsPlaying)
                return true;

            ReplayPlaybackManager mgr = ReplayPlaybackManager.Instance;
            __result = mgr != null && InputCaptureUtil.IsKeyHeldForSnapshot(key, mgr.CurrentInputSnapshot);
            return false;
        }

        private static bool ReadMouseDeltaPrefix(ref Vector2 __result)
        {
            if (!ReplayPlaybackManager.IsPlaying)
                return true;

            ReplayPlaybackManager mgr = ReplayPlaybackManager.Instance;
            if (mgr == null || mgr.IsPaused || mgr.ExitConfirmOpen || mgr.IsLoadingSegment || mgr.IsWaitingAtTransitionTail)
            {
                __result = Vector2.zero;
                return false;
            }

            PlayerInputSnapshot inp = mgr.CurrentInputSnapshot;
            if (inp == null)
            {
                __result = Vector2.zero;
                return false;
            }

            float fixedDt = mgr.FixedDeltaTime > 0f ? mgr.FixedDeltaTime : (1f / 60f);
            float dt = Time.deltaTime;
            if (dt <= 0f) dt = Time.unscaledDeltaTime;
            if (dt <= 0f) dt = fixedDt;

            // Scale recorded per-tick mouse delta to match render frame dt and playback speed.
            float scale = Mathf.Clamp((dt / fixedDt) * mgr.PlaybackSpeed, 0f, 4f);
            __result = new Vector2(inp.MouseDeltaX * scale, inp.MouseDeltaY * scale);
            return false;
        }
    }
}
