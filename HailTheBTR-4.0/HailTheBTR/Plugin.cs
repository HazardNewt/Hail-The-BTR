#nullable disable
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.GlobalEvents;
using EFT.UI.Gestures;
using EFT.Vehicle;
using EFT.Vehicle.Vehicles;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Vector3 = UnityEngine.Vector3;

namespace HailTheBTR
{
    [BepInPlugin("com.hazardnewt.hailthebtr", "Hail The BTR", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin instance;
        internal static ConfigEntry<bool> isEnabled;
        internal static ConfigEntry<bool> skipStopWait;
        internal static ConfigEntry<bool> playVoiceLine;
        internal static ConfigEntry<bool> playGesture;
        internal static ConfigEntry<bool> instantSpawn;
        internal static ConfigEntry<float> regularStopSeconds;
        internal static VehicleBase heldVehicle;
        private static ConfigEntry<float> stopSeconds;
        private static ConfigEntry<float> brakeSeconds;
        private static ConfigEntry<float> hailRange;
        private static bool isBraking;
        private static int sightMask;

        private void Awake()
        {
            instance = this;
            sightMask = LayerMask.GetMask("Terrain", "HighPolyCollider");

            isEnabled = AddSetting("1. General", "Enabled", true, "Turns the mod on or off.", 2);
            skipStopWait = AddSetting("1. General", "Skip wait on hailed rides", true, "Don't wait at the next stop after ordering a ride mid-road.", 1);
            stopSeconds = AddSetting("2. Hailing", "Stop seconds", 40f, "How long the BTR waits for you.", 5, new AcceptableValueRange<float>(5f, 120f));
            brakeSeconds = AddSetting("2. Hailing", "Brake seconds", 3f, "How long the BTR takes to slow down.", 4, new AcceptableValueRange<float>(0f, 10f));
            hailRange = AddSetting("2. Hailing", "Hail range", 40f, "How close you must be, in meters.", 3, new AcceptableValueRange<float>(5f, 100f));
            playVoiceLine = AddSetting("2. Hailing", "Play voice line", true, "Your character says 'Stop' when hailing.", 2);
            playGesture = AddSetting("2. Hailing", "Play gesture", true, "Your character does the hand gesture when hailing.", 1);
            instantSpawn = AddSetting("3. Debug", "Instant BTR spawn", false, "Set before loading into a raid. Restart the game after turning it off.", 2, null, true);
            regularStopSeconds = AddSetting("3. Debug", "Regular stop seconds", 0f, "Length of normal stops. 0 uses the game's own time.", 1, new AcceptableValueRange<float>(0f, 120f), true);

            new Harmony("com.hazardnewt.hailthebtr").PatchAll();
        }

        private ConfigEntry<T> AddSetting<T>(string section, string key, T value, string description, int order, AcceptableValueBase range = null, bool advanced = false)
        {
            var attributes = new ConfigurationManagerAttributes { Order = order, IsAdvanced = advanced };
            return Config.Bind(section, key, value, new ConfigDescription(description, range, attributes));
        }

        internal static bool CanHail()
        {
            if (!isEnabled.Value || isBraking || !Singleton<GameWorld>.Instantiated) return false;

            GameWorld world = Singleton<GameWorld>.Instance;
            Player player = world.MainPlayer;
            BtrController btr = world.BtrController;
            Camera camera = Camera.main;

            if (player == null || camera == null || !player.HealthController.IsAlive || player.BtrState != EPlayerBtrState.Outside) return false;
            if (btr == null || btr.BtrVehicle == null || btr.BtrView == null) return false;

            // A held BTR isn't running, so this also blocks hailing twice.
            if (btr.BtrVehicle.BtrState != EBtrState.Running) return false;

            Transform view = btr.BtrView.transform;
            Vector3 toBtr = view.position - player.Transform.position;

            if (toBtr.sqrMagnitude > hailRange.Value * hailRange.Value) return false;
            if (Vector3.Angle(camera.transform.forward, toBtr) > 45f) return false;
            if (!CanSee(camera.transform.position, view)) return false;

            return !btr.BtrVehicle.IsInBlackList(player) && btr.BtrVehicle.CanInteract(player);
        }

        private static bool CanSee(Vector3 eye, Transform view)
        {
            Vector3 middle = view.position + Vector3.up * 1.5f;
            Vector3 length = view.forward * 2.5f;

            return IsPointVisible(eye, middle, view) || IsPointVisible(eye, middle + length, view) || IsPointVisible(eye, middle - length, view);
        }

        private static bool IsPointVisible(Vector3 eye, Vector3 point, Transform view)
        {
            if (!Physics.Linecast(eye, point, out RaycastHit hit, sightMask, QueryTriggerInteraction.Ignore)) return true;

            // Hitting the BTR's own body still counts as seeing it.
            return hit.transform.IsChildOf(view) || (hit.point - point).sqrMagnitude < 4f;
        }

        internal void Hail()
        {
            isBraking = true;
            StartCoroutine(BrakeThenStop(Singleton<GameWorld>.Instance.BtrController.BtrVehicle));
        }

        internal void ResetState()
        {
            StopAllCoroutines();
            isBraking = false;
            heldVehicle = null;
            Taxi.vehicle = null;
        }

        internal static void RefreshDoorMenu()
        {
            if (!Singleton<GameWorld>.Instantiated) return;

            // Rebuild the door menu in case the player is already looking at it.
            Player player = Singleton<GameWorld>.Instance.MainPlayer;
            if (player != null) Traverse.Create(player).Method("UpdateInteractionCast").GetValue();
        }

        private IEnumerator BrakeThenStop(VehicleBase vehicle)
        {
            float fullSpeed = vehicle.moveSpeed;
            float elapsed = 0f;

            // Lower the speed a little on every physics step.
            while (elapsed < brakeSeconds.Value && vehicle != null && vehicle.BtrState == EBtrState.Running)
            {
                vehicle.moveSpeed = Mathf.Lerp(fullSpeed, fullSpeed * 0.05f, elapsed / brakeSeconds.Value);
                elapsed += Time.fixedDeltaTime;
                yield return new WaitForFixedUpdate();
            }

            isBraking = false;

            // The raid may have ended while braking.
            if (vehicle == null || !Singleton<GameWorld>.Instantiated) yield break;

            vehicle.moveSpeed = fullSpeed;

            // The BTR may have reached a normal stop while braking.
            if (vehicle.BtrState != EBtrState.Running) yield break;

            heldVehicle = vehicle;
            FillTaxiDestinations(vehicle);
            vehicle.MovePauseOn(stopSeconds.Value);

            // Give the stop a moment to register.
            yield return new WaitForSeconds(0.2f);
            RefreshDoorMenu();
        }

        private void FillTaxiDestinations(VehicleBase vehicle)
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            BtrController btr = world.BtrController;

            // Prices normally appear only after the BTR's first arrival.
            if (btr.destinationPrices.Count > 0) return;

            PathDestination lastStop = Traverse.Create(vehicle).Field("_currentPathDestination").GetValue<PathDestination>();

            if (lastStop == null) return;

            btr.CalculatePricesToDestination(lastStop, false);

            // The spawn point has no proper name, so leave it off the menu.
            if (lastStop.id == vehicle.CurrentPathConfig.enterPoint)
            {
                string key = $"{world.LocationId}/{lastStop.id}";
                var taxi = Singleton<GlobalConfiguration>.Instance.ServicesData[ETraderServiceType.PlayerTaxi];
                taxi.SubServices = taxi.SubServices.Where(x => x.Id != key).ToArray();
                btr.destinationPrices.Remove(key);
            }

            btr.GetOrUpdateTraderServiceData(world.MainPlayer);
        }
    }

    // BepInEx Configuration Manager reads these fields by name.
    internal sealed class ConfigurationManagerAttributes
    {
        public bool? IsAdvanced;
        public int? Order;
    }

    [HarmonyPatch(typeof(GesturesQuickPanel), nameof(GesturesQuickPanel.ActivateCommand))]
    internal static class HailPatch
    {
        private static void Postfix(ref EPhraseTrigger __result)
        {
            if (__result != EPhraseTrigger.Cooperation || !Plugin.CanHail()) return;

            // Stop the game from handling the cooperation line.
            __result = EPhraseTrigger.PhraseNone;

            Player player = Singleton<GameWorld>.Instance.MainPlayer;
            if (Plugin.playVoiceLine.Value) player.Say(EPhraseTrigger.Stop, true);
            if (Plugin.playGesture.Value) player.ShowGesture(EInteraction.FriendlyGesture);
            Plugin.instance.Hail();
        }
    }

    [HarmonyPatch(typeof(GesturesQuickPanel), nameof(GesturesQuickPanel.Update))]
    internal static class CooperatePromptPatch
    {
        private const string Label = "HAIL THE BTR";
        private static bool isShowing;

        private static void Postfix(GesturesQuickPanel __instance, Dictionary<EPhraseTrigger, int> ____activeCommandsList, Player ____player, TMP_Text ____textField)
        {
            if (____player == null) return;

            if (Plugin.CanHail())
            {
                if (!____activeCommandsList.ContainsKey(EPhraseTrigger.Cooperation)) __instance.SetPhraseActive(EPhraseTrigger.Cooperation, true);
                if (!____activeCommandsList.ContainsKey(EPhraseTrigger.Cooperation)) return;

                // Rank it above other prompts, such as injury callouts.
                ____activeCommandsList[EPhraseTrigger.Cooperation] = 101;
                if (____textField.text != Label) ____textField.text = Label;
                isShowing = true;
            }
            else if (isShowing)
            {
                isShowing = false;

                // Restore the game's own prompt if you're looking at a player.
                __instance.SetPhraseActive(EPhraseTrigger.Cooperation, false);
                __instance.SetPhraseActive(EPhraseTrigger.Cooperation, ____player.InteractablePlayer != null);
            }
        }
    }

    [HarmonyPatch(typeof(VehicleWheelsBase), nameof(VehicleWheelsBase.SnapToSurface))]
    internal static class WheelPatch
    {
        private static bool Prefix(VehicleWheelsBase __instance, float ____targetWheelHeight)
        {
            if (Plugin.heldVehicle == null || ____targetWheelHeight == 0f) return true;

            // Keep the wheel on the ground instead of returning it to its default height.
            Vector3 position = __instance.transform.localPosition;
            position.y = Mathf.Lerp(position.y, ____targetWheelHeight + __instance.heightOffset, __instance.lerpToTargetHeight);
            __instance.transform.localPosition = position;
            return false;
        }
    }

    [HarmonyPatch(typeof(VehicleBase), nameof(VehicleBase.InitPauseOnDestinationPoint))]
    internal static class RegularStopPatch
    {
        private static bool Prefix(VehicleBase __instance)
        {
            if (!Plugin.isEnabled.Value || Plugin.regularStopSeconds.Value <= 0f) return true;

            __instance.MovePauseOn(Plugin.regularStopSeconds.Value);
            return false;
        }
    }

    [HarmonyPatch(typeof(VehicleBase), nameof(VehicleBase.MovePauseOff))]
    internal static class ResumePatch
    {
        private static bool Prefix(VehicleBase __instance, ref bool ____pauseOn, ref float ____pauseDuration, ref float ____tempPauseDuration, ref float ____changeSpeedMultiplier)
        {
            if (Plugin.heldVehicle != __instance) return true;

            Plugin.heldVehicle = null;

            // Unpaid passengers get out, unless they've ordered a ride.
            if (!__instance.IsPaid && Taxi.vehicle != __instance) __instance.ExtractPassengers();

            __instance.BtrState = EBtrState.Running;
            ____pauseOn = false;
            ____pauseDuration = 0f;
            ____tempPauseDuration = 0f;

            // Pull away gently.
            ____changeSpeedMultiplier = 0.1f;

            GlobalEventsController.CreateEvent<BtrPauseMoveEvent>().Invoke(false);
            Plugin.RefreshDoorMenu();
            return false;
        }
    }

    internal static class Taxi
    {
        internal static VehicleBase vehicle;
        internal static string destination;
    }

    [HarmonyPatch(typeof(VehicleBase), nameof(VehicleBase.MoveToDestination))]
    internal static class TaxiOrderPatch
    {
        private static bool Prefix(VehicleBase __instance, string __0)
        {
            if (Plugin.heldVehicle != __instance) return true;

            // Save the trip for the next stop and shorten the wait.
            Taxi.vehicle = __instance;
            Taxi.destination = __0;
            __instance.InitReadyToRide();
            __instance.BtrState = EBtrState.StopPaid;
            return false;
        }
    }

    [HarmonyPatch(typeof(VehicleBase), nameof(VehicleBase.IncomingToDestination))]
    internal static class TaxiStartPatch
    {
        private static void Postfix(VehicleBase __instance, PathDestination __0)
        {
            if (Taxi.vehicle != __instance) return;

            Taxi.vehicle = null;

            // The next stop may already be where the player wanted to go.
            bool arrived = Taxi.destination == __0.id || Taxi.destination.EndsWith("/" + __0.id);

            if (arrived || __instance.VehicleRouteState == EVehicleRouteState.OnDepot) return;

            __instance.IsPaid = true;
            __instance.MoveToDestination(Taxi.destination);
            BtrController.Instance.IsBtrPaid = true;

            // Carry straight on instead of waiting at this stop.
            if (Plugin.skipStopWait.Value) __instance.MovePauseOff();
        }
    }

    [HarmonyPatch(typeof(BtrController), MethodType.Constructor, typeof(GameWorld))]
    internal static class RaidStartPatch
    {
        private static void Prefix(GameWorld __0)
        {
            // Clear anything left over from the last raid.
            Plugin.instance.ResetState();

            if (!Plugin.isEnabled.Value || !Plugin.instantSpawn.Value) return;

            var settings = Singleton<GlobalConfiguration>.Instance.BTRLocalSettings;

            foreach (var entry in settings.ServerMapBTRSettings.ToList())
            {
                if (entry.Value.MapID != __0.LocationId) continue;

                var btrSettings = entry.Value;
                btrSettings.ChanceSpawn = 100;

                var spawnPeriod = btrSettings.SpawnPeriod;
                spawnPeriod.x = 5;
                spawnPeriod.y = 10;
                btrSettings.SpawnPeriod = spawnPeriod;
                settings.ServerMapBTRSettings[entry.Key] = btrSettings;
            }
        }
    }
}