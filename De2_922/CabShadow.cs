//FILE:		CabShadow.cs

using DV.VFX;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Kabinenlicht mit Schattenwurf. Das Spiel gibt nur der einen Leuchte Schatten, die der Kamera am nächsten ist, und nur bei höchster
	/// Schattenqualität; im Führerstand traf es meist das Streulicht. Hier werfen die Deckenstrahler immer Schatten, solange man in der Nähe ist.
	/// </summary>
	internal sealed class CabShadow : MonoBehaviour
	{
		private const float Near = 12f;			// Meter
		private Light? lamp;
		private bool spot, taken;

		/// <summary>Beim Einschalten: Das Spiel kann die Leuchte inzwischen wieder bei sich angemeldet haben.</summary>
		private void OnEnable() => taken = false;

		private void LateUpdate()
		{
			if (lamp == null)
			{
				lamp = GetComponent<Light>();
				if (lamp == null)
					return;
				spot = lamp.type == LightType.Spot;
			}
			if (!taken)
			{
				taken = true;
				if (TryGetComponent<ItemLight>(out var item))
					Destroy(item);
				return;					// schaltet die Schatten beim Entfernen noch einmal ab, deshalb erst im nächsten Bild weiter
			}
			var camera = PlayerManager.ActiveCamera;
			var wanted = spot && camera != null && (camera.transform.position - transform.position).sqrMagnitude < Near * Near ? LightShadows.Soft : LightShadows.None;
			if (lamp.shadows == wanted && (wanted == LightShadows.None || lamp.shadowStrength > 0.9f))
				return;
			lamp.shadows = wanted;
			lamp.shadowStrength = 0.92f;
			lamp.shadowResolution = UnityEngine.Rendering.LightShadowResolution.High;
		}
	}
}
