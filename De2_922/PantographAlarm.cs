//FILE:		PantographAlarm.cs

using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Führerstand der WE2-920: Störungsmeldung des Stromabnehmers (Vorgabe). Warnton als Dauerton, dazu die sonst unbenutzten Lampen.
	/// Bügel gesperrt: Öl- und Gesamtstrom-Lampe blinken im Wechsel. Bügel ohne Draht ganz ausgefahren: Gesamtstrom-Lampe blinkt.
	/// </summary>
	internal sealed class PantographAlarm : MonoBehaviour
	{
		public const float None = 0f, Defect = 1f, Stretched = 2f;		// Werte des Anschlusses ElectricCab.AlarmPort

		private const float BlinkTime = 1f;		// Sekunden an, Sekunden aus

		private static AudioClip? tone;

		private TrainCar? car;
		private SimulationFlow? flow;
		private Port? alarm;
		private LampControl? oil, amps;
		private AudioSource? source;
		private float since;
		private bool active;

		public static void Add(GameObject interior, AudioClip? clip)
		{
			tone = clip;
			interior.AddComponent<PantographAlarm>();
		}

		private void Start()
		{
			oil = transform.Find("GaugeCluster/Oil/L_Oil").GetComponent<LampControl>();
			amps = transform.Find("GaugeCluster/Fuel/L_Fuel").GetComponent<LampControl>();
			source = new GameObject("De2_922_Alarm").AddComponent<AudioSource>();
			source.transform.SetParent(amps.transform, false);
			source.playOnAwake = false;
			source.loop = true;
			source.clip = tone;
			source.spatialBlend = 1f;
			source.minDistance = 1f;
			source.maxDistance = 50f;
			source.dopplerLevel = 0f;
			source.outputAudioMixerGroup = amps.lampAudioMixerGroup;
		}

		private void OnDisable() => Stop();

		private void Update()
		{
			if (car == null)
				car = TrainCar.Resolve(gameObject);
			var sim = car != null && car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim != flow)
			{
				flow = sim;
				alarm = null;
				sim?.TryGetPort(ElectricCab.AlarmPort, out alarm);
			}
			float state = alarm?.Value ?? None;
			if (state < 0.5f)
			{
				if (active)
					Stop();
				return;
			}
			if (!active)
			{
				active = true;
				since = Time.time;
				if (source!.clip != null)
					source.Play();
			}
			bool first = Mathf.Repeat(Time.time - since, 2f * BlinkTime) < BlinkTime;
			Set(amps!, first);
			Set(oil!, !first && state < 1.5f);
		}

		private void Stop()
		{
			if (!active)
				return;
			active = false;
			source!.Stop();
			Set(oil!, false);
			Set(amps!, false);
		}

		private static void Set(LampControl lamp, bool on) => lamp.SetLampState(on ? LampControl.LampState.On : LampControl.LampState.Off);
	}
}
