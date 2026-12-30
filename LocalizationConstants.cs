namespace MWC_Localization_Core
{
    /// <summary>
    /// Centralized timing constants for the localization system.
    /// </summary>
    public static class LocalizationConstants
    {
        public const float ARRAY_MONITOR_INTERVAL = 4.0f;                                  // Check arrays every 4 seconds
        public const float ARRAY_MONITOR_STEP_INTERVAL = ARRAY_MONITOR_INTERVAL / 4f;      // Four staggered passes share one full array/proxy monitoring cycle.
        public const float CHAT_MONITOR_INTERVAL = 1.0f;                                   // Reserved cadence for compatible extensions
        public const float FSM_SOURCE_POLL_INTERVAL = 5.0f;                                // Retry unresolved mod integrations
        public const float GUI_MONITOR_RETRY_INTERVAL = 1.0f;                              // Legacy public constant retained for compatibility
    }
}
