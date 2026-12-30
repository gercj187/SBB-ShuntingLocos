//FILE:		CabDead.cs

using System;
using System.Collections.Generic;
using System.Linq;
using DV.CabControls;
using DV.Simulation.Ports;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// WE2-922 ohne Elektrik, auch nach der Abschaltautomatik (Vorgabe): Alle elektrischen Bedienelemente sind ohne Funktion, am Pult wie über
	/// Tastatur und Bildschirm-Anzeige, bewegen lassen sie sich trotzdem (Vorgabe): Tasten klicken und springen zurück, Drehschalter und Kombihebel
	/// bleiben stehen, wie man sie stellt. Das gilt erst, wenn die Elektrik wieder da ist (Kombihebel: CabMaster). Die Bremshebel, Handbremse, Absperrhahn, Sicherungen, Fenster und Türen gehen immer, die Taste zum Lösen der
	/// Bremse nicht. Dazu läuft die Hauptluftleitung leer (CabBrake). Die Taste Kabinenlicht wirkt dann wie der Taster an der Treppe: 30 s Licht (Vorgabe).
	/// </summary>
	internal sealed class CabDead
	{
		private const string Throttle = "throttle.EXT_IN", Reverser = "reverser.CONTROL_EXT_IN", Dynamic = NewCab.DynamicBrake + NewCab.In,
			Horn = "hornControl.EXT_IN", Sander = "sander.CONTROL_EXT_IN", CabLight = "cabLightControl.EXT_IN";
		/// <summary>Bedienelemente, deren Befehl ohne Strom verfällt. Drehschalter gehören nicht dazu: Was an ihnen hängt, ist ohne Strom ohnehin aus.</summary>
		private static readonly HashSet<string> controls = new(new[]
		{
			Throttle, Reverser, Dynamic, Horn, Sander, "headlightsControlFront.EXT_IN", "headlightsControlRear.EXT_IN",
			CabLight, ElectricCab.PantographPort, ElectricCab.BreakerPort,
		}.Concat(new[]
		{
			NewCab.LightFrontOn, NewCab.LightRearOn, NewCab.Equalize, NewCab.BrakeRelease, NewCab.LampTest,
		}.Select(id => id + NewCab.In)));
		private static readonly string[] momentary = { Horn, Sander, NewCab.Equalize + NewCab.In, NewCab.BrakeRelease + NewCab.In, NewCab.LampTest + NewCab.In };
		private const float Settle = 3f;			// nach dem Laden stellt das Spiel erst noch die gespeicherten Werte

		private static readonly HashSet<Port> locked = new();
		private static readonly List<Port> refused = new();
		private static readonly Dictionary<Port, CabExtras> lights = new();		// Schalter des Kabinenlichts
		private static readonly AccessTools.FieldRef<Port, Action<float>?> updated = AccessTools.FieldRefAccess<Port, Action<float>?>("ValueUpdatedInternally");
		/// <summary>Die Lok stellt den Anschluss gerade selbst, das ist immer erlaubt.</summary>
		public static bool Own;

		private readonly TrainCar car;
		private readonly List<Port> ports = new(), drive = new(), rest = new();
		private Fuse? electronics;
		private float since;
		private bool? dead;

		public CabDead(TrainCar car) => this.car = car;

		public void Connect(SimulationFlow? flow)
		{
			Remove();
			electronics = flow != null && flow.TryGetFuse("fusebox.ELECTRONICS_MAIN", out var fuse) ? fuse : null;
			since = Time.time;
			dead = null;
			if (flow == null)
				return;
			foreach (string id in controls)
				if (flow.TryGetPort(id, out var port))
				{
					(id is Throttle or Reverser or Dynamic ? drive : ports).Add(port);
					if (momentary.Contains(id))
						rest.Add(port);
					if (id == CabLight)
						lights[port] = car.GetComponent<CabExtras>();
				}
		}

		public void Remove()
		{
			foreach (var port in ports.Concat(drive))
			{
				locked.Remove(port);
				lights.Remove(port);
			}
			ports.Clear();
			drive.Clear();
			rest.Clear();
		}

		/// <summary>Bedienelemente ohne Funktion?</summary>
		public bool Off => electronics != null && (!electronics.State || dead == true);
		public bool Cable => car.muModule != null && (car.muModule.FrontCable?.IsConnected == true || car.muModule.RearCable?.IsConnected == true);

		public void Tick()
		{
			if (electronics == null || dead == null && Time.time - since < Settle)
				return;
			bool now = !electronics.State;
			if (now != dead)
			{
				if (now && dead != null && !Mp.IsClient)
				{
					Own = true;
					foreach (var port in rest)
						port.ExternalValueUpdate(port.id == Horn ? 0.5f : 0f);			// Horn ruht in der Mitte; mitten im Hupen oder Sanden ausgegangen
					Own = false;
				}
				dead = now;
				foreach (var port in ports)
					Lock(port, now);
			}
			// Am MU-Kabel geben die anderen Loks Richtung und Leistung vor: Die muss sie sich merken, sonst zieht sie später falsch herum
			foreach (var port in drive)
				Lock(port, now && !Cable);

			// abgewiesene Bedienung: Griffe und Anzeigen springen auf den echten Wert zurück
			for (int i = refused.Count - 1; i >= 0; i--)
				if (ports.Contains(refused[i]) || drive.Contains(refused[i]))
				{
					var port = refused[i];
					refused.RemoveAt(i);
					Own = true;
					updated(port)?.Invoke(port.Value);
					Own = false;
				}

			static void Lock(Port port, bool on)
			{
				if (on)
					locked.Add(port);
				else
					locked.Remove(port);
			}
		}

		[HarmonyPatch(typeof(Port), nameof(Port.ExternalValueUpdate))]
		private static class LockPatch
		{
			private static bool Prefix(Port __instance, float newValue)
			{
				// beim Client kommen auf diesem Weg auch die Werte des Hosts
				if (locked.Count == 0 || Own || Mp.IsClient || !locked.Contains(__instance))
					return true;
				Refuse(__instance, newValue);
				return false;
			}
		}

		private static void Refuse(Port port, float value)
		{
			if (value == port.Value)
				return;
			if (lights.TryGetValue(port, out var cab))
				cab.StairButton();
			if (value != port.Value && !refused.Contains(port))
				refused.Add(port);
		}

		/// <summary>Bedienung am Pult, auch beim Client: Die Taste klickt, springt aber wieder zurück.</summary>
		[HarmonyPatch(typeof(InteractablePortFeeder), "OnControlChanged")]
		private static class HandPatch
		{
			private static bool Prefix(ValueChangedEventArgs v, Port ___port)
			{
				if (locked.Count == 0 || Own || ___port == null || !locked.Contains(___port))
					return true;
				Refuse(___port, v.newValue);
				return false;
			}
		}
	}
}
