//FILE:		CabDesk.cs

using System.Collections;
using System;
using System.Linq;
using DV.CabControls;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Anzeigen beider Pulte der WE2-922: Zeiger, Meldelampen, Leuchttasten (Bildschirme: CabScreens). Die Werte kommen von den unsichtbar
	/// weiterlaufenden Instrumenten und Lampen der DE2, damit Sicherungen, Trägheit und Warntöne wie gewohnt wirken.
	/// </summary>
	internal sealed class CabDesk : MonoBehaviour
	{
		public static readonly string[] Needles = { "Needle_BrakeCylinder", "Needle_BrakePipe", "Needle_MainReservoir", "Needle_Speed" };
		public static readonly string[] Pointers = { "Pointer_LineVoltage", "Pointer_TractiveEffort" };
		/// <summary>Meldelampen ohne Tastenfunktion.</summary>
		public static readonly string[] Lamps =
		{
			"Key_Fan", "Key_Fault", "Key_BatteryVolts", "Key_WheelslipD", "Key_LampsOff", "Key_PantographDown", "Key_HighBeam", "Key_Converter",
			"Key_ParkingBrake", "Lamp_Dimmer", "Key_BrakeApplied",
		};
		public const string BrakeScale = "BrakeScale", Blind = "SunBlind";

		private const float ScaleLength = 448f * 0.000196162f;		// senkrechte Skalen, Meter
		private const float LampTime = 0.1f;

		private readonly Transform[] desks = new Transform[2];
		private readonly Transform[,] needles = new Transform[2, 4], pointers = new Transform[2, 2];
		private readonly Vector3[,] pointerZero = new Vector3[2, 2];
		private readonly Quaternion[] needleZero = new Quaternion[4];
		private Renderer radio = null!;
		private CabExtras? extras;
		private Renderer labels = null!, screen = null!;
		private Renderer[] scaleParts = null!;
		private Renderer[][] keys = null!;
		private Renderer[] diagnosis = null!;

		private static readonly string[] keyNames = Lamps.Concat(new[]
		{
			"Key_CabLight", "Key_Pantograph", "Key_MainBreaker", CabKey.Forward, CabKey.Neutral, CabKey.Reverse, CabKey.Release, CabKey.LightFront, CabKey.LightRear, CabKey.FarLight, CabKey.Horn, CabKey.Equalize, CabKey.LampTest, "Key_Sand",
		}).ToArray();

		private Indicator cylinder = null!, pipe = null!, reservoir = null!, speed = null!, volts = null!, amps = null!;
		private LampControl hot = null!, offline = null!, battery = null!, slip = null!;

		private TrainCar? car;
		private SimulationFlow? flow;
		private Pantograph? bow;
		private Port? rpm, level, frontLight, rearLight, sander, dash, horn, reverser, cabLight, pantograph, breaker, workingMotors, alarm;
		private Fuse? electronics, motors, pantographFuse, batteryFuse;
		private float next;

		private void Awake()
		{
			desks[0] = transform.Find(NewCab.Desk1);
			desks[1] = transform.Find(NewCab.Desk2);
			for (int d = 0; d < 2; d++)
			{
				for (int i = 0; i < Needles.Length; i++)
				{
					needles[d, i] = desks[d].Find(Needles[i]);
					needleZero[i] = needles[d, i].localRotation;
				}
				for (int i = 0; i < Pointers.Length; i++)
				{
					pointers[d, i] = desks[d].Find(Pointers[i]);
					pointerZero[d, i] = pointers[d, i].localPosition;
				}
			}
			radio = desks[0].Find(CabKey.Radio + "/C_Key/De2_922_Model").GetComponent<Renderer>();
			labels = transform.Find("De2_922_" + NewCab.Labels).GetComponent<Renderer>();
			screen = transform.Find("De2_922_" + NewCab.Screen).GetComponent<Renderer>();
			scaleParts = desks.SelectMany(d => Needles.Concat(Pointers).Select(n => d.Find(n).GetComponent<Renderer>()))
				.Concat(GetComponentsInChildren<Renderer>(true).Where(r => r.name == BrakeScale)).ToArray();
			keys = keyNames.Select(n => desks.Select(d => Key(d, n)).ToArray()).ToArray();

			diagnosis = CabKey.Diagnosis.Select(n => Key(desks[0], n)).ToArray();

			cylinder = Gauge("BrakeCylinder/I_BrakeCylinder");
			pipe = Gauge("BrakePipe/I_BrakePipe");
			reservoir = Gauge("BrakeMainReservoir/I_BrakeMainReservoir");
			speed = Gauge("Speedometer/I_Speedometer");
			volts = Gauge("Tachometer/I_Tachometer");
			amps = Gauge("Ammeter/I_Ammeter");
			hot = Lamp("GaugeCluster/TMTemperature/L_TMTemperature");
			battery = Lamp("GaugeCluster/Oil/L_Oil");
			offline = Lamp("DashCluster/TMOffline/L_TMOffline");
			slip = Lamp("DashCluster/Wheelslip/L_Wheelslip");

			Indicator Gauge(string path) => transform.Find("GaugeCluster/" + path).GetComponent<Indicator>();
			LampControl Lamp(string path) => transform.Find(path).GetComponent<LampControl>();
		}

		/// <summary>Leuchtfeld einer Taste: Meldelampe, Taste oder das umgezogene Bedienteil "Sanden".</summary>
		private Renderer Key(Transform desk, string name)
		{
			var t = name == "Key_Sand"
				? (desk == desks[0] ? transform.Find("DashCluster/Sander") : desk.Find("Sander")).Find("C_Sander/De2_922_Model")
				: desk.Find(name + "/C_Key/De2_922_Model") ?? desk.Find(name);
			return t.GetComponent<Renderer>();
		}

		private void Connect()
		{
			if (car == null)
				car = TrainCar.Resolve(gameObject);
			var sim = car != null && car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim == flow)
				return;
			flow = sim;
			bow = car != null ? car.GetComponentInChildren<Pantograph>(true) : null;
			rpm = Find("de.RPM_NORMALIZED");
			level = Find(ElectricCab.BatteryLevelPort);
			frontLight = Find("headlightsControlFront.EXT_IN");
			rearLight = Find("headlightsControlRear.EXT_IN");
			sander = Find("sander.CONTROL_EXT_IN");
			dash = Find("dashLightControl.EXT_IN");
			extras = car != null ? car.GetComponent<CabExtras>() : null;
			horn = Find("hornControl.EXT_IN");
			reverser = Find("reverser.CONTROL_EXT_IN");
			cabLight = Find("cabLightControl.EXT_IN");
			pantograph = Find(ElectricCab.PantographPort);
			breaker = Find(ElectricCab.BreakerPort);
			workingMotors = Find(ElectricCab.MotorsPort);		// 0 = beide ausgefallen, dann blinkt die Meldelampe
			alarm = Find(ElectricCab.AlarmPort);
			electronics = Fuse("fusebox.ELECTRONICS_MAIN");
			motors = Fuse("fusebox.TM_POWER");
			pantographFuse = Fuse("fusebox.ENGINE_STARTER");
			batteryFuse = Fuse(ElectricCab.BatteryFuse);

			Port? Find(string id) => flow != null && flow.TryGetPort(id, out var port) ? port : null;
			Fuse? Fuse(string id) => flow != null && flow.TryGetFuse(id, out var fuse) ? fuse : null;
		}

		private void Update()
		{
			// Druckanzeigen des Spiels zählen den Luftdruck mit (1 bar = leer)
			Turn(0, (cylinder.Value - 1f) / 6f, 280f);
			Turn(1, (pipe.Value - 1f) / 12f, 270f);
			Turn(2, (reservoir.Value - 1f) / 12f, 270f);
			Turn(3, speed.Value / 80f, 244f);
			float effort = bow != null && bow.FullCurrent > 1f ? Mathf.Clamp(amps.Value / bow.FullCurrent, -1f, 1f) : 0f;
			Slide(0, Mathf.Clamp01(volts.Value / 2000f) * ScaleLength);
			Slide(1, effort * ScaleLength / 2f);

			if (Time.time < next)
				return;
			next = Time.time + LampTime;
			Connect();
			bool power = electronics?.State ?? false;
			// Instrumentenlicht: kein eigener Schalter mehr, geht mit der Elektrik an
			if (dash != null && dash.Value < 0.5f)
				dash.ExternalValueUpdate(1f);
			var rest = power ? NewCab.LabelsLight : NewCab.LabelsDark;
			// Lampentest: alle Meldelampen und Leuchttasten, solange die Taste gedrückt ist (Vorgabe)
			bool test = power && extras != null && extras.Testing;
			Set(radio, test || extras != null && extras.Radio.ButtonLit ? NewCab.LabelsLit : rest);
			Set(labels, rest);
			foreach (var r in scaleParts)
				Set(r, rest);
			Set(screen, rest);		// Rahmentasten; die Bildfläche selbst deckt CabScreens ab
			foreach (var r in diagnosis)
				Set(r, rest);
			for (int i = 0; i < keyNames.Length; i++)
			{
				for (int d = 0; d < 2; d++)
					Set(keys[i][d], test || power && Lit(keyNames[i], d == 1) ? NewCab.LabelsLit : rest);
			}
		}

		/// <summary>Auf Pult 2 sitzt der Lokführer andersherum: vorwärts und rückwärts, Licht vorn und hinten sind dort vertauscht.</summary>
		private bool Lit(string key, bool turned) => (turned ? CabKey.Opposite(key) : key) switch
		{
			"Key_Fan" => hot.IsOn,
			"Key_Fault" => workingMotors != null && workingMotors.Value < 0.5f ? Mathf.Repeat(Time.time, 1f) < 0.5f : offline.IsOn || Value(alarm) > 0.5f,
			"Key_BatteryVolts" => battery.IsOn,
			"Key_WheelslipD" => slip.IsOn,
			"Key_LampsOff" => motors != null && !motors.State,
			"Key_PantographDown" => pantographFuse != null && !pantographFuse.State && !OnBattery,
			"Key_HighBeam" => Value(frontLight) > 0.9f || Value(rearLight) > 0.9f,
			"Key_Converter" => Value(rpm) < 0.05f,
			"Key_ParkingBrake" => car != null && car.brakeSystem.handbrakePosition > 0.05f,
			"Lamp_Dimmer" => true,
			"Key_CabLight" => Value(cabLight) > 0.5f,
			"Key_Pantograph" => Value(pantograph) < 0.5f && !OnBattery,
			"Key_MainBreaker" => Value(breaker) < 0.5f,
			CabKey.Forward => Value(reverser) > 0.75f,
			CabKey.Neutral => Mathf.Abs(Value(reverser) - 0.5f) <= 0.25f,
			CabKey.Reverse => Value(reverser) < 0.25f,
			"Key_BrakeApplied" or CabKey.Release => extras != null && extras.Brake.Applied,
			CabKey.Equalize => extras != null && extras.Brake.Equalizing,
			CabKey.LightFront => extras != null && extras.Lights.On(true),
			CabKey.LightRear => extras != null && extras.Lights.On(false),
			CabKey.FarLight => Value(frontLight) > 0.9f || Value(rearLight) > 0.9f,
			CabKey.Horn => horn != null && Mathf.Abs(horn.Value - 0.5f) > 0.1f,
			"Key_Sand" => Value(sander) > 0.5f,
			_ => false,
		};

		/// <summary>Stromquelle Batterie: Der Bügel lässt sich nicht heben, seine Lampen bleiben dunkel (Vorgabe).</summary>
		private bool OnBattery => batteryFuse != null && batteryFuse.State;

		private static float Value(Port? port) => port?.Value ?? 0f;

		private void Turn(int needle, float value, float range)
		{
			var turn = needleZero[needle] * Quaternion.AngleAxis(Mathf.Clamp01(value) * range, Vector3.up);
			needles[0, needle].localRotation = turn;
			needles[1, needle].localRotation = turn;
		}

		private void Slide(int pointer, float way)
		{
			for (int d = 0; d < 2; d++)
				pointers[d, pointer].localPosition = pointerZero[d, pointer] + pointers[d, pointer].localRotation * new Vector3(0f, 0f, way);
		}

		private static void Set(Renderer r, Material m)
		{
			if (r.sharedMaterial != m)
				r.sharedMaterial = m;
		}
	}

	/// <summary>Taste eines Pults, die kein eigenes Bedienteil der DE2 ist, sondern eines verstellt. Der Name des Elternobjekts sagt welches.</summary>
	internal sealed class CabKey : MonoBehaviour
	{
		public const string Forward = "Key_Forward", Neutral = "Key_Neutral", Reverse = "Key_Reverse", Release = "Key_Bell", LightFront = "Key_Wipers", LightRear = "Key_LightRear", FarLight = "Key_FarLight", Horn = "Key_Horn", Radio = "Key_Remote", Stair = "Key_StairLight", Equalize = "Key_Coupler", LampTest = "Key_LampTest";
		public const string Back = "Key_DiagC", Up = "Key_DiagUp", Down = "Key_DiagDown", Enter = "Key_DiagEnter";
		/// <summary>Tasten rechts am Diagnosedisplay. Links und rechts haben keine Funktion (Vorgabe).</summary>
		public static readonly string[] Diagnosis = { Back, Up, Down, "Key_DiagLeft", "Key_DiagRight", Enter };

		/// <summary>Stufen der Scheinwerfer: 0 und 1 rot, 2 aus, 3 bis 5 weiß (5 = Fernlicht).</summary>
		public const int LightOff = 2;
		private const int LightSteps = 5;
		public static int LightStep(Port? port) => port == null ? LightOff : Mathf.RoundToInt(port.Value * LightSteps);

		/// <summary>Dieselbe Taste aus Sicht des anderen Pults.</summary>
		public static string Opposite(string key) => key switch
		{
			Forward => Reverse,
			Reverse => Forward,
			LightFront => LightRear,
			LightRear => LightFront,
			_ => key,
		};

		private ControlImplBase? control;
		private BaseControlsOverrider? controls;

		private IEnumerator Start()
		{
			while ((control = GetComponent<ControlImplBase>()) == null)
				yield return null;
			control.ValueChanged += Changed;
		}

		private bool held;

		private void OnDestroy()
		{
			if (control != null)
				control.ValueChanged -= Changed;
			if (!held)
				return;
			// mit gedrückter Taste ausgestiegen
			var brake = Extras()?.Brake;
			brake?.Release(false);
			brake?.Equalize(false);
			Extras()?.LampTest(false);
		}

		private CabExtras? Extras() => TrainCar.Resolve(gameObject)?.GetComponent<CabExtras>();

		private void Changed(ValueChangedEventArgs e)
		{
			if (controls == null)
			{
				var car = TrainCar.Resolve(gameObject);
				controls = car != null && car.SimController != null ? car.SimController.controlsOverrider : null;
				if (controls == null)
					return;
			}
			bool pressed = e.newValue >= 0.5f;
			string key = transform.parent.name;
			if (key != Stair && Extras() is { Powered: false })
				return;						// klickt nur (Vorgabe)
			if (transform.parent.parent.name == NewCab.Desk2)
				key = Opposite(key);
			switch (key)			// wirken, solange sie gedrückt sind
			{
				case Horn: controls.Horn.Set(pressed ? 1f : 0f); return;
				case Release: held = pressed; Extras()?.Brake.Release(pressed); return;
				case Equalize: held = pressed; Extras()?.Brake.Equalize(pressed); return;
				case LampTest: held = pressed; Extras()?.LampTest(pressed); return;
			}
			if (!pressed)
				return;
			switch (key)
			{
				case Forward: controls.Reverser.Set(1f); break;
				case Neutral: controls.Reverser.Set(0.5f); break;
				case Reverse: controls.Reverser.Set(0f); break;
				case Back or Up or Down or Enter: GetComponentInParent<CabScreens>()?.Press(key); break;
				case LightFront: Extras()?.Lights.Toggle(controls, true); break;
				case LightRear: Extras()?.Lights.Toggle(controls, false); break;
				case FarLight: Extras()?.Lights.ToggleFar(controls); break;
				case Radio: Extras()?.Radio.Press(); break;
				case Stair: Extras()?.StairButton(); break;
			}
		}
	}

	/// <summary>Kugel an der Kette des Rollos: ein Klick lässt es ganz einrollen.</summary>
	internal sealed class BlindBall : MonoBehaviour
	{
		private const float Speed = 1.6f;		// ganze Länge je Sekunde

		private ControlImplBase? ball, blind;

		private IEnumerator Start()
		{
			while ((ball = GetComponent<ControlImplBase>()) == null || (blind = transform.parent.GetComponent<ControlImplBase>()) == null)
				yield return null;
			ball.ValueChanged += Pressed;
		}

		private void OnDestroy()
		{
			if (ball != null)
				ball.ValueChanged -= Pressed;
		}

		private void Pressed(ValueChangedEventArgs e)
		{
			if (e.newValue < 0.5f || !isActiveAndEnabled)
				return;
			StopAllCoroutines();
			StartCoroutine(RollUp());
		}

		private IEnumerator RollUp()
		{
			while (blind != null && blind.Value > 0f && !blind.IsGrabbed())
			{
				blind.SetValue(Mathf.Max(0f, blind.Value - Speed * Time.deltaTime));
				yield return null;
			}
		}
	}
}
