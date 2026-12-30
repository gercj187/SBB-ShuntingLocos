//FILE:		Burnt.cs

using System.Collections.Generic;
using System.Linq;
using DV.Customization.Paint;
using DV.ThingTypes;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>
	/// Ausgebrannte Lok nach einer Explosion. Das Spiel tauscht nur die Teile der DE2 und kennt für den Führerstand nur deren ausgebrannte
	/// Fassung; hier bekommt alles, was zu dieser Mod gehört, dieselbe verbrannte Textur wie die DE2. Führerstand, Türen und Bedienteile
	/// sind dafür verkohlte Kopien der eigenen Prefabs, die das Spiel nach der Explosion lädt.
	/// </summary>
	internal sealed class Burnt : MonoBehaviour
	{
		private const float Tile = 2f;			// Meter je Kachel
		private static Material? basis;
		private static readonly Dictionary<int, Material> materials = new();		// nach Kachelgröße, in halben Zweierpotenzen

		private readonly Dictionary<Renderer, (Material[] Materials, bool Enabled)> before = new();
		private bool burnt;

		public static void Build(TrainCarLivery livery, LocoAssets assets, Material exterior)
		{
			if (basis == null)
			{
				basis = LocoBuilder.Clean(new Material(exterior) { name = "De2_922_Burnt", mainTexture = assets.Texture("Exploded_d.png"), color = Color.white });
				basis.SetTexture("_MetallicGlossMap", assets.Texture("Exploded_s.png", true));
				basis.SetTexture("_BumpMap", assets.Texture("Exploded_n.png", true));
				basis.SetTexture("_OcclusionMap", null);
				basis.EnableKeyword("_NORMALMAP");
				basis.EnableKeyword("_METALLICGLOSSMAP");
			}
			livery.prefab.AddComponent<Burnt>();
			livery.explodedInteriorPrefab = Charred(livery.interiorPrefab);
			livery.explodedExternalInteractablesPrefab = Charred(livery.externalInteractablesPrefab);
		}

		private static GameObject Charred(GameObject prefab)
		{
			var copy = Object.Instantiate(prefab, prefab.transform.parent, false);
			copy.name = prefab.name + "_Exploded";
			// Lack, Leuchttasten und Bildschirme gibt es hier nicht mehr
			foreach (var part in copy.GetComponentsInChildren<MonoBehaviour>(true).Where(c => c is TrainCarPaint or CabDesk or CabScreens).ToArray())
				Object.DestroyImmediate(part);
			foreach (var r in copy.GetComponentsInChildren<MeshRenderer>(true))
				Char(r);
			return copy;
		}

		private static void Char(MeshRenderer r)
		{
			if (Vanishes(r))
				r.enabled = false;
			else
				r.sharedMaterials = Enumerable.Repeat(For(r), r.sharedMaterials.Length).ToArray();
		}

		/// <summary>Glas, Lichthöfe, Schrift und Ziffern verbrennen spurlos.</summary>
		private static bool Vanishes(MeshRenderer r)
		{
			var m = r.sharedMaterial;
			return m == null || m.renderQueue >= 2900 || m.name.StartsWith("De2_922_Number") || r.name is "De2_922_Wet" or "De2_922_Tint" || r.GetComponent("TextMeshPro") != null;
		}

		/// <summary>Gleich große Rostflecken auf allen Teilen, egal wie dicht ihre Texturen liegen. Teile der DE2 passen schon.</summary>
		private static Material For(MeshRenderer r)
		{
			var filter = r.GetComponent<MeshFilter>();
			float density = filter != null && filter.sharedMesh != null && LocoAssets.Density.TryGetValue(filter.sharedMesh, out float d) ? d : 0f;
			int size = density <= 0f ? 0 : Mathf.Clamp(Mathf.RoundToInt(2f * Mathf.Log(1f / (Tile * density), 2f)), -4, 10);
			if (!materials.TryGetValue(size, out var m))
			{
				float tiles = Mathf.Pow(2f, size / 2f);
				materials[size] = m = new Material(basis!) { name = "De2_922_Burnt" + size, mainTextureScale = new Vector2(tiles, tiles) };
			}
			return m;
		}

		private bool Ours(MeshRenderer r)
		{
			if (r.name == "[axle]" || r.sharedMaterials.Any(m => m != null && m.name.StartsWith("De2_922")))
				return true;
			for (var t = r.transform; t != null && t != transform; t = t.parent)
				if (t.name.StartsWith("De2_922"))
					return true;
			return false;
		}

		/// <summary>Aussehen merken, bevor das Spiel seine Teile tauscht.</summary>
		private void Remember()
		{
			foreach (var r in GetComponentsInChildren<MeshRenderer>(true))
				if (!before.ContainsKey(r) && Ours(r))
					before[r] = (r.sharedMaterials, r.enabled);
		}

		private void Burn()
		{
			burnt = true;
			foreach (var r in before.Keys)
				if (r is MeshRenderer mesh)
					Char(mesh);
			CancelInvoke();
			Invoke(nameof(Late), 1f);
		}

		/// <summary>Beim Laden eines Spielstands kommen manche Teile erst nach der Explosion dazu.</summary>
		private void Late()
		{
			if (!burnt)
				return;
			var known = new HashSet<Renderer>(before.Keys);
			Remember();
			foreach (var r in before.Keys)
				if (!known.Contains(r) && r is MeshRenderer mesh)
					Char(mesh);
		}

		private void Restore()
		{
			burnt = false;
			foreach (var pair in before)
				if (pair.Key != null)
				{
					pair.Key.sharedMaterials = pair.Value.Materials;
					pair.Key.enabled = pair.Value.Enabled;
				}
			before.Clear();
			var extras = GetComponent<CabExtras>();
			if (extras != null)
				extras.Paint.Apply();
		}

		[HarmonyPatch(typeof(ExplosionModelHandler), nameof(ExplosionModelHandler.HandleExplosionModelChange))]
		private static class ExplodePatch
		{
			private static void Prefix(ExplosionModelHandler __instance)
			{
				if (__instance.TryGetComponent<Burnt>(out var look) && !look.burnt)
					look.Remember();
			}

			private static void Postfix(ExplosionModelHandler __instance)
			{
				if (__instance.TryGetComponent<Burnt>(out var look) && !look.burnt)
					look.Burn();
			}
		}

		[HarmonyPatch(typeof(ExplosionModelHandler), nameof(ExplosionModelHandler.RevertToUnexplodedModel))]
		private static class RevertPatch
		{
			private static void Postfix(ExplosionModelHandler __instance)
			{
				if (__instance.TryGetComponent<Burnt>(out var look) && look.burnt)
					look.Restore();
			}
		}
	}
}
