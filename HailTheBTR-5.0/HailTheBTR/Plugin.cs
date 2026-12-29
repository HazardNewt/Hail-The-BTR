#nullable disable
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using Dissonance;
using EFT;
using EFT.GlobalEvents;
using EFT.UI.Gestures;
using EFT.Vehicle;
using EFT.Vehicle.Vehicles;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace HailTheBTR
{
    using Vector3 = UnityEngine.Vector3;

    [BepInPlugin("com.hazardnewt.hailthebtr", "Hail The BTR", "1.0.0")]
    public class Plugin : BasePlugin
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
        private static int sightMask;
        private VehicleBase brakingVehicle;
        private float fullSpeed;
        private float brakeElapsed;
        private float refreshTimer;

        public override void Load()
        {
            instance = this;
            sightMask = LayerMask.GetMask(new[] { "Terrain", "HighPolyCollider" });

            isEnabled = AddSetting("1. General", "Enabled", true, "Turns the mod on or off.", 2);
            skipStopWait = AddSetting("1. General", "Skip wait on hailed rides", true, "Don't wait at the next stop after ordering a ride mid-road.", 1);
            stopSeconds = AddSetting("2. Hailing", "Stop seconds", 40f, "How long the BTR waits for you.", 5, new AcceptableValueRange<float>(5f, 120f));
            brakeSeconds = AddSetting("2. Hailing", "Brake seconds", 3f, "How long the BTR takes to slow down.", 4, new AcceptableValueRange<float>(0f, 10f));
            hailRange = AddSetting("2. Hailing", "Hail range", 40f, "How close you must be, in meters.", 3, new AcceptableValueRange<float>(5f, 100f));
            playVoiceLine = AddSetting("2. Hailing", "Play voice line", true, "Your character says 'Stop' when hailing.", 2);
            playGesture = AddSetting("2. Hailing", "Play gesture", true, "Your character does the hand gesture when hailing.", 1);
            instantSpawn = AddSetting("3. Debug", "Instant BTR spawn", false, "Set before loading into a raid. Restart the game after turning it off.", 2, null, true);
            regularStopSeconds = AddSetting("3. Debug", "Regular stop seconds", 0f, "Length of normal stops. 0 uses the game's own time.", 1, new AcceptableValueRange<float>(0f, 120f), true);

            Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log);
            AddComponent<Runner>();

            new HailPatch().Enable();
            new PromptPatch().Enable();
            new WheelPatch().Enable();
            new RegularStopPatch().Enable();
            new ResumePatch().Enable();
            new TaxiOrderPatch().Enable();
            new TaxiStartPatch().Enable();
            new RaidStartPatch().Enable();
            Log.LogInfo("All patches enabled.");
        }
        private void LogDestinations(string stage)
        {
            BtrController btr = Singleton<GameWorld>.Instance.BtrController;
            var taxi = Singleton<GlobalConfiguration>.Instance.ServicesData[ETraderServiceType.PlayerTaxi];
            string prices = string.Join(", ", btr.destinationPrices.ToManagedDictionary().Keys);
            string services = string.Join(", ", taxi.SubServices.Select(x => x.Id));
            LogInfo($"{stage}: prices [{prices}], services [{services}].");
        }

        private ConfigEntry<T> AddSetting<T>(string section, string key, T value, string description, int order, AcceptableValueBase range = null, bool advanced = false)
        {
            var attributes = new ConfigurationManagerAttributes { Order = order, IsAdvanced = advanced };
            return Config.Bind(section, key, value, new ConfigDescription(description, range, attributes));
        }

        internal void LogError(System.Exception error)
        {
            Log.LogError(error);

        }
        internal void LogInfo(string message)
        {
            Log.LogInfo(message);
        }

        internal static bool CanHail()
        {
            return HailBlocker() == null;
        }

        // Returns the reason hailing is blocked, or null if it's allowed.
        internal static string HailBlocker()
        {
            if (!isEnabled.Value) return "mod disabled";
            if (instance.brakingVehicle != null) return "already braking";
            if (!Singleton<GameWorld>.Instantiated) return "no GameWorld";

            GameWorld world = Singleton<GameWorld>.Instance;
            Player player = world.MainPlayer;
            BtrController btr = world.BtrController;
            Camera camera = Camera.main;

            if (player == null) return "no player";
            if (camera == null) return "no camera";
            if (!player.HealthController.IsAlive) return "player dead";
            if (player.BtrState != EPlayerBtrState.Outside) return $"player BTR state is {player.BtrState}";
            if (btr == null) return "no BtrController";
            if (btr.BtrVehicle == null) return "no BtrVehicle";
            if (btr.BtrView == null) return "no BtrView";

            // A held BTR isn't running, so this also blocks hailing twice.
            if (btr.BtrVehicle.BtrState != EBtrState.Running) return $"BTR state is {btr.BtrVehicle.BtrState}";

            Transform view = btr.BtrView.transform;
            Vector3 toBtr = view.position - player.Transform.position;

            if (toBtr.sqrMagnitude > hailRange.Value * hailRange.Value) return $"too far: {toBtr.magnitude} m";
            if (Vector3.Angle(camera.transform.forward, toBtr) > 45f) return "not facing the BTR";
            if (!CanSee(camera.transform.position, view)) return "no line of sight";
            if (btr.BtrVehicle.IsInBlackList(player)) return "player is blacklisted";
            if (!btr.BtrVehicle.CanInteract(player)) return "CanInteract is false";

            return null;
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
            brakingVehicle = Singleton<GameWorld>.Instance.BtrController.BtrVehicle;
            fullSpeed = brakingVehicle.moveSpeed;
            brakeElapsed = 0f;
        }

        internal void ResetState()
        {
            brakingVehicle = null;
            refreshTimer = 0f;
            heldVehicle = null;
            Taxi.vehicle = null;
        }

        internal static void RefreshDoorMenu()
        {
            if (!Singleton<GameWorld>.Instantiated) return;

            // Rebuild the door menu in case the player is already looking at it.
            Player player = Singleton<GameWorld>.Instance.MainPlayer;
            if (player != null) player.UpdateInteractionCast();
        }

        internal void Tick()
        {
            if (refreshTimer > 0f)
            {
                refreshTimer -= Time.fixedDeltaTime;
                if (refreshTimer <= 0f)
                {
                    LogDestinations("After hail");
                    RefreshDoorMenu();
                }
            }

            if (brakingVehicle == null) return;

            // The raid may have ended while braking.
            if (!Singleton<GameWorld>.Instantiated)
            {
                brakingVehicle = null;
                return;
            }

            // Lower the speed a little on every physics step.
            if (brakeElapsed < brakeSeconds.Value && brakingVehicle.BtrState == EBtrState.Running)
            {
                brakingVehicle.moveSpeed = Mathf.Lerp(fullSpeed, fullSpeed * 0.05f, brakeElapsed / brakeSeconds.Value);
                brakeElapsed += Time.fixedDeltaTime;
                return;
            }

            VehicleBase vehicle = brakingVehicle;
            brakingVehicle = null;
            vehicle.moveSpeed = fullSpeed;

            // The BTR may have reached a normal stop while braking.
            if (vehicle.BtrState != EBtrState.Running) return;

            heldVehicle = vehicle;
            FillTaxiDestinations(vehicle);
            vehicle.MovePauseOn(stopSeconds.Value);

            // Give the stop a moment to register.
            refreshTimer = 0.2f;
        }

        private void FillTaxiDestinations(VehicleBase vehicle)
        {
            GameWorld world = Singleton<GameWorld>.Instance;
            BtrController btr = world.BtrController;

            LogDestinations("Before fill");
            LogInfo($"Last stop: {vehicle._currentPathDestination?.id}, enter point: {vehicle.CurrentPathConfig.enterPoint}.");

            // Prices normally appear only after the BTR's first arrival.
            if (btr.destinationPrices.Count > 0) return;

            PathDestination lastStop = vehicle._currentPathDestination;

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

    public class Runner : MonoBehaviour
    {
        public Runner(System.IntPtr pointer) : base(pointer) { }

        private void FixedUpdate()
        {
            try
            {
                Plugin.instance?.Tick();
            }
            catch (System.Exception error)
            {
                Plugin.instance.LogError(error);
            }
        }
    }

    // BepInEx Configuration Manager reads these fields by name.
    internal sealed class ConfigurationManagerAttributes
    {
        public bool? IsAdvanced;
        public int? Order;
    }

    internal class HailPatch : ModulePatch
    {
        // ActivateCommand is inlined into this method, so patch the caller instead.
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(GamePlayerOwner), nameof(GamePlayerOwner.QuickMumbleStart));

        [PatchPrefix]
        private static bool Prefix()
        {
            string blocker = Plugin.HailBlocker();
            Plugin.instance.LogInfo($"QuickMumbleStart called, blocker: {blocker ?? "none"}.");

            // Let the game handle the key as usual.
            if (blocker != null) return true;

            Player player = Singleton<GameWorld>.Instance.MainPlayer;
            if (Plugin.playVoiceLine.Value) player.Say(EPhraseTrigger.Stop, true);
            if (Plugin.playGesture.Value) player.ShowGesture(EInteraction.FriendlyGesture);
            Plugin.instance.Hail();

            // Skip the original, so the cooperation line doesn't play.
            return false;
        }
    }

    internal class PromptPatch : ModulePatch
    {
        private const string Label = "HAIL THE BTR";
        private static bool isShowing;

        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(GesturesQuickPanel), nameof(GesturesQuickPanel.Update));

        [PatchPostfix]
        private static void Postfix(GesturesQuickPanel __instance)
        {
            Player player = __instance._player;

            if (player == null) return;

            var commands = __instance._activeCommandsList;

            if (Plugin.CanHail())
            {
                if (!commands.ContainsKey(EPhraseTrigger.Cooperation)) __instance.SetPhraseActive(EPhraseTrigger.Cooperation, true);
                if (!commands.ContainsKey(EPhraseTrigger.Cooperation)) return;

                // Rank it above other prompts, such as injury callouts.
                commands[EPhraseTrigger.Cooperation] = 101;
                if (__instance._textField.text != Label) __instance._textField.text = Label;
                isShowing = true;
            }
            else if (isShowing)
            {
                isShowing = false;

                // Restore the game's own prompt if you're looking at a player.
                __instance.SetPhraseActive(EPhraseTrigger.Cooperation, false);
                __instance.SetPhraseActive(EPhraseTrigger.Cooperation, player.InteractablePlayer != null);
            }
        }
    }

    internal class WheelPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(VehicleWheelsBase), nameof(VehicleWheelsBase.SnapToSurface));

        [PatchPrefix]
        private static bool Prefix(VehicleWheelsBase __instance)
        {
            if (Plugin.heldVehicle == null || __instance._targetWheelHeight == 0f) return true;

            // Keep the wheel on the ground instead of returning it to its default height.
            Vector3 position = __instance.transform.localPosition;
            position.y = Mathf.Lerp(position.y, __instance._targetWheelHeight + __instance.heightOffset, __instance.lerpToTargetHeight);
            __instance.transform.localPosition = position;
            return false;
        }
    }

    internal class RegularStopPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(VehicleBase), nameof(VehicleBase.InitPauseOnDestinationPoint));

        [PatchPrefix]
        private static bool Prefix(VehicleBase __instance)
        {
            if (!Plugin.isEnabled.Value || Plugin.regularStopSeconds.Value <= 0f) return true;

            __instance.MovePauseOn(Plugin.regularStopSeconds.Value);
            return false;
        }
    }

    internal class ResumePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(VehicleBase), nameof(VehicleBase.MovePauseOff));

        [PatchPrefix]
        private static bool Prefix(VehicleBase __instance)
        {
            if (Plugin.heldVehicle != __instance) return true;

            Plugin.heldVehicle = null;

            // Unpaid passengers get out, unless they've ordered a ride.
            if (!__instance.IsPaid && Taxi.vehicle != __instance) __instance.ExtractPassengers();

            __instance.BtrState = EBtrState.Running;
            __instance._pauseOn = false;
            __instance._pauseDuration = 0f;
            __instance._tempPauseDuration = 0f;

            // Pull away gently.
            __instance._changeSpeedMultiplier = 0.1f;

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

    internal class TaxiOrderPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(VehicleBase), nameof(VehicleBase.MoveToDestination));

        [PatchPrefix]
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


    internal class TaxiStartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(VehicleBase), nameof(VehicleBase.IncomingToDestination));

        [PatchPostfix]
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

    internal class RaidStartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredConstructor(typeof(BtrController), new[] { typeof(GameWorld) });

        [PatchPrefix]
        private static void Prefix(GameWorld __0)
        {
            // Clear anything left over from the last raid.
            Plugin.instance.ResetState();

            if (!Plugin.isEnabled.Value || !Plugin.instantSpawn.Value) return;

            var settings = Singleton<GlobalConfiguration>.Instance.BTRLocalSettings;

            foreach (var entry in settings.ServerMapBTRSettings.ToManagedDictionary())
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