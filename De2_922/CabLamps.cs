//FILE:		CabLamps.cs

using System;
using System.Collections.Generic;
using DV.Damage;
using DV.Simulation.Cars;
using HarmonyLib;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Scheinwerfer der WE2-922 gehen vorn und hinten getrennt kaputt. Das Spiel schaltet sonst alle ab, sobald die Karosserie zur Hälfte
	/// beschädigt ist. Hier zählt für jede Seite der Schaden, den sie abbekommen hat: Ein Aufprall trifft die Seite, an der er war, Feuer oder
	/// Explosionen treffen beide halb. Ab 25 % sind die Lampen der Seite defekt, bis die Lok repariert ist. Der Schaden je Seite ist ein
	/// Anschluss der Simulation (Speichern, Multiplayer), gerechnet wird beim Host.
	/// </summary>
	internal sealed class CabLamps
	{
		private const float Limit = 0.25f;			// Anteil der ganzen Karosserie
		private const float Middle = 1.5f;			// so nah an der Lokmitte trifft ein Stoß beide Seiten
		private const float Recent = 0.3f, Push = 0.4f;		// Sekunden, m/s: Geschwindigkeitssprung, der als Aufprall gilt
		private const float Settle = 3f;

		private static readonly Dictionary<HeadlightsMainController, CabLamps> all = new();
		private static readonly Action<HeadlightsMainController, bool> refresh =
			AccessTools.MethodDelegate<Action<HeadlightsMainController, bool>>(AccessTools.Method(typeof(HeadlightsMainController), "OnFuseChanged"));

		private readonly TrainCar car;
		private readonly HeadlightsMainController lights;
		private Port? front, rear;
		private CarDamageModel? body;
		private float since, health = 1f, hitTime = -10f, hitPlace, slow;
		private bool ready, frontWas, rearWas;

		public CabLamps(TrainCar car)
		{
			this.car = car;
			lights = car.GetComponentInChildren<HeadlightsMainController>(true);
			all[lights] = this;
		}

		public void Remove()
		{
			all.Remove(lights);
			if (body != null)
				body.CarEffectiveHealthStateUpdate -= Hurt;
			body = null;
		}

		public void Connect(SimulationFlow? flow)
		{
			front = Find(NewCab.LampDamageFront);
			rear = Find(NewCab.LampDamageRear);
			since = Time.time;
			ready = false;
			if (body == null && car.CarDamage != null)
			{
				body = car.CarDamage;
				body.CarEffectiveHealthStateUpdate += Hurt;
			}

			Port? Find(string id) => flow != null && flow.TryGetPort(id + NewCab.In, out var port) ? port : null;
		}

		/// <summary>Sind die Lampen dieser Seite defekt? Vorn = Seite von Pult 1.</summary>
		public bool Broken(bool frontSide) => ((frontSide ? front : rear)?.Value ?? 0f) >= Limit;

		public void Tick()
		{
			if (!ready && body != null && Time.time - since > Settle)
			{
				ready = true;				// Spielstand ist geladen, ab jetzt zählt neuer Schaden
				health = body.EffectiveHealthPercentage;
				Fit();
			}
			if (frontWas == Broken(true) && rearWas == Broken(false))
				return;
			frontWas = Broken(true);
			rearWas = Broken(false);
			refresh(lights, true);
			if (ready)
				ModLog.Info(car.ID + ": Scheinwerfer vorn " + (frontWas ? "defekt" : "in Ordnung") + ", hinten " + (rearWas ? "defekt" : "in Ordnung"));
		}

		/// <summary>Jeder Rechenschritt der Physik: Geschwindigkeit vor dem Stoß merken.</summary>
		public void Watch()
		{
			float now = car.GetForwardSpeed();
			slow = Mathf.Abs(now - slow) < 0.02f ? now : Mathf.Lerp(slow, now, Time.fixedDeltaTime / 0.12f);
		}

		/// <summary>Berührung mit einem Hindernis, Stelle längs der Lok ab ihrer Mitte.</summary>
		public void Touch(Collision collision)
		{
			if (collision.contactCount == 0)
				return;
			hitTime = Time.time;
			hitPlace = car.transform.InverseTransformPoint(collision.GetContact(0).point).z - car.Bounds.center.z;
		}

		private void Hurt(float percent)
		{
			float now = percent / 100f, loss = health - now;
			health = now;
			if (!ready || Mp.IsClient)
				return;
			if (loss <= 0f)
			{
				Fit();
				return;
			}
			// abgebremst = vorn aufgefahren, angestoßen = von hinten getroffen
			float push = car.GetForwardSpeed() - slow;
			float place = Time.time - hitTime < Recent ? hitPlace : Mathf.Abs(push) > Push ? push < 0f ? 10f : -10f : 0f;
			Add(front, place > Middle ? loss : place < -Middle ? 0f : loss / 2f);
			Add(rear, place < -Middle ? loss : place > Middle ? 0f : loss / 2f);

			static void Add(Port? port, float amount)
			{
				if (amount > 0f)
					port?.ExternalValueUpdate(Mathf.Min(1f, port.Value + amount));
			}
		}

		/// <summary>Repariert: Keine Seite ist stärker beschädigt als die ganze Lok.</summary>
		private void Fit()
		{
			if (Mp.IsClient)
				return;
			float left = health > 0.99f ? 0f : 1f - health;
			foreach (var port in new[] { front, rear })
				if (port != null && port.Value > left)
					port.ExternalValueUpdate(left);
		}

		/// <summary>Die gemeinsame Schwelle des Spiels gilt an dieser Lok nicht.</summary>
		[HarmonyPatch(typeof(HeadlightsMainController), nameof(HeadlightsMainController.HeadlightsBroken), MethodType.Setter)]
		private static class SharedPatch
		{
			private static void Prefix(HeadlightsMainController __instance, ref bool value) => value &= !all.ContainsKey(__instance);
		}

		[HarmonyPatch(typeof(HeadlightsMainController), "RecalculatedIndexFront", MethodType.Getter)]
		private static class FrontPatch
		{
			private static void Postfix(HeadlightsMainController __instance, ref int __result)
			{
				if (all.TryGetValue(__instance, out var lamps) && lamps.Broken(true))
					__result = -1;
			}
		}

		[HarmonyPatch(typeof(HeadlightsMainController), "RecalculatedIndexRear", MethodType.Getter)]
		private static class RearPatch
		{
			private static void Postfix(HeadlightsMainController __instance, ref int __result)
			{
				if (all.TryGetValue(__instance, out var lamps) && lamps.Broken(false))
					__result = -1;
			}
		}
	}
}
