//FILE:		CabRadio.cs

using System;
using DV.RemoteControls;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Funkfernsteuerung der WE2-922 mit dem Gerät des Spiels:
	/// Schlüssel gedreht = Lok geht auf N, die Hauptluftleitung wird leer (siehe CabBrake) und bleibt es bis zum Funkbetrieb, nach 10 s Start kann sich das Gerät verbinden, Kennleuchten blinken; verbunden = Taster blinkt; Taster gedrückt = Funkbetrieb,
	/// Taster und Kennleuchten leuchten, höchstens so schnell wie am Vmax-Schalter gewählt. Reißt die Verbindung ab oder wird abgeschaltet, läuft die Hauptluftleitung leer und die Kennleuchten blinken.
	/// Mit gestecktem MU-Kabel ist Funkbetrieb nicht möglich (Vorgabe): Kennleuchten blinken schnell, die Hauptluftleitung bleibt leer, das
	/// Diagnosedisplay meldet die Störung, bis das Kabel getrennt oder der Schlüssel zurückgedreht ist.
	/// </summary>
	internal sealed class CabRadio
	{
		public enum Mode { Off, Boot, Wait, Ready, Active, Lost, Blocked }

		private const float Ready = 0f, Boot = 0.2f, Lost = 0.5f, Active = 1f;		// Werte des Anschlusses
		private const float BootTime = 10f;
		/// <summary>Stellungen des Vmax-Schalters in km/h; die letzte (">11") ist die Höchstgeschwindigkeit im Funkbetrieb.</summary>
		private static readonly int[] limits = { 0, 3, 4, 5, 6, 7, 8, 9, 10, 11, 25 };
		private const float SpeedBrake = 0.4f, Notch = 1f / 11f;
		private const float BlinkTime = 0.5f;

		private static readonly Func<LocomotiveRemoteController, bool> signalLost =
			AccessTools.MethodDelegate<Func<LocomotiveRemoteController, bool>>(AccessTools.Method(typeof(LocomotiveRemoteController), "IsSignalLost"));
		private static readonly AccessTools.FieldRef<RemoteControllerModule, LocomotiveRemoteController> pairedWith =
			AccessTools.FieldRefAccess<RemoteControllerModule, LocomotiveRemoteController>("pairedLocomotiveRemote");

		private readonly RemoteControllerModule module;
		private readonly TrainCar car;
		private Port? key, state, speedKnob;
		private Fuse? electronics, allowed;
		private bool owner, slowing;		// owner: Das Gerät dieses Spielers steuert die Lok
		private bool? keyWas;
		private bool stopped;				// Störung MU: Leistung ist schon weggenommen
		private float bootEnd, wanted;		// wanted: Fahrstufe, die der Geschwindigkeitswächter weggenommen hat

		public CabRadio(TrainCar car)
		{
			this.car = car;
			module = car.GetComponent<RemoteControllerModule>();
		}

		private bool Power => electronics != null && electronics.State;
		private bool KeyOn => Power && key != null && key.Value > 0.5f;
		/// <summary>Funkmodus: Schlüssel gedreht. Solange fährt die Lok nicht mit den Hebeln, siehe CabLevers.</summary>
		public bool InUse => KeyOn;
		/// <summary>Störung: Schlüssel gedreht, obwohl ein MU-Kabel steckt.</summary>
		public bool Blocked => KeyOn && car.muModule != null && (car.muModule.FrontCable?.IsConnected == true || car.muModule.RearCable?.IsConnected == true);
		private float State => state?.Value ?? Ready;

		private const float DumpTime = 20f;
		private float dumpEnd = -1f;		// eben ausgeschaltet: Leitung einmal leeren
		/// <summary>Hauptluftleitung leer halten? Die Hebel bleiben dabei stehen.</summary>
		public bool Vents => Now is Mode.Blocked or Mode.Boot or Mode.Wait or Mode.Ready or Mode.Lost || Time.time < dumpEnd;
		/// <summary>Die Leitung ist leer.</summary>
		public void Vented() => dumpEnd = -1f;
		private static bool Blink => Time.time % (2f * BlinkTime) < BlinkTime;

		/// <summary>Kennleuchten außen.</summary>
		public bool LampsLit => KeyOn && (Blocked ? Fast : State > 0.75f || Blink);
		private static bool Fast => Time.time % BlinkTime < BlinkTime / 2f;
		/// <summary>Betriebszustand für Diagnosedisplay und Verlauf.</summary>
		public Mode Now => !KeyOn ? Mode.Off : Blocked ? Mode.Blocked : State > 0.75f ? Mode.Active : State > 0.35f ? Mode.Lost : State > 0.1f ? Mode.Boot : module.IsPaired ? Mode.Ready : Mode.Wait;
		/// <summary>Gewählte Höchstgeschwindigkeit, km/h.</summary>
		public int Limit => limits[Mathf.Clamp(Mathf.RoundToInt((speedKnob?.Value ?? 0f) * (limits.Length - 1)), 0, limits.Length - 1)];
		/// <summary>Leuchttaster neben dem Schlüssel.</summary>
		public bool ButtonLit => Blocked ? Fast : KeyOn && (State > 0.75f || (State > 0.35f || State < 0.1f && module.IsPaired) && Blink);

		public void Connect(SimulationFlow? flow)
		{
			key = flow != null && flow.TryGetPort(NewCab.RadioKey + NewCab.In, out var k) ? k : null;
			state = flow != null && flow.TryGetPort(NewCab.RadioState + NewCab.In, out var s) ? s : null;
			speedKnob = flow != null && flow.TryGetPort(NewCab.RadioSpeed + NewCab.In, out var v) ? v : null;
			electronics = flow != null && flow.TryGetFuse("fusebox.ELECTRONICS_MAIN", out var e) ? e : null;
			allowed = flow != null && flow.TryGetFuse(NewCab.RadioFuse, out var a) ? a : null;
			owner = slowing = false;
			keyWas = null;
			dumpEnd = -1f;
			wanted = 0f;
		}

		public void Press()
		{
			if (!KeyOn || !module.IsPaired || Now is Mode.Boot or Mode.Blocked)
				return;
			if (State > 0.35f)
			{
				owner = slowing = false;
				wanted = 0f;
				Write(Ready);
				Neutral(car.SimController != null ? car.SimController.controlsOverrider : null);
			}
			else
			{
				owner = true;
				Write(Active);
			}
		}

		/// <summary>Befehle des Geräts gelten erst im Funkbetrieb. throttle: Änderung der Fahrstufe, sonst 0.</summary>
		public bool Obeys(float throttle)
		{
			if (!KeyOn || Blocked || State <= 0.75f)
				return false;
			if (throttle < 0f)
				wanted = 0f;				// Lokführer nimmt selbst zurück
			return throttle <= 0f || Speed < Limit;
		}

		private float Speed => Mathf.Abs(car.GetForwardSpeed()) * 3.6f;

		private void Write(float value)
		{
			if (state != null && state.Value != value)
				state.ExternalValueUpdate(value);
		}

		public void Tick(BaseControlsOverrider? controls)
		{
			if (state == null || allowed == null || controls == null)
				return;
			bool on = KeyOn;
			if (Blocked)
			{
				// einmal Leistung weg, Kopplung gesperrt. Danach startet die Anlage von vorn
				if (allowed.State)
					allowed.ChangeState(false);
				if (!stopped)
					Neutral(controls);
				stopped = true;
				keyWas = true;
				owner = slowing = false;
				wanted = 0f;
				Write(Boot);
				bootEnd = Time.time + BootTime;
				return;
			}
			stopped = false;
			if (on && keyWas == false)
			{
				// Schlüssel eben gedreht: Lok sichern, dann startet die Anlage
				bootEnd = Time.time + BootTime;
				Write(Boot);
				Neutral(controls);
			}
			else if (on && keyWas == null && State > 0.1f && State < 0.35f)
				bootEnd = Time.time + BootTime;
			else if (!on && keyWas == true)
			{
				// Funkmodus aus: Lok bleibt ohne Richtung und Leistung stehen, die Bremse legt einmal an
				Neutral(controls);
				dumpEnd = Time.time + DumpTime;
			}
			keyWas = on;
			if (on && State > 0.1f && State < 0.35f && Time.time >= bootEnd)
				Write(Ready);
			// ohne Schlüssel, ohne Strom oder während des Starts keine Kopplung; das Spiel trennt ein verbundenes Gerät dabei selbst
			bool pair = on && !(State > 0.1f && State < 0.35f);
			if (allowed.State != pair)
				allowed.ChangeState(pair);
			if (!on)
			{
				if (owner && State > 0.35f && !Power)
					controls.Throttle?.Set(0f);				// Strom weg mitten im Funkbetrieb
				owner = slowing = false;
				wanted = 0f;
				Write(Ready);
				return;
			}
			if (!owner)
				return;
			var remote = module.IsPaired ? pairedWith(module) : null;
			bool connected = remote != null && remote.InControl && !signalLost(remote);
			if (!connected)
			{
				if (State > 0.75f)
				{
					Write(Lost);
					controls.Throttle?.Set(0f);
				}
				wanted = 0f;
				if (controls.Throttle != null && controls.Throttle.Value > 0f)
					controls.Throttle.Set(0f);
				return;
			}
			Write(Active);

			// Geschwindigkeitswächter: oberhalb Leistung weg, darunter wieder eine Stufe schwächer, bergab bremst er
			float speed = Speed, limit = Limit;
			if (controls.Throttle != null)
			{
				float now = controls.Throttle.Value;
				if (speed > limit && now > 0f)
				{
					wanted = Mathf.Max(wanted, now);
					controls.Throttle.Set(0f);
				}
				else if (wanted > 0f && limit > 0f && speed < limit - Mathf.Max(0.4f, limit * 0.05f))
				{
					if (now <= 0f)
						controls.Throttle.Set(Mathf.Max(wanted - Notch, Notch));
					wanted = 0f;
				}
				else if (limit == 0f)
					wanted = 0f;
			}
			if (controls.IndependentBrake == null)
				return;
			if (speed > limit + Mathf.Max(0.8f, limit * 0.08f) && !slowing && controls.IndependentBrake.Value < SpeedBrake)
			{
				slowing = true;
				controls.IndependentBrake.Set(SpeedBrake);
			}
			else if (slowing && speed < Mathf.Max(limit * 0.96f, 0.1f))
			{
				slowing = false;
				controls.IndependentBrake.Set(0f);
			}
		}

		private static void Neutral(BaseControlsOverrider? controls)
		{
			controls?.Throttle?.Set(0f);
			controls?.DynamicBrake?.Set(0f);
			controls?.Reverser?.Set(0.5f);
		}
	}
}
