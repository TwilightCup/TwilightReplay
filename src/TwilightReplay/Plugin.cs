using System;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using HSRTimer;
using UnityEngine;

namespace TwilightReplay
{
    /// <summary>
    /// BepInEx 5 entry point for TwilightReplay. Wires configuration, localization,
    /// replay library, Harmony patches, recording/playback engines, HUD, HSRTimer
    /// settings tab, native menus, optional TwilightInputOverlay bridge, and console commands.
    /// </summary>
    [BepInPlugin(PluginInfo.PLUGIN_GUID, PluginInfo.PLUGIN_NAME, PluginInfo.PLUGIN_VERSION)]
    [BepInDependency(PluginInfo.HSRTIMER_GUID)]
    [BepInDependency("TwilightInputOverlay", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static readonly Version MinHsrTimerVersion = new Version(PluginInfo.MIN_HSRTIMER_VERSION);

        private Harmony _harmony;
        private GameObject _runtimeHost;
        private bool _settingsSavedSubscribed;

        private void Awake()
        {
            ReplayLog.Attach(Logger);

            if (!CheckHsrTimerVersion())
            {
                enabled = false;
                return;
            }

            InitializePlugin();
        }

        private static bool CheckHsrTimerVersion()
        {
            BepInEx.PluginInfo hsrInfo;
            Version installedVersion =
                Chainloader.PluginInfos.TryGetValue(PluginInfo.HSRTIMER_GUID, out hsrInfo)
                && hsrInfo != null
                && hsrInfo.Metadata != null
                    ? hsrInfo.Metadata.Version
                    : null;

            if (IsSupportedHsrTimerVersion(installedVersion))
            {
                return true;
            }

            string foundText = installedVersion != null ? "v" + installedVersion : "unknown/missing";
            ReplayLog.Error(
                "TwilightReplay requires HSRTimer v" + PluginInfo.MIN_HSRTIMER_VERSION +
                " or newer (or dev build 0.0.0), but found " + foundText +
                ". Plugin initialization aborted.");
            return false;
        }

        internal static bool IsSupportedHsrTimerVersion(Version version)
        {
            if (version == null)
            {
                return false;
            }

            // Dev builds of HSRTimer use version 0.0.0 (or 0.0.0.0).
            if (version.Major == 0 && version.Minor == 0 && version.Build <= 0 && version.Revision <= 0)
            {
                return true;
            }

            if (version.Major != MinHsrTimerVersion.Major)
            {
                return version.Major > MinHsrTimerVersion.Major;
            }

            if (version.Minor != MinHsrTimerVersion.Minor)
            {
                return version.Minor > MinHsrTimerVersion.Minor;
            }

            int build = version.Build < 0 ? 0 : version.Build;
            int minBuild = MinHsrTimerVersion.Build < 0 ? 0 : MinHsrTimerVersion.Build;
            return build >= minBuild;
        }

        // Kept non-inlined so Mono does not eagerly JIT HSRTimer 1.11.0+ type/member
        // references during Awake() before CheckHsrTimerVersion() has run.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void InitializePlugin()
        {
            ConfigService.Instance.Load();

            LocalizationService.Instance.EnsureDefaultLangFiles(Info != null ? Info.Location : null);
            LocalizationService.Instance.Reload();

            ReplayLibrary.Instance.Refresh();

            _harmony = new Harmony(PluginInfo.PLUGIN_GUID);
            ReplayPatches.Apply(_harmony);
            TwilightInputOverlayBridge.Apply(_harmony);

            _runtimeHost = new GameObject("TwilightReplay.Runtime");
            UnityEngine.Object.DontDestroyOnLoad(_runtimeHost);
            _runtimeHost.AddComponent<ReplayRecorderManager>();
            _runtimeHost.AddComponent<ReplayPlaybackManager>();
            _runtimeHost.AddComponent<PlaybackHud>();
            _runtimeHost.AddComponent<LevelSelectMenuHook>();

            var tab = new ReplaySettingsTab();
            SettingsPanelTabRegistry.Instance.Register(this, tab);
            SettingsPanelTabRegistry.Instance.SettingsSaved += OnSettingsSaved;
            _settingsSavedSubscribed = true;

            ReplayConsoleCommands.Register();

            ReplayLog.Info("TwilightReplay v" + PluginInfo.PLUGIN_VERSION + " initialized.");
        }

        private void OnSettingsSaved()
        {
            ConfigService.Instance.Save();
        }

        private void OnDestroy()
        {
            if (_settingsSavedSubscribed)
            {
                UnsubscribeSettingsSaved();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void UnsubscribeSettingsSaved()
        {
            if (SettingsPanelTabRegistry.Instance != null)
            {
                SettingsPanelTabRegistry.Instance.SettingsSaved -= OnSettingsSaved;
            }
            _settingsSavedSubscribed = false;
        }
    }
}
