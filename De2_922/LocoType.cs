//FILE:		LocoType.cs

using System;
using System.Collections.Generic;
using System.Linq;
using DV;
using DV.ThingTypes;
using UnityEngine;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>
	/// Legt die De2 922 als eigenen Fahrzeugtyp neben der DE2 an.
	/// Alles sind Kopien (Typ, Lackierung, Prefabs) – die Original-DE2 wird nirgends verändert.
	/// </summary>
	internal static class LocoType
	{
		// NIE ändern: beide stehen im Spielstand bzw. gehen im Multiplayer über die Leitung
		public const string OldId = "SBB_De2_922_alt";
		public const int OldV1 = 922002;

		/// <summary>Neue Lackierung (Hauptvariante, steht auch an den Bahnhöfen).</summary>
		public static TrainCarLivery? Livery { get; private set; }

		/// <summary>E-Lok WE2-920. Beide E-Loks gibt es nur mit der Oberleitungs-Mod, sonst null.</summary>
		public static TrainCarLivery? Electric { get; private set; }
		/// <summary>Längere E-Lok WE2-921 mit Rangierbatterie.</summary>
		public static TrainCarLivery? Battery { get; private set; }
		/// <summary>WE2-922: wie die WE2-921, mit neuem Führerstand.</summary>
		public static TrainCarLivery? Modern { get; private set; }

		/// <summary>Die wählbaren Loks dieses Spielstarts: eine oder alle.</summary>
		public static IEnumerable<TrainCarLivery> Usable => new[] { Livery, Electric, Battery, Modern }.Where(l => l != null)!;

		public static IEnumerable<TrainCarLivery> All => Usable.SelectMany(l => l.parentType.liveries);

		public static bool IsOurs(int v1) => v1 == LocoSpec.Diesel.V1 || v1 == OldV1
			|| Electric != null && (v1 == LocoSpec.Electric.V1 || v1 == LocoSpec.Battery.V1 || v1 == LocoSpec.Modern.V1);

		public static void Register(Pack pack, bool withElectric)
		{
			if (Livery != null)
				return;
			var types = Globals.G.Types;
			var de2 = types.Liveries.First(l => l.v1 == TrainCarType.LocoShunter);
			if (types.Liveries.Any(l => l.id.StartsWith(LocoSpec.Diesel.Id) || l.id.StartsWith(LocoSpec.Electric.Id) || (int)l.v1 >= LocoSpec.Diesel.V1 && (int)l.v1 <= LocoSpec.Modern.V1))
				throw new InvalidOperationException("Fahrzeug-ID schon vergeben");

			// inaktiver Behälter: darin läuft bei den Kopien kein Awake, erst beim echten Spawnen
			var holder = new GameObject("[De2_922 Prefabs]");
			holder.SetActive(false);
			Object.DontDestroyOnLoad(holder);

			var assets = new LocoAssets(pack, withElectric);
			var builder = new LocoBuilder(assets);
			var diesel = Create(de2, holder.transform, builder, LocoSpec.Diesel);
			var electric = withElectric ? Create(de2, holder.transform, builder, LocoSpec.Electric) : null;
			var battery = withElectric ? Create(de2, holder.transform, builder, LocoSpec.Battery) : null;


			// je eine eigene Lizenz mit Sperre an der Lok (vor der Kopie für alte Spielstände, die übernimmt beides)
			License.Diesel.Create(diesel, holder.transform, assets);
			if (electric != null)
				License.Electric.Create(electric, holder.transform, assets);
			if (battery != null)
				License.Battery.Create(battery, holder.transform, assets, LocoSpec.Battery.Rear);
			// Der neue Führerstand greift tief in die Vorlage ein: Passt sie nach einem Spiel-Update nicht mehr, fehlt nur diese Lok
			TrainCarLivery? modern = null;
			if (withElectric)
				try
				{
					var made = Create(de2, holder.transform, builder, LocoSpec.Modern);
					License.Modern.Create(made, holder.transform, assets, LocoSpec.Modern.Rear);
					modern = made;
				}
				catch (Exception e)
				{
					ModLog.Error("WE2-922 konnte nicht angelegt werden", e);
				}

			// Testversion 0.01.11 hatte die alte Lackierung als eigene Lok: nur noch zum Laden solcher Spielstände, nicht mehr wählbar
			var old = Object.Instantiate(diesel);
			old.name = "TrainCarLivery_" + OldId;
			old.id = OldId;
			old.v1 = (TrainCarType)OldV1;
			old.isHidden = true;
			old.prefab = Object.Instantiate(diesel.prefab, holder.transform, false);
			old.prefab.name = OldId;
			var car = old.prefab.GetComponent<TrainCar>();
			car.carLivery = old;
			car.carType = old.v1;
			diesel.parentType.liveries.Add(old);

			// gleiche Schadenswerte wie die DE2
			var damage = TrainCarAndCargoDamageProperties.carDamageProperties;
			damage[diesel.v1] = damage[old.v1] = damage[TrainCarType.LocoShunter];
			foreach (var livery in new[] { electric, battery, modern })
				if (livery != null)
					damage[livery.v1] = damage[TrainCarType.LocoShunter];

			// erst ganz am Ende eintragen: bei einem Fehler oben bleibt das Spiel unverändert
			types.carTypes.Add(diesel.parentType);
			foreach (var livery in new[] { electric, battery, modern })
				if (livery != null)
					types.carTypes.Add(livery.parentType);
			License.Register();
			types.RecalculateCaches();
			Livery = diesel;
			Electric = electric;
			Battery = battery;
			Modern = modern;
			Names.Ensure();
			ModLog.Info("Fahrzeugtypen angelegt: " + string.Join(", ", Usable.Select(l => l.id + " (" + (int)l.v1 + ")")) + ", Vorlage " + de2.id);
		}

		private static TrainCarLivery Create(TrainCarLivery de2, Transform holder, LocoBuilder builder, LocoSpec spec)
		{
			string id = spec.Id;
			var type = Object.Instantiate(de2.parentType);
			type.name = "TrainCarType_" + id;
			type.id = id;
			type.localizationKey = spec.TypeKey;
			if (spec.Mass > 0f)
				type.mass = spec.Mass;
			// Fahrzeugnummer wie bei der DE2: "L-xxx" (die Vorgabe steckt in der Kopie)

			var livery = Object.Instantiate(de2);
			livery.name = "TrainCarLivery_" + id;
			livery.id = id;
			livery.v1 = (TrainCarType)spec.V1;
			livery.localizationKey = spec.LiveryKey;
			livery.parentType = type;
			type.liveries = new List<TrainCarLivery> { livery };

			livery.prefab = Copy(de2.prefab, holder, id);
			livery.interiorPrefab = Copy(de2.interiorPrefab, holder, id);
			livery.externalInteractablesPrefab = Copy(de2.externalInteractablesPrefab, holder, id);
			type.audioPrefab = Copy(de2.parentType.audioPrefab, holder, id);		// eigener Klang, die DE2 behält ihren
			builder.Build(livery, spec);
			return livery;
		}

		private static GameObject Copy(GameObject prefab, Transform holder, string id)
		{
			var go = Object.Instantiate(prefab, holder, false);
			go.name = prefab.name.Replace("LocoDE2", id);
			return go;
		}
	}
}
