//FILE:		Patches.cs

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DV.CabControls;
using DV.HUD;
using DV.ThingTypes;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>Der Spielstand lässt nur Fahrzeugtypen zu, die Enum.IsDefined kennt – unseren eigenen melden.</summary>
	[HarmonyPatch(typeof(Enum), nameof(Enum.IsDefined))]
	internal static class EnumIsDefinedPatch
	{
		private static bool Prefix(Type enumType, object value, ref bool __result)
		{
			if (enumType != typeof(TrainCarType))
				return true;
			if (!(value is int i && LocoType.IsOurs(i)) && !(value is TrainCarType t && LocoType.IsOurs((int)t)))
				return true;
			__result = true;
			return false;
		}
	}

	/// <summary>Beim Laden der Welt: Namen sicherstellen (die Sprachdateien des Spiels werden erst spät eingelesen).</summary>
	[HarmonyPatch(typeof(CarSpawner), "Awake")]
	internal static class CarSpawnerAwakePatch
	{
		private static void Postfix() => Names.Ensure();
	}

	/// <summary>
	/// Loks an den Bahnhöfen: Alle (die E-Loks nur mit Oberleitungs-Mod) kommen gleichberechtigt überall dazu, wo eine einzelne
	/// DE2 stehen kann. Ob dort Fahrdraht hängt, spielt keine Rolle (Vorgabe): Fast alle Abstellgleise haben keinen.
	/// </summary>
	[HarmonyPatch(typeof(StationLocoSpawner), "Start")]
	internal static class StationLocoSpawnerPatch
	{
		// im Multiplayer spawnt ausschließlich der Host, beim Client bleibt die Liste ungenutzt
		private static void Postfix(StationLocoSpawner __instance, ref int ___nextLocoGroupSpawnIndex)
		{
			var ours = LocoType.Usable.ToArray();
			var groups = __instance.locoTypeGroupsToSpawn;
			if (ours.Length == 0 || groups == null || groups.Count == 0)
				return;
			bool de2 = false;
			foreach (var g in groups)
			{
				if (g?.liveries == null || g.liveries.Count != 1 || g.liveries[0] == null)
					continue;
				if (ours.Contains(g.liveries[0]))
					return;
				de2 |= g.liveries[0].v1 == TrainCarType.LocoShunter;
			}
			if (!de2)
				return;
			foreach (var livery in ours)
				groups.Add(new ListTrainCarTypeWrapper(new List<TrainCarLivery> { livery }));
			// Die erste Lok hat das Spiel schon vorher aus der alten Liste gewürfelt
			___nextLocoGroupSpawnIndex = UnityEngine.Random.Range(0, groups.Count);
			ModLog.Info("Spawn möglich auf " + __instance.name + " (" + __instance.locoSpawnTrackName + "): " + ours.Length + " eigene unter "
				+ groups.Count + " Einträgen");
		}
	}

	/// <summary>
	/// E-Loks: Der Schalter für den Stromabnehmer ist der umgebaute Anlasser. Der Anlasser-Anschluss der Simulation bleibt frei
	/// für "Lok einschalten" des Spiels, deshalb wird der Griff hier von Hand zugeordnet.
	/// </summary>
	[HarmonyPatch(typeof(InteriorControlsManager), "SetBaseControlsReferences")]
	internal static class ElectricControlsPatch
	{
		private static void Postfix(InteriorControlsManager __instance)
		{
			if (!ElectricCab.IsElectric(__instance.Car))
				return;
			var knob = __instance.transform.Find("RightCluster/Starter/C_Starter").gameObject;
			__instance.SetupControl(knob, InteriorControlsManager.ControlType.StarterControl);
			__instance.StartCoroutine(ShowPositions(knob, __instance.transform.Find("DashCluster/FuelCutoff/C_FuelCutoff").gameObject));
		}

		/// <summary>Beim Betreten des Führerstands stehen die Griffe erst in Ruhelage: einmal auf ihre wirkliche Stellung bringen.</summary>
		private static IEnumerator ShowPositions(params GameObject[] controls)
		{
			yield return new WaitForSeconds(0.5f);
			foreach (var go in controls)
				if (go != null && go.GetComponent<ControlImplBase>() is { } control)
					control.SetValue(control.Value);
		}
	}

	/// <summary>Bildschirm-Anzeige der E-Loks: Klick auf Stromabnehmer und Hauptschalter schaltet um.</summary>
	[HarmonyPatch(typeof(LocoHUDObserver), "StarterControlUpdated")]
	internal static class HudPantographPatch
	{
		private static bool Prefix(float value, InteriorControlsManager ___controlsManager)
		{
			if (___controlsManager == null || !ElectricCab.IsElectric(___controlsManager.Car))
				return true;
			if (value > 0.5f && ___controlsManager.TryGetControl(InteriorControlsManager.ControlType.StarterControl, out var control))
				control.controlImplBase.SetValue(control.controlImplBase.Value > 0.5f ? 0f : 1f);
			return false;
		}
	}

	[HarmonyPatch(typeof(LocoHUDObserver), "FuelCutoffUpdated")]
	internal static class HudBreakerPatch
	{
		private static bool Prefix(float value, InteriorControlsManager ___controlsManager)
		{
			if (___controlsManager == null || !ElectricCab.IsElectric(___controlsManager.Car))
				return true;
			if (value > 0.5f && ___controlsManager.TryGetControl(InteriorControlsManager.ControlType.FuelCutoff, out var control))
				control.controlImplBase.Use();
			return false;
		}
	}

	/// <summary>Auch ein offenes Schiebefenster der WE2-922 lässt den Schall ungedämpft herein.</summary>
	[HarmonyPatch(typeof(DV.Openables.DoorsAndWindowsController), nameof(DV.Openables.DoorsAndWindowsController.AnythingOpen))]
	internal static class WindowSoundPatch
	{
		private static void Postfix(DV.Openables.DoorsAndWindowsController __instance, ref bool __result)
		{
			if (!__result && CabExtras.Doors.Count > 0 && CabExtras.Doors.TryGetValue(__instance, out var cab))
				__result = cab.AnyWindowOpen();
		}
	}

	/// <summary>Das Funkgerät steuert die WE2-922 erst nach dem Druck auf den Leuchttaster, und nicht schneller als erlaubt.</summary>
	[HarmonyPatch]
	internal static class RadioCommandPatch
	{
		private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
		{
			foreach (string name in new[] { "UpdateThrottle", "UpdateBrake", "UpdateIndependentBrake", "UpdateReverser", "UpdateSand", "UpdateHorn", "RemoteControllerCouple", "Uncouple" })
				yield return AccessTools.Method(typeof(DV.RemoteControls.RemoteControllerModule), name);
		}

		private static bool Prefix(DV.RemoteControls.RemoteControllerModule __instance, System.Reflection.MethodBase __originalMethod, object[] __args)
		{
			if (!CabExtras.Remotes.TryGetValue(__instance, out var cab))
				return true;
			return cab.Radio.Obeys(__originalMethod.Name == "UpdateThrottle" && __args[0] is float step ? step : 0f);
		}
	}
}
