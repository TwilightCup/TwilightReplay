using System;
using System.Reflection;
using HarmonyLib;
using HumanAPI;
using Multiplayer;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// Installs checked Harmony patches for recording capture, <c>Game.Fall</c>
    /// transition safety, playback isolation, and engine side-effect suppression
    /// (Appendix C.1, C.3, C.4).
    /// </summary>
    public static class ReplayPatches
    {
        private static bool _suppressIsRecordingInFall;
        private static bool _applied;

        /// <summary>
        /// Applies all verified TwilightReplay Harmony patches safely.
        /// Missing targets log a warning instead of throwing at startup.
        /// </summary>
        public static void Apply(Harmony harmony)
        {
            if (_applied || harmony == null)
                return;
            _applied = true;

            // ── ReplayRecorder core hooks ──────────────────────────────────
            PatchPostfix(harmony,
                AccessTools.PropertyGetter(typeof(ReplayRecorder), "isRecording"),
                typeof(ReplayPatches), nameof(IsRecordingPostfix), "ReplayRecorder.isRecording");

            PatchPostfix(harmony,
                AccessTools.PropertyGetter(typeof(ReplayRecorder), "isPlaying"),
                typeof(ReplayPatches), nameof(IsPlayingPostfix), "ReplayRecorder.isPlaying");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(ReplayRecorder), "Update", new Type[0]),
                typeof(ReplayPatches), nameof(ReplayRecorderUpdatePrefix), "ReplayRecorder.Update");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(ReplayRecorder), "PostSimulate", new Type[0]),
                typeof(ReplayPatches), nameof(ReplayRecorderPostSimulatePrefix), "ReplayRecorder.PostSimulate");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(ReplayRecorder), "SubmitFrame", new[] { typeof(NetScope), typeof(NetStream), typeof(NetStream) }),
                typeof(ReplayPatches), nameof(ReplayRecorderSubmitFramePrefix), "ReplayRecorder.SubmitFrame");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(ReplayRecorder), "Play", new[] { typeof(NetScope) }),
                typeof(ReplayPatches), nameof(ReplayRecorderPlayPrefix), "ReplayRecorder.Play");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(ReplayRecorder), "Stop", new Type[0]),
                typeof(ReplayPatches), nameof(ReplayRecorderStopAbortPrefix), "ReplayRecorder.Stop");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(ReplayRecorder), "Abort", new Type[0]),
                typeof(ReplayPatches), nameof(ReplayRecorderStopAbortPrefix), "ReplayRecorder.Abort");

            // ── Game lifecycle & Fall suppression (Appendix C.1) ──────────
            MethodInfo gameFall = AccessTools.Method(typeof(Game), "Fall", new[] { typeof(HumanBase), typeof(bool), typeof(bool) });
            if (gameFall != null)
            {
                harmony.Patch(gameFall,
                    prefix: new HarmonyMethod(typeof(ReplayPatches), nameof(GameFallPrefix)),
                    finalizer: new HarmonyMethod(typeof(ReplayPatches), nameof(GameFallFinalizer)));
            }
            else
            {
                ReplayLog.Warn("TwilightReplay: patch target not found: Game.Fall");
            }

            PatchPostfix(harmony,
                AccessTools.Method(typeof(Game), "AfterLoad", new[] { typeof(int), typeof(int) }),
                typeof(ReplayPatches), nameof(GameAfterLoadPostfix), "Game.AfterLoad");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(NetGame), "PreLateUpdate", new Type[0]),
                typeof(ReplayPatches), nameof(NetGamePreLateUpdatePrefix), "NetGame.PreLateUpdate");

            PatchPostfix(harmony,
                AccessTools.Method(typeof(CameraController3), "LateUpdate", new Type[0]),
                typeof(ReplayPatches), nameof(CameraControllerLateUpdatePostfix), "CameraController3.LateUpdate");

            // ── Playback-gated side-effect guards (Appendix C.4) ──────────
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(Level), "LateUpdate", new Type[0]), "Level.LateUpdate");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(FreeRoamCam), "Update", new Type[0]), "FreeRoamCam.Update");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(HumanHead), "PlayBubble", new[] { typeof(float) }), "HumanHead.PlayBubble");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(Game), "ShowPause", new Type[0]),
                typeof(ReplayPatches), nameof(GameShowPausePrefix), "Game.ShowPause");

            PatchPrefix(harmony,
                AccessTools.Method(typeof(MenuSystem), "BindCursor", new[] { typeof(bool) }),
                typeof(ReplayPatches), nameof(MenuSystemBindCursorPrefix), "MenuSystem.BindCursor");

            // Run after other mods' App.PauseLeave prefixes (e.g. TwilightCore preload cleanup)
            // so replay exits can return to the originating screen instead of forcing MainMenu/SubscribedWorkshop.
            MethodInfo appPauseLeave = AccessTools.Method(typeof(App), "PauseLeave", new[] { typeof(bool) });
            if (appPauseLeave != null)
            {
                var prefix = new HarmonyMethod(typeof(ReplayPatches), nameof(AppPauseLeavePrefix));
                prefix.priority = Priority.Last;
                harmony.Patch(appPauseLeave, prefix: prefix);
            }
            else
            {
                ReplayLog.Warn("TwilightReplay: patch target not found: App.PauseLeave");
            }

            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(GameSave), "PassCheckpointCampaign", new[] { typeof(uint), typeof(int), typeof(int) }), "GameSave.PassCheckpointCampaign");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(GameSave), "PassCheckpointEditorPick", new[] { typeof(uint), typeof(int), typeof(int) }), "GameSave.PassCheckpointEditorPick");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(GameSave), "PassCheckpointWorkshop", new[] { typeof(ulong), typeof(int) }), "GameSave.PassCheckpointWorkshop");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(GameSave), "CompleteGame", new[] { typeof(int) }), "GameSave.CompleteGame");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(GameSave), "StartFromBeginning", new Type[0]), "GameSave.StartFromBeginning");

            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(GameProgress), "CustomLevelProgress", new[] { typeof(ulong), typeof(int) }), "GameProgress.CustomLevelProgress");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(Game), "EnterCheckpoint", new[] { typeof(int), typeof(int) }), "Game.EnterCheckpoint");

            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "UnlockAchievement", new[] { typeof(Achievement), typeof(bool), typeof(int) }), "StatsAndAchievements.UnlockAchievement");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "Save", new[] { typeof(bool) }), "StatsAndAchievements.Save");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "PassLevel", new[] { typeof(string), typeof(Human) }), "StatsAndAchievements.PassLevel");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "AddTravel", new[] { typeof(Human), typeof(float) }), "StatsAndAchievements.AddTravel");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "AddClimb", new[] { typeof(Human), typeof(float) }), "StatsAndAchievements.AddClimb");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "IncreaseJumpCount", new[] { typeof(Human) }), "StatsAndAchievements.IncreaseJumpCount");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "AddCarry", new[] { typeof(Human), typeof(float) }), "StatsAndAchievements.AddCarry");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "AddDumpster", new[] { typeof(float) }), "StatsAndAchievements.AddDumpster");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "AddShip", new[] { typeof(float) }), "StatsAndAchievements.AddShip");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "AddDrive", new[] { typeof(float) }), "StatsAndAchievements.AddDrive");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "IncreaseDrownCount", new[] { typeof(Human) }), "StatsAndAchievements.IncreaseDrownCount");
            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(StatsAndAchievements), "IncreaseFallCount", new[] { typeof(Human) }), "StatsAndAchievements.IncreaseFallCount");

            PatchSkipDuringPlayback(harmony, AccessTools.Method(typeof(RatingMenu), "LevelOver", new Type[0]), "RatingMenu.LevelOver");
        }

        private static void PatchPrefix(Harmony harmony, MethodBase target, Type patchType, string methodName, string label)
        {
            if (target == null)
            {
                ReplayLog.Warn("TwilightReplay: patch target not found: " + label);
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(patchType, methodName));
        }

        private static void PatchPostfix(Harmony harmony, MethodBase target, Type patchType, string methodName, string label)
        {
            if (target == null)
            {
                ReplayLog.Warn("TwilightReplay: patch target not found: " + label);
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(patchType, methodName));
        }

        private static void PatchSkipDuringPlayback(Harmony harmony, MethodBase target, string label)
        {
            PatchPrefix(harmony, target, typeof(ReplayPatches), nameof(SkipDuringPlaybackPrefix), label);
        }

        // ── Hook implementations ───────────────────────────────────────────

        private static void IsRecordingPostfix(ref bool __result)
        {
            if (_suppressIsRecordingInFall)
            {
                __result = false;
                return;
            }
            if (ReplayRecorderManager.IsRecordingActive)
                __result = true;
        }

        private static void IsPlayingPostfix(ref bool __result)
        {
            if (ReplayPlaybackManager.IsPlaying)
                __result = true;
        }

        private static bool ReplayRecorderUpdatePrefix()
        {
            if (ReplayRecorderManager.IsRecordingActive || ReplayPlaybackManager.IsPlaying)
                return false;
            return true;
        }

        private static bool ReplayRecorderPostSimulatePrefix()
        {
            if (ReplayPlaybackManager.IsPlaying)
                return false;
            if (ReplayRecorderManager.IsRecordingActive)
            {
                if (ReplayRecorderManager.Instance != null)
                    ReplayRecorderManager.Instance.OnPostSimulateBegin();
                return false;
            }
            return true;
        }

        private static bool ReplayRecorderSubmitFramePrefix(NetScope scope, NetStream full, NetStream events)
        {
            if (ReplayRecorderManager.IsRecordingActive)
            {
                if (ReplayRecorderManager.Instance != null)
                    ReplayRecorderManager.Instance.OnScopeCollected(scope, full, events);
                return false;
            }
            return true;
        }

        private static bool ReplayRecorderPlayPrefix(NetScope scope)
        {
            if (ReplayPlaybackManager.IsPlaying)
            {
                if (ReplayPlaybackManager.Instance != null)
                    ReplayPlaybackManager.Instance.OnPlayScope(scope);
                return false;
            }
            return true;
        }

        private static bool ReplayRecorderStopAbortPrefix()
        {
            // Prevent vanilla aborts/stops from tearing down active TwilightReplay recording or playback.
            if (ReplayRecorderManager.IsRecordingActive || ReplayPlaybackManager.IsPlaying)
                return false;
            return true;
        }

        private static void GameFallPrefix()
        {
            if (ReplayRecorderManager.IsRecordingActive)
                _suppressIsRecordingInFall = true;
        }

        private static void GameFallFinalizer()
        {
            _suppressIsRecordingInFall = false;
        }

        private static void GameAfterLoadPostfix()
        {
            if (ReplayPlaybackManager.Instance != null)
                ReplayPlaybackManager.Instance.OnGameAfterLoad();
        }

        private static void NetGamePreLateUpdatePrefix()
        {
            if (ReplayPlaybackManager.IsPlaying && ReplayPlaybackManager.Instance != null)
                ReplayPlaybackManager.Instance.OnPreLateUpdate();
        }

        private static void CameraControllerLateUpdatePostfix(CameraController3 __instance)
        {
            if (ReplayRecorderManager.IsRecordingActive && ReplayRecorderManager.Instance != null)
                ReplayRecorderManager.Instance.OnCameraLateUpdate(__instance);
        }

        private static bool GameShowPausePrefix()
        {
            if (!ReplayPlaybackManager.IsPlaying)
                return true;

            if (ReplayPlaybackManager.Instance != null)
                ReplayPlaybackManager.Instance.ToggleExitConfirm();
            return false;
        }

        private static bool MenuSystemBindCursorPrefix(MenuSystem __instance)
        {
            if (!ReplayPlaybackManager.IsPlaying || ReplayPlaybackManager.Instance == null)
                return true;

            if (ReplayPlaybackManager.Instance.ShouldUnlockCursor)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
                if (__instance != null && __instance.mouseBlocker != null)
                    __instance.mouseBlocker.SetActive(false);
            }
            else
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                Cursor.SetCursor(Texture2D.blackTexture, Vector2.zero, CursorMode.ForceSoftware);
                if (__instance != null && __instance.mouseBlocker != null)
                    __instance.mouseBlocker.SetActive(true);
            }

            return false;
        }

        private static bool AppPauseLeavePrefix()
        {
            if (ReplayPlaybackManager.Instance != null &&
                ReplayPlaybackManager.Instance.TryHandleCustomPauseLeave())
            {
                return false;
            }
            return true;
        }

        private static bool SkipDuringPlaybackPrefix()
        {
            return !ReplayPlaybackManager.IsPlaying;
        }
    }
}
