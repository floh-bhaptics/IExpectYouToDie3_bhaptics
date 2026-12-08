using System;
using System.Runtime.InteropServices;
using tact_csharp2;

namespace Bhaptics.SDK2
{
    // Same values as in the old Bhaptics.Tact.dll
    public enum PositionType
    {
        Vest = 0,
        ForearmL = 1,
        ForearmR = 2,
        Head = 3,
        HandL = 4,
        HandR = 5,
        FootL = 6,
        FootR = 7,
        GloveL = 8,
        GloveR = 9
    }

    /// <summary>
    /// Drop-in replacement for the BhapticsSDK2 class of the old Bhaptics.Tact.dll, built on bHaptics'
    /// official P/Invoke wrapper (tact-csharp2, BhapticsSDK2Wrapper.cs) and native library 2.8.2.
    /// The official wrapper marshals the native bools correctly, which the old DLL didn't (IsPlaying was broken).
    /// </summary>
    public static class BhapticsSDK2
    {
        private static string _appId = "";
        private static string _apiKey = "";

        /// <summary>
        /// Starts the connection to the bHaptics Player in the background (returns immediately).
        /// Returns 0 on success, -1 if the native library refused to start.
        /// </summary>
        public static int Initialize(string appId, string apiKey, string defaultConfig = "")
        {
            _appId = appId;
            _apiKey = apiKey;
            return BhapticsSDK2Wrapper.registryAndInit(apiKey, appId, defaultConfig ?? "") ? 0 : -1;
        }

        /// <summary>
        /// Asks the bHaptics server for the workspace's mappings to validate app ID / API key (blocking, web request).
        /// 0 = OK, 100 = not changed, 2 = API key error, 3 = workspace error, 4 = workspace not deployed, 999 = unknown.
        /// </summary>
        public static int CheckWorkspace()
        {
            BhapticsSDK2Wrapper.bHapticsGetHapticMappings(_apiKey, _appId, -1, out int status);
            return status;
        }

        public static string Version()
        {
            try { return Marshal.PtrToStringAnsi(BhapticsSDK2Wrapper.bHapticsGetVersion()) ?? "?"; }
            catch { return "?"; }
        }

        public static bool IsConnected() => BhapticsSDK2Wrapper.wsIsConnected();
        public static bool IsPlayerRunning() => BhapticsSDK2Wrapper.isPlayerRunning();
        public static bool IsDeviceConnected(PositionType position) => BhapticsSDK2Wrapper.isbHapticsConnected((int)position);

        public static int Play(string eventId)
            => BhapticsSDK2Wrapper.play(eventId);

        public static int Play(string eventId, float intensity, float duration, float angleX, float offsetY)
            => BhapticsSDK2Wrapper.playParam(eventId, -1, intensity, duration, angleX, offsetY);

        /// <summary>Repeats the event every <paramref name="interval"/> ms until stopped (or maxCount repeats).</summary>
        public static int PlayLoop(string eventId, float intensity = 1f, float duration = 1f, float angleX = 0f, float offsetY = 0f, int interval = 200, int maxCount = 999999)
            => BhapticsSDK2Wrapper.playLoop(eventId, -1, intensity, duration, angleX, offsetY, interval, maxCount);

        /// <summary>Length of the event in ms (0 or less if the event isn't known to the Player).</summary>
        public static int GetEventTime(string eventId) => BhapticsSDK2Wrapper.getEventTime(eventId);

        public static bool IsPlaying() => BhapticsSDK2Wrapper.isPlaying();
        public static bool IsPlaying(string eventId) => BhapticsSDK2Wrapper.isPlayingByEventId(eventId);
        public static bool IsPlaying(int requestId) => BhapticsSDK2Wrapper.isPlayingByRequestId(requestId);

        public static bool Stop(int requestId) => BhapticsSDK2Wrapper.stop(requestId);
        public static bool Stop(string eventId) => BhapticsSDK2Wrapper.stopByEventId(eventId);
        public static bool StopAll() => BhapticsSDK2Wrapper.stopAll();

        public static void Destroy() => BhapticsSDK2Wrapper.bHapticsShutdown();
    }
}
