using System.Linq;
using DV.Damage;
using DV.Simulation.Cars;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Deckenlampen der WE2-922 bei schwerem Schaden: Sind Karosserie und Elektrik beide über 50 % beschädigt, wird einmal ausgewürfelt, welche der
	/// zwei Lampen heil bleibt, flackert oder kaputt ist. Das gilt, bis eines von beiden wieder unter 50 % repariert ist. Das Ergebnis ist ein
	/// Anschluss der Simulation (Speichern, Multiplayer), gewürfelt wird beim Host. Das Flackern selbst rechnet jeder Spieler für sich.
	/// </summary>
	internal sealed class CabFlicker
	{
		private const float Limit = 0.5f, Settle = 3f;
		private const float Ruined = 0.2f;			// darunter geht gar kein Licht mehr; an der Karosserie dieselbe Grenze wie im Spiel
		private static readonly int emission = Shader.PropertyToID("_EmissionColor"), tone = Shader.PropertyToID("_Color");

		private enum State { Fine, Flickers, Dead }

		private sealed class Lamp
		{
			public State State;
			public Renderer Lens = null!;
			public Light[] Lights = null!;
			public float[] Full = null!;
			public float Shown = 1f, Next;
			public int Burst;
		}

		private readonly TrainCar car;
		private readonly DamageController? damage;
		private readonly CabLightsController controller;
		private readonly Lamp[] lamps;
		private readonly MaterialPropertyBlock block = new();
		private Port? port;
		private float since;
		private int code;
		private bool ruined;

		/// <summary>Beide Lampen sind defekt, auch das 30-s-Licht ohne Elektrik geht dann nicht.</summary>
		public bool Dead => ruined || lamps.All(l => l.State == State.Dead);

		public CabFlicker(TrainCar car, CabLightsController controller)
		{
			this.car = car;
			this.controller = controller;
			damage = car.GetComponent<DamageController>();
			lamps = Enumerable.Range(0, 2).Select(i =>
			{
				var lights = controller.lights.Where(l => l.transform.localPosition.x > 0f == (i == 0)).Select(l => l.GetComponent<Light>()).ToArray();
				return new Lamp { Lens = controller.lightRenderers[i], Lights = lights, Full = lights.Select(l => l.intensity).ToArray() };
			}).ToArray();
		}

		public void Connect(SimulationFlow? flow)
		{
			port = flow != null && flow.TryGetPort(NewCab.CabLampFault + NewCab.In, out var found) ? found : null;
			since = Time.time;
		}

		/// <summary>Alle 0,1 s: würfeln oder zurücksetzen, Zustand übernehmen. 0 = nichts, sonst 0,1 bis 0,9 = eine der neun Möglichkeiten.</summary>
		public void Tick()
		{
			if (port == null)
				return;
			ruined = car.CarDamage != null && car.CarDamage.EffectiveHealthPercentage < Ruined || (damage?.electricalPT?.HealthPercentage ?? 1f) < Ruined;
			if (!Mp.IsClient && damage != null && car.CarDamage != null && Time.time - since > Settle)		// vorher lädt der Spielstand noch
			{
				bool bad = car.CarDamage.EffectiveHealthPercentage < Limit && (damage.electricalPT?.HealthPercentage ?? 1f) < Limit;
				if (bad != port.Value > 0.05f)
					port.ExternalValueUpdate(bad ? Random.Range(1, 10) / 10f : 0f);
			}
			int now = Mathf.RoundToInt(port.Value * 10f);
			if (now == code)
				return;
			code = now;
			for (int i = 0; i < 2; i++)
			{
				var lamp = lamps[i];
				lamp.State = now == 0 ? State.Fine : (State)(i == 0 ? (now - 1) / 3 : (now - 1) % 3);
				lamp.Next = 0f;
				lamp.Burst = 0;
			}
			ModLog.Info(car.ID + ": Kabinenlicht Lampe 1 " + Name(lamps[0]) + ", Lampe 2 " + Name(lamps[1]));

			static string Name(Lamp lamp) => lamp.State == State.Fine ? "heil" : lamp.State == State.Flickers ? "flackert" : "kaputt";
		}

		/// <summary>Jedes Bild. Ein und aus schaltet weiter das Spiel, hier wird nur gedämpft.</summary>
		public void Update()
		{
			if (car.isExploded)
				return;					// Gläser gehören dann Burnt
			foreach (var lamp in lamps)
			{
				var state = ruined ? State.Dead : lamp.State;
				if (state == State.Fine && lamp.Shown == 1f)
					continue;
				bool on = lamp.Lights[0].gameObject.activeSelf;
				float bright = state == State.Fine ? 1f : state == State.Dead ? 0f : on ? Flicker(lamp) : lamp.Shown;
				if (bright != lamp.Shown)
				{
					lamp.Shown = bright;
					for (int i = 0; i < lamp.Lights.Length; i++)
					{
						lamp.Lights[i].enabled = bright > 0f;
						lamp.Lights[i].intensity = lamp.Full[i] * bright;
					}
					if (bright is > 0f and < 1f)
					{
						block.SetColor(emission, NewCab.LampLit.GetColor(emission) * bright);
						block.SetColor(tone, Color.Lerp(new Color(0.62f, 0.62f, 0.62f), Color.white, bright));
						lamp.Lens.SetPropertyBlock(block);
					}
					else
						lamp.Lens.SetPropertyBlock(null);
				}
				var glass = on && bright > 0f ? controller.lightsLit : controller.lightsUnlit;
				if (lamp.Lens.sharedMaterial != glass)
					lamp.Lens.sharedMaterial = glass;
			}
		}

		/// <summary>Wackelkontakt: einige Sekunden ruhig, dann eine Salve kurzer Aussetzer, ab und zu länger dunkel.</summary>
		private static float Flicker(Lamp lamp)
		{
			if (Time.time < lamp.Next)
				return lamp.Shown;
			if (lamp.Burst <= 0)
			{
				lamp.Burst = Random.Range(3, 12);
				bool dark = Random.value < 0.25f;
				lamp.Next = Time.time + (dark ? Random.Range(0.4f, 2.5f) : Random.Range(0.6f, 6f));
				return dark ? 0f : 1f;
			}
			lamp.Burst--;
			lamp.Next = Time.time + Random.Range(0.03f, 0.16f);
			return lamp.Shown > 0.5f ? Random.value < 0.6f ? 0f : Random.Range(0.15f, 0.45f) : Random.Range(0.6f, 1f);
		}
	}
}
