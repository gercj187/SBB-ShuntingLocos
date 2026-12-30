//FILE:		Pantograph.cs

using System.Collections.Generic;
using DV.Damage;
using DV.MultipleUnit;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Stromabnehmer, Hauptschalter, Batterie und Anzeigen der E-Loks. Schalter "Stromabnehmer" (0/1) hebt und senkt den Bügel, der
	/// Hauptschalter lässt sich nur mit gehobenem Bügel und Spannung einlegen und schaltet dann den Umrichter ein.
	/// WE2-921 und WE2-922 haben im Sicherungskasten einen Schalter Batterie/0/Stromabnehmer (SourceSwitch): Auf Batterie fahren sie mit stark
	/// verringerter Leistung und der Bügel bleibt unten, auf Stromabnehmer lädt die Batterie von selbst, sobald der Hauptschalter eingelegt ist.
	/// Gerechnet wird beim Host/Einzelspieler; Schalterstellungen und Anzeigewerte sind Anschlüsse der Simulation und
	/// kommen beim Client dadurch von selbst an.
	/// </summary>
	internal sealed class Pantograph : MonoBehaviour
	{
		// Gelenke im Lokmaß (x = Mitte), eingeklappte Lage des Modells
		public static readonly Vector3 LowerJoint = new(0.0019f, 4.1504f, -0.2400f), Elbow = new(0.0019f, 4.1882f, 1.3124f),
			HeadJoint = new(0.0019f, 4.2303f, -0.2063f), RodFoot = new(0.0019f, 4.1083f, 0.5467f), RodTop = new(0.0019f, 4.1209f, 1.5438f),
			GuideFoot = new(0.0398f, 4.1924f, 1.2704f), GuideTop = new(0.3090f, 4.2303f, -0.1811f);
		private const float Strip = 0.1167f;		// Schleifleiste über dem Wippengelenk
		private const float MaxHeight = 6.5f, FreeHeight = 5.6f;
		private const float MinVolts = 500f;		// Netze der Oberleitungs-Mod: 750 bis 1650 V, dazu der Spannungsabfall unter Last

		private TrainCar car = null!;
		private Transform lower = null!, upper = null!, head = null!, rod = null!, guide = null!, foot = null!, end1 = null!, end2 = null!;
		private float lowerLength, upperLength;

		private const float NominalVolts = 1500f;		// ohne Oberleitungs-Mod
		private const float Efficiency = 0.92f, AuxiliaryWatts = 12000f;		// Umrichter und Hilfsbetriebe

		private SimulationFlow? flow;
		private CabSleep? sleep;			// WE2-921; an der WE2-922 läuft die Abschaltautomatik in CabExtras
		// Netz mit 750 V: weniger Leistung, langsamerer Kompressor (Vorgabe). Umschalten mit etwas Abstand gegen Flattern
		private const float LowVolts = 900f, LowVoltsEnd = 950f, LowPower = 0.6f, LowCompressor = 0.5f;
		private const float TopSpeed = 70f, SpeedFade = 2f;		// km/h: darüber nimmt der Umrichter die Leistung weg

		// Batterie der WE2-921/-922 (Vorgabe: 10 % Leistung, Kompressor wie bei Niederspannung)
		// Schwache Batterie (Vorgabe): unter 10 % Ladung sinken Leistung und Zugkraft stetig, unter 5 % reicht es nur noch, um die Lok allein
		// von der Strecke zu fahren: 18 kW und 20 kN, das sind mit 48 t noch gut 3 % Steigung
		private const float WeakFrom = 0.1f, WeakTo = 0.05f, WeakPower = 18f / 61.2f, WeakForce = 20f / 120f;
		private Port? currentLimit;
		/// <summary>Motorstrom bei der größten Zugkraft, Ampere je Motor.</summary>
		public float FullCurrent { get; private set; }

		private const float BatterySpeed = 35f, BatteryPower = 0.1f, BatteryVolts = 400f, BatteryIdleWatts = 3000f, ChargeWatts = 40000f;

		private const float LoadAmps = 200f;					// Summe der Fahrmotoren: darüber gilt ein Kurzschluss als „unter Last“

		private Port? motorAmps, arc, loadArc, alarm, powerFactor, compressorFactor;
		private Port? ignition, off, cut, engineOn, broken, power, pantoSwitch, breaker, voltMeter, ampMeter;
		private Port? charge, consume, refill, batteryAmps;

		// Elektrische Bremse der WE2-922: Der Fahrmotor arbeitet als Generator, der Strom geht in die Batterie, was sie nicht aufnimmt, in den Bremswiderstand
		private const float RegenWatts = 80000f;				// so viel nimmt die Batterie höchstens auf (Ende der Stromanzeige)
		private Port? brakeLever, brakeDemand, reverser, motorVolts;

		// Traktionssperre (Vorgabe): Sobald der Hauptschalter fällt, auch beim Wechsel der Stromquelle, ist die Leistung 0. Ist er wieder eingelegt,
		// gibt erst der Leistungshebel auf 0 sie frei. Vorher sprang die Leistung beim Auslaufen des Umrichters von Batterie auf Fahrdraht
		private Port? throttle, tractionLock;
		private bool Locked => tractionLock!.Value > 0.5f;
		private Fuse? electronics, starter, motorFuse, batteryFuse;		// starter: Sicherung des Stromabnehmers
		private bool hasBattery;
		private int source = -1;				// Stromquelle beim letzten Rechenschritt: 0 aus, 1 Stromabnehmer, 2 Batterie, -1 noch unbekannt
		// Schäden (Vorgabe): Die Leistung aus dem Fahrdraht sinkt stetig mit dem Elektrikschaden, ab 70 % Mechanikschaden hebt der Bügel nicht mehr
		private const float RaiseHealth = 0.3f;
		private DamageController? damage;
		private bool raised;					// Bügel wurde ordnungsgemäß gehoben und bleibt oben, auch wenn der Schaden später zunimmt
		private bool stretched;					// ganz ausgefahren ohne Draht: Folge schon eingetreten
		private float attached;
		private float lastMeasure;
		private const float CompressorDelay = 5f;		// Kompressor läuft erst, wenn der Hauptschalter so lange eingelegt ist (Vorgabe)
		private float closedAt = -1f;

		private bool local;			// Schutzauslösung oder Befehl über das MU-Kabel: nicht (noch einmal) weitergeben
		private bool starting, running, ownWrite, energised, lowVoltage;
		private float height = HeadJoint.y, wire, nextQuery, lastWire = -10f, lastPower = -10f, autoCloseUntil, arcUntil;
		private bool hasWire;
		private float volts, amps;

		private void Start()
		{
			car = GetComponentInParent<TrainCar>();
			damage = car.GetComponent<DamageController>();
			lower = transform.Find("Lower");
			upper = transform.Find("Upper");
			head = transform.Find("Head");
			rod = transform.Find("Rod");
			guide = transform.Find("Guide");
			foot = transform.Find("Foot");
			end1 = head.Find("End1");
			end2 = head.Find("End2");
			lowerLength = (Elbow - LowerJoint).magnitude;
			upperLength = (HeadJoint - Elbow).magnitude;
			Pose();
		}

		private void OnDestroy() => Detach();

		private void Detach()
		{
			if (flow != null)
				flow.TickEvent -= OnTick;
			if (off != null)
				off.ValueUpdatedInternally -= OnPowerOff;
			if (ignition != null)
				ignition.ValueUpdatedInternally -= OnIgnition;
			if (pantoSwitch != null)
				pantoSwitch.ValueUpdatedInternally -= OnPantograph;
			if (breaker != null)
				breaker.ValueUpdatedInternally -= OnBreaker;
			if (starter != null)
				starter.StateUpdated -= OnLineFuse;
			if (batteryFuse != null)
				batteryFuse.StateUpdated -= OnBatteryFuse;
			flow = null;
		}

		/// <summary>Auch nach dem Zurückholen aus dem Fahrzeug-Vorrat des Spiels gehört die Simulation wieder zur richtigen Lok.</summary>
		private void Attach(SimulationFlow sim)
		{
			Detach();
			sim.TryGetPort("de.IGNITION_EXT_IN", out ignition);
			sim.TryGetPort("de.EMERGENCY_ENGINE_OFF_EXT_IN", out off);
			sim.TryGetPort("de.COLLISION_ENGINE_OFF_EXT_IN", out cut);
			sim.TryGetPort("de.ENGINE_ON", out engineOn);
			sim.TryGetPort("de.IS_BROKEN", out broken);
			sim.TryGetPort("tractionGenerator.POWER_IN", out power);
			sim.TryGetPort(ElectricCab.PantographPort, out pantoSwitch);
			sim.TryGetPort(ElectricCab.BreakerPort, out breaker);
			sim.TryGetPort(ElectricCab.VoltsPort, out voltMeter);
			sim.TryGetPort(ElectricCab.AmpsPort, out ampMeter);
			sim.TryGetPort(ElectricCab.ArcPort, out arc);
			sim.TryGetPort(ElectricCab.LoadArcPort, out loadArc);
			sim.TryGetPort(ElectricCab.AlarmPort, out alarm);
			sim.TryGetPort(ElectricCab.PowerFactorPort, out powerFactor);
			sim.TryGetPort(ElectricCab.CompressorFactorPort, out compressorFactor);
			sim.TryGetPort("tm.TOTAL_AMPS", out motorAmps);
			if (sim.TryGetPort("lineMeter.CURRENT_LIMIT", out currentLimit))
				FullCurrent = Mathf.Max(FullCurrent, currentLimit.Value);
			sim.TryGetPort("tm.MOTOR_VOLTS", out motorVolts);
			sim.TryGetPort("throttle.EXT_IN", out throttle);
			sim.TryGetPort(ElectricCab.LockPort, out tractionLock);
			sim.TryGetPort("reverser.CONTROL_EXT_IN", out reverser);
			sim.TryGetPort(NewCab.DynamicBrake + NewCab.In, out brakeLever);		// nur WE2-922
			sim.TryGetPort(ElectricCab.BrakeDemandPort, out brakeDemand);
			hasBattery = sim.TryGetPort(ElectricCab.BatteryLevelPort, out charge) && sim.TryGetPort(ElectricCab.BatteryUsePort, out consume)
				&& sim.TryGetPort(ElectricCab.BatteryChargePort, out refill) && sim.TryGetPort(ElectricCab.BatteryAmpsPort, out batteryAmps);
			sim.TryGetFuse("fusebox.ELECTRONICS_MAIN", out electronics);
			sim.TryGetFuse("fusebox.ENGINE_STARTER", out starter);
			sim.TryGetFuse("fusebox.TM_POWER", out motorFuse);
			sim.TryGetFuse(ElectricCab.BatteryFuse, out batteryFuse);		// nur WE2-921 und WE2-922
			if (ignition == null || off == null || cut == null || engineOn == null || electronics == null || starter == null
				|| pantoSwitch == null || breaker == null || voltMeter == null || ampMeter == null
				|| arc == null || loadArc == null || alarm == null || powerFactor == null || compressorFactor == null || motorAmps == null || throttle == null || tractionLock == null)
			{
				ModLog.Warning("E-Lok: Simulation unvollständig, Stromabnehmer ohne Funktion");
				enabled = false;
				return;
			}
			starting = energised = false;
			source = -1;
			stretched = true;			// ein schon gehobener Bügel ohne Draht schadet nach dem Laden nicht noch einmal
			attached = Time.time;
			arcUntil = 0f;
			running = engineOn.Value > 0.5f;
			autoCloseUntil = 0f;
			if (!Mp.IsClient)
			{
				if (running && breaker.Value < 0.5f && !hasBattery)			// Spielstand aus Version 0.01.13 oder älter
				{
					pantoSwitch.ExternalValueUpdate(1f);
					breaker.ExternalValueUpdate(1f);
				}
				Show(tractionLock, breaker.Value > 0.5f ? 0f : 1f);
				if (breaker.Value > 0.5f)
					lastPower = Time.time + 8f;		// Fahrdraht wird nach dem Laden erst aufgebaut, der Bügel hebt sich erst
			}
			flow = sim;
			if (hasBattery && brakeLever == null)
			{
				sleep ??= new CabSleep(car);
				sleep.Connect(sim);
			}
			flow.TickEvent += OnTick;
			off.ValueUpdatedInternally += OnPowerOff;
			ignition.ValueUpdatedInternally += OnIgnition;
			pantoSwitch.ValueUpdatedInternally += OnPantograph;
			breaker.ValueUpdatedInternally += OnBreaker;
			if (batteryFuse != null)
			{
				starter.StateUpdated += OnLineFuse;
				batteryFuse.StateUpdated += OnBatteryFuse;
				OnBatteryFuse(batteryFuse.State);
			}
		}

		// Batterie und Stromabnehmer schließen sich aus, auch wenn Bildschirm-Anzeige, Zubehör oder ein alter Spielstand beide einschalten
		private void OnLineFuse(bool on)
		{
			if (on && !Mp.IsClient && batteryFuse!.State)
				batteryFuse.ChangeState(false);
		}

		private void OnBatteryFuse(bool on)
		{
			if (!on || Mp.IsClient || !starter!.State)
				return;
			if (pantoSwitch!.Value > 0.5f)
				batteryFuse!.ChangeState(false);			// der gehobene Bügel geht vor
			else
				starter.ChangeState(false);
		}

		private bool Wanted => pantoSwitch!.Value > 0.5f && electronics!.State && starter!.State;
		/// <summary>WE2-920 mit zu stark beschädigter Mechanik: Der Schalter bleibt auf Ein, der Bügel unten. Steht im Anschluss, damit es auch die Mitspieler wissen.</summary>
		private bool Blocked => Mathf.Approximately(alarm!.Value, PantographAlarm.Defect);
		private bool Up => Wanted && !Blocked;
		private bool Powered => Up && Time.time - lastPower < 1f;		// kurze Lücken im Fahrdraht überbrücken

		private bool CellChosen => hasBattery && batteryFuse != null && batteryFuse.State;
		/// <summary>Batterie könnte liefern. Eine leere muss erst wieder etwas geladen sein.</summary>
		private bool CellReady => CellChosen && electronics!.State && charge!.Value > (running ? 0f : 0.01f);
		/// <summary>Batteriebetrieb: Schalter auf Batterie und Hauptschalter von Hand eingelegt (Vorgabe), genau wie unter Fahrdraht.</summary>
		private bool OnBattery => breaker!.Value > 0.5f && CellReady;

		/// <summary>Motor-aus von Überhitzungsschutz, Schaltpult-Zubehör usw. öffnet den Hauptschalter.</summary>
		private void OnPowerOff(float value)
		{
			if (value <= 0f || Mp.IsClient)
				return;
			autoCloseUntil = 0f;
			Open("Motor aus");
		}

		/// <summary>"Lok einschalten" des Spiels bzw. Anlasser am Schaltpult-Zubehör: Bügel heben und einschalten, sobald Spannung da ist.</summary>
		private void OnIgnition(float value)
		{
			if (value <= 0f || ownWrite || Mp.IsClient || !electronics!.State)
				return;
			if (CellChosen)
			{
				if (CellReady)
					Write(breaker!, 1f);
			}
			else
			{
				pantoSwitch!.ExternalValueUpdate(1f);
				autoCloseUntil = Time.time + CloseTime;
			}
			foreach (var other in Coupled())
				other.RemoteBreaker(true);
		}

		// ---- Mehrfachtraktion ----
		// Über das MU-Kabel gehen nur Bedienhandlungen: Stromabnehmer heben/senken, Hauptschalter ein/aus. Löst eine Lok aus (stromloser
		// Abschnitt, Schaden), bleibt das wie beim Vorbild bei ihr. Gerechnet wird beim Host, auch wenn ein Client bedient.

		private const float CloseTime = 20f;		// so lange wartet der Hauptschalter auf Spannung

		private void Write(Port port, float value)
		{
			bool before = local;
			bool own = CabDead.Own;
			local = CabDead.Own = true;
			port.ExternalValueUpdate(value);
			local = before;
			CabDead.Own = own;
		}

		private void OnPantograph(float value)
		{
			if (local || CabDead.Own || Mp.IsClient)
				return;
			foreach (var other in Coupled())
				other.RemotePantograph(value > 0.5f);
		}

		private void OnBreaker(float value)
		{
			if (local || CabDead.Own || Mp.IsClient)
				return;
			autoCloseUntil = 0f;
			if (value > 0.5f && !Powered && !CellReady)
				return;			// springt hier gleich wieder heraus, dann sollen die anderen auch nicht einschalten
			foreach (var other in Coupled())
				other.RemoteBreaker(value > 0.5f);
		}

		private void RemotePantograph(bool up)
		{
			if (!up)
				autoCloseUntil = 0f;
			if (pantoSwitch!.Value > 0.5f == up)
				return;
			Write(pantoSwitch, up ? 1f : 0f);
			ModLog.Info(car.ID + ": Stromabnehmer " + (up ? "heben" : "senken") + " (MU-Kabel)");
		}

		/// <summary>Einschalten, sobald Spannung da ist: Die Bügel der Loks erreichen den Draht nicht gleichzeitig.</summary>
		private void RemoteBreaker(bool on)
		{
			if (!on)
			{
				autoCloseUntil = 0f;
				Open("MU-Kabel");
			}
			else if (breaker!.Value > 0.5f)
				return;
			else if (CellReady)
				Write(breaker, 1f);
			else if (Up)
				autoCloseUntil = Time.time + CloseTime;
		}

		/// <summary>Alle anderen E-Loks dieser Mod am durchgehenden MU-Kabel, auch über dazwischen gekuppelte Dieselloks hinweg.</summary>
		private List<Pantograph> Coupled()
		{
			var found = new List<Pantograph>();
			if (car.muModule == null)
				return found;
			var seen = new HashSet<MultipleUnitModule> { car.muModule };
			var open = new Queue<MultipleUnitModule>(seen);
			while (open.Count > 0)
			{
				var unit = open.Dequeue();
				foreach (var cable in new[] { unit.FrontCable, unit.RearCable })
				{
					var next = cable?.connectedTo?.muModule;
					if (next == null || !seen.Add(next))
						continue;
					open.Enqueue(next);
					var other = next.GetComponentInChildren<Pantograph>(true);
					if (other != null && other.flow != null)
						found.Add(other);
				}
			}
			return found;
		}

		private void Ignite(bool on)
		{
			ownWrite = true;
			ignition!.ExternalValueUpdate(on ? 1f : 0f);
			ownWrite = false;
		}

		private void Open(string reason)
		{
			if (breaker!.Value < 0.5f)
				return;
			Write(breaker, 0f);
			ModLog.Info(car.ID + ": Hauptschalter aus (" + reason + ")");
		}

		/// <summary>
		/// Stark beschädigte Mechanik: Der Bügel lässt sich nicht mehr heben. Bei der WE2-920 bleibt der Schalter stehen, und Warnton und
		/// Lampen melden die Störung, bis er zurückgestellt oder die Lok repariert ist (Vorgabe). Bei WE2-921/-922 springt er zurück.
		/// </summary>
		private void CheckRaise()
		{
			if (!Wanted)
			{
				raised = false;
				if (Blocked)
					Show(alarm!, PantographAlarm.None);
			}
			else if (!raised)
			{
				float health = damage?.mechanicalPT?.HealthPercentage ?? 1f;
				raised = health >= RaiseHealth;
				if (raised)
				{
					if (Blocked)
						Show(alarm!, PantographAlarm.None);
					return;
				}
				if (Blocked)
					return;
				autoCloseUntil = 0f;
				if (hasBattery)
					Write(pantoSwitch!, 0f);
				else
					Show(alarm!, PantographAlarm.Defect);
				ModLog.Info(car.ID + ": Stromabnehmer lässt sich nicht heben, Mechanik zu " + Mathf.RoundToInt((1f - health) * 100f) + " % beschädigt");
			}
		}

		private void OnTick()
		{
			if (Mp.IsClient)
				return;
			CheckRaise();
			bool on = engineOn!.Value > 0.5f;
			ElectricBrake(on);
			if (on && !running && !starting && breaker!.Value > 0.5f)
			{
				lastPower = Time.time + 8f;			// Spielstand kam erst nach dem Anmelden
				Show(tractionLock!, 0f);
			}
			bool powered = Powered;
			if (powered && Time.time < autoCloseUntil)
			{
				autoCloseUntil = 0f;
				Write(breaker!, 1f);
			}
			// der Hauptschalter springt heraus bzw. lässt sich nicht einlegen
			int now = CellChosen ? 2 : starter!.State ? 1 : 0;
			bool changed = hasBattery && source >= 0 && source != now && Time.time - attached > 3f;		// kurz nach dem Laden stellt das Spiel noch die Sicherungen
			source = now;
			if (breaker!.Value > 0.5f)
			{
				if (changed)
					Open("Stromquelle umgeschaltet");		// auf der neuen muss er wieder von Hand eingelegt werden
				else if (now == 2)
				{
					if (!CellReady)
						Open(electronics!.State ? "Batterie leer" : "Elektrik aus");
					else if (broken != null && broken.Value > 0.5f)
						Open("Umrichter defekt");
					else if (running && !on)
						Open("Umrichter ausgefallen");
				}
				else if (!Up)
				{
					// unter Spannung gesenkt: Der Bügel zieht einen Lichtbogen (Vorgabe). Fällt nur die Sicherung, schaltet zuerst der Hauptschalter ab.
					if (pantoSwitch!.Value < 0.5f && energised && on)
						ShortCircuit("Stromabnehmer mit eingelegtem Hauptschalter gesenkt");
					Open("Stromabnehmer ist unten");
				}
				else if (!powered)
					Open("keine Fahrdrahtspannung");
				else if (broken != null && broken.Value > 0.5f)
					Open("Umrichter defekt");
				else if (running && !on)
					Open("Umrichter ausgefallen");
			}

			// auf Batterie lässt sich der Bügel nicht heben: Der Schalter am Pult springt zurück
			if (batteryFuse != null && batteryFuse.State && pantoSwitch!.Value > 0.5f)
			{
				autoCloseUntil = 0f;
				Write(pantoSwitch, 0f);
			}

			if (breaker.Value < 0.5f)
			{
				Show(tractionLock!, 1f);
				Show(powerFactor!, 0f);			// sofort, nicht erst mit der nächsten Messung
			}
			else if (Locked && throttle!.Value < 0.01f)
				Show(tractionLock!, 0f);

			if (breaker.Value < 0.5f)
			{
				if (on)
					cut!.ExternalValueUpdate(1f);		// setzt die Simulation selbst zurück
				if (ignition!.Value > 0f)
					Ignite(false);
				starting = running = false;
			}
			else if (!on)
			{
				starting = true;
				if (ignition!.Value <= 0f)
					Ignite(true);
			}
			else
			{
				if (starting)
				{
					starting = false;
					Ignite(false);
					ModLog.Info(car.ID + ": Hauptschalter ein" + (OnBattery ? ", Batteriebetrieb" : ""));
				}
				running = true;
			}
		}

		/// <summary>
		/// Bremskraft im Verhältnis zur Hebelstellung: Das Erregerfeld geht mit der Wurzel ein, und oberhalb der Eckgeschwindigkeit gilt
		/// gleiche Leistung statt gleicher Kraft. Nur mit laufendem Umrichter und gewählter Fahrtrichtung.
		/// </summary>
		private void ElectricBrake(bool on)
		{
			if (brakeLever == null || brakeDemand == null)
				return;
			float wanted = on && brakeLever.Value > 0f && motorFuse != null && motorFuse.State && reverser != null && Mathf.Abs(reverser.Value - 0.5f) > 0.25f ? brakeLever.Value : 0f;
			if (wanted > 0f)
				wanted = Mathf.Max(0.01f, Mathf.Round(Mathf.Sqrt(wanted) * Mathf.Min(1f, NewCab.BrakeCorner / Mathf.Max(0.1f, car.GetAbsSpeed())) * 100f) / 100f);
			Show(brakeDemand, wanted);
		}

		private void Update()
		{
			var sim = car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim == null)
				return;
			if (sim != flow)
			{
				Attach(sim);
				if (flow == null)
					return;
			}

			bool raise = Up, free = Catenary.Everywhere, query = Time.time >= nextQuery;
			if (query)
			{
				nextQuery = Time.time + 0.1f;
				sleep?.Tick();
				hasWire = false;
				if (raise)
				{
					var (h, v) = Catenary.Wire(car.transform, foot, end1, end2, amps);
					hasWire = h.HasValue;
					if (h.HasValue)
					{
						wire = h.Value;
						lastWire = Time.time;
					}
					volts = v;
				}
			}

			// kurze Lücken (Weichen, Streckentrenner): Höhe halten, statt nach oben wegzuschießen und den Draht danach zu suchen
			float target = !raise ? HeadJoint.y : Mathf.Clamp((hasWire || Time.time - lastWire < 2f ? wire : free ? FreeHeight : MaxHeight) - Strip, HeadJoint.y, MaxHeight);
			bool touching = raise && Mathf.Abs(height - target) < 0.12f;
			float supply = !touching ? 0f : hasWire && volts > 1f ? volts : free ? NominalVolts : 0f;
			if (supply > MinVolts)
				lastPower = Mathf.Max(lastPower, Time.time);
			if (query && !Mp.IsClient)
			{
				CheckArc(raise, supply);
				CheckStretched(raise, free, target);
				if (!hasBattery && !Blocked)		// WE2-920 ohne Überhebeschutz: Warnung, solange der Bügel ohne Draht ganz ausgefahren ist
					Show(alarm!, raise && !hasWire && !free && target > MaxHeight - Strip - 0.01f && height > target - 0.02f
						&& Time.time - attached > 12f ? PantographAlarm.Stretched : PantographAlarm.None);
				Measure(supply);
			}

			if (Mathf.Abs(height - target) > 0.0005f)
			{
				height = Mathf.MoveTowards(height, target, (arc!.Value + loadArc!.Value > 0.5f ? 6f : touching || raise && height > target ? 2.5f : 0.45f) * Time.deltaTime);
				Pose();
			}
		}

		/// <summary>
		/// Wie bei der 2WE3: Wer mit eingelegtem Hauptschalter in einen stromlosen Abschnitt fährt, zieht einen Lichtbogen.
		/// Hauptschalter und Bügel fallen, die Elektrik nimmt Schaden. Kurzes Abspringen vom Draht zählt nicht.
		/// </summary>
		private void CheckArc(bool raise, float supply)
		{
			if (Time.time > arcUntil)
			{
				Show(arc!, 0f);
				Show(loadArc!, 0f);
			}
			if (supply > MinVolts)
				energised = true;
			else if (!raise)
				energised &= breaker!.Value > 0.5f;		// OnTick muss das Senken unter Spannung noch erkennen
			else if (energised && (hasWire && volts < 100f || !hasWire && Time.time - lastPower > 0.8f))
			{
				energised = false;
				if (breaker!.Value < 0.5f || engineOn!.Value < 0.5f || !AStartGameData.carsAndJobsLoadingFinished)
					return;
				ShortCircuit("stromloser Abschnitt");
				Write(pantoSwitch!, 0f);
			}
		}

		/// <summary>Lichtbogen: Hauptschalter und Fahrmotorsicherung fallen (Vorgabe), unter Last ist der Schaden größer.</summary>
		private void ShortCircuit(string reason)
		{
			energised = false;
			arcUntil = Time.time + 2f;
			bool load = Mathf.Abs(motorAmps!.Value) >= LoadAmps;
			Show(load ? loadArc! : arc!, 1f);
			motorFuse?.ChangeState(false);
			Open("Kurzschluss: " + reason + (load ? ", unter Last" : ""));
		}

		/// <summary>
		/// Bügel ganz ausgefahren, ohne einen Fahrdraht zu finden (Vorgabe): Die WE2-921 und WE2-922 haben einen Überhebeschutz und senken ihn wieder.
		/// Bei der WE2-920 bleibt er oben, das kostet einmal je Heben 10 % Mechanik und 5 % Elektrik.
		/// </summary>
		private void CheckStretched(bool raise, bool free, float target)
		{
			if (!raise || hasWire)
				stretched = false;
			else if (!free && Time.time - attached < 12f)
				stretched = true;			// Fahrdraht wird nach dem Laden erst aufgebaut
			else if (!stretched && !free && target > MaxHeight - Strip - 0.01f && height > target - 0.02f && AStartGameData.carsAndJobsLoadingFinished)
			{
				stretched = true;
				if (hasBattery)
				{
					autoCloseUntil = 0f;
					Write(pantoSwitch!, 0f);
					ModLog.Info(car.ID + ": Überhebeschutz, Stromabnehmer gesenkt (kein Fahrdraht)");
					return;
				}
				damage!.mechanicalPT?.ApplyDamage(damage.mechanicalPT.fullHitPoints * 0.1f);
				damage.electricalPT?.ApplyDamage(damage.electricalPT.fullHitPoints * 0.05f);
				ModLog.Info(car.ID + ": Stromabnehmer überdehnt (kein Fahrdraht), Schaden an Mechanik und Elektrik");
			}
		}

		/// <summary>Anzeigewerte zehnmal je Sekunde, gerundet: hält den Datenverkehr im Multiplayer klein.</summary>
		private void Measure(float supply)
		{
			if (supply > MinVolts)
				lowVoltage = supply < (lowVoltage ? LowVoltsEnd : LowVolts);
			float speed = car.GetAbsSpeed() * 3.6f;
			bool cell = OnBattery;
			float electric = Mathf.Round((damage?.electricalPT?.HealthPercentage ?? 1f) * 100f) / 100f;
			// in Schritten von 2 %, hält den Datenverkehr im Multiplayer klein
			float strong = cell ? Mathf.Round(Mathf.InverseLerp(WeakTo, WeakFrom, charge!.Value) * 50f) / 50f : 1f;
			if (currentLimit != null)
				Show(currentLimit, FullCurrent * Mathf.Sqrt(Mathf.Lerp(WeakForce, 1f, strong)));		// Zugkraft wächst mit dem Quadrat des Stroms
			Show(powerFactor!, Locked ? 0f : (cell ? BatteryPower * Mathf.Lerp(WeakPower, 1f, strong) : (lowVoltage ? LowPower : 1f) * electric) * (Mathf.Round(Mathf.Clamp01(((cell ? BatterySpeed : TopSpeed) + SpeedFade - speed) / SpeedFade) * 20f) / 20f));
			if (breaker!.Value < 0.5f)
				closedAt = -1f;
			else if (closedAt < 0f)
				closedAt = Time.time - attached < 3f ? 0f : Time.time;		// gerade geladener Spielstand: war schon eingelegt
			Show(compressorFactor!, closedAt < 0f || Time.time - closedAt < CompressorDelay && closedAt > 0f ? 0f : cell || lowVoltage ? LowCompressor : 1f);
			// amps = Strom aus dem Fahrdraht (belastet die Oberleitung), angezeigt wird die Summe der Fahrmotoren
			bool load = breaker!.Value > 0.5f && engineOn!.Value > 0.5f && supply > MinVolts;
			float drive = Mathf.Max(0f, power != null ? power.Value : 0f) / Efficiency;
			// Generator = Strom gegen die Spannung. Rollt die Lok gegen die gewählte Fahrtrichtung, drehen sich beide Vorzeichen um
			float braking = brakeDemand != null && brakeDemand.Value > 0f && motorVolts != null && motorAmps!.Value * motorVolts.Value < 0f ? Mathf.Abs(motorAmps.Value * motorVolts.Value) * Efficiency : 0f;
			float charging = hasBattery ? Battery(load, cell && engineOn!.Value > 0.5f ? drive + BatteryIdleWatts : 0f, braking) : 0f;
			amps = load ? Mathf.Max(0f, drive + AuxiliaryWatts + charging - braking) / supply : 0f;
			Show(voltMeter!, Mathf.Round(supply / 10f) * 10f);
			Show(ampMeter!, Mathf.Round(Mathf.Abs(motorAmps!.Value)));
		}

		/// <summary>Batterie leeren, beim elektrischen Bremsen oder unter Fahrdraht laden (Hauptschalter ein). Ergebnis: Ladeleistung.</summary>
		private float Battery(bool line, float used, float braking)
		{
			float time = Mathf.Clamp(Time.time - lastMeasure, 0f, 0.5f);
			lastMeasure = Time.time;
			float charging = charge!.Value < 1f ? Mathf.Max(line ? ChargeWatts : 0f, Mathf.Min(braking - used, RegenWatts)) : 0f;
			if (charging > 0f || braking > used)
				used = 0f;
			if (used > 0f)
				consume!.ExternalValueUpdate(used * time / 1e6f * DV.Globals.G.GameParams.SimParams.ResourceConsumptionModifier);
			else if (charging > 0f)
				refill!.ExternalValueUpdate(charging * time / 1e6f);
			Show(batteryAmps!, Mathf.Round((charging - used) / BatteryVolts / 2f) * 2f);
			return charging;
		}

		private static void Show(Port meter, float value)
		{
			if (meter.Value != value)
				meter.Value = value;
		}

		/// <summary>Zwei Arme mit festen Längen: Die Wippe geht senkrecht, der Ellenbogen weicht nach hinten aus.</summary>
		private void Pose()
		{
			var c = new Vector3(HeadJoint.x, height, HeadJoint.z);
			var d = c - LowerJoint;
			float dist = Mathf.Clamp(d.magnitude, 0.03f, lowerLength + upperLength - 0.02f);
			float cos = (lowerLength * lowerLength + dist * dist - upperLength * upperLength) / (2f * lowerLength * dist);
			var elbow = LowerJoint + Quaternion.AngleAxis(Mathf.Acos(Mathf.Clamp(cos, -1f, 1f)) * Mathf.Rad2Deg, Vector3.right) * d.normalized * lowerLength;

			var lowerTurn = Quaternion.FromToRotation(Elbow - LowerJoint, elbow - LowerJoint);
			var upperTurn = Quaternion.FromToRotation(HeadJoint - Elbow, c - elbow);
			lower.localPosition = LowerJoint;
			lower.localRotation = lowerTurn;
			upper.localPosition = elbow;
			upper.localRotation = upperTurn;
			head.localPosition = c;
			Link(rod, RodFoot, elbow + upperTurn * (RodTop - Elbow), RodTop - RodFoot);
			Link(guide, LowerJoint + lowerTurn * (GuideFoot - LowerJoint), c + (GuideTop - HeadJoint), GuideTop - GuideFoot);
		}

		/// <summary>Stange zwischen zwei Gelenken; kleine Längenunterschiede gleicht die Skalierung aus.</summary>
		private static void Link(Transform t, Vector3 from, Vector3 to, Vector3 rest)
		{
			t.localPosition = from;
			t.localRotation = Quaternion.FromToRotation(rest, to - from);
			t.localScale = new Vector3(1f, 1f, (to - from).magnitude / rest.magnitude);
		}
	}
}
