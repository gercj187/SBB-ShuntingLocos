//FILE:		CabFaults.cs

using System;
using System.Collections.Generic;
using System.Linq;
using DV.Damage;
using DV.Simulation.Cars;
using DV.Wheels;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Störungen und Warnungen der WE2-922 für das Diagnosedisplay, mit Fehlercode und Zähler. Läuft an der Lok mit, zählt also auch ohne
	/// Lokführer. Gezählt wird jedes Auftreten bei eingeschalteter Elektronik, bis die Lok repariert ist (alle Bauteile über 99 %).
	/// Die Zähler sind Anschlüsse der Simulation: Speichern und Multiplayer macht damit das Spiel, gezählt wird nur beim Host.
	/// </summary>
	internal sealed class CabFaults
	{
		internal sealed class Fault
		{
			/// <summary>Vierstellige Nummer, gibt es nur einmal. NIE ändern: steht als Anschluss des Zählers im Spielstand.</summary>
			public readonly int Number;
			public readonly string Key, Cause, Help;		// Meldung, Ursache, Abhilfe (Schlüssel der Sprachdateien)
			public readonly string? Part;					// Bauteil für "LSS {0}"
			public readonly bool Severe;
			public readonly Func<CabFaults, bool> Check;
			public Port? Counter;
			public bool Active;
			public float Until;

			public Fault(int number, bool severe, string key, string cause, string help, Func<CabFaults, bool> check, string? part = null)
			{
				Number = number;
				Severe = severe;
				Key = key;
				Cause = "cause." + cause;
				Help = "help." + help;
				Check = check;
				Part = part;
			}

			public string Code => (Severe ? "F" : "W") + Number;
			public int Count => Counter == null ? 0 : Mathf.Clamp(Mathf.RoundToInt(Counter.Value), 0, Most);
		}

		private const int Most = 9999;
		private const float Hold = 1.5f;					// so lange bleibt eine Meldung mindestens stehen
		private const float LowAir = 5f;					// bar
		private const float BatteryLow = 0.25f, BatteryEmpty = 0.1f, BatteryFlat = 0.005f;	// wie die Meldelampe: darunter leuchtet, darunter blinkt sie
		private const float SlideSpeed = 0.56f;				// m/s
		private const float Repaired = 0.99f;

		/// <summary>
		/// Reihenfolge = Reihenfolge auf dem Display. Übertemperatur, Batterie und Fahrmotor folgen den Meldelampen (Vorgabe): leuchtet die
		/// Lampe, kommt die Warnung, blinkt sie, kommt die Störung.
		/// </summary>
		public readonly Fault[] All = Create();

		private static Fault[] Create() => new Fault[]
		{
			new(1204, true, "diag.trafo_critical", "trafo", "trafo", s => s.Hot(MultipleUnitStateObserver.TemperatureState.Critical)),
			new(2310, true, "diag.slip", "slip", "slip", s => s.Slipping),
			new(3106, true, "diag.battery_flat", "battery_flat", "battery_flat", s => s.Flat),
			new(3105, true, "diag.battery_empty", "battery_empty", "battery", s => s.level != null && s.level.Value < BatteryEmpty && !s.Flat),
			new(3211, true, "diag.motors_dead", "motors_dead", "motors_dead", s => s.workingMotors != null && s.workingMotors.Value < 0.5f),
			new(3402, true, "diag.electronics", "electronics", "repair", s => Broken(s.Damage?.electricalPT)),
			new(4201, true, "diag.mechanics", "mechanics", "repair", s => Broken(s.Damage?.mechanicalPT)),
			new(4307, true, "diag.wheels", "wheels", "repair", s => Broken(s.Damage?.wheels)),
			// nur solange das Licht dieser Seite eingeschaltet ist, zählt also jedes Einschalten (Vorgabe)
			new(3501, true, "diag.lamp_front", "lamps", "lamps", s => s.lamps.Broken(true) && s.lights.Wanted(true)),
			new(3502, true, "diag.lamp_rear", "lamps", "lamps", s => s.lamps.Broken(false) && s.lights.Wanted(false)),
			new(7101, true, "diag.remote_mu", "remote_mu", "remote_mu", s => s.radio.Blocked),
			new(5103, true, "diag.air", "air", "air", s => s.car.brakeSystem.mainReservoirPressure - 1f < LowAir),
			new(5210, true, "diag.cutout", "cutout", "cutout", s => s.cutout != null && s.cutout.Value < 0.5f),
			new(6102, true, "diag.sand_empty", "sand_empty", "sand", s => s.sand != null && s.sand.Value < 0.01f),
			new(3251, true, "diag.fuse", "source", "source", s => Off(s.pantographFuse) && Off(s.batteryFuse), "cab.pantograph"),
			new(3252, true, "diag.fuse", "motors", "motors", s => Off(s.motorFuse), "cab.motoramps"),
			new(3253, true, "diag.fuse", "source", "source", s => Off(s.pantographFuse) && Off(s.batteryFuse), "cab.battery"),
			new(1203, false, "diag.trafo_hot", "trafo", "trafo", s => s.Hot(MultipleUnitStateObserver.TemperatureState.Warning) && !s.Hot(MultipleUnitStateObserver.TemperatureState.Critical)),
			new(3104, false, "diag.battery_low", "battery_low", "battery", s => s.level != null && s.level.Value >= BatteryEmpty && s.level.Value < BatteryLow),
			new(6101, false, "diag.sand_low", "sand_low", "sand", s => s.sand != null && s.sand.Value >= 0.01f && s.sand.Value < 0.125f),
			new(3210, false, "diag.motor_dead", "motor_dead", "repair", s => s.workingMotors != null && s.workingMotors.Value > 0.5f && s.workingMotors.Value < 1.5f),
			new(5301, false, "diag.handbrake", "handbrake", "handbrake", s => s.car.brakeSystem.handbrakePosition > 0.05f),
			new(3320, false, "diag.traction_lock", "traction_lock", "traction_lock", s => s.tractionLock != null && s.tractionLock.Value > 0.5f
				&& s.breaker != null && s.breaker.Value > 0.5f && s.throttle != null && s.throttle.Value >= 0.01f),
			new(3310, false, "diag.pantograph", "pantograph", "pantograph", s => s.pantograph != null && s.pantograph.Value < 0.5f && Off(s.batteryFuse)),
		};

		/// <summary>Anschlüsse der Zähler, IDs NIE ändern.</summary>
		public static IEnumerable<string> Counters => Create().Select(f => Id(f.Number));
		private static string Id(int number) => "fault" + number;

		private readonly TrainCar car;
		private readonly CabRadio radio;
		private readonly CabLights lights;
		private readonly CabLamps lamps;
		private readonly DamageController? damage;
		private readonly WheelslipController? slip;
		private readonly WheelSlideTrainsetObserver? slide;
		private readonly MultipleUnitStateObserver? chain;
		private SimulationFlow? flow;
		private Port? level, sand, cutout, pantograph, workingMotors, tractionLock, breaker, throttle;
		private Fuse? electronics, pantographFuse, motorFuse, batteryFuse;
		private float worst = 1f;
		private bool ready;

		/// <summary>Zählt jede Änderung an Meldungen oder Zählern.</summary>
		public int Version { get; private set; }

		public CabFaults(TrainCar car, CabRadio radio, CabLights lights, CabLamps lamps)
		{
			this.lights = lights;
			this.lamps = lamps;
			this.car = car;
			this.radio = radio;
			damage = car.GetComponent<DamageController>();
			chain = car.GetComponent<MultipleUnitStateObserver>();
			slip = car.GetComponentInChildren<WheelslipController>(true);
			slide = car.GetComponent<WheelSlideTrainsetObserver>();
		}

		/// <summary>Anzeige steht auf 0 %, oder die Ladung reicht nicht mehr, um den Hauptschalter einzulegen (Pantograph.CellReady).</summary>
		private bool Flat => level != null && (level.Value < BatteryFlat || level.Value <= 0.01f && breaker != null && breaker.Value < 0.5f);
		private DamageController? Damage => damage != null ? damage : null;
		/// <summary>Dieselbe Quelle wie die Meldelampe: heißeste Lok am MU-Kabel.</summary>
		private bool Hot(MultipleUnitStateObserver.TemperatureState state) => chain != null && (chain.MUChainTemperatureState & state) == state;
		private bool Slipping => slip != null && slip.IsWheelslipping || slide != null && slide.AnyWheelSlidingInTrainset && car.GetAbsSpeed() > SlideSpeed;

		public void Connect(SimulationFlow? sim)
		{
			flow = sim;
			level = Find(ElectricCab.BatteryLevelPort);
			sand = Find("sand.NORMALIZED");
			cutout = Find("brakeCutout.EXT_IN");
			pantograph = Find(ElectricCab.PantographPort);
			tractionLock = Find(ElectricCab.LockPort);
			breaker = Find(ElectricCab.BreakerPort);
			throttle = Find("throttle.EXT_IN");
			workingMotors = Find(ElectricCab.MotorsPort);		// 2, 1 oder 0
			electronics = Fuse("fusebox.ELECTRONICS_MAIN");
			pantographFuse = Fuse("fusebox.ENGINE_STARTER");
			motorFuse = Fuse("fusebox.TM_POWER");
			batteryFuse = Fuse(ElectricCab.BatteryFuse);
			foreach (var f in All)
			{
				f.Counter = Find(Id(f.Number) + NewCab.In);
				f.Active = false;
			}
			ready = false;
			Version++;

			Port? Find(string id) => flow != null && flow.TryGetPort(id, out var port) ? port : null;
			Fuse? Fuse(string id) => flow != null && flow.TryGetFuse(id, out var fuse) ? fuse : null;
		}

		public void Tick()
		{
			if (flow == null)
				return;
			float now = Worst();
			if (ready && now > Repaired && worst <= Repaired)
			{
				foreach (var f in All)
					Write(f, 0);
				Version++;
			}
			worst = now;
			bool power = electronics != null && electronics.State;
			foreach (var f in All)
			{
				bool on = power && f.Check(this);
				if (on)
					f.Until = Time.time + Hold;
				bool active = on || power && f.Active && Time.time < f.Until;
				if (active == f.Active)
					continue;
				f.Active = active;
				// was beim Laden oder Anschließen schon ansteht, wurde früher gezählt
				if (active && ready)
					Write(f, Mathf.Min(f.Count + 1, Most));
				Version++;
			}
			ready = true;
		}

		private static void Write(Fault f, int count)
		{
			if (!Mp.IsClient && f.Counter != null && f.Count != count)
				f.Counter.ExternalValueUpdate(count);
		}

		/// <summary>Zustand des schlechtesten Bauteils, 0 bis 1.</summary>
		private float Worst()
		{
			var d = Damage;
			if (d == null)
				return 1f;
			return Mathf.Min((d.bodyDamage != null && d.bodyDamage.maxHealth > 0f ? d.bodyDamage.currentHealth / d.bodyDamage.maxHealth : 1f), Health(d.wheels), Mathf.Min(Health(d.mechanicalPT), Health(d.electricalPT)));

			static float Health(TrainDamage? part) => part != null ? part.HealthPercentage : 1f;
		}

		private static bool Off(Fuse? fuse) => fuse != null && !fuse.State;
		private static bool Broken(TrainDamage? part) => part != null && part.HealthPercentage < 0.5f;
	}
}
