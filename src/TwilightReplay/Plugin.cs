using BepInEx;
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
    [BepInDependency("HSRTimer")]
    [BepInDependency("TwilightInputOverlay", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        private Harmony _harmony;
        private GameObject _runtimeHost;
        private bool _settingsSavedSubscribed;

        private void Awake()
        {
            ReplayLog.Attach(Logger);

            ConfigService.Instance.Load();

            LocalizationService.Instance.EnsureDefaultLangFiles(Info != null ? Info.Location : null);
            LocalizationService.Instance.Reload();

            ReplayLibrary.Instance.Refresh();

            _harmony = new Harmony(PluginInfo.PLUGIN_GUID);
            ReplayPatches.Apply(_harmony);
            TwilightInputOverlayBridge.Apply(_harmony);

            _runtimeHost = new GameObject("TwilightReplay.Runtime");
            Object.DontDestroyOnLoad(_runtimeHost);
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
            if (_settingsSavedSubscribed && SettingsPanelTabRegistry.Instance != null)
            {
                SettingsPanelTabRegistry.Instance.SettingsSaved -= OnSettingsSaved;
                _settingsSavedSubscribed = false;
            }
        }
    }
}
