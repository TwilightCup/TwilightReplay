using BepInEx.Logging;

namespace TwilightReplay
{
    /// <summary>
    /// Internal logging facade wrapping BepInEx's <see cref="ManualLogSource"/>.
    /// Safely no-ops before <see cref="Attach"/> is called so lower-level
    /// modules can log without requiring Plugin initialization first.
    /// </summary>
    internal static class ReplayLog
    {
        private static ManualLogSource _logger;

        public static void Attach(ManualLogSource logger)
        {
            _logger = logger;
        }

        public static void Info(string message)
        {
            if (_logger != null) _logger.LogInfo(message);
        }

        public static void Warn(string message)
        {
            if (_logger != null) _logger.LogWarning(message);
        }

        public static void Error(string message)
        {
            if (_logger != null) _logger.LogError(message);
        }

        public static void Debug(string message)
        {
            if (_logger != null) _logger.LogDebug(message);
        }
    }
}
