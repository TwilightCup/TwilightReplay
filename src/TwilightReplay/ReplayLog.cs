using System.Diagnostics;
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
        private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

        /// <summary>
        /// Fast check for whether verbose debug and performance diagnostic logging is enabled.
        /// Callers on hot paths should guard formatting and timing work with this flag.
        /// </summary>
        public static bool IsDebugEnabled
        {
            get
            {
                return _logger != null &&
                       ConfigService.Instance != null &&
                       ConfigService.Instance.Settings.DebugLogging;
            }
        }

        public static void Attach(ManualLogSource logger)
        {
            _logger = logger;
        }

        public static double TicksToMs(long elapsedTicks)
        {
            return elapsedTicks * MsPerTick;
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
            if (IsDebugEnabled)
                _logger.LogInfo("[Debug] " + message);
        }
    }
}
