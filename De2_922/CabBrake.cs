//FILE:		CabBrake.cs

using System.Collections.Generic;
using DV.Simulation.Brake;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Eingriffe der WE2-922 in die Bremse, ohne die Hebel zu bewegen:
	/// Funk nicht betriebsbereit (Start, Warten, Verbindung verloren) oder eben ausgeschaltet = Leitung leer, sie füllt sich erst wieder, wenn
	/// der Funkbetrieb steht oder die Funkfernsteuerung aus ist.
	/// Angleichen (Taster "> 5 bar") = solange gedrückt steigt die Leitung um 0,2 bar in 5 s bis auf 5,5 bar, danach sinkt sie langsam auf 5,0 bar;
	/// die Steuerbehälter aller Fahrzeuge gehen mit, so lösen auch überladene Bremsen.
	/// Lokbremse lösen (Taster L) = solange gedrückt läuft der Bremszylinder der Lok leer, auch gegen die Zusatzbremse.
	/// Ohne Elektrik (Vorgabe) = Leitung leer, der Zugbremshebel bleibt stehen, Angleichen und Lösen gehen nicht. Auch die Hebel legen dann
	/// nur an, das geht immer über die Luft: Den Lösebefehl müsste der Bremsrechner ausführen, und der ist aus. Er gilt, sobald die Elektrik wieder da ist.
	/// Steht der Lokbremshebel auf Lösen, löst sie der Lösezug außen oder eine
	/// zweite Lok, die die Leitung füllt; steht er auf Anlegen, legt sie weiter an (Vorgabe). Ist der Absperrhahn zu, hängt die Lok
	/// nicht an der Leitung: So lässt sie sich abgestellt mitziehen.
	/// Rechnet PhysxSimulationRework die Bremse, geht alles über deren Führerbremsventil (PhysxBrake).
	/// </summary>
	internal sealed class CabBrake
	{
		public static readonly Dictionary<BrakeSystem, CabBrake> All = new();

		// Drücke des Spiels zählen den Luftdruck mit
		private const float Running = 6f, High = 6.5f, Empty = 1.05f;
		private const float RiseRate = 0.2f / 5f, FallRate = (High - Running) / 60f;		// bar je Sekunde (Vorgabe)
		private const float Dump = 150f;					// wie eine Schnellbremsung
		private const float Released = 0.1f;				// bis hier fährt der Zugbremshebel "gelöst"

		private static readonly AccessTools.FieldRef<BrakeSystem, float> reservoir = AccessTools.FieldRefAccess<BrakeSystem, float>("mainReservoirPressureUnsmoothed");

		private readonly BrakeSystem brakes;
		private readonly CabRadio radio;
		private Port? equalize, release;
		private Fuse? electronics;
		private bool vents;
		private float level;						// Zieldruck beim Angleichen, 0 = kein Eingriff
		private bool muted;
		private float held = -1f;					// stärkste Stellung des Lokbremshebels, seit die Elektrik aus ist oder zuletzt gelöst wurde; -1 = Elektrik an
		private const float Filled = 5.5f;				// 4,5 bar Überdruck: Leitung ist gefüllt
		private bool drained;						// am Lösezug gezogen
		private float independent;
		private object? valve;						// Führerbremsventil von PhysxSimulationRework, solange wir es stellen

		public CabBrake(TrainCar car, CabRadio radio)
		{
			brakes = car.brakeSystem;
			this.radio = radio;
			All[brakes] = this;
			brakes.BrakeCylinderReleased += Drain;
		}

		private void Drain() => drained = true;

		public void Remove()
		{
			All.Remove(brakes);
			brakes.BrakeCylinderReleased -= Drain;
			Free();
		}

		public void Connect(SimulationFlow? flow)
		{
			equalize = Find(NewCab.Equalize);
			release = Find(NewCab.BrakeRelease);
			electronics = flow != null && flow.TryGetFuse("fusebox.ELECTRONICS_MAIN", out var fuse) ? fuse : null;
			level = 0f;
			held = -1f;
			Free();

			Port? Find(string id) => flow != null && flow.TryGetPort(id + NewCab.In, out var port) ? port : null;
		}

		/// <summary>Füllt eine andere Lok im Zug die Leitung? Die eigene kann es ohne Elektrik nicht.</summary>
		private bool Supplied()
		{
			if (brakes.brakePipePressure < Filled)
				return false;
			foreach (var other in brakes.brakeset.cars)
				if (other != brakes && other.hasTrainBrake && other.trainBrakeCutout)
					return true;
			return false;
		}

		private bool Dead => electronics != null && !electronics.State;
		private bool Held(Port? port) => port != null && port.Value > 0.5f && !Dead;

		/// <summary>Taster gedrückt oder losgelassen. Als Anschlüsse der Simulation, gerechnet wird beim Host.</summary>
		public void Equalize(bool on) => equalize?.ExternalValueUpdate(on ? 1f : 0f);

		public void Release(bool on)
		{
			release?.ExternalValueUpdate(on ? 1f : 0f);
			if (on && !Dead)
				brakes.ReleaseBrakeCylinderPressure();		// wie der Lösezug außen, mit Geräusch
		}

		/// <summary>Leitung über 5 bar oder Taster gedrückt.</summary>
		public bool Equalizing => Held(equalize) || level > 0f;

		/// <summary>Bremst die Lok, egal ob mit Lok- oder Zugbremse?</summary>
		public bool Applied => brakes.brakeCylinderPressure > 1.15f;

		private bool Runs => brakes.trainBrakeCutout && brakes.trainBrakePosition <= Released;

		/// <summary>Vor jedem Rechenschritt des Zuges, egal welche Mod die Bremse rechnet.</summary>
		private void Begin(float dt)
		{
			if (Mp.IsClient)
				return;
			var set = brakes.brakeset;
			if (Held(release))
			{
				muted = true;
				independent = brakes.independentBrakePosition;
				brakes.independentBrakePosition = 0f;
				brakes.controlReservoirPressureReleased = true;
			}
			if (Dead)
			{
				float lever = brakes.independentBrakePosition;
				held = drained || Supplied() ? lever : Mathf.Max(held, lever);
				muted = true;
				independent = brakes.independentBrakePosition;
				brakes.independentBrakePosition = held;
			}
			else
				held = -1f;
			drained = false;
			vents = radio.Vents || Dead && brakes.trainBrakeCutout;
			if (vents)
			{
				level = 0f;
				if (set.pipePressure <= Empty)
					radio.Vented();
			}
			else if (Held(equalize) && Runs)
			{
				if (level <= 0f)
					level = Mathf.Clamp(set.pipePressure, Running, High);
				if (set.pipePressure >= level - 0.05f)
					level = Mathf.Min(High, level + RiseRate * dt);
			}
			else if (level > 0f)
			{
				level = Mathf.Max(Running, level - FallRate * dt);
				Limit(set, level);
				if (level <= Running)
					level = 0f;
			}

			var other = vents || level > 0f ? PhysxBrake.Valve(brakes) : null;
			if (other != valve)
			{
				if (other == null)
					PhysxBrake.Valve(brakes);		// eine ruhende Leitung aufwecken, damit sie sich wieder füllt
				Free();
				valve = other;
			}
			if (other != null)
				PhysxBrake.Orders[other] = vents ? PhysxBrake.Vent : level - Running;
		}

		private void Free()
		{
			if (valve != null)
				PhysxBrake.Orders.Remove(valve);
			valve = null;
		}

		private void End()
		{
			if (!muted)
				return;
			muted = false;
			brakes.independentBrakePosition = independent;
		}

		/// <summary>Bremsmodell des Spiels, statt des Führerbremsventils. true = das Spiel rechnet normal weiter.</summary>
		private bool Drive(float dt)
		{
			if (Mp.IsClient || valve != null)
				return true;
			var set = brakes.brakeset;
			if (vents)
			{
				if (set.pipePressure > 1f)
				{
					brakes.exhaustMassFlow += BrakeSystem.VentToAtmosphere(dt, ref set.pipePressure, set.pipeVolume, Dump) / dt;
					if (set.pipePressure < Empty)
						set.pipePressure = 1f;
				}
				return false;
			}
			if (level <= 0f || !Runs)
				return true;			// zwischendurch bremsen geht wie immer
			if (set.pipePressure > level)
				brakes.exhaustMassFlow += BrakeSystem.VentToAtmosphere(dt, ref set.pipePressure, set.pipeVolume, BrakeSystemConsts.DUMP_EQ_SPEED_MULTIPLIER, level) / dt;
			else
				Fill(set, dt);
			return false;
		}

		/// <summary>Sinkt die Leitung nach dem Angleichen, dürfen die Steuerbehälter nicht höher stehen, sonst bremst der Zug an.</summary>
		private static void Limit(Brakeset set, float level)
		{
			foreach (var car in set.cars)
			{
				if (car.controlReservoirPressure > level)
					car.controlReservoirPressure = level;
				PhysxBrake.Limit(car, level);
			}
		}

		/// <summary>Luft aus dem Hauptluftbehälter, wie im Führerbremsventil des Spiels.</summary>
		private void Fill(Brakeset set, float dt)
		{
			ref float main = ref reservoir(brakes);
			float over = main - set.pipePressure;
			if (over <= 0f)
				return;
			float own = brakes.mainResVolume, pipe = set.pipeVolume;
			float mass = Mathf.Min(dt * BrakeSystemConsts.MR_TO_BP_EQ_SPEED_MULTIPLIER * over, over * own * pipe / (own + pipe), Mathf.Max(0f, (level - set.pipePressure) * pipe));
			main -= mass / own;
			set.pipePressure += mass / pipe;
			brakes.pipeMassFlow += mass / dt;
		}

		[HarmonyPatch(typeof(Brakeset), "Tick")]
		private static class SetPatch
		{
			[HarmonyPriority(Priority.First)]
			private static void Prefix(Brakeset __instance, float dt)
			{
				foreach (var pair in All)
					if (pair.Key.brakeset == __instance)
						pair.Value.Begin(dt);
			}

			private static void Finalizer(Brakeset __instance)
			{
				foreach (var pair in All)
					if (pair.Key.brakeset == __instance)
						pair.Value.End();
			}
		}

		[HarmonyPatch(typeof(BrakeSystem), "SimulateTrainBrake")]
		private static class DriverPatch
		{
			private static bool Prefix(BrakeSystem __instance, float dt) =>
				All.Count == 0 || !All.TryGetValue(__instance, out var brake) || brake.Drive(dt);
		}
	}
}
