//FILE:		GlideLever.cs

using System.Collections;
using DV.CabControls;
using DV.CabControls.Spec;
using DV.HUD;
using DV.Simulation.Ports;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Hebel ohne Stufen: gleitet mit Mausrad, Tasten und Maus und bleibt stehen, wo man ihn lässt. Das Spiel kennt nur Hebel mit festen Stufen
	/// oder solche, die von selbst zurückfedern. Der Kombihebel rastet dazu in der Mitte ein: Er hält dort an, klickt und braucht einen
	/// kurzen Moment, bis das Mausrad ihn wieder herausbewegt.
	/// </summary>
	[DefaultExecutionOrder(1000)]		// nach den Griffen des Spiels, die im selben Schritt das Ziel der Feder setzen
	internal sealed class GlideLever : MonoBehaviour
	{
		/// <summary>Halbe Breite der Nullstellung, Anteil des ganzen Wegs. CabMaster rechnet innerhalb davon mit 0.</summary>
		public const float Zero = 0.03f;
		private const float Magnet = 0.045f;				// so nah zieht die Raste einen mit der Maus gezogenen Hebel an
		private const float Leave = 0.012f;					// so weit springt er beim Herausbewegen über die Raste hinaus
		private const float Pause = 0.35f;					// so lange hält die Raste das Mausrad fest
		private const float Fast = 0.07f;					// schneller aufeinander folgende Raster des Mausrads zählen doppelt
		private const float Slowest = 0.12f, Swift = 14f;	// Geschwindigkeit: Rest des Wegs je Sekunde

		private bool detent;
		private float step;									// Weg je Raster des Mausrads

		private Lever spec = null!;
		private LeverBase? lever;
		private HingeJoint? joint;
		private HingeJointAngleFix? angle;
		private AudioSource? sound;
		private float goal, shown = -1f, dragged, held, lastScroll;
		private bool moving, wasGrabbed;

		private void Awake()
		{
			// nur an diesem Hebel, nicht in der Vorlage: Dort liest das Spiel die Zahl der Stufen für die Bildschirm-Anzeige
			spec = GetComponent<Lever>();
			spec.useSteppedJoint = false;
			detent = GetComponent<InteractablePortFeeder>().portId == NewCab.Master + NewCab.In;
			step = detent ? 0.02f : 0.04f;
		}

		private bool Ready()
		{
			if (lever == null)
				lever = GetComponent<LeverBase>();
			if (joint == null)
				joint = GetComponent<HingeJoint>();
			if (angle == null)
				angle = GetComponent<HingeJointAngleFix>();
			return lever != null && joint != null && angle != null;
		}

		private float Angle(float value) => Mathf.Lerp(spec.jointLimitMin, spec.jointLimitMax, value);

		/// <summary>Ein Raster des Mausrads oder ein Tastendruck, dir = Richtung des Werts.</summary>
		private void Turn(int dir)
		{
			if (!Ready() || lever!.IsGrabbed() || lever.IsScrollingBlocked || !lever.InteractionAllowed)
				return;
			float now = Time.time, way = now - lastScroll < Fast ? step * 2f : step, from = moving ? goal : lever.Value;
			lastScroll = now;
			if (detent)
			{
				if (now < held)
					return;
				if (Mathf.Abs(from - 0.5f) < 0.001f)
					from = 0.5f + dir * (Zero + Leave - way);			// mit einem Raster ganz aus der Raste
				else if ((from - 0.5f) * dir < 0f && Mathf.Abs(from - 0.5f) <= way + Zero)
				{
					goal = 0.5f;
					moving = true;
					held = now + Pause;
					Click();
					return;
				}
			}
			goal = Mathf.Clamp01(from + dir * way);
			moving = true;
		}

		private void Click()
		{
			if (spec.notch == null)
				return;
			if (sound == null)
			{
				var other = GetComponentInChildren<AudioSource>();		// Schleifgeräusch des Hebels: gleicher Weg durch das Mischpult
				sound = gameObject.AddComponent<AudioSource>();
				sound.playOnAwake = false;
				sound.spatialBlend = 1f;
				if (other != null)
					sound.outputAudioMixerGroup = other.outputAudioMixerGroup;
			}
			sound.PlayOneShot(spec.notch, 1f);
		}

		private void FixedUpdate()
		{
			// Raste beim Ziehen mit der Maus: Die Feder hält den Hebel in der Mitte fest, bis die Hand deutlich weiter zieht
			if (!detent || !Ready() || !lever!.IsGrabbed())
				return;
			var spring = joint!.spring;
			float middle = Angle(0.5f);
			if (spring.targetPosition != middle && Mathf.Abs(spring.targetPosition - middle) < Magnet * (spec.jointLimitMax - spec.jointLimitMin))
			{
				spring.targetPosition = middle;
				joint.spring = spring;
			}
		}

		private void Update()
		{
			if (!Ready())
				return;
			if (lever!.IsGrabbed())
			{
				float value = Mathf.InverseLerp(spec.jointLimitMin, spec.jointLimitMax, angle!.Angle);
				if (detent && Mathf.Abs(value - 0.5f) < Zero)
					value = 0.5f;
				if (Mathf.Abs(value - lever.Value) > 0.004f || value != lever.Value && value is 0f or 0.5f or 1f)
				{
					if (detent && value == 0.5f)
						Click();
					lever.SetValue(value);
				}
				moving = false;
				wasGrabbed = true;
				dragged = shown = lever.Value;
				return;
			}
			if (wasGrabbed)
			{
				// das Spiel lässt losgelassene Hebel ohne Stufen zurückfedern
				wasGrabbed = false;
				lever.SetValue(dragged);
			}
			if (moving && lever.Value != shown && shown >= 0f)
				moving = false;					// inzwischen von anderswo verstellt
			if (moving)
			{
				float left = goal - lever.Value, way = Mathf.Max(Slowest, Mathf.Abs(left) * Swift) * Time.deltaTime;
				float value = Mathf.Abs(left) <= way ? goal : lever.Value + Mathf.Sign(left) * way;
				moving = value != goal;
				lever.SetValue(value);
			}
			else if (Mathf.Abs(joint!.spring.targetPosition - Angle(lever.Value)) > 0.01f)
				lever.SetValue(lever.Value);	// Feder auf die Stellung setzen, damit er dort bleibt
			shown = lever.Value;
		}

		[HarmonyPatch(typeof(LeverBase), "Scroll")]
		private static class ScrollPatch
		{
			private static bool Prefix(LeverBase __instance, ScrollAction action)
			{
				if (!__instance.TryGetComponent<GlideLever>(out var glide))
					return true;
				if (action != ScrollAction.Release)
				{
					bool up = action.IsPositive() != __instance.InvertScrollingDirection;
					// wie LeverBase.Scroll und ScrollWheelRotate: Raster nach oben dreht mit dem Vorzeichen des Bedienteils
					glide.Turn(up == glide.spec.scrollWheelHoverScroll > 0f ? 1 : -1);
				}
				return false;
			}
		}

		/// <summary>Den Wert meldet dieser Hebel selbst; die Abfrage des Spiels würde die Raste verwackeln.</summary>
		[HarmonyPatch(typeof(LeverBase), "CheckValueChange")]
		private static class ValuePatch
		{
			private static bool Prefix(LeverBase __instance, ref IEnumerator __result)
			{
				if (__instance.GetComponent<GlideLever>() == null)
					return true;
				__result = System.Array.Empty<object>().GetEnumerator();
				return false;
			}
		}
	}

	/// <summary>Beschriftung des Kombihebels unter dem Mauszeiger: Fahren positiv, elektrische Bremse negativ.</summary>
	internal sealed class MasterName : ControlNameHolderBase
	{
		private ControlImplBase? control;

		public override (string value, string unit) GetName()
		{
			if (control == null)
				control = GetComponent<ControlImplBase>();
			int percent = control == null ? 0 : Mathf.RoundToInt(CabMaster.Way(control.Value) * 100f);
			return ((percent > 0 ? "+" : "") + percent, "%");
		}
	}
}
