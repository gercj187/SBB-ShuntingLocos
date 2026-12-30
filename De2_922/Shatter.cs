using System.Collections.Generic;
using UnityEngine;
using DV.Damage;

namespace De2_922
{
	/// <summary>Scheiben außerhalb der Fenstergruppe des Spiels (Schiebefenster, Tönung, Türen): beim Glasbruch weg, dafür Scherben. Nach der Reparatur wieder ganz.</summary>
	internal sealed class Shatter : MonoBehaviour
	{
		[SerializeField] private GameObject[] whole = null!, pieces = null!;
		private WindowsBreakingController? windows;

		public static void Add(GameObject to, List<GameObject> whole, List<GameObject> pieces)
		{
			var shatter = to.AddComponent<Shatter>();
			shatter.whole = whole.ToArray();
			shatter.pieces = pieces.ToArray();
			shatter.Show(false);
		}

		private void Start()
		{
			var car = TrainCar.Resolve(gameObject);
			windows = car != null ? car.GetComponentInChildren<WindowsBreakingController>(true) : null;
			if (windows == null)
				return;
			windows.WindowsBroken += Broken;
			windows.WindowsRestored += Restored;
			Show(windows.windowsBroken);
		}

		private void OnDestroy()
		{
			if (windows == null)
				return;
			windows.WindowsBroken -= Broken;
			windows.WindowsRestored -= Restored;
		}

		private void Broken() => Show(true);
		private void Restored() => Show(false);

		private void Show(bool broken)
		{
			foreach (var part in whole)
				if (part != null)
					part.SetActive(!broken);
			foreach (var part in pieces)
				if (part != null)
					part.SetActive(broken);
		}
	}
}
