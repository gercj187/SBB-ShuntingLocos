//FILE:		LeverZone.cs

using System.Collections.Generic;
using DV.CabControls;
using DV.Interaction;
using DV.Utils;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Feste Greifzone über den ganzen Weg eines Hebels, damit er unter dem Mauszeiger bleibt, während er sich bewegt. Sie verdeckt nichts:
	/// Liegt eine Taste oder ein Schalter dahinter, gilt der (Vorgabe). Nur solange man den Hebel gerade verstellt, geht die Zone vor, sonst
	/// spränge der Zeiger mitten im Drehen am Mausrad auf die Taste, die der Hebel freigibt. Der Griff selbst zählt immer.
	/// </summary>
	internal sealed class LeverZone : MonoBehaviour
	{
		private const float Reach = 4f;				// wie die Suche des Spiels
		private const float Hold = 0.6f;			// so lange nach der letzten Bewegung hält die Zone den Zeiger noch
		private const float Skin = 0.001f;

		private static readonly List<LeverZone> all = new();

		private BoxCollider box = null!;
		private StaticInteractionArea? area;
		private ControlImplBase? control;
		private float value, moved = -10f;
		private bool hovered;

		private void Awake()
		{
			box = GetComponent<BoxCollider>();
			area = GetComponentInParent<StaticInteractionArea>();
		}

		private void OnEnable() => all.Add(this);

		private void OnDisable()
		{
			all.Remove(this);
			hovered = false;
		}

		private AGrabHandler? Handler => area != null ? area.grabHandler : null;

		/// <summary>Wird der Hebel unter dem Zeiger gerade verstellt?</summary>
		private bool Busy(AGrabHandler handler)
		{
			if (control == null)
				control = handler.GetComponent<ControlImplBase>();
			if (control != null && control.Value != value)
			{
				value = control.Value;
				moved = Time.time;
			}
			return hovered && Time.time - moved < Hold;
		}

		[HarmonyPatch(typeof(GrabberRaycasterDV), nameof(GrabberRaycasterDV.RaycastPassThrough))]
		private static class RayPatch
		{
			// Die Suche des Spiels übergeht die Zonen (GrabberRaycastPassThrough), hier kommen sie als Letztes dazu
			private static void Postfix(Ray ray, ref AGrabHandler? __result, ref RaycastHitDV ___hit)
			{
				if (all.Count == 0)
					return;
				var found = __result;
				float reach = ___hit.collider != null ? ___hit.distance + Skin : Reach;
				foreach (var zone in all)
				{
					var handler = zone.Handler;
					if (handler == null)
						continue;
					bool busy = zone.Busy(handler);
					if (found != null && !busy || !handler.interactionAllowed || !zone.box.Raycast(ray, out var hit, Reach) || hit.distance > reach)
						continue;
					reach = hit.distance;
					__result = handler;
					___hit = new RaycastHitDV(hit);
				}
				foreach (var zone in all)
					zone.hovered = __result != null && __result == zone.Handler;
			}
		}
	}
}
