//FILE:		ElectricCab.cs

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DV.CabControls;
using DV.CabControls.Spec;
using DV.HUD;
using DV.KeyboardInput;
using DV.Localization;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using DV.Simulation.Ports;
using DV.ThingTypes;
using DV.UI.LocoHUD;
using LocoSim.Definitions;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>
	/// Pult der E-Loks: Fahrdrahtspannung (kV) statt Drehzahl, Gesamtstrom (kA) statt Kraftstoff, kein Ölstand.
	/// Der Anlasser wird zum rastenden Schalter für den Stromabnehmer, der Knopf "Fuel Cutoff" zum Hauptschalter.
	/// </summary>
	internal static class ElectricCab
	{
		// NIE ändern: stehen im Spielstand und gehen im Multiplayer über die Leitung
		public const string PantographPort = "pantographSwitch.EXT_IN", BreakerPort = "mainBreaker.EXT_IN";
		public const string VoltsPort = "lineMeter.VOLTS", AmpsPort = "lineMeter.AMPS", ArcPort = "lineMeter.ARC", LoadArcPort = "lineMeter.ARC_LOAD",
			PowerFactorPort = "lineMeter.POWER_FACTOR", CompressorFactorPort = "lineMeter.COMPRESSOR_FACTOR",
			AlarmPort = "lineMeter.PANTOGRAPH_ALARM", BrakeDemandPort = "lineMeter.BRAKE_DEMAND", LockPort = "lineMeter.TRACTION_LOCK", MotorsPort = "tm.WORKING_TRACTION_MOTORS";
		// nur WE2-921 und WE2-922
		public const string BatteryId = "battery", BatteryLevelPort = BatteryId + ".NORMALIZED", BatteryUsePort = BatteryId + ".CONSUME_EXT_IN",
			BatteryChargePort = BatteryId + ".REFILL_EXT_IN", BatteryAmpsPort = "lineMeter.BATTERY_AMPS";
		/// <summary>Nur WE2-922: zusätzliche Sicherung der Batterie im Sicherungskasten.</summary>
		public const string BatteryFuse = "fusebox.BATTERY";
		private const string ElectronicsFuse = "fusebox.ELECTRONICS_MAIN";
		private const float BatteryCapacity = 25f, BatteryCapacityNew = 50f;		// Vorgabe; eine Einheit = 1 MJ (0,28 kWh), die BE2 hat 360
		private const float MaxBatteryAmps = 200f;

		private const float MaxVolts = 2000f, MaxAmps = 2000f;

		private const float WheelRadius = 0.5025f;

		private static Material? dials, batteryDials, yellow;
		/// <summary>Material der Instrumente im Original (leuchtet je nach Schalterstellung), Grundlage für die Schilder der WE2-922.</summary>
		public static Material? Stickers { get; private set; }

		// ---- Simulation ----

		/// <summary>Zusätzliche Anschlüsse in der Simulation: Speichern und Multiplayer-Abgleich macht dann das Spiel selbst.</summary>
		public static void Ports(Transform sim, LocoSpec spec)
		{
			var pantograph = Child<ExternalControlDefinition>(sim, "pantographSwitch");
			pantograph.ID = "pantographSwitch";
			pantograph.saveState = true;
			var breaker = Child<ExternalControlDefinition>(sim, "mainBreaker");
			breaker.ID = "mainBreaker";
			breaker.saveState = true;
			var meter = Child<ConfigurablePortsDefinition>(sim, "lineMeter");
			meter.ID = "lineMeter";
			meter.ports = new[]
			{
				new PortDefinition(PortType.READONLY_OUT, PortValueType.VOLTS, "VOLTS"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.AMPS, "AMPS"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.STATE, "ARC"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.GENERIC, "POWER_FACTOR"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.GENERIC, "COMPRESSOR_FACTOR"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.STATE, "ARC_LOAD"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.AMPS, "CURRENT_LIMIT"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.AMPS, "BATTERY_AMPS"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.STATE, "PANTOGRAPH_ALARM"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.CONTROL, "BRAKE_DEMAND"),
				new PortDefinition(PortType.READONLY_OUT, PortValueType.STATE, "TRACTION_LOCK"),
			};
			meter.startingValues = new[] { 0f, 0f, 0f, 1f, 1f, 0f, Stronger(sim, spec), 0f, 0f, 0f, 0f };

			// Fahrleistung und Kompressor laufen über je einen Faktor (Niederspannung, Höchstgeschwindigkeit)
			var limit = Factor(sim, "powerLimit");
			var compressor = Factor(sim, "compressorSpeed");

			var connections = sim.GetComponent<SimConnectionDefinition>();
			NoTank<FuelContainerDefinition>(sim, connections, "fuel", PortValueType.FUEL);
			NoTank<OilContainerDefinition>(sim, connections, "oil", PortValueType.OIL);
			var order = new List<SimComponentDefinition> { pantograph, breaker, meter };
			foreach (var part in connections.executionOrder)
			{
				if (part.ID == "compressor")
					order.Add(compressor);
				order.Add(part);
				if (part.ID == "throttlePower")
					order.Add(limit);
			}
			if (order.Count != connections.executionOrder.Length + 5)
				throw new InvalidDataException("E-Lok: Simulation der DE2 hat sich geändert");
			if (spec.HasBattery)
				order.Insert(0, Battery(sim, connections, spec));
			if (spec.NewCab)
				order.InsertRange(0, NewCab.Ports(sim));
			else if (spec.HasBattery)
			{
				var asleep = Child<ExternalControlDefinition>(sim, NewCab.Asleep);		// Abschaltautomatik (CabSleep)
				asleep.ID = NewCab.Asleep;
				asleep.saveState = true;
				order.Insert(0, asleep);
			}
			connections.executionOrder = order.ToArray();
			Wire(connections, "tractionGenerator.GOAL_POWER", limit, PowerFactorPort);
			Wire(connections, "compressor.ENGINE_RPM_NORMALIZED", compressor, CompressorFactorPort);
			// Der Umrichter begrenzt den Motorstrom. Der alte Eingang (Umschaltpause) ist bei nur einer Motorschaltung ohne Funktion
			connections.portReferenceConnections.First(c => c.portReferenceId == "tractionGenerator.TRANSITION_CURRENT_LIMIT").portId = "lineMeter.CURRENT_LIMIT";
		}

		/// <summary>
		/// Kleine Batterie zum Rangieren ohne Fahrdraht. Der Behälter ist derselbe wie bei der BE2: Füllstand, Laden im Pitstop und
		/// Gebühren macht damit das Spiel. Eingeschaltet wird sie mit dem Schalter im Sicherungskasten (SourceSwitch).
		/// </summary>
		private static SimComponentDefinition Battery(Transform sim, SimConnectionDefinition connections, LocoSpec spec)
		{
			var battery = Child<ElectricChargeContainerDefinition>(sim, BatteryId);
			battery.ID = BatteryId;
			battery.capacity = battery.defaultValue = spec.NewCab ? BatteryCapacityNew : BatteryCapacity;
			// zweite Hälfte des Schalters Batterie/0/Stromabnehmer; hinten angefügt, die drei Sicherungen der DE2 behalten ihren Platz im Spielstand
			var box = Need(sim, "fusebox").GetComponent<IndependentFusesDefinition>();
			box.fuses = box.fuses.Append(new FuseDefinition(BatteryFuse.Split('.')[1], false)).ToArray();
			// auf Batterie startet der Umrichter auch ohne die Sicherung des Stromabnehmers
			sim.GetComponentInChildren<DieselEngineDirectDefinition>(true).engineStarterFuseId = ElectronicsFuse;

			// Warnlampe am Instrument: leuchtet unter 25 %, blinkt unter 10 %
			var lamp = sim.GetComponentsInChildren<LampLogicDefinition>(true).First(l => l.ID == "oilLamp");
			lamp.inputReader = new PortReferenceDefinition(PortValueType.ELECTRIC_CHARGE, "INPUT");
			lamp.offRangeMin = lamp.onRangeMax = 0.25f;
			lamp.onRangeMin = lamp.blinkRangeMax = 0.1f;
			connections.portReferenceConnections.First(c => c.portReferenceId == "oilLamp.INPUT").portId = BatteryLevelPort;
			return battery;
		}

		private const float Ambient = 25f, HotEnd = 135f, HeatMass = 3f;		// °C, °C bei dauernd höchstem Strom, Vielfaches der DE2

		/// <summary>Mehr Leistung für Umrichter und Fahrmotoren. Ergebnis: Motorstrom, bei dem die größte Zugkraft erreicht ist.</summary>
		private static float Stronger(Transform sim, LocoSpec spec)
		{
			var inverter = sim.GetComponentInChildren<DieselEngineDirectDefinition>(true);
			var keys = inverter.rpmToPowerCurve.keys;
			float more = spec.Power / keys.Max(k => k.value);
			for (int i = 0; i < keys.Length; i++)
			{
				keys[i].value *= more;
				keys[i].inTangent *= more;
				keys[i].outTangent *= more;
			}
			inverter.rpmToPowerCurve = new AnimationCurve(keys) { preWrapMode = WrapMode.ClampForever, postWrapMode = WrapMode.ClampForever };
			// höhere Ausgangsspannung, sonst fehlt die Mehrleistung oberhalb von etwa 50 km/h
			sim.GetComponentInChildren<TractionGeneratorDefinition>(true).torqueFactor *= more;

			var motors = sim.GetComponentInChildren<TractionMotorSetDefinition>(true);
			motors.motorTorqueFactor *= spec.MotorStrength;

			float gear = sim.GetComponentInChildren<TransmissionFixedGearDefinition>(true).gearRatio;
			float limit = Mathf.Sqrt(spec.Force * WheelRadius / (gear * motors.numberOfTractionMotors * motors.motorTorqueFactor));

			// Mit dem höchsten Strom dürfen die Fahrmotoren nicht auf Dauer laufen: Aus dem Kalten nach etwa 25 s Warnung (90 °C), nach 35 s
			// Störung (105 °C), nach knapp 1 min schaltet das Spiel bei 120 °C ab. Rund 85 % der größten Zugkraft gehen dauernd.
			sim.GetComponentsInChildren<PassiveCoolerDefinition>(true).First(c => c.ID == "tmPassiveCooler").coolingRate = limit * limit * motors.motorResistance / (HotEnd - Ambient);
			sim.GetComponentsInChildren<HeatReservoirDefinition>(true).First(h => h.ID == "tmHeat").heatCapacity *= HeatMass;
			return limit;
		}

		/// <summary>
		/// Kein Diesel, kein Öl: Statt des Tanks bleiben nur gleichnamige Festwerte ("voll") für den Umrichter übrig. Damit bietet
		/// der Pitstop beides nicht mehr an, und Gewicht, Gebühren und Fahrzeugkatalog zählen es nicht mehr mit.
		/// </summary>
		private static void NoTank<T>(Transform sim, SimConnectionDefinition connections, string id, PortValueType value)
			where T : SimComponentDefinition
		{
			var tank = Need(sim, id).GetComponent<T>();
			int index = Array.IndexOf(connections.executionOrder, tank);
			if (tank == null || index < 0)
				throw new InvalidDataException("E-Lok: Tank " + id + " nicht gefunden");
			var fix = tank.gameObject.AddComponent<ConfigurablePortsDefinition>();
			fix.ID = tank.ID;
			fix.ports = new[]
			{
				new PortDefinition(PortType.EXTERNAL_IN, value, "REFILL_EXT_IN"),
				new PortDefinition(PortType.EXTERNAL_IN, value, "CONSUME_EXT_IN"),
				new PortDefinition(PortType.READONLY_OUT, value, "AMOUNT"),
				new PortDefinition(PortType.READONLY_OUT, value, "NORMALIZED"),
				new PortDefinition(PortType.READONLY_OUT, value, "CAPACITY"),
			};
			fix.startingValues = new[] { 0f, 0f, 100f, 1f, 100f };
			connections.executionOrder[index] = fix;
			Object.DestroyImmediate(tank);
		}

		private static ConfigurableMultiplierDefinition Factor(Transform sim, string id)
		{
			var factor = Child<ConfigurableMultiplierDefinition>(sim, id);
			factor.ID = id;
			return factor;
		}

		/// <summary>Setzt den Faktor zwischen einen Eingang und seine bisherige Quelle.</summary>
		private static void Wire(SimConnectionDefinition connections, string input, ConfigurableMultiplierDefinition factor, string factorPort)
		{
			var link = connections.portReferenceConnections.First(c => c.portReferenceId == input);
			string source = link.portId;
			link.portId = factor.ID + ".MUL_OUT";
			connections.portReferenceConnections = connections.portReferenceConnections
				.Append(new PortReferenceConnection(factor.ID + ".A", source))
				.Append(new PortReferenceConnection(factor.ID + ".B", factorPort)).ToArray();
		}

		/// <summary>
		/// Kurzschluss am Stromabnehmer. Ohne Last gleiche Schäden wie bei der 2WE3 der Oberleitungs-Mod, unter Last mehr (Vorgabe).
		/// Ausgelöst über die Anschlüsse ARC und ARC_LOAD, deshalb knallt es im Multiplayer bei allen.
		/// </summary>
		public static void Arc(Transform root, Transform anchor)
		{
			Arc(root, anchor, ArcPort, 0.1f, 0.02f);
			Arc(root, anchor, LoadArcPort, 0.2f, 0.05f);
		}

		private static void Arc(Transform root, Transform anchor, string port, float electricDamage, float bodyDamage)
		{
			var arc = Need(root, "[sim]/lineMeter").gameObject.AddComponent<ExplosionActivationOnSignal>();
			arc.explosionSignalPortId = port;
			arc.explosionPrefab = Need(root, "[sim]/tm").GetComponent<DeadTractionMotorsController>().tmBlowPrefab;
			arc.explosionAnchor = anchor;
			arc.explosionParticlesDuration = 5f;
			arc.bodyDamagePercentage = bodyDamage;
			arc.electricalPTDamagePercentage = electricDamage;
			arc.windowsBreakingDelay = 1e7f;			// die Scheiben bleiben ganz, wie bei der 2WE3
			var controller = root.GetComponent<SimController>();
			controller.otherSimControllers = controller.otherSimControllers.Append(arc).ToArray();
		}

		private static T Child<T>(Transform parent, string name) where T : Component
		{
			var go = new GameObject(name);
			go.transform.SetParent(parent, false);
			return go.AddComponent<T>();
		}

		// ---- Führerstand ----

		public static void Build(TrainCarLivery livery, LocoSpec spec, LocoAssets assets, Dictionary<Material, Material> swap)
		{
			var cab = livery.interiorPrefab.transform;
			Controls(cab);
			Gauges(cab, spec.HasBattery, assets, swap);
			Labels(cab, spec.HasBattery);
			if (spec.HasBattery)
				SourceSwitch.Build(cab);
			if (!spec.HasBattery)
				PantographAlarm.Add(livery.interiorPrefab, OwnSound.Load(assets.Pack, "motor_elektrisch.json", "warningLoop"));
			livery.parentType.hudPrefab = Hud(livery, spec);
		}

		private static void Controls(Transform cab)
		{
			// Stromabnehmer: Drehschalter mit zwei Raststellungen (Rastung und Klick wie beim Scheibenwischer)
			var knob = Need(cab, "RightCluster/Starter/C_Starter").gameObject;
			var rotary = knob.GetComponent<Rotary>();
			var wiper = Need(cab, "DashCluster/Wipers/C_Wipers").GetComponent<Rotary>();
			rotary.useSteppedJoint = true;
			rotary.notches = 2;
			rotary.jointLimitMin = 0f;
			rotary.jointLimitMax = 45f;
			rotary.jointStartingPos = 0f;
			rotary.jointSpring = wiper.jointSpring;
			rotary.jointDamper = wiper.jointDamper;
			rotary.scrollWheelHoverScroll = wiper.scrollWheelHoverScroll;
			rotary.scrollWheelUseSpringRotation = wiper.scrollWheelUseSpringRotation;
			rotary.notch = wiper.notch;
			knob.GetComponent<InteractablePortFeeder>().portId = PantographPort;
			knob.AddComponent<NotchedControlCustomNames>().customNames = new[] { "0", "1" };
			// Taste des Anlassers schaltet um, statt gehalten zu werden
			var hold = knob.GetComponent<MouseScrollKeyboardInput>();
			if (hold != null)
			{
				var toggle = knob.AddComponent<ToggleValueKeyboardInput>();
				toggle.useAction = hold.scrollAction;
				var keys = cab.GetComponent<InteractablesKeyboardControl>();
				keys.entries = keys.entries.Select(k => k == hold ? toggle : k).ToArray();
				Object.DestroyImmediate(hold);
			}

			// Hauptschalter: Knopf bleibt gedrückt, solange er eingelegt ist
			var button = Need(cab, "DashCluster/FuelCutoff/C_FuelCutoff").gameObject;
			button.GetComponent<Button>().isToggle = true;
			button.GetComponent<InteractablePortFeeder>().portId = BreakerPort;
		}

		private static void Gauges(Transform cab, bool battery, LocoAssets assets, Dictionary<Material, Material> swap)
		{
			var cluster = Need(cab, "GaugeCluster");
			var stickers = Need(cluster, "Gauges/L_GaugesBacklight/lamp emmision indicator/gauge_stickers model");
			var original = Stickers = stickers.GetComponent<Renderer>().sharedMaterial;
			// GaugesB: wie GaugesE, dazu Batterieanzeige und blauer Bereich am Tacho (Höchstgeschwindigkeit mit Batterie)
			swap[original] = battery ? batteryDials ??= Dials("GaugesB") : dials ??= Dials("GaugesE");

			Material Dials(string file)
			{
				var m = new Material(original) { name = "De2_922_" + file, mainTexture = assets.Texture(file + "_d.png") };
				m.SetTexture("_EmissionMap", assets.Texture(file + "_e.png"));
				return m;
			}

			// das Kraftstoff-Zifferblatt teilte sich die Textur mit Öl und Sand: auf die eigene kA-Skala umlegen
			var filter = stickers.GetComponent<MeshFilter>();
			var mesh = Object.Instantiate(filter.sharedMesh);
			mesh.name = "De2_922_gauge_stickers";
			var points = mesh.vertices;
			var uv = mesh.uv;
			int moved = 0;
			for (int i = 0; i < points.Length; i++)
				if (points[i].x > 0.165f && points[i].x < 0.235f && points[i].y < 2.56f)
				{
					uv[i] += new Vector2(320f / 2048f, 0.25f);
					moved++;
				}
				else if (battery && points[i].x > 0.075f && points[i].x < 0.145f && points[i].y < 2.56f)
				{
					uv[i] += new Vector2(700f / 2048f, 0.25f);		// Batterieanzeige statt Ölstand
					moved++;
				}
			if (moved != (battery ? 66 : 33))
				ModLog.Warning("E-Lok: Zifferblatt nicht wie erwartet (" + moved + " Punkte)");
			mesh.uv = uv;
			filter.sharedMesh = mesh;

			var volts = Meter(Need(cluster, "Tachometer/I_Tachometer"), VoltsPort, MaxVolts, 1f);
			Meter(Need(cluster, "Fuel/I_Fuel"), AmpsPort, MaxAmps, 1f);

			var level = battery ? BatteryMeter(cab, cluster) : null;
			if (!battery)
				NoOil(cab, cluster);

			// Warnlampen für Öl und Kraftstoff zeigen nichts mehr an, bei der WE2-920 meldet PantographAlarm damit Störungen (WE2-921/-922: die Öllampe warnt vor leerer Batterie)
			var lamps = cab.GetComponent<LampPortReadersController>();
			var dark = (battery ? new[] { "Fuel/L_Fuel" } : new[] { "Oil/L_Oil", "Fuel/L_Fuel" })
				.Select(p => Need(cluster, p).GetComponent<LampPortReader>()).ToArray();
			lamps.entries = lamps.entries.Where(l => !dark.Contains(l)).ToArray();

			var hud = cab.GetComponent<LocoIndicatorReader>();
			hud.engineRpm = hud.oil = hud.fuel = null;
			hud.voltage = volts;
			hud.battery = level;
			var hudLamps = cab.GetComponent<LocoLampReader>();
			hudLamps.oil = hudLamps.fuel = null;
		}

		/// <summary>Kein Ölstand: Anzeige aus, Blinddeckel auf das Loch.</summary>
		private static void NoOil(Transform cab, Transform cluster)
		{
			var oil = Need(cluster, "Oil/I_Oil");
			var readers = cab.GetComponent<IndicatorPortReadersController>();
			var oilReader = oil.GetComponent<IndicatorPortReader>();
			readers.entries = readers.entries.Where(r => r != oilReader).ToArray();
			oil.gameObject.SetActive(false);
			var cover = new GameObject("De2_922_Cover") { layer = oil.gameObject.layer }.transform;
			cover.SetParent(oil.parent, false);
			cover.gameObject.AddComponent<MeshFilter>().sharedMesh = Cover();
			cover.gameObject.AddComponent<MeshRenderer>().sharedMaterial = Need(cab, "Deck").GetComponent<Renderer>().sharedMaterial;
		}

		/// <summary>
		/// Batterieanzeige mit zwei Zeigern auf einer Achse, wie bei der BE2: links der Ladestand (roter Zeiger, 0–100 %), rechts der
		/// Strom (gelber Zeiger): nach oben wird geladen, nach unten verbraucht.
		/// </summary>
		private static Indicator BatteryMeter(Transform cab, Transform cluster)
		{
			var gauge = Need(cluster, "Oil/I_Oil");
			var second = Object.Instantiate(gauge.gameObject, gauge.parent, false).transform;
			second.name = "I_BatteryAmps";
			var level = Meter(gauge, BatteryLevelPort, 1f, 0.001f);
			level.GetComponent<IndicatorGauge>().maxAngle = -115f;
			var amps = Meter(second, BatteryAmpsPort, MaxBatteryAmps, 0.5f).GetComponent<IndicatorGauge>();
			amps.minValue = -MaxBatteryAmps;
			amps.minAngle = 45f;
			amps.maxAngle = -65f;
			amps.needle.localPosition += amps.rotationAxis.normalized * 0.0012f;		// über dem ersten Zeiger
			var needle = amps.needle.GetComponentInChildren<Renderer>(true);
			if (yellow == null)
			{
				// der ganze Zeiger bekommt die Farbe eines gelben Felds der Textur
				yellow = new Material(batteryDials!) { name = "De2_922_NeedleYellow", mainTextureScale = Vector2.zero, mainTextureOffset = new Vector2(1390f / 2048f, 1f - 970f / 1024f) };
			}
			needle.sharedMaterial = yellow;
			var readers = cab.GetComponent<IndicatorPortReadersController>();
			readers.entries = readers.entries.Append(second.GetComponent<IndicatorPortReader>()).ToArray();
			return level;
		}

		private static Indicator Meter(Transform gauge, string port, float max, float threshold)
		{
			var reader = gauge.GetComponent<IndicatorPortReader>();
			reader.portId = port;
			reader.indicatorRangeScalerPortId = "";
			reader.valueMultiplier = 1f;
			reader.valueOffset = 0f;
			var indicator = gauge.GetComponent<IndicatorGaugeLagging>();
			indicator.minValue = 0f;
			indicator.maxValue = max;
			indicator.minAngle = -225f;
			indicator.maxAngle = 45f;
			indicator.updateThreshold = threshold;
			return indicator;
		}

		/// <summary>Runder Blinddeckel über der Einfassung des Instruments (Achse y zeigt zum Fahrer).</summary>
		private static Mesh Cover()
		{
			const int n = 40;
			// Halbmesser und Höhe der Kanten; doppelte Ringe = harte Kante
			var rings = new[] { (0.0385f, -0.002f), (0.0385f, 0.0100f), (0.0385f, 0.0100f), (0.0370f, 0.0115f), (0.0370f, 0.0115f), (0f, 0.0115f) };
			var normals = new[] { new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(0.7f, 0.7f), new Vector2(0.7f, 0.7f), new Vector2(0f, 1f), new Vector2(0f, 1f) };
			var v = new List<Vector3>();
			var nor = new List<Vector3>();
			var uv = new List<Vector2>();
			var tri = new List<int>();
			for (int r = 0; r < rings.Length; r++)
				for (int i = 0; i <= n; i++)
				{
					float a = i * 2f * Mathf.PI / n, x = Mathf.Cos(a), z = Mathf.Sin(a);
					v.Add(new Vector3(x * rings[r].Item1, rings[r].Item2, z * rings[r].Item1));
					nor.Add(new Vector3(x * normals[r].x, normals[r].y, z * normals[r].x).normalized);
					uv.Add(new Vector2(CoverU + x * rings[r].Item1 * 0.15f, CoverV + z * rings[r].Item1 * 0.15f));
				}
			for (int r = 0; r < rings.Length - 1; r += 2)
				for (int i = 0; i < n; i++)
				{
					int a = r * (n + 1) + i, b = a + n + 1;
					tri.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
				}
			var mesh = new Mesh { name = "De2_922_Cover" };
			mesh.SetVertices(v);
			mesh.SetNormals(nor);
			mesh.SetUVs(0, uv);
			mesh.SetTriangles(tri, 0);
			mesh.RecalculateTangents();
			mesh.RecalculateBounds();
			return mesh;
		}

		// glatte Stelle des Pults in der Führerstandstextur
		private const float CoverU = 0.5996f, CoverV = 0.4969f;

		// ---- Beschriftung ----

		private static void Labels(Transform cab, bool battery)
		{
			var labels = Need(cab, "Labels");
			foreach (Transform label in labels)
				switch (label.name)
				{
					case "Starter":				// oben der Schalter, unten seine Sicherung
						Rename(label, Names.PantographKey);
						break;
					case "FuelCutoff":
						Rename(label, Names.BreakerKey);
						break;
					case "Tachometer":
						Rename(label, Names.VoltsKey);
						break;
					case "Ammeter":
						Rename(label, Names.MotorAmpsKey);
						break;
					case "Fuel":
						Rename(label, Names.LineAmpsKey);
						break;
					case "Oil":
						if (battery)
							Rename(label, Names.BatteryKey);
						else
							label.gameObject.SetActive(false);
						break;
				}
		}

		internal static void Rename(Transform label, string key)
		{
			label.GetComponentInChildren<Localize>(true).key = key;
			label.GetComponentInChildren<TextMeshPro>(true).gameObject.AddComponent<LabelFit>();
		}

		// ---- Anzeige am Bildschirm ----

		/// <summary>Kopie der DE2-Anzeige: Spannung statt Drehzahl, ohne Kraftstoff und Öl.</summary>
		private static GameObject Hud(TrainCarLivery livery, LocoSpec spec)
		{
			var original = livery.parentType.hudPrefab;
			var hud = Object.Instantiate(original, livery.prefab.transform.parent, false);
			hud.name = original.name + "-" + spec.Id;
			var c = hud.GetComponent<HUDLocoControls>();
			Show(c.basicControls.rpmMeter, false);
			Show(c.cab.fuelLevelMeter, false);
			Show(c.cab.oilLevelMeter, false);
			Show(c.basicControls.voltageMeter, true);
			Show(c.cab.batteryLevelMeter, spec.HasBattery);
			Show(c.braking.dynBrake, spec.NewCab);
			Caption(c.mechanical.starterControl, Names.PantographKey);
			Caption(c.mechanical.starterFuse, Names.PantographKey);
			Caption(c.mechanical.fuelCutoff, Names.BreakerKey);
			if (c.mechanical.starterControl != null && c.mechanical.starterControl.controlModule is HUDButtonSimple button)
			{
				button.holdValue = false;			// umschalten statt halten, siehe HudPatches
				button.sendUpdatesEveryFrame = false;
			}
			return hud;
		}

		private static void Show(LocoHUDControlBase? element, bool on)
		{
			if (element != null)
				element.gameObject.SetActive(on);
		}

		private static void Caption(LocoHUDControlBase? element, string key)
		{
			var text = element != null ? element.GetComponentInChildren<Localize>(true) : null;
			if (text != null)
				text.key = key;
		}

		public static bool IsElectric(TrainCar? car) => car != null && LocoType.Electric != null
			&& (car.carLivery == LocoType.Electric || car.carLivery == LocoType.Battery || car.carLivery == LocoType.Modern);

		private static Transform Need(Transform parent, string path) =>
			parent.Find(path) ?? throw new InvalidDataException("Nicht gefunden: " + parent.name + "/" + path);
	}

	/// <summary>
	/// Hält die Schrift so groß wie auf den anderen Schildern und verkleinert sie nur so weit, wie das Schild es verlangt.
	/// Die Automatik von TextMeshPro rechnet bei so kleinen Schildern zu grob und landet immer beim Minimum.
	/// Gerechnet wird nur beim Einsteigen und beim Sprachwechsel.
	/// </summary>
	internal sealed class LabelFit : MonoBehaviour
	{
		private const float Width = 0.0615f;		// Schild 65 mm, etwas Rand

		private TextMeshPro text = null!;
		private float normal;

		private void Awake()
		{
			text = GetComponent<TextMeshPro>();
			normal = text.fontSize;
			text.enableAutoSizing = false;
			text.textWrappingMode = TextWrappingModes.NoWrap;
			text.overflowMode = TextOverflowModes.Overflow;
		}

		private void OnEnable()
		{
			Loc.LanguageChanged += Refresh;
			Refresh();
		}

		private void OnDisable() => Loc.LanguageChanged -= Refresh;

		private void Refresh() => StartCoroutine(Fit());

		private IEnumerator Fit()
		{
			yield return null;			// erst trägt das Spiel den übersetzten Text ein
			text.fontSize = normal;
			text.ForceMeshUpdate();
			float width = text.textBounds.size.x;
			if (width > Width)
				text.fontSize = normal * Width / width;
		}
	}
}
