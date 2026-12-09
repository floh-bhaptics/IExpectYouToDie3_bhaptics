using HarmonyLib;
using MelonLoader;
using MyBhapticsTactsuit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

using Il2CppSG.Assets.Code.IEYTD.Haptics;
using Il2CppSG.Assets.Code.IEYTD.InputManagement;
using Il2CppSG.Assets.Code.IEYTD.Interactables;
using Il2CppSG.Assets.Code.IEYTD.PlayerManagement;
using Il2CppSG.Assets.Code.IEYTD.WorldAttributes;
using Il2CppSG.Assets.Code.Quantum.SEA;
using Il2CppSG.Assets.Code.Quantum.MNE;

[assembly: MelonInfo(typeof(IExpectYouToDie3_bhaptics.IExpectYouToDie3_bhaptics), "IExpectYouToDie3_bhaptics", IExpectYouToDie3_bhaptics.IExpectYouToDie3_bhaptics.ModVersion, "Florian Fahrenberger")]
[assembly: AssemblyVersion(IExpectYouToDie3_bhaptics.IExpectYouToDie3_bhaptics.ModVersion)]
[assembly: AssemblyFileVersion(IExpectYouToDie3_bhaptics.IExpectYouToDie3_bhaptics.ModVersion)]
[assembly: MelonGame("Schell Games", "I Expect You To Die 3")]
// Patches are applied one by one in OnInitializeMelon, so a single missing method
// (game update) doesn't take all the other effects down with it.
[assembly: HarmonyDontPatchAll]

// Generic hooks are ported from the IEYTD2 mod (same code base, namespace SG.Phoenix.Assets.Code -> SG.Assets.Code.IEYTD).
// New in IEYTD3: the game has its own controller haptics (HapticsData assets), which are mirrored onto the arms.

namespace IExpectYouToDie3_bhaptics
{
    public class IExpectYouToDie3_bhaptics : MelonMod
    {
        public const string ModVersion = "0.1.0";

        public static TactsuitVR tactsuitVr;

        private static MelonPreferences_Entry<bool> logEvents;
        private static MelonPreferences_Entry<bool> logGameAssets;
        private static MelonPreferences_Entry<bool> mirrorControllerHaptics;
        private static MelonPreferences_Entry<float> controllerHapticsIntensity;
        private static MelonPreferences_Entry<string> ignoredControllerHaptics;
        private static string[] ignoredHapticNames = new string[0];

        // Index 0 = left hand, 1 = right hand (VRHandInput.HandIndex == 1 is the right hand, as in IEYTD2)
        private static readonly VRHandInput[] hands = new VRHandInput[2];
        private static readonly Interactable[] heldBy = new Interactable[2];
        private static readonly bool[] tkActive = new bool[2];
        private static DateTime nextHandSearch = DateTime.MinValue;

        // Controller haptics mirror: throttle per hand, and stay quiet while a specific arm effect (recoil) plays
        private static readonly DateTime[] lastMirror = new DateTime[2];
        private static readonly DateTime[] armEffectUntil = new DateTime[2];
        private const double MirrorMinIntervalMs = 50;
        private static int playerHapticsDepth = 0;

        // Damage over time, tracked between Player.AddDamage and RemoveDamage
        private class ActiveDamage
        {
            public DamageData data;
            public string category;
            public DateTime started;
            public float timeToDeath;
            public DateTime nextPulse = DateTime.MinValue;
            public bool heartbeat;
        }
        // Gas that kills slower than this (e.g. HOT_PoisonGas, a ~5 minute timer) builds up slowly instead of playing nonstop
        private const float LongDamageSeconds = 20f;
        private const float HeartbeatLastSeconds = 60f;
        private const double MaxGasPulsePauseSeconds = 10.0;
        private static readonly Dictionary<string, ActiveDamage> activeDamages = new Dictionary<string, ActiveDamage>();
        private static Player player = null;
        private static DateTime nextDamageCheck = DateTime.MinValue;

        // Set while an Explosive explodes, so a player hit (ExplosionFace) replaces the ambient effect (ExplosionUp)
        private static bool playerHitByExplosion = false;
        private const float AmbientExplosionRange = 15f;

        // Asset names already written to the log (LogGameAssets)
        private static readonly HashSet<string> loggedAssets = new HashSet<string>();

        public override void OnInitializeMelon()
        {
            var category = MelonPreferences.CreateCategory("IExpectYouToDie3_bhaptics");
            logEvents = category.CreateEntry("LogHapticEvents", false, "Log every played bHaptics event and what triggered it (for debugging)");
            logGameAssets = category.CreateEntry("LogGameAssets", false, "On every scene load, log all haptics and damage assets the game has loaded (names to map effects to)");
            mirrorControllerHaptics = category.CreateEntry("MirrorControllerHaptics", true, "Play the game's own controller vibrations on the bHaptics arm sleeves");
            controllerHapticsIntensity = category.CreateEntry("ControllerHapticsIntensity", 1.0f, "Intensity factor for the mirrored controller vibrations (0.1 - 1.0)");
            ignoredControllerHaptics = category.CreateEntry("IgnoredControllerHaptics", "", "Comma-separated (parts of) haptics asset names that should NOT be mirrored to the arms");
            TactsuitVR.LogEvents = logEvents.Value;
            ignoredHapticNames = ignoredControllerHaptics.Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(n => n.ToLower()).ToArray();

            // the startup heartbeat is played by TactsuitVR as soon as the bHaptics Player is connected
            tactsuitVr = new TactsuitVR();
            ApplyPatches();
        }

        private void ApplyPatches()
        {
            int ok = 0, failed = 0;
            foreach (Type type in typeof(IExpectYouToDie3_bhaptics).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0) continue;
                try
                {
                    HarmonyInstance.CreateClassProcessor(type).Patch();
                    ok++;
                }
                catch (Exception e)
                {
                    failed++;
                    LoggerInstance.Warning($"Could not apply {type.Name}: {e.Message}");
                }
            }
            LoggerInstance.Msg($"Applied {ok} patches, {failed} failed.");
        }

        public override void OnUpdate()
        {
            FindHands();
            UpdateTelekinesis(0);
            UpdateTelekinesis(1);
            UpdateDamages();
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            ResetState();
            LogHook($"Scene initialized: {sceneName} ({buildIndex})");
            if (logGameAssets.Value) LogGameAssets(sceneName);
        }

        private static void ResetState()
        {
            for (int i = 0; i < 2; i++)
            {
                if (tkActive[i]) StopTelekinesis(i == 1);
                tkActive[i] = false;
                hands[i] = null;
                heldBy[i] = null;
            }
            activeDamages.Clear();
            player = null;
            playerHapticsDepth = 0;
            tactsuitVr.StopThreads();
        }

        #region Helpers

        // Log what triggered something (hook fired, filtered out, ...), only when logging is enabled
        public static void LogHook(string msg)
        {
            if (TactsuitVR.LogEvents) MelonLogger.Msg("[hook] " + msg);
        }

        private static bool IsAlive(UnityEngine.Object obj)
        {
            try { return obj != null && obj; }
            catch { return false; }
        }

        private static string NameOf(UnityEngine.Object obj) => IsAlive(obj) ? obj.name : "-";

        private static int HandIdx(VRHandInput hand) => hand.HandIndex == 1 ? 1 : 0;

        private static string HandName(int idx) => idx == 1 ? "right" : "left";

        private static void PlayIfNotPlaying(string key, float intensity = 1.0f, float duration = 1.0f)
        {
            if (tactsuitVr.IsPlaying(key)) return;
            tactsuitVr.PlaybackHaptics(key, intensity, duration);
        }

        // A specific arm effect was played on this hand: don't mirror the game's own controller haptics on top of it
        private static void MarkArmEffect(int idx, int millis = 250)
        {
            armEffectUntil[idx] = DateTime.UtcNow.AddMilliseconds(millis);
        }

        private static float CurvePeak(AnimationCurve curve)
        {
            try
            {
                if (curve == null || curve.length == 0) return 1f;
                var keys = curve.keys;
                float peak = 0f;
                for (int i = 0; i < keys.Length; i++) peak = Math.Max(peak, keys[i].value);
                return peak > 0f ? peak : 1f;
            }
            catch { return 1f; }
        }

        // Angle for PlayBackHit: 0 = hit from the front, increasing = turning to the left (90 = left, 270 = right)
        private static float HitAngle(Vector3 impactDirection)
        {
            try
            {
                var cam = Camera.main;
                if (cam == null) return 0f;
                Vector3 forward = cam.transform.forward;
                forward.y = 0f;
                // impactDirection is assumed to be the direction the bullet travels, so the shooter is the other way
                Vector3 toSource = -impactDirection;
                toSource.y = 0f;
                if (forward.sqrMagnitude < 0.0001f || toSource.sqrMagnitude < 0.0001f) return 0f;
                float signed = Vector3.SignedAngle(forward, toSource, Vector3.up); // positive = source to the right
                return (360f - signed) % 360f;
            }
            catch { return 0f; }
        }

        #endregion

        #region Game asset list (the "enum" of haptics and damage types)

        // HapticsData and DamageData are ScriptableObject assets, not enum values. This writes every loaded
        // one to the log once, so all names can be collected by playing through the levels.
        private static void LogGameAssets(string sceneName)
        {
            try
            {
                foreach (var haptics in Resources.FindObjectsOfTypeAll<HapticsData>())
                {
                    if (!IsAlive(haptics) || !loggedAssets.Add("H:" + haptics.name)) continue;
                    MelonLogger.Msg($"[assets] HapticsData '{haptics.name}' (scene {sceneName}): duration {haptics.Duration:0.###} s, " +
                        $"scale {haptics.IntensityScaleFactor:0.##}, curve peak {CurvePeak(haptics.IntensityCurve):0.##}");
                }
                foreach (var damage in Resources.FindObjectsOfTypeAll<DamageData>())
                {
                    if (!IsAlive(damage) || !loggedAssets.Add("D:" + damage.name)) continue;
                    MelonLogger.Msg($"[assets] DamageData '{damage.name}' (scene {sceneName}): category {DamageCategory(damage)}, " +
                        $"haptics '{NameOf(damage.DamageHapticsData)}', time to death {damage.TimeToDeath:0.#} s, text '{SafeFallbackText(damage)}'");
                }
            }
            catch (Exception e)
            {
                MelonLogger.Warning("Could not list game assets: " + e.Message);
            }
        }

        #endregion

        #region Hands and telekinesis

        private static void RememberHand(VRHandInput hand)
        {
            if (!IsAlive(hand)) return;
            hands[HandIdx(hand)] = hand;
        }

        // Fallback if no hook has given us the hands yet: look for them in the scene (at most once a second)
        private static void FindHands()
        {
            if (IsAlive(hands[0]) && IsAlive(hands[1])) return;
            if (DateTime.UtcNow < nextHandSearch) return;
            nextHandSearch = DateTime.UtcNow.AddSeconds(1);
            try
            {
                foreach (var hand in UnityEngine.Object.FindObjectsOfType<VRHandInput>()) RememberHand(hand);
            }
            catch { }
        }

        // Holding something with telekinesis = hand is in TK mode, and the interactable it grabbed is held by this hand
        private static bool IsHoldingWithTK(int idx, out string details)
        {
            details = "";
            var hand = hands[idx];
            if (!IsAlive(hand)) return false;
            bool tkMode = hand.TelekinesisEnabled;
            Interactable item = IsAlive(heldBy[idx]) ? heldBy[idx] : hand.FocusedInteractable;
            bool heldByThisHand = false;
            if (IsAlive(item) && item.isHeld)
            {
                var holder = item.heldHand;
                heldByThisHand = IsAlive(holder) && holder.Pointer == hand.Pointer;
            }
            details = $"TK mode {tkMode}, interactable '{NameOf(item)}', held by this hand {heldByThisHand}";
            return tkMode && heldByThisHand;
        }

        private static void UpdateTelekinesis(int idx)
        {
            bool holding;
            string details;
            try { holding = IsHoldingWithTK(idx, out details); }
            catch
            {
                // hand object went away (scene change)
                hands[idx] = null;
                holding = false;
                details = "hand lost";
            }

            if (holding != tkActive[idx])
            {
                tkActive[idx] = holding;
                LogHook($"Telekinesis {(holding ? "start" : "stop")} with {HandName(idx)} hand ({details})");
                if (!holding) StopTelekinesis(idx == 1);
            }
            if (holding) PlayTelekinesis(idx == 1);
        }

        private static void PlayTelekinesis(bool isRight)
        {
            string key = isRight ? "Telekinesis_R" : "Telekinesis_L";
            // re-trigger shortly before the pattern ends, so the loop has no gap
            if (tactsuitVr.IsPlayingTimed(key, 30)) return;
            tactsuitVr.PlaybackHaptics(key, 1.0f, 1.0f, false);
        }

        private static void StopTelekinesis(bool isRight)
        {
            tactsuitVr.StopHapticFeedback(isRight ? "Telekinesis_R" : "Telekinesis_L");
        }

        private static void Grabbed(Interactable item, VRHandInput hand)
        {
            if (!IsAlive(hand)) return;
            RememberHand(hand);
            int idx = HandIdx(hand);
            heldBy[idx] = item;
            LogHook($"{HandName(idx)} hand grabbed '{NameOf(item)}' (TK mode {hand.TelekinesisEnabled})");
        }

        private static void Released(Interactable item, VRHandInput hand)
        {
            if (!IsAlive(hand)) return;
            int idx = HandIdx(hand);
            if (IsAlive(heldBy[idx]) && IsAlive(item) && heldBy[idx].Pointer != item.Pointer) return;
            heldBy[idx] = null;
            LogHook($"{HandName(idx)} hand released '{NameOf(item)}'");
        }

        // PickUp overrides OnInteract/OnRelease, so both the base class and PickUp are hooked
        [HarmonyPatch(typeof(Interactable), "OnInteract")]
        public class bhaptics_InteractableGrab
        {
            [HarmonyPostfix]
            public static void Postfix(Interactable __instance, VRHandInput hand) => Grabbed(__instance, hand);
        }

        [HarmonyPatch(typeof(PickUp), "OnInteract")]
        public class bhaptics_PickUpGrab
        {
            [HarmonyPostfix]
            public static void Postfix(PickUp __instance, VRHandInput hand) => Grabbed(__instance, hand);
        }

        [HarmonyPatch(typeof(Interactable), "OnRelease")]
        public class bhaptics_InteractableRelease
        {
            [HarmonyPostfix]
            public static void Postfix(Interactable __instance, VRHandInput hand) => Released(__instance, hand);
        }

        [HarmonyPatch(typeof(PickUp), "OnRelease")]
        public class bhaptics_PickUpRelease
        {
            [HarmonyPostfix]
            public static void Postfix(PickUp __instance, VRHandInput hand) => Released(__instance, hand);
        }

        // Only for the log / to find the hands early - the effect itself is driven by UpdateTelekinesis
        [HarmonyPatch(typeof(VRHandInput), "TelekinesisPerformed")]
        public class bhaptics_TelekinesisPerformed
        {
            [HarmonyPostfix]
            public static void Postfix(VRHandInput __instance)
            {
                RememberHand(__instance);
                LogHook($"TelekinesisPerformed on {HandName(HandIdx(__instance))} hand");
            }
        }

        [HarmonyPatch(typeof(VRHandInput), "TelekinesisCancelled")]
        public class bhaptics_TelekinesisCancelled
        {
            [HarmonyPostfix]
            public static void Postfix(VRHandInput __instance)
            {
                RememberHand(__instance);
                LogHook($"TelekinesisCancelled on {HandName(HandIdx(__instance))} hand");
            }
        }

        #endregion

        #region Game's own controller haptics (mirrored to the arms)

        private static bool IsIgnored(string assetName)
        {
            string lower = assetName.ToLower();
            foreach (string part in ignoredHapticNames) if (lower.Contains(part)) return true;
            return false;
        }

        private static void MirrorControllerHaptics(VRHandInput hand, HapticsData data)
        {
            if (!mirrorControllerHaptics.Value || !IsAlive(hand) || !IsAlive(data)) return;
            string name = data.name;
            int idx = HandIdx(hand);
            string via = playerHapticsDepth > 0 ? " (via Player)" : "";

            if (IsIgnored(name)) { LogHook($"Controller haptic '{name}' on {HandName(idx)} hand ignored (IgnoredControllerHaptics){via}"); return; }

            DateTime now = DateTime.UtcNow;
            if (now < armEffectUntil[idx]) return;
            if ((now - lastMirror[idx]).TotalMilliseconds < MirrorMinIntervalMs) return;
            lastMirror[idx] = now;

            float scale = data.IntensityScaleFactor;
            if (scale <= 0f) scale = 1f; // treat as "not set"
            float intensity = Mathf.Clamp(CurvePeak(data.IntensityCurve) * scale * controllerHapticsIntensity.Value, 0.1f, 1f);

            string key = idx == 1 ? "ControllerHaptic_R" : "ControllerHaptic_L";
            float duration = 1f;
            if (data.Duration > 0f) duration = Mathf.Clamp(data.Duration * 1000f / tactsuitVr.DurationMillis(key), 0.2f, 5f);

            LogHook($"Controller haptic '{name}' on {HandName(idx)} hand{via}: duration {data.Duration:0.###} s, scale {data.IntensityScaleFactor:0.##} -> intensity {intensity:0.##}");
            tactsuitVr.PlaybackHaptics(key, intensity, duration, false);
        }

        // Central point where (almost) all of the game's HapticsData end up for a hand
        [HarmonyPatch(typeof(VRHandInput), "RequestHaptics")]
        public class bhaptics_RequestHaptics
        {
            [HarmonyPrefix]
            public static void Prefix(VRHandInput __instance, HapticsData data)
            {
                try
                {
                    RememberHand(__instance);
                    MirrorControllerHaptics(__instance, data);
                }
                catch (Exception e) { LogHook("RequestHaptics hook failed: " + e.Message); }
            }
        }

        // Haptics the game plays for the player as a whole (probably on both controllers) - only tagged in the log
        [HarmonyPatch(typeof(Player), "PlayHapticsData")]
        public class bhaptics_PlayerHapticsData
        {
            [HarmonyPrefix]
            public static void Prefix(Player __instance, HapticsData hapticsData)
            {
                player = __instance;
                playerHapticsDepth++;
                LogHook($"Player.PlayHapticsData '{NameOf(hapticsData)}'");
            }

            [HarmonyPostfix]
            public static void Postfix()
            {
                if (playerHapticsDepth > 0) playerHapticsDepth--;
            }
        }

        #endregion

        #region Player hit

        [HarmonyPatch(typeof(Player), "OnExplosionDamage")]
        public class bhaptics_PlayerExplosionDamage
        {
            [HarmonyPostfix]
            public static void Postfix(Player __instance, Explosive explosive)
            {
                player = __instance;
                playerHitByExplosion = true;
                LogHook($"Player hit by explosion '{NameOf(explosive)}'");
                tactsuitVr.PlaybackHaptics("ExplosionFace");
            }
        }

        [HarmonyPatch(typeof(Player), "OnLaserImpact")]
        public class bhaptics_PlayerLaserImpact
        {
            [HarmonyPostfix]
            public static void Postfix(DamageData damageData)
            {
                LogHook($"Player hit by laser ({NameOf(damageData)})");
                PlayIfNotPlaying("HitByLaser");
            }
        }

        [HarmonyPatch(typeof(Player), "OnPenetratorImpact")]
        public class bhaptics_PlayerPenetratorImpact
        {
            [HarmonyPostfix]
            public static void Postfix(Penetrator penetrator, DamageData damageData)
            {
                LogHook($"Player hit by penetrator '{NameOf(penetrator)}' ({NameOf(damageData)})");
                tactsuitVr.PlaybackHaptics("ArrowPierce");
            }
        }

        [HarmonyPatch(typeof(Player), "OnShotImpact")]
        public class bhaptics_PlayerShotImpact
        {
            [HarmonyPostfix]
            public static void Postfix(Vector3 impactDirection, DamageData damageData)
            {
                float angle = HitAngle(impactDirection);
                LogHook($"Player shot ({NameOf(damageData)}), direction {impactDirection} -> angle {angle:0}");
                tactsuitVr.PlayBackHit("BulletHit", angle, 0f);
            }
        }

        [HarmonyPatch(typeof(Player), "Kill")]
        public class bhaptics_PlayerKill
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                LogHook("Player killed");
                activeDamages.Clear();
                tactsuitVr.StopThreads();
            }
        }

        #endregion

        #region Damage over time

        private static string SafeFallbackText(DamageData data)
        {
            try { return data.DeathDescriptionFallback ?? ""; } catch { return ""; }
        }

        private static bool ContainsAny(string text, params string[] parts)
        {
            foreach (string part in parts) if (text.Contains(part)) return true;
            return false;
        }

        // Damage types are assets, matched by name (IEYTD2 names plus keywords, as names changed between the games)
        private static string DamageCategory(DamageData data)
        {
            string text = (data.name + " " + SafeFallbackText(data)).ToLower();
            // these come with their own impact hooks (OnExplosionDamage, OnShotImpact, OnPenetratorImpact, OnLaserImpact)
            if (ContainsAny(text, "explo", "tnt", "grenade", "bomb", "blown")) return "Explosion";
            if (ContainsAny(text, "laser")) return "Laser";
            if (ContainsAny(text, "shot", "shoot", "bullet", "dart", "arrow", "penetrat")) return "Impact";
            // continuous effects
            if (ContainsAny(text, "gas", "suffoc", "poison", "toxic", "drown", "underwater", "choke")) return "Gas";
            if (ContainsAny(text, "fire", "flame", "burn", "lava", "magma", "heat")) return "Fire";
            if (ContainsAny(text, "electr", "shock", "zap")) return "Electrocution";
            if (ContainsAny(text, "pendulum", "blade", "axe", "saw", "impale", "stab", "crush")) return "Blunt";
            return "Unknown";
        }

        [HarmonyPatch(typeof(Player), "AddDamage")]
        public class bhaptics_PlayerAddDamage
        {
            [HarmonyPostfix]
            public static void Postfix(Player __instance, DamageData damageData)
            {
                if (!IsAlive(damageData)) return;
                player = __instance;
                string name = damageData.name;
                if (activeDamages.ContainsKey(name)) return;

                string category = DamageCategory(damageData);
                float timeToDeath = 0f;
                try { timeToDeath = damageData.TimeToDeath; } catch { }
                var damage = new ActiveDamage { data = damageData, category = category, started = DateTime.UtcNow, timeToDeath = timeToDeath };
                activeDamages[name] = damage;
                LogHook($"Damage added: '{name}' ('{SafeFallbackText(damageData)}', haptics '{NameOf(damageData.DamageHapticsData)}', time to death {timeToDeath:0.#} s) -> category {category}");

                switch (category)
                {
                    case "Gas":
                        if (timeToDeath <= LongDamageSeconds)
                        {
                            damage.heartbeat = true;
                            tactsuitVr.StartHeartBeat();
                        }
                        else LogHook($"Long gas damage '{name}': building up over {timeToDeath:0} s");
                        break;
                    case "Electrocution":
                        tactsuitVr.PlaybackHaptics("Electrocution");
                        break;
                    case "Blunt":
                        tactsuitVr.PlaybackHaptics("AxeHit");
                        break;
                    case "Unknown":
                        MelonLogger.Msg($"Unknown damage type: '{name}' ('{SafeFallbackText(damageData)}')");
                        break;
                }
            }
        }

        [HarmonyPatch(typeof(Player), "RemoveDamage")]
        public class bhaptics_PlayerRemoveDamage
        {
            [HarmonyPostfix]
            public static void Postfix(DamageData damageData)
            {
                if (!IsAlive(damageData)) return;
                if (activeDamages.Remove(damageData.name)) LogHook($"Damage removed: '{damageData.name}'");
                if (!activeDamages.Values.Any(d => d.heartbeat)) tactsuitVr.StopHeartBeat();
            }
        }

        // Continuous effects, and a safety check that the game still has the damage (in case RemoveDamage was missed)
        private static void UpdateDamages()
        {
            if (activeDamages.Count == 0) return;

            if (DateTime.UtcNow >= nextDamageCheck)
            {
                nextDamageCheck = DateTime.UtcNow.AddSeconds(0.5);
                try
                {
                    if (IsAlive(player))
                    {
                        foreach (var key in activeDamages.Keys.ToList())
                        {
                            var d = activeDamages[key].data;
                            if (!IsAlive(d) || !player.HasDamageType(d))
                            {
                                activeDamages.Remove(key);
                                LogHook($"Damage '{key}' is gone");
                            }
                        }
                        if (!activeDamages.Values.Any(d => d.heartbeat)) tactsuitVr.StopHeartBeat();
                    }
                }
                catch { }
            }

            foreach (var damage in activeDamages.Values)
            {
                if (damage.category == "Gas") UpdateGas(damage);
                else if (damage.category == "Fire") PlayIfNotPlaying("FlameThrower");
            }
        }

        // Short gas: nonstop GasDeath (heartbeat started in AddDamage).
        // Long gas: single GasDeath pulses that get stronger and more frequent towards the end, heartbeat for the last minute.
        private static void UpdateGas(ActiveDamage damage)
        {
            if (damage.timeToDeath <= LongDamageSeconds)
            {
                PlayIfNotPlaying("GasDeath");
                return;
            }

            DateTime now = DateTime.UtcNow;
            double elapsed = (now - damage.started).TotalSeconds;
            float progress = Mathf.Clamp01((float)(elapsed / damage.timeToDeath));
            double remaining = damage.timeToDeath - elapsed;

            if (!damage.heartbeat && remaining <= HeartbeatLastSeconds)
            {
                damage.heartbeat = true;
                LogHook($"Gas '{damage.data.name}': {remaining:0} s left, starting heartbeat");
                tactsuitVr.StartHeartBeat();
            }

            if (now < damage.nextPulse || tactsuitVr.IsPlaying("GasDeath")) return;
            float intensity = 0.2f + 0.8f * progress * progress;
            double pause = MaxGasPulsePauseSeconds * (1.0 - progress);
            damage.nextPulse = now.AddSeconds(pause + tactsuitVr.DurationMillis("GasDeath") / 1000.0);
            tactsuitVr.PlaybackHaptics("GasDeath", intensity, 1.0f, false);
        }

        #endregion

        #region Weapons and explosions

        public class ShotState { public int ammo; public bool loaded; }

        [HarmonyPatch(typeof(Shooter), "Shoot")]
        public class bhaptics_ShooterShoot
        {
            [HarmonyPrefix]
            public static void Prefix(Shooter __instance, out ShotState __state)
            {
                __state = new ShotState();
                try
                {
                    __state.ammo = __instance._remainingAmmo;
                    __state.loaded = IsAlive(__instance._loadedProjectile);
                }
                catch { }
            }

            [HarmonyPostfix]
            public static void Postfix(Shooter __instance, ShotState __state)
            {
                try
                {
                    int ammoAfter = __instance._remainingAmmo;
                    bool loadedAfter = IsAlive(__instance._loadedProjectile);
                    // Shoot() is also called on an empty weapon, so only count real shots:
                    // ammo went down, or a loaded projectile was fired. Ammo <= 0 without a projectile pool is taken as "unlimited".
                    bool fired = ammoAfter < __state.ammo || (__state.loaded && !loadedAfter)
                        || (__instance._Ammo <= 0 && !__instance._UseProjectilePool);

                    var item = __instance.GetComponentInParent<Interactable>();
                    var hand = IsAlive(item) ? item.heldHand : null;
                    LogHook($"Shooter '{__instance.name}' Shoot(): ammo {__state.ammo} -> {ammoAfter} (max {__instance._Ammo}), " +
                        $"projectile {__state.loaded} -> {loadedAfter}, fired {fired}, held by {(IsAlive(hand) ? HandName(HandIdx(hand)) : "nobody")}");
                    if (!fired || !IsAlive(hand)) return;

                    int idx = HandIdx(hand);
                    MarkArmEffect(idx);
                    tactsuitVr.GunRecoil(idx == 1);
                }
                catch (Exception e) { LogHook("Shoot hook failed: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(Explosive), "Explode")]
        public class bhaptics_ExplosiveExplode
        {
            [HarmonyPrefix]
            public static void Prefix(Explosive __instance, out bool __state)
            {
                playerHitByExplosion = false;
                __state = false;
                try { __state = !__instance.IsExploded; } catch { }
            }

            [HarmonyPostfix]
            public static void Postfix(Explosive __instance, bool __state)
            {
                // __state: wasn't exploded before (Explode() on an exploded object does nothing)
                if (!__state || playerHitByExplosion) return;
                try
                {
                    var cam = Camera.main;
                    if (cam == null) return;
                    float distance = (cam.transform.position - __instance.transform.position).magnitude;
                    float radius = Math.Max(__instance._ExplosionDamageRadius, 0f);
                    float intensity = 1f - Math.Max(distance - radius, 0f) / AmbientExplosionRange;
                    LogHook($"Explosion '{__instance.name}' at {distance:0.0} m (damage radius {radius:0.0}) -> intensity {intensity:0.##}");
                    if (intensity < 0.1f) return;
                    tactsuitVr.PlaybackHaptics("ExplosionUp", Math.Min(intensity, 1f));
                }
                catch (Exception e) { LogHook("Explode hook failed: " + e.Message); }
            }
        }

        #endregion

        #region Eating, drinking, smoking

        [HarmonyPatch(typeof(Edible), "Eat")]
        public class bhaptics_EatEdible
        {
            [HarmonyPostfix]
            public static void Postfix(Edible __instance)
            {
                LogHook($"Eating '{NameOf(__instance)}'");
                tactsuitVr.PlaybackHaptics("Eating");
            }
        }

        [HarmonyPatch(typeof(Mouth), "OnTriggerEnter")]
        public class bhaptics_EnterMouth
        {
            [HarmonyPostfix]
            public static void Postfix(Collider other)
            {
                string objectName;
                try { objectName = other.attachedRigidbody.name; }
                catch { return; }
                if (objectName.Contains("Cigar"))
                {
                    tactsuitVr.PlaybackHaptics("Smoking");
                }
                else if (ContainsAny(objectName, "Glass", "Bottle", "Cup", "Straw", "Mug", "Flask", "Soda", "Shaker"))
                {
                    tactsuitVr.PlaybackHaptics("Drinking");
                }
                else LogHook($"Something entered the mouth: '{objectName}'");
            }
        }

        #endregion

        #region TEMPORARY: save file debugging (remove before release)

        // Logs the save path and all entries when the game loads the save, and only the changed entries on every save
        private static readonly Dictionary<string, string> lastSaveValues = new Dictionary<string, string>();
        private static bool savePathLogged = false;

        private static void DumpSaveFile(Il2CppSG.Assets.Code.IEYTD.SaveSystem.SaveManager manager, bool onlyChanges)
        {
            try
            {
                if (!savePathLogged || !onlyChanges)
                {
                    MelonLogger.Msg($"[save] Save path: {manager.SavePath}");
                    savePathLogged = true;
                }
                var file = manager.SaveFile;
                if (file == null) { MelonLogger.Msg("[save] No save file loaded"); return; }
                if (!onlyChanges) MelonLogger.Msg($"[save] Save file version {file.SaveFileVersion}, most recent slot {file.MostRecentSaveSlot}");

                var slots = file.SaveSlots;
                if (slots == null) return;
                for (int s = 0; s < slots.Length; s++)
                {
                    var slot = slots[s];
                    if (slot == null || slot.data == null) continue;
                    if (!onlyChanges) MelonLogger.Msg($"[save] Slot {s}: {slot.data.Length} entries, new slot {slot.NewSaveSlot}");
                    foreach (var item in slot.data)
                    {
                        if (item == null) continue;
                        string key = $"{s}|{item.GUID}";
                        string value = item.value;
                        bool known = lastSaveValues.TryGetValue(key, out string old);
                        lastSaveValues[key] = value;
                        if (onlyChanges && known && old == value) continue;
                        MelonLogger.Msg(onlyChanges && known
                            ? $"[save] Slot {s} changed: {item.name} ({item.type}) '{old}' -> '{value}'"
                            : $"[save] Slot {s}: {item.name} ({item.type}) = '{value}' [{item.GUID}]");
                    }
                }
            }
            catch (Exception e) { MelonLogger.Warning("[save] Could not read the save file: " + e.Message); }
        }

        [HarmonyPatch(typeof(Il2CppSG.Assets.Code.IEYTD.SaveSystem.SaveManager), "Load")]
        public class bhaptics_TempSaveLoad
        {
            [HarmonyPostfix]
            public static void Postfix(Il2CppSG.Assets.Code.IEYTD.SaveSystem.SaveManager __instance) => DumpSaveFile(__instance, false);
        }

        [HarmonyPatch(typeof(Il2CppSG.Assets.Code.IEYTD.SaveSystem.SaveManager), "Save")]
        public class bhaptics_TempSaveSave
        {
            [HarmonyPostfix]
            public static void Postfix(Il2CppSG.Assets.Code.IEYTD.SaveSystem.SaveManager __instance) => DumpSaveFile(__instance, true);
        }

        #endregion

        #region Level: SEA (submarine lab)

        [HarmonyPatch(typeof(ShakeAttack), "Shake")]
        public class bhaptics_SeaShake
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                LogHook("SEA: ShakeAttack.Shake");
                PlayIfNotPlaying("Shake");
            }
        }

        [HarmonyPatch(typeof(WaterBreachController), "Breach")]
        public class bhaptics_SeaBreach
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                LogHook("SEA: WaterBreachController.Breach");
                tactsuitVr.PlaybackHaptics("ExplosionUp", 0.8f);
            }
        }

        #endregion

        #region Level: MNE (mine)

        [HarmonyPatch(typeof(CraneDrillBreakController), "KinesiumExplosion")]
        public class bhaptics_MineKinesiumExplosion
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                LogHook("MNE: CraneDrillBreakController.KinesiumExplosion");
                tactsuitVr.PlaybackHaptics("ExplosionUp");
            }
        }

        [HarmonyPatch(typeof(CraneDrillBreakController), "CraneBreaking")]
        public class bhaptics_MineCraneBreaking
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                LogHook("MNE: CraneDrillBreakController.CraneBreaking");
                PlayIfNotPlaying("Shake");
            }
        }

        [HarmonyPatch(typeof(GumBubbleBlower), "PopBubble")]
        public class bhaptics_MineBubblePop
        {
            [HarmonyPostfix]
            public static void Postfix()
            {
                LogHook("MNE: GumBubbleBlower.PopBubble");
                tactsuitVr.PlaybackHaptics("BubblePop");
            }
        }

        #endregion
    }
}