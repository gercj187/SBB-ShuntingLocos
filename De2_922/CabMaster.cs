//FILE:		CabMaster.cs

using DV.Simulation.Cars;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Kombihebel der WE2-922: Mitte = 0, nach vorn Fahren, nach hinten elektrische Bremse. Er stellt die beiden getrennten Bedienteile des
	/// Spiels (Fahrschalter und dynamische Bremse) und folgt ihnen, wenn Tastatur, Bildschirm-Anzeige, MU-Kabel oder andere Mods sie
	/// verstellen. Im Funkmodus ist er ohne Wirkung und steht danach auf 0. Ohne Elektrik lässt er sich bewegen, bewirkt aber nichts; ist sie wieder
	/// da, gilt seine Stellung. Nur am MU-Kabel richtet er sich dann nach der Lok, damit er nicht den ganzen Verband verstellt.
	/// </summary>
	internal sealed class CabMaster
	{
		private const float Small = 0.002f;

		private Port? lever, throttle, brake;
		private float lastLever, lastThrottle, lastBrake;
		private bool coupled, waiting;			// waiting: ohne Elektrik bewegt, gilt noch nicht

		public void Connect(SimulationFlow? flow)
		{
			lever = Find(NewCab.Master + NewCab.In);
			throttle = Find("throttle.EXT_IN");
			brake = Find(NewCab.DynamicBrake + NewCab.In);
			coupled = waiting = false;

			Port? Find(string id) => flow != null && flow.TryGetPort(id, out var port) ? port : null;
		}

		/// <summary>Stellung des Kombihebels (0 bis 1) als Fahren (+) oder Bremsen (-), -1 bis 1. Die Raste in der Mitte ist 0.</summary>
		public static float Way(float value)
		{
			float way = value - 0.5f, part = (Mathf.Abs(way) - GlideLever.Zero) / (0.5f - GlideLever.Zero);
			return part <= 0.001f ? 0f : Mathf.Sign(way) * Mathf.Min(1f, part);
		}

		private static float Place(float way) => way == 0f ? 0.5f : 0.5f + Mathf.Sign(way) * GlideLever.Zero + way * (0.5f - GlideLever.Zero);

		private static bool Same(float a, float b) => Mathf.Abs(a - b) < Small;

		public void Tick(BaseControlsOverrider? controls, bool radio, bool dead, bool cable)
		{
			if (lever == null || throttle == null || brake == null || controls == null)
				return;
			if (radio)
			{
				coupled = waiting = false;
				return;
			}
			bool still = coupled && Same(throttle.Value, lastThrottle) && Same(brake.Value, lastBrake), moved = coupled && !Same(lever.Value, lastLever);
			if (dead && moved)
			{
				waiting = true;
				if (still)
					return;
			}
			else if (moved && !(waiting && cable))
			{
				float way = Way(lever.Value), drive = Mathf.Max(0f, way), slow = Mathf.Max(0f, -way);
				if (!Same(brake.Value, slow))
					controls.DynamicBrake?.Set(slow);
				if (!Same(throttle.Value, drive))
					controls.Throttle?.Set(drive);
				Remember();
				return;
			}
			else if (still && !moved)
				return;
			// eines der beiden wurde von außen verstellt: nie gleichzeitig fahren und bremsen, das zuletzt bewegte gilt
			if (throttle.Value > 0f && brake.Value > 0f)
			{
				if (coupled && !Same(throttle.Value, lastThrottle))
					controls.DynamicBrake?.Set(0f);
				else
					controls.Throttle?.Set(0f);
			}
			float place = Place(brake.Value > 0f ? -brake.Value : throttle.Value);
			if (!Same(lever.Value, place))
				lever.ExternalValueUpdate(place);
			coupled = true;
			Remember();
		}

		private void Remember()
		{
			lastLever = lever!.Value;
			lastThrottle = throttle!.Value;
			lastBrake = brake!.Value;
			waiting = false;
		}
	}
}
