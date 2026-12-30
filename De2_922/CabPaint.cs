//FILE:		CabPaint.cs

using System.Collections.Generic;
using DV.Customization.Paint;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Führerstand der WE2-922 je Lack: normal grau, bei "Demo" (Relic) petrolblau mit dunklen Pulten wie die Museums-DE2, bei "Relikt" (Relic_Rusty)
	/// derselbe Anstrich verrostet wie bei der verlassenen DE2. Es gilt der Innenlack; steht der auf normal, richtet sich der Führerstand nach dem Außenlack.
	/// </summary>
	internal sealed class CabPaint
	{
		private static readonly Dictionary<Material, Material[]> kinds = new();		// jede Fassung → { normal, Demo, Relikt }

		public static void Add(Material normal, Material demo, Material relic)
		{
			var set = new[] { normal, demo, relic };
			foreach (var m in set)
				kinds[m] = set;
		}

		private readonly TrainCar car;
		private TrainCarPaint? outside, inside;
		private GameObject? doors;

		public CabPaint(TrainCar car)
		{
			this.car = car;
			car.InteriorLoaded += Loaded;
		}

		public void Remove()
		{
			car.InteriorLoaded -= Loaded;
			if (outside is not null)
				outside.OnThemeChanged -= Changed;
			if (inside is not null)
				inside.OnThemeChanged -= Changed;
		}

		/// <summary>Zweimal je Sekunde: Lackierung anmelden, sobald das Spiel sie bereitstellt; Türen mitnehmen, wenn sie geladen sind.</summary>
		public void Tick()
		{
			if (outside is null && car.PaintExterior != null)
			{
				outside = car.PaintExterior;
				outside.OnThemeChanged += Changed;
				inside = car.PaintInterior;
				if (inside != null)
					inside.OnThemeChanged += Changed;
				Apply();
			}
			var now = car.loadedExternalInteractables != null ? car.loadedExternalInteractables : car.loadedDummyExternalInteractables;
			if (now == doors)
				return;
			doors = now;
			Apply(now);
		}

		private void Changed(TrainCarPaint _) => Apply();
		private void Loaded(GameObject cab) => Apply(cab);

		public void Apply()
		{
			Apply(car.gameObject);
			Apply(car.loadedInterior);
			Apply(doors);
		}

		private void Apply(GameObject? root)
		{
			if (root == null)
				return;
			int look = Look(inside);
			if (look == 0)
				look = Look(outside);
			foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
			{
				var m = r.sharedMaterial;
				if (m != null && kinds.TryGetValue(m, out var set) && set[look] != m)
					r.sharedMaterial = set[look];
			}
		}

		private static int Look(TrainCarPaint? paint) =>
			paint == null || paint.CurrentTheme == null ? 0 : paint.CurrentTheme.AssetName switch { Paint.Relic => 1, Paint.Rusty => 2, _ => 0 };
	}
}
