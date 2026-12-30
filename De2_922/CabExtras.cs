//FILE:		CabExtras.cs

using System.Collections.Generic;
using System.Linq;
using DV.Openables;
using DV.Rain;
using DV.RemoteControls;
using DV.Simulation.Cars;
using DV.Utils;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Teile der WE2-922, die auch ohne geladenen Führerstand stimmen müssen: Schiebefenster und Schranktüren (von außen sichtbar),
	/// Regenautomatik der Scheibenwischer, Störungsverlauf der Bildschirme, Leselampen, Lichtwahlschalter und Funkfernsteuerung.
	/// </summary>
	internal sealed class CabExtras : MonoBehaviour
	{
		public const string Slide = "De2_922_Slide";
		private const int Auto = 4;						// Stufe A
		private const float RainTime = 0.5f, LampTime = 0.1f, LampPower = 2.2f;
		/// <summary>Schnellste Stufe der Scheibenwischer (das Spiel nutzt höchstens 1,2). Darüber springt das Blatt je Rechenschritt zu weit und lässt nasse Streifen stehen.</summary>
		public const float FastWipers = 1.5f;
		private const float WiperJump = 0.03f;
		private static readonly int tiling = Shader.PropertyToID("_MainTex_ST"), emission = Shader.PropertyToID("_EmissionColor"), tone = Shader.PropertyToID("_Color");
		private const float OpenGap = 0.08f;			// ab hier dringt der Schall ungedämpft herein

		/// <summary>Klänge der Schiebefenster (aus der DE2).</summary>
		public static AudioClip? SlideSound, SlideStop;
		/// <summary>Türen- und Fensterabfrage des Spiels und zugehörige Lok, siehe WindowSoundPatch.</summary>
		public static readonly Dictionary<DoorsAndWindowsController, CabExtras> Doors = new();
		/// <summary>Funkempfänger und zugehörige Lok, siehe RadioCommandPatch.</summary>
		public static readonly Dictionary<RemoteControllerModule, CabExtras> Remotes = new();

		public CabLights Lights = null!;
		public CabRadio Radio = null!;
		public CabBrake Brake = null!;
		public CabFaults Faults = null!;
		public CabPaint Paint = null!;
		public CabLamps Bulbs = null!;
		private CabFlicker flicker = null!;
		private readonly CabMaster master = new();
		private CabSleep sleep = null!;
		private CabDead dead = null!;
		private readonly Renderer[] lenses = new Renderer[2];
		private readonly Light[] beams = new Light[2];
		private readonly Port?[] lampPorts = new Port?[2];
		private readonly AudioSource?[] sounds = new AudioSource?[2];
		private Renderer radioLens = null!;
		private GameObject[] radioGlare = null!;
		private DoorsAndWindowsController? doors;
		private RemoteControllerModule? remote;
		private Fuse? electronics;
		private float nextLamp;

		private const float StairTime = 30f;			// Licht ohne Elektrik-Sicherung (Vorgabe)
		private CabLightsController? cabLights;
		private Port? cabLight, stairLight, lampTest;
		private bool stairLit;
		private float stairEnd;

		/// <summary>Verlauf des Hauptdisplays.</summary>
		public CabLog Log = null!;

		private readonly List<(string Port, Transform Part, bool Turns)> parts = new();
		private readonly List<(Port Port, Transform Part, bool Turns, Quaternion Closed)> moving = new();
		private TrainCar? car;
		private SimulationFlow? flow;
		private WiperController? wipers, wipersRear;
		private Port? rearKnob;
		private int rearStep = -1;
		/// <summary>Zeitpunkt des letzten Ein- und Ausschaltens der Elektronik, für Start- und Abschaltbild der Bildschirme.</summary>
		public float PowerOn { get; private set; } = -1000f;
		public float PowerOff { get; private set; } = -1000f;
		/// <summary>So viel länger dauert das Hochfahren der Bildschirme, festgelegt beim Einschalten.</summary>
		public float BootSlow { get; private set; } = 1f;
		private DV.Damage.DamageController? damage;
		private bool? powered;
		/// <summary>Elektrik an? Ohne sie sind die Tasten ohne Funktion.</summary>
		public bool Powered => electronics == null || electronics.State;
		private Transform? handWheel;
		private Quaternion handWheelRest;
		private float handWheelShown = -1f;
		private readonly Port?[] blindPorts = new Port?[2];
		private readonly Transform?[] blindBars = new Transform?[2], blindCloths = new Transform?[2];
		private readonly float[] blindShown = { -1f, -1f };
		private MaterialPropertyBlock block = null!;
		private float next;

		private void Awake()
		{
			car = GetComponent<TrainCar>();
			parts.Add((NewCab.WindowRight, transform.Find(Slide + "Right"), false));
			parts.Add((NewCab.WindowLeft, transform.Find(Slide + "Left"), false));
			for (int i = 0; i < 2; i++)
			{
				sounds[i] = Sound(parts[i].Part);
				lenses[i] = transform.Find(NewCab.ReadLamp + (i + 1)).GetComponent<Renderer>();
				beams[i] = lenses[i].GetComponentInChildren<Light>(true);
				beams[i].gameObject.AddComponent<DV.VFX.ItemLight>().light = beams[i];
				beams[i].gameObject.SetActive(true);
			}
			radioLens = transform.Find("LocoDE2_Body/" + NewCab.RadioLens).GetComponent<Renderer>();
			radioGlare = radioLens.transform.Cast<Transform>().Select(t => t.gameObject).ToArray();
			cabLights = GetComponentInChildren<CabLightsController>(true);
			Lights = new CabLights(transform);
			Radio = new CabRadio(car);
			Log = new CabLog(Radio);
			Brake = new CabBrake(car, Radio);
			Bulbs = new CabLamps(car);
			flicker = new CabFlicker(car, cabLights!);
			Faults = new CabFaults(car, Radio, Lights, Bulbs);
			Paint = new CabPaint(car);
			damage = car.GetComponent<DV.Damage.DamageController>();
			sleep = new CabSleep(car);
			dead = new CabDead(car);
			for (int i = 0; i < 2; i++)
			{
				blindBars[i] = transform.Find(NewCab.BlindOut + (i + 1));
				blindCloths[i] = transform.Find(NewCab.ClothOut + (i + 1));
				panes[i] = transform.Find("StuffThatCanBeDisabledWhenNotClose/" + parts[i].Part.name + "Rain");
			}
			paneZ = panes[0]!.localPosition.z;
			blindTop = blindBars[0]!.localPosition.y;
			remote = GetComponent<RemoteControllerModule>();
			Remotes[remote] = this;
			block = new MaterialPropertyBlock();
			foreach (var w in GetComponentsInChildren<WiperController>(true))
			{
				// eigene Felder: Sonst teilen sich alle Loks die Werte der Vorlage
				w.speeds = (float[])w.speeds.Clone();
				w.timeBetweenWipes = (float[])w.timeBetweenWipes.Clone();
				if (w.name == NewCab.WipersRear)
					wipersRear = w;
				else
					wipers = w;
			}
		}

		/// <summary>
		/// Taster an der Treppe, ohne Elektrik auch die Taste am Pult (CabDead): schaltet den Schalter des Kabinenlichts mit. Ist die Elektrik aus, brennt das Licht 30 s, dann geht der Schalter
		/// zurück; wird die Elektrik in dieser Zeit eingeschaltet, bleibt es an.
		/// </summary>
		public void StairButton()
		{
			if (cabLight == null || stairLight == null)
				return;
			bool power = electronics != null && electronics.State, burns = power ? cabLight.Value > 0.5f : stairLight.Value > 0.5f;
			if (!power && !burns && flicker.Dead)
				return;					// Lampen defekt: Die Taste klickt nur
			CabDead.Own = true;				// das 30-s-Licht geht auch ohne Elektrik
			cabLight.ExternalValueUpdate(burns ? 0f : 1f);
			CabDead.Own = false;
			stairLight.ExternalValueUpdate(burns || power ? 0f : 1f);
		}

		/// <summary>Taste "Lampentest" gedrückt: Meldelampen, Leuchttasten und Kennleuchten an, ohne Scheinwerfer und Innenlicht.</summary>
		public bool Testing => lampTest != null && lampTest.Value > 0.5f;
		public void LampTest(bool on) => lampTest?.ExternalValueUpdate(on ? 1f : 0f);

		private void Stairs()
		{
			if (stairLight == null || cabLight == null || electronics == null || cabLights == null)
				return;
			bool on = stairLight.Value > 0.5f;
			if (on && electronics.State)
			{
				// Elektrik kam dazu: Der Schalter steht auf Ein, ab jetzt führt das Spiel die Lampe
				stairLight.ExternalValueUpdate(0f);
				on = false;
			}
			else if (on && (cabLight.Value < 0.5f || stairLit && Time.time >= stairEnd))
			{
				stairLight.ExternalValueUpdate(0f);
				cabLight.ExternalValueUpdate(0f);
				on = false;
			}
			if (on == stairLit)
				return;
			stairLit = on;
			stairEnd = Time.time + StairTime;
			if (electronics.State)
				return;					// mit Strom schaltet das Spiel die Lampe selbst
			foreach (var lamp in cabLights.lights)
				lamp.SetActive(on);
			foreach (var r in cabLights.lightRenderers)
				r.sharedMaterial = on ? cabLights.lightsLit : cabLights.lightsUnlit;
		}

		private void OnDestroy()
		{
			Brake?.Remove();
			Paint?.Remove();
			Bulbs?.Remove();
			dead?.Remove();
			if (remote is not null)
				Remotes.Remove(remote);
			if (doors is not null)
				Doors.Remove(doors);
		}

		/// <summary>Laufgeräusch an der Scheibe; Lautstärkekurve und Mischpult wie das Wischgeräusch der Lok.</summary>
		private AudioSource? Sound(Transform pane)
		{
			var model = GetComponentsInChildren<AudioSource>(true).FirstOrDefault(a => a.name == "AudioSourceSlide");
			if (model == null || SlideSound == null)
				return null;
			var source = Instantiate(model.gameObject, pane, false).GetComponent<AudioSource>();
			source.name = "De2_922_SlideSound";
			source.transform.localPosition = new Vector3(pane.name.EndsWith("Right") ? 1.35f : -1.35f, 3.05f, -0.88f);
			source.gameObject.SetActive(true);
			source.playOnAwake = false;
			source.Stop();
			source.clip = SlideSound;
			source.loop = true;
			source.pitch = 0.85f;
			source.volume = 0f;
			return source;
		}

		/// <summary>Ist ein Schiebefenster offen? Dann klingt es im Führerstand wie bei offener Tür.</summary>
		public bool AnyWindowOpen()
		{
			foreach (var m in moving)
				if (!m.Turns && m.Port.Value > OpenGap)
					return true;
			return false;
		}

		private void Power()
		{
			if (electronics == null)
				return;
			bool now = electronics.State;
			if (powered != null && powered != now)
			{
				if (now)
				{
					PowerOn = Time.time;
					// beschädigte Elektronik fährt langsamer hoch (Vorgabe): ganz heil 1fach, ganz kaputt 5fache Zeit
					BootSlow = 1f + 4f * (1f - Mathf.Clamp01(damage?.electricalPT?.HealthPercentage ?? 1f));
				}
				else
					PowerOff = Time.time;
			}
			powered = now;
		}

		private void Lamps()
		{
			bool power = electronics != null && electronics.State;
			if (car != null && car.isExploded)
			{
				// ausgebrannt: Gläser gehören jetzt Burnt
				foreach (var beam in beams)
					beam.enabled = false;
				return;
			}
			for (int i = 0; i < 2; i++)
			{
				float bright = power ? lampPorts[i]?.Value ?? 0f : 0f;
				bool on = bright > 0.01f;
				beams[i].intensity = bright * LampPower;
				if (beams[i].enabled != on)
					beams[i].enabled = on;
				Show(lenses[i], on, NewCab.LampLit, NewCab.LampDark);
				// Glas wird mit dem Dimmer heller
				if (lampShown[i] != bright)
				{
					lampShown[i] = bright;
					float glow = on ? Mathf.Lerp(0.16f, 1f, bright) : 1f;
					block.Clear();
					block.SetColor(emission, NewCab.LampLit.GetColor(emission) * glow);
					block.SetColor(tone, on ? Color.Lerp(new Color(0.62f, 0.62f, 0.62f), Color.white, bright) : Color.white);
					lenses[i].SetPropertyBlock(on ? block : null);
				}
			}
			bool radio = Radio.LampsLit || power && Testing;
			Show(radioLens, radio, NewCab.LabelsLit, NewCab.LabelsDark);
			foreach (var glare in radioGlare)
				if (glare.activeSelf != radio)
					glare.SetActive(radio);

			static void Show(Renderer r, bool on, Material lit, Material dark)
			{
				var m = on ? lit : dark;
				if (r.sharedMaterial != m)
					r.sharedMaterial = m;
			}
		}

		/// <summary>Scheibe fährt: Laufgeräusch, am Ende Anschlag.</summary>
		private void Hear(int i, float speed, bool end)
		{
			var source = sounds[i];
			if (source == null)
				return;
			float loud = Mathf.Clamp01(speed / 0.6f) * 0.8f;
			if (loud == 0f && !source.isPlaying)
				return;
			source.volume = Mathf.MoveTowards(source.volume, loud, 6f * Time.deltaTime);
			if (loud > 0f && !source.isPlaying)
				source.Play();
			else if (source.volume <= 0f)
				source.Stop();
			if (end && SlideStop != null)
				source.PlayOneShot(SlideStop, 1f);
		}

		private void FixedUpdate() => Bulbs.Watch();
		private void OnCollisionEnter(Collision collision) => Bulbs.Touch(collision);

		private void Update()
		{
			if (Time.time >= nextLamp)
			{
				nextLamp = Time.time + LampTime;
				var controls = car != null && car.SimController != null ? car.SimController.controlsOverrider : null;
				CabDead.Own = true;				// was die Lok selbst stellt, geht auch ohne Strom
				try
				{
					Lights.Tick(controls);
					Radio.Tick(controls);
					Lamps();
					Stairs();
				}
				finally
				{
					CabDead.Own = false;
				}
				Power();
				sleep.Tick();
				Bulbs.Tick();
				flicker.Tick();
				dead.Tick();
				Log.Tick();
				Faults.Tick();
				RearWipers();
			}
			if (Time.time >= next)
			{
				next = Time.time + RainTime;
				Connect();
				Paint.Tick();
				Rain();
				var now = car != null && car.loadedExternalInteractables != null ? car.loadedExternalInteractables.GetComponent<DoorsAndWindowsController>() : null;
				if (now != doors)
				{
					if (doors is not null)
						Doors.Remove(doors);
					doors = now;
					if (now != null)
						Doors[now] = this;
				}
			}
			flicker.Update();
			Blinds();
			master.Tick(car != null && car.SimController != null ? car.SimController.controlsOverrider : null, Radio.InUse, dead.Off, dead.Cable);
			if (handWheel != null && car != null && car.brakeSystem.handbrakePosition != handWheelShown)
			{
				handWheelShown = car.brakeSystem.handbrakePosition;
				handWheel.localRotation = handWheelRest * Quaternion.AngleAxis((handWheelShown - 0.5f) * NewCab.HandWheelRange, Vector3.forward);
			}
			for (int i = 0; i < moving.Count; i++)
			{
				var m = moving[i];
				if (m.Turns)
				{
					var turn = m.Closed * Quaternion.Euler(0f, m.Port.Value * NewCab.CabinetAngle, 0f);
					if (m.Part.localRotation != turn)
						m.Part.localRotation = turn;
				}
				else
				{
					var p = m.Part.localPosition;
					float way = m.Port.Value * NewCab.WindowWay;
					float z = Mathf.MoveTowards(p.z, way, 3f * Time.deltaTime), speed = Time.deltaTime > 0f ? Mathf.Abs(z - p.z) / Time.deltaTime : 0f;
					int side = m.Part == parts[0].Part ? 0 : 1;
					Hear(side, speed < 0.01f ? 0f : speed, speed > 0.05f && (z <= 0.001f || z >= NewCab.WindowWay - 0.001f));
					if (z != p.z)
						m.Part.localPosition = new Vector3(p.x, p.y, z);
					var pane = panes[side];
					if (pane != null && pane.localPosition.z != paneZ + z)
						pane.localPosition = new Vector3(pane.localPosition.x, pane.localPosition.y, paneZ + z);
				}
			}
		}

		private void Connect()
		{
			var sim = car != null && car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim == flow)
				return;
			flow = sim;
			moving.Clear();
			Lights.Connect(sim);
			Radio.Connect(sim);
			Log.Connect(sim);
			Brake.Connect(sim);
			master.Connect(sim);
			sleep.Connect(sim);
			Bulbs.Connect(sim);
			flicker.Connect(sim);
			dead.Connect(sim);
			Faults.Connect(sim);
			rearKnob = sim != null && sim.TryGetPort(NewCab.WipersRear + NewCab.In, out var rear) ? rear : null;
			powered = null;
			rearStep = -1;
			blindPorts[0] = sim != null && sim.TryGetPort(NewCab.Blind1 + NewCab.In, out var blind1) ? blind1 : null;
			blindPorts[1] = sim != null && sim.TryGetPort(NewCab.Blind2 + NewCab.In, out var blind2) ? blind2 : null;
			cabLight = sim != null && sim.TryGetPort("cabLightControl.EXT_IN", out var cab) ? cab : null;
			stairLight = sim != null && sim.TryGetPort(NewCab.StairLight + NewCab.In, out var stair) ? stair : null;
			lampTest = sim != null && sim.TryGetPort(NewCab.LampTest + NewCab.In, out var test) ? test : null;
			lampPorts[0] = sim != null && sim.TryGetPort(NewCab.DeskLamp1 + NewCab.In, out var lamp1) ? lamp1 : null;
			lampPorts[1] = sim != null && sim.TryGetPort(NewCab.DeskLamp2 + NewCab.In, out var lamp2) ? lamp2 : null;
			electronics = sim != null && sim.TryGetFuse("fusebox.ELECTRONICS_MAIN", out var fuse) ? fuse : null;
			if (sim == null)
				return;
			// Ansicht durch die Fenster, solange der Führerstand nicht geladen ist
			var lod = parts.Count == 2 && car!.interiorLOD != null ? car.interiorLOD.Find("InteriorLOD") : null;
			if (lod != null)
			{
				parts.Add((NewCab.CabinetPipes, lod.Find("De2_922_Cabinet_Pipes"), true));
				parts.Add((NewCab.CabinetSmall, lod.Find("De2_922_Cabinet_Small"), true));
				parts.Add((NewCab.Cabinet2, lod.Find("De2_922_Cabinet_2"), true));
				handWheel = lod.Find(NewCab.HandWheelOut);
				if (handWheel != null)
					handWheelRest = handWheel.localRotation;
			}
			foreach (var p in parts)
				if (p.Part != null && sim.TryGetPort(p.Port + NewCab.In, out var port))
					moving.Add((port, p.Part, p.Turns, p.Part.localRotation));
		}

		/// <summary>Stufe A: ohne Regen aus, bei Nieselregen im Abstand von einigen Sekunden, bei starkem Regen durchgehend und schnell.</summary>
		private void Rain()
		{
			var manager = SingletonBehaviour<WindowSimulationManager>.Instance;
			float rain = manager != null ? manager.rainAmount : 0f;
			// Weiter springt das Blatt im Spiel sonst nie; über dieser Grenze lässt es einen Streifen aus
			var settings = SingletonBehaviour<WindowSettings>.Instance;
			if (settings != null && settings.wiperEdgeMaxDistance < WiperJump)
				settings.wiperEdgeMaxDistance = WiperJump;
			foreach (var w in new[] { wipers, wipersRear })
				if (w != null && w.speedIndex == Auto)
				{
					w.speeds[Auto] = rain < 0.02f ? 0f : rain < 0.7f ? 1f : FastWipers;
					w.timeBetweenWipes[Auto] = rain < 0.4f ? Mathf.Round(Mathf.Lerp(9f, 2f, rain / 0.4f)) : 0f;
				}
		}

		/// <summary>Wischer hinten: Schalter auf Pult 2, wie vorn nur mit eingeschalteter Elektrik.</summary>
		private void RearWipers()
		{
			if (wipersRear == null)
				return;
			int step = rearKnob != null && electronics != null && electronics.State ? Mathf.RoundToInt(rearKnob.Value * (wipersRear.speeds.Length - 1)) : 0;
			if (step == rearStep)
				return;
			rearStep = step;
			wipersRear.SetSpeed(step);
		}

		/// <summary>Rollos hängen an der Lok und folgen ihren Anschlüssen; das Stoffmuster läuft mit statt sich zu dehnen (4 Kacheln je Meter).</summary>
		private void Blinds()
		{
			for (int i = 0; i < 2; i++)
			{
				var bar = blindBars[i];
				var cloth = blindCloths[i];
				float value = blindPorts[i]?.Value ?? 0f;
				if (bar == null || cloth == null || blindShown[i] == value)
					continue;
				var p = bar.localPosition;
				blindShown[i] = value;
				float way = value * NewCab.BlindWay, height = 0.05f + way;
				bar.localPosition = new Vector3(p.x, blindTop - way, p.z);
				cloth.localScale = new Vector3(1f, height, 1f);
				block.Clear();
				block.SetVector(tiling, new Vector4(1f, 4f * height, 0f, 0f));
				cloth.GetComponent<Renderer>().SetPropertyBlock(block);
			}
		}

		private float blindTop, paneZ;
		private readonly Transform?[] panes = new Transform?[2];		// Regenscheiben der Schiebefenster
		private readonly float[] lampShown = { -1f, -1f };
	}

	/// <summary>Kollision der Schiebescheibe: Das Spiel hängt die Kollisionsteile an einen eigenen Körper, deshalb fährt sie selbst mit.</summary>
	internal sealed class SlideHit : MonoBehaviour
	{
		public string Port = "";
		private TrainCar? car;
		private float next;

		private void Update()
		{
			if (Time.time < next)
				return;
			next = Time.time + 0.2f;
			if (car == null && (car = TrainCar.Resolve(gameObject)) == null)
				return;
			var sim = car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim == null || !sim.TryGetPort(Port, out var port))
				return;
			var at = new Vector3(0f, 0f, port.Value * NewCab.WindowWay);
			if (transform.localPosition != at)
				transform.localPosition = at;
		}
	}
}
