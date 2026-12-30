//FILE:		CabSleep.cs

using DV.CabControls;
using DV.Simulation.Fuses;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Abschaltautomatik der WE2-921 und WE2-922 (Vorgabe): Ist die Elektrik 5 min an, ohne dass der Hauptschalter eingelegt ist, geht alles aus, als wäre die
	/// Lok abgestellt. Der Hebel der Sicherung bleibt dabei oben; erst aus- und wieder einschalten weckt die Lok. Dafür fällt die Sicherung
	/// in der Simulation wirklich, nur der Hebel im Führerstand macht es nicht mit. Der Anschluss merkt sich das für Speichern und Multiplayer.
	/// </summary>
	internal sealed class CabSleep
	{
		private const string ElectronicsFuse = "fusebox.ELECTRONICS_MAIN";
		private const float Delay = 300f;			// Sekunden

		private readonly TrainCar car;
		private Port? asleep, breaker;
		private Fuse? electronics;
		private float since = -1f;					// seit wann ohne Hauptschalter, -1 = gerade nicht

		public CabSleep(TrainCar car) => this.car = car;

		public void Connect(SimulationFlow? flow)
		{
			asleep = flow != null && flow.TryGetPort(NewCab.Asleep + NewCab.In, out var port) ? port : null;
			breaker = flow != null && flow.TryGetPort(ElectricCab.BreakerPort, out var main) ? main : null;
			electronics = flow != null && flow.TryGetFuse(ElectronicsFuse, out var fuse) ? fuse : null;
			since = -1f;
		}

		public void Tick()
		{
			if (asleep == null || breaker == null || electronics == null || Mp.IsClient)
				return;
			if (electronics.State && asleep.Value > 0.5f)
				asleep.ExternalValueUpdate(0f);
			if (!electronics.State || breaker.Value > 0.5f)
			{
				since = -1f;
				return;
			}
			if (since < 0f)
				since = Time.time;
			if (Time.time - since < Delay)
				return;
			since = -1f;
			asleep.ExternalValueUpdate(1f);			// zuerst, damit der Hebel oben bleibt
			electronics.ChangeState(false);
			ModLog.Info(car.ID + ": Elektrik abgeschaltet, 5 min ohne Hauptschalter");
		}

		private static Port? Of(InteractableFuseFeeder feeder)
		{
			if (feeder.fuseId != ElectronicsFuse)
				return null;
			var car = TrainCar.Resolve(feeder.gameObject);
			var flow = car != null && car.SimController != null ? car.SimController.SimulationFlow : null;
			return flow != null && flow.TryGetPort(NewCab.Asleep + NewCab.In, out var port) && port.Value > 0.5f ? port : null;
		}

		/// <summary>Sicherung fällt von selbst: Hebel bleibt oben.</summary>
		[HarmonyPatch(typeof(InteractableFuseFeeder), "PropagateSimValue")]
		private static class StayPatch
		{
			private static bool Prefix(InteractableFuseFeeder __instance, bool newFuseValue) => newFuseValue || Of(__instance) == null;
		}

		/// <summary>Führerstand neu betreten oder Spielstand geladen: Hebel steht noch oben.</summary>
		[HarmonyPatch(typeof(InteractableFuseFeeder), nameof(InteractableFuseFeeder.Init))]
		private static class EnterPatch
		{
			private static void Postfix(InteractableFuseFeeder __instance)
			{
				if (Of(__instance) != null)
					__instance.GetComponent<ControlImplBase>()?.SetValue(1f);
			}
		}

		/// <summary>Von Hand ausgeschaltet: Damit ist die Automatik zurückgesetzt, das nächste Einschalten wirkt wieder.</summary>
		[HarmonyPatch(typeof(InteractableFuseFeeder), "OnControlChange")]
		private static class HandPatch
		{
			private static void Postfix(InteractableFuseFeeder __instance, ValueChangedEventArgs v)
			{
				if (v.newValue <= 0.5f)
					Of(__instance)?.ExternalValueUpdate(0f);
			}
		}
	}
}
