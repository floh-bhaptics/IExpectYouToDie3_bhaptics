using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bhaptics.SDK2;
using MelonLoader;

namespace MyBhapticsTactsuit
{
    public class TactsuitVR
    {
        public bool suitDisabled = true;
        private static ManualResetEvent HeartBeat_mrse = new ManualResetEvent(false);

        // Logging of every played event (can be switched off via MelonPreferences in the mod)
        public static bool LogEvents = false;
        // Event lengths in ms as reported by the Player (only cached once known)
        private static readonly Dictionary<string, int> eventMillis = new Dictionary<string, int>();
        // When each event we started will be finished. The Player only reports an event as playing a
        // moment after Play(), so this avoids re-triggering it every frame in between.
        private static readonly Dictionary<string, DateTime> playingUntil = new Dictionary<string, DateTime>();
        private const int DefaultDurationMillis = 1000;
        private static readonly HashSet<string> reportedMissing = new HashSet<string>();


        public void HeartBeatFunc()
        {
            while (true)
            {
                HeartBeat_mrse.WaitOne();
                int id = BhapticsSDK2.Play("heartbeat");
                if (id < 0) LOG("[ERROR] heartbeat loop: Play returned " + id);
                Thread.Sleep(1000);
            }
        }

        public TactsuitVR()
        {
            LOG("Initializing suit");

            var res = BhapticsSDK2.Initialize("6b185c4bdad4d3bf054d24e6", "I0CgdOTtyOJdMbLQ5ocL");

            suitDisabled = res != 0;
            LOG("Starting HeartBeat thread... " + res);
            if (suitDisabled) LOG("[ERROR] bHaptics initialization failed (" + res + "), events will not play.");
            new Thread(CheckConnection) { IsBackground = true }.Start();
            Thread HeartBeatThread = new Thread(HeartBeatFunc);
            HeartBeatThread.Start();
        }

        public void LOG(string logStr)
        {
            MelonLogger.Msg(logStr);
        }

        // Runs once in the background: logs SDK version, checks app ID / API key and the Player connection.
        private void CheckConnection()
        {
            try
            {
                LOG("bHaptics native library version " + BhapticsSDK2.Version());

                int status = BhapticsSDK2.CheckWorkspace();
                switch (status)
                {
                    case 0:
                    case 100: LOG("bHaptics workspace OK."); break;
                    case 2: LOG("[ERROR] bHaptics: API key is invalid."); break;
                    case 3: LOG("[ERROR] bHaptics: workspace / app ID is invalid."); break;
                    case 4: LOG("[ERROR] bHaptics: workspace has not been deployed in the developer portal."); break;
                    default: LOG("[WARNING] bHaptics: could not check the workspace (status " + status + ")."); break;
                }

                for (int i = 0; i < 30 && !BhapticsSDK2.IsConnected(); i++) Thread.Sleep(500);
                if (BhapticsSDK2.IsConnected())
                {
                    LOG("Connected to the bHaptics Player.");
                    // The Player needs a moment after connecting until it knows the events - wait for that,
                    // then play the startup heartbeat to show the mod is working.
                    for (int i = 0; i < 25 && LookupMillis("heartbeat") <= 0; i++) Thread.Sleep(200);
                    PlaybackHaptics("HeartBeat");
                }
                else LOG("[WARNING] Not connected to the bHaptics Player after 15 s" + (BhapticsSDK2.IsPlayerRunning() ? "." : " (Player doesn't seem to be running)."));
            }
            catch (Exception e)
            {
                LOG("[WARNING] bHaptics connection check failed: " + e.Message);
            }
        }

        // All playback goes through here, so every event gets logged with its result.
        private int PlayEvent(string key, float intensity, float duration, float angle, float shift, bool log = true)
        {
            key = key.ToLower();
            string info = $"'{key}' (intensity {intensity:0.##}, duration {duration:0.##}"
                + (angle != 0f || shift != 0f ? $", angle {angle:0}, shift {shift:0.##})" : ")");

            if (!HasEvent(key))
            {
                lock (reportedMissing)
                {
                    if (reportedMissing.Add(key)) LOG($"[ERROR] Event '{key}' does not exist in the bHaptics project!");
                }
            }

            int id;
            try
            {
                id = BhapticsSDK2.Play(key, intensity, duration, angle, shift);
            }
            catch (Exception e)
            {
                LOG($"[ERROR] Playing {info} threw: {e.Message}");
                return -1;
            }

            if (id >= 0)
            {
                int millis = DurationMillis(key);
                lock (playingUntil) playingUntil[key] = DateTime.UtcNow.AddMilliseconds(millis * Math.Max(duration, 0.01f));
            }

            if (id < 0) LOG($"[ERROR] Playing {info} failed, Play returned {id}" + (suitDisabled ? " (SDK not initialized)" : ""));
            else if (LogEvents && log) LOG($"Play {info} -> request {id}");
            return id;
        }


        // log = false for effects re-triggered in a loop, so they don't flood the log
        public void PlaybackHaptics(String key, float intensity = 1.0f, float duration = 1.0f, bool log = true)
        {
            PlayEvent(key, intensity, duration, 0f, 0f, log);
        }

        public void PlayBackHit(String key, float xzAngle, float yShift)
        {
            // two parameters can be given to the pattern to move it on the vest:
            // 1. An angle in degrees [0, 360] to turn the pattern to the left
            // 2. A shift [-0.5, 0.5] in y-direction (up and down) to move it up or down
            PlayEvent(key, 1f, 1f, xzAngle, yShift);
        }

        // Same pattern names as the IEYTD2 mod: Recoil_L/R on the arm, RecoilVest_L/R on the vest
        public void GunRecoil(bool isRightHand, float intensity = 1.0f)
        {
            string postfix = isRightHand ? "_R" : "_L";
            PlayEvent("Recoil" + postfix, intensity, 1.0f, 0f, 0f);
            PlayEvent("RecoilVest" + postfix, intensity, 1.0f, 0f, 0f);
        }

        public void StartHeartBeat()
        {
            if (LogEvents && !HeartBeat_mrse.WaitOne(0)) LOG("Heartbeat loop started");
            HeartBeat_mrse.Set();
        }

        public void StopHeartBeat()
        {
            if (LogEvents && HeartBeat_mrse.WaitOne(0)) LOG("Heartbeat loop stopped");
            HeartBeat_mrse.Reset();
        }

        // Length of an event in ms, or 0 if the Player doesn't know it (yet)
        private int LookupMillis(string key)
        {
            key = key.ToLower();
            lock (eventMillis) if (eventMillis.TryGetValue(key, out int cached)) return cached;
            int millis;
            try { millis = BhapticsSDK2.GetEventTime(key); } catch { millis = 0; }
            if (millis > 0) lock (eventMillis) eventMillis[key] = millis;
            return millis;
        }

        public bool HasEvent(string key)
        {
            // as long as we're not connected, the Player can't tell us - assume the event exists
            if (!BhapticsSDK2.IsConnected()) return true;
            return LookupMillis(key) > 0;
        }

        public int DurationMillis(string key)
        {
            int millis = LookupMillis(key);
            return millis > 0 ? millis : DefaultDurationMillis;
        }

        // Only the mod's own timer. earlyMillis > 0 reports "done" slightly before the end, for gapless loops.
        public bool IsPlayingTimed(String effect, int earlyMillis = 0)
        {
            lock (playingUntil)
            {
                return playingUntil.TryGetValue(effect.ToLower(), out DateTime until)
                    && DateTime.UtcNow.AddMilliseconds(earlyMillis) < until;
            }
        }

        public bool IsPlaying(String effect)
        {
            string key = effect.ToLower();
            lock (playingUntil)
            {
                if (playingUntil.TryGetValue(key, out DateTime until) && DateTime.UtcNow < until) return true;
            }
            try { return BhapticsSDK2.IsPlaying(key); } catch { return false; }
        }

        // Loops an event until StopLoop() is called with the returned request ID.
        // The interval defaults to the event's own length, so it repeats without a gap.
        public int PlayLoop(string key, float intensity = 1.0f, int interval = 0)
        {
            key = key.ToLower();
            if (interval <= 0) interval = DurationMillis(key);
            int id;
            try { id = BhapticsSDK2.PlayLoop(key, intensity, 1.0f, 0f, 0f, interval); }
            catch (Exception e) { LOG($"[ERROR] Looping '{key}' threw: {e.Message}"); return -1; }
            if (id < 0) LOG($"[ERROR] Looping '{key}' failed, PlayLoop returned {id}");
            else if (LogEvents) LOG($"Loop '{key}' (intensity {intensity:0.##}, every {interval} ms) -> request {id}");
            return id;
        }

        public void StopLoop(int requestId)
        {
            if (requestId < 0) return;
            try { BhapticsSDK2.Stop(requestId); } catch { }
            if (LogEvents) LOG($"Stopped loop request {requestId}");
        }

        public void StopHapticFeedback(String effect)
        {
            lock (playingUntil) playingUntil.Remove(effect.ToLower());
            BhapticsSDK2.Stop(effect.ToLower());
        }

        public void StopAllHapticFeedback()
        {
            lock (playingUntil) playingUntil.Clear();
            StopThreads();
            BhapticsSDK2.StopAll();
        }

        public void StopThreads()
        {
            StopHeartBeat();
        }


    }
}
