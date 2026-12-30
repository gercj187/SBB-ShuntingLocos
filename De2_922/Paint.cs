//FILE:		Paint.cs

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using DV.Customization.Paint;
using DV.ThingTypes;
using HarmonyLib;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Eine Lok, fünf Lackierungen – wie bei den Loks des Spiels und über deren Lacke:
	/// DVRT = etwas abgenutzt, DVRT_New = werksfrisch, Relic = Traditionslack, Relic_Rusty = Wrack, Null = Grundierung.
	/// Spielstand, Funkgerät, Spraydosen und Multiplayer kennen diese Lacke schon. Ist der SkinManager installiert,
	/// übernimmt er die Lackauswahl; dort werden die Loks deshalb zusätzlich angemeldet.
	/// </summary>
	internal static class Paint
	{
		public const string Used = "DVRT", New = "DVRT_New", Relic = "Relic", Rusty = "Relic_Rusty", Primer = "Null";
		public static readonly string[] Themes = { Used, New, Relic, Rusty, Primer };

		/// <summary>Endung der Texturdateien je Lack (Body_neu_d.png …).</summary>
		private static readonly Dictionary<string, string> files = new()
		{
			[Used] = "alt", [New] = "neu", [Relic] = "trad", [Rusty] = "wrack", [Primer] = "grund",
		};

		private struct Entry
		{
			public string theme;
			public Material original;
			public Material? substitute;
		}

		private static readonly List<Entry> entries = new();

		// ---- Materialien ----

		/// <summary>Legt ein Material je Lack an; Grundmaterial ist "gebraucht", so wie im Spiel.</summary>
		public static Material Create(string part, Func<string, Material> make)
		{
			var original = make(files[Used]);
			original.name = "De2_922_" + part;
			Add(Used, original, null);
			foreach (string theme in Themes)
				if (theme != Used)
				{
					var m = make(files[theme]);
					m.name = "De2_922_" + part + "_" + files[theme];
					Add(theme, original, m);
				}
			return original;
		}

		/// <summary>Teile mit Material der DE2 (Fahrwerk, Führerstand): in den genannten Lacken wie bei der Original-DE2.</summary>
		public static void Follow(Material ours, Material de2, params string[] themes)
		{
			foreach (string theme in themes)
				if (Stock(theme).TryGetSubstitute(de2, out var s) && s.substitute != null)
					Add(theme, ours, s.substitute);
		}

		public static void Add(string theme, Material original, Material? substitute)
		{
			var entry = new Entry { theme = theme, original = original, substitute = substitute };
			entries.Add(entry);
			var stock = Stock(theme);
			Append(stock, entry);
			// hat der SkinManager den Lack schon durch seinen eigenen ersetzt, bekommt der den Eintrag auch
			if (PaintTheme.TryLoad(theme, out var active) && active != stock)
				Append(active, entry);
		}

		/// <summary>Lack des Spiels selbst, auch wenn der SkinManager ihn schon ersetzt hat.</summary>
		private static PaintTheme Stock(string theme) =>
			Resources.Load<PaintTheme>(theme.ToLower()) ?? throw new InvalidOperationException("Lack nicht gefunden: " + theme);

		private static void Append(PaintTheme theme, Entry e)
		{
			var field = LocoBuilder.Field(typeof(PaintTheme), "substitutions");
			var item = new PaintTheme.Substitution { original = e.original, substitute = e.substitute! };
			field.SetValue(theme, ((PaintTheme.Substitution[])field.GetValue(theme)).Append(item).ToArray());
			LocoBuilder.Field(typeof(PaintTheme), "substitutionDictionary").SetValue(theme, null);		// wird beim nächsten Zugriff neu gebaut
		}

		/// <summary>Trägt weitere Teile in die Außenlackierung des Prefabs ein.</summary>
		public static void Setup(Transform root, params (Material original, Renderer[] renderers)[] parts)
		{
			var paint = Exterior(root);
			var sets = LocoBuilder.Field(typeof(TrainCarPaint), "sets");
			var list = ((TrainCarPaint.MaterialSet[])sets.GetValue(paint)).ToList();
			foreach (var (original, renderers) in parts)
			{
				var set = new TrainCarPaint.MaterialSet { renderers = renderers.Select(r => new TrainCarPaint.RendererMaterialReplacement(r, 0)).ToArray() };
				LocoBuilder.Field(typeof(TrainCarPaint.MaterialSet), "originalMaterial").SetValue(set, original);
				list.Add(set);
			}
			sets.SetValue(paint, list.ToArray());
			LocoBuilder.Field(typeof(TrainCarPaint), "currentTheme").SetValue(paint, Stock(Used));
		}

		private static TrainCarPaint Exterior(Transform root) =>
			root.GetComponents<TrainCarPaint>().First(p => p.TargetArea == TrainCarPaint.Target.Exterior);

		// ---- SkinManager ----

		/// <summary>
		/// Der SkinManager zeigt nur Lacke, die bei ihm für die Lok angemeldet sind. Lädt er vor dieser Mod, kennt er nur "DVRT".
		/// Aufruf einmal, wenn alle Mods geladen sind.
		/// </summary>
		public static void RegisterSkinManager(IEnumerable<TrainCarLivery> liveries)
		{
			var provider = AccessTools.TypeByName("SkinManagerMod.SkinProvider");
			if (provider == null)
				return;
			try
			{
				AccessTools.Method(provider, "UpdateThemeableLiveries").Invoke(null, null);
				var ensure = AccessTools.Method(provider, "EnsureDefaultSkinForLivery");
				foreach (string theme in Themes)
				{
					if (!PaintTheme.TryLoad(theme, out var custom) || custom.GetType() == typeof(PaintTheme))
						continue;
					foreach (var livery in liveries)
						ensure.Invoke(null, new object[] { custom, livery });
					var list = (IList)AccessTools.Field(custom.GetType(), "CCLSubstitutions").GetValue(custom);
					foreach (var e in entries.Where(e => e.theme == theme && e.substitute != null))
						list.Add(new PaintTheme.Substitution { original = e.original, substitute = e.substitute! });
				}
				ModLog.Info("Lackierungen beim SkinManager angemeldet");
			}
			catch (Exception e)
			{
				ModLog.Error("Anmeldung beim SkinManager fehlgeschlagen", e);
			}
		}

		// ---- Spawnen ----

		/// <summary>Neue Loks stehen immer im gebrauchten Lack da (Vorgabe). Vor dem Ereignis "CarSpawned": So geht die Lok im Multiplayer gleich mit dem richtigen Lack hinaus.</summary>
		[HarmonyPatch(typeof(CarSpawner), "BaseSpawn")]
		private static class SpawnPatch
		{
			private static void Postfix(TrainCar __result, bool uniqueCar)
			{
				if (uniqueCar || __result == null || !LocoType.IsOurs((int)__result.carType) || __result.PaintExterior == null)
					return;
				if (!PaintTheme.TryLoad(Used, out var theme))
					return;
				__result.PaintExterior.CurrentTheme = theme;
				ModLog.Info(__result.ID + " aufgestellt, Lackierung " + theme.AssetName);
			}
		}
	}
}
