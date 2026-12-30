//FILE:		EndlessKnob.cs

using DV.CabControls;
using DV.CabControls.Spec;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Drehschalter, der mit jedem Raster des Mausrads sofort in die nächste Stellung springt. Das Spiel stößt ihn nur an, dann muss er
	/// erst gegen die Feder der Raste ankommen. Ohne Endanschlag (Endless) geht es über die letzte Stellung hinaus mit der ersten weiter;
	/// der Winkel zwischen beiden muss dann eine Raste sein.
	/// </summary>
	internal sealed class StepKnob : MonoBehaviour
	{
		public bool Endless;
	}

	[HarmonyPatch(typeof(RotaryBase), nameof(RotaryBase.Scroll))]
	internal static class StepKnobPatch
	{
		private static bool Prefix(RotaryBase __instance, ScrollAction action, bool ___isScrollingBlocked)
		{
			if (!__instance.TryGetComponent<StepKnob>(out var knob))
				return true;
			if (action == ScrollAction.Release || ___isScrollingBlocked || !__instance.InteractionAllowed || __instance.IsGrabbed())
				return false;
			int last = __instance.Spec.notches - 1, now = Mathf.RoundToInt(__instance.Value * last);
			int next = now + (action.IsPositive() == __instance.Spec.scrollWheelHoverScroll > 0f ? 1 : -1);
			if (next < 0 || next > last)
			{
				if (!knob.Endless)
					return false;
				next = next < 0 ? last : 0;
			}
			__instance.SetValue(next / (float)last);
			return false;
		}
	}
}
