//FILE:		SlideGrip.cs

using DV.CabControls;
using DV.Interaction;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Griff der Schiebefenster und Rollos. Das Spiel hängt solche Griffe an ein Gelenk der Physik: In einer fahrenden, schaukelnden Lok zieht
	/// es den Griff ständig zurück, das Fenster zittert. Hier steht er fest, wo man ihn hinschiebt; bewegt wird er nur von Hand, Mausrad und Anschluss.
	/// </summary>
	internal sealed class SlideGrip : MonoBehaviour
	{
		private Rigidbody? body;

		private void Update()
		{
			if (body == null && !TryGetComponent(out body))
				return;
			// in VR führt die Hand den Griff über das Gelenk, dort muss es arbeiten
			if (!VRManager.IsVREnabled())
				body!.isKinematic = true;
			enabled = false;
		}

		/// <summary>Ziehen mit gesperrtem Mauszeiger: Das Spiel rechnet den Weg ab "ganz zu" statt ab der Stellung beim Anfassen, der Griff sprang zurück.</summary>
		[HarmonyPatch(typeof(GrabHandlerPuller), nameof(GrabHandlerPuller.StartInteraction))]
		private static class StartPatch
		{
			private static void Postfix(GrabHandlerPuller __instance, ref float ___deltaY)
			{
				if (__instance.GetComponent<SlideGrip>() != null)
					___deltaY = 0f;
			}
		}
	}
}
