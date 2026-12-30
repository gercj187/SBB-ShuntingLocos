//FILE:		License.cs

using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using DV;
using DV.Booklets.Rendered;
using DV.RenderTextureSystem.BookletRender;
using DV.ServicePenalty.UI;
using DV.ThingTypes;
using DV.Utils;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>
	/// Eigene Lizenzen der Loks. Kauf, Speichern und Multiplayer erledigt das Spiel über die ID, der Host verteilt sie.
	/// Im freien Spiel (Sandbox) besitzt sie jeder, in der Karriere sperrt die Lizenzsperre die Lok bis zum Kauf.
	/// </summary>
	internal sealed class License
	{
		// NIE ändern: IDs und die daraus gebildeten Prefab-Namen stehen im Spielstand
		// Preise: DE2 kostenlos, DM3 30.000, DH4 50.000
		public static readonly License Diesel = new("DE2_922", 922001, 20000f, 2000f, 0.01f, "_de2",
			Names.DieselLicenseKey, Names.DieselLicenseTextKey, Names.DieselLicenseItemKey, Names.DieselLicenseInfoKey);
		// "WE2_922" gehört zur E-Lok, die heute WE2-920 heißt
		public static readonly License Electric = new("WE2_922", 922010, 40000f, 5000f, 0.02f, "",
			Names.ElectricLicenseKey, Names.ElectricLicenseTextKey, Names.ElectricLicenseItemKey, Names.ElectricLicenseInfoKey);
		// "WE2_922B" gehört zur heutigen WE2-921
		public static readonly License Battery = new("WE2_922B", 922020, 50000f, 5000f, 0.02f, "_b",
			Names.BatteryLicenseKey, Names.BatteryLicenseTextKey, Names.BatteryLicenseItemKey, Names.BatteryLicenseInfoKey);

		public static readonly License Modern = new("WE2_922C", 922030, 50000f, 5000f, 0.02f, "_c",
			Names.ModernLicenseKey, Names.ModernLicenseTextKey, Names.ModernLicenseItemKey, Names.ModernLicenseInfoKey);

		private static readonly License[] All = { Diesel, Electric, Battery, Modern };

		private readonly string id, picture, nameKey, textKey, itemKey, infoKey;
		private readonly int v1;
		private readonly float price, copay, bonusTime;
		private GeneralLicenseType_v2? type;
		private GameObject itemRender = null!, infoRender = null!;

		private string ItemName => "LicenseLocomotive" + id;
		private string InfoName => ItemName + "Info";

		private static GeneralLicenseType_v2 template = null!;
		private static License? loading;		// ein gespeichertes Lizenzblatt entsteht gerade aus dem der DE2

		private License(string id, int v1, float price, float copay, float bonusTime, string picture,
			string nameKey, string textKey, string itemKey, string infoKey)
		{
			this.id = id;
			this.v1 = v1;
			this.price = price;
			this.copay = copay;
			this.bonusTime = bonusTime;
			this.picture = picture;
			this.nameKey = nameKey;
			this.textKey = textKey;
			this.itemKey = itemKey;
			this.infoKey = infoKey;
		}

		private static readonly FieldInfo PrefabName = Field(typeof(InventoryItemSpec), "itemPrefabName");
		private static readonly FieldInfo FreeRoam = Field(typeof(GeneralLicenseType_v2), "freeRoamAvailability");

		private static FieldInfo Field(Type type, string name) =>
			AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);

		/// <summary>Kopie der DE2-Lizenz mit eigenen Werten samt Sperre an der Lok. Noch nicht beim Spiel eingetragen.</summary>
		public void Create(TrainCarLivery livery, Transform holder, LocoAssets assets, float rear = 0f)
		{
			var types = Globals.G.Types;
			if (types.generalLicenses.Any(l => l.id == id || (int)l.v1 == v1))
				throw new InvalidOperationException("Lizenz-ID schon vergeben");
			template = types.generalLicenses.First(l => l.v1 == GeneralLicenseType.DE2);

			var license = Object.Instantiate(template);
			license.name = "GeneralLicenseType_" + id;
			license.id = id;
			license.v1 = (GeneralLicenseType)v1;
			license.localizationKey = nameKey;
			license.localizationKeysDescription = new[] { textKey };
			license.price = price;
			license.insuranceFeeQuotaIncrease = copay;
			license.bonusTimeDecreasePercentage = bonusTime;
			license.requiredGeneralLicense = null;
			license.requiredJobLicense = null;
			license.icon = Icon(assets.Texture("License" + picture + ".png"));
			FreeRoam.SetValue(license, FreeRoamAvailability.ALWAYS);

			var sheet = Icon(assets.Texture("LicenseItem" + picture + ".png"));
			license.licensePrefab = Item(template.licensePrefab, holder, ItemName, itemKey, sheet, license, out itemRender);
			license.licenseInfoPrefab = Item(template.licenseInfoPrefab, holder, InfoName, infoKey, sheet, license, out infoRender);
			type = license;
			livery.requiredLicense = license;
			Blocker(livery.prefab.transform, rear);
		}

		/// <summary>Beim Spiel eintragen (Kaches berechnet der Aufrufer neu).</summary>
		public static void Register()
		{
			// Gegenstandsliste: der Multiplayer legt Blätter anderer Spieler darüber an
			var items = Globals.G.Items?.items;
			foreach (var license in All.Where(l => l.type != null))		// ohne Oberleitungs-Mod nur die der DE2-920
			{
				Globals.G.Types.generalLicenses.Add(license.type!);
				items?.Add(license.type!.licensePrefab.GetComponent<InventoryItemSpec>());
				items?.Add(license.type!.licenseInfoPrefab.GetComponent<InventoryItemSpec>());
			}
		}

		private static Sprite Icon(Texture2D texture) =>
			Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);

		private GameObject Item(GameObject source, Transform holder, string name, string titleKey, Sprite sheet,
			GeneralLicenseType_v2 license, out GameObject render)
		{
			var page = source.GetComponent<RuntimeRenderedStaticTextureBooklet>();
			var renderSource = Resources.Load<GameObject>(page.renderPrefabName);
			if (renderSource == null)
				throw new InvalidOperationException("Lizenzvorlage fehlt: " + page.renderPrefabName);
			render = Object.Instantiate(renderSource, holder, false);
			render.name = name + "Render";
			render.GetComponent<StaticLicenseBookletRender>().generalLicense = license;

			var item = Object.Instantiate(source, holder, false);
			item.name = name;
			Label(item, name, titleKey, sheet);
			return item;
		}

		private void Label(GameObject item, string name, string titleKey, Sprite sheet)
		{
			var spec = item.GetComponent<InventoryItemSpec>();
			PrefabName.SetValue(spec, name);
			spec.localizationKeyName = titleKey;
			spec.localizationKeyDescription = textKey;
			spec.ItemIconSprite = sheet;
			spec.ItemIconSpriteDropped = sheet;
			item.GetComponent<RuntimeRenderedStaticTextureBooklet>().renderPrefabName = name + "Render";
		}

		// ---- Sperre an der Lok ----

		/// <summary>
		/// Lizenzsperre wie an DE6, DH4 und DM3: Die DE2 hat keine, deshalb kommt die der DM3 (etwa gleich groß) ins Prefab.
		/// Mit Lizenz entfernt sie sich beim Erscheinen der Lok selbst, beim Kauf sofort.
		/// </summary>
		private static void Blocker(Transform root, float rear)
		{
			var source = Globals.G.Types.Liveries.First(l => l.v1 == TrainCarType.LocoDM3).prefab
				.GetComponentInChildren<LocoZoneBlocker>(true);
			var cab = root.GetComponentInChildren<CabTeleportDestination>(true);
			if (source == null || cab == null)
				throw new InvalidOperationException("Vorlage der Lizenzsperre fehlt");
			var blocker = Object.Instantiate(source, root, false);
			blocker.name = "LicenseBlocker";
			blocker.cab = cab;
			foreach (var box in blocker.GetComponentsInChildren<BoxCollider>(true))
			{
				box.size = new Vector3(box.size.x, box.size.y, 7f - rear);		// Länge des Aufbaus, Kupplungen bleiben erreichbar
				box.center += new Vector3(0f, 0f, rear / 2f);
			}
		}

		// ---- Lizenzblatt ----

		/// <summary>Druckvorlage für unsere Blätter, sonst null (dann lädt das Spiel sie selbst).</summary>
		private static GameObject? Render(string name)
		{
			if (loading != null)
				return name == template.licenseInfoPrefab.GetComponent<RuntimeRenderedStaticTextureBooklet>().renderPrefabName
					? loading.infoRender : loading.itemRender;
			foreach (var license in All)
			{
				if (name == license.ItemName + "Render")
					return license.itemRender;
				if (name == license.InfoName + "Render")
					return license.infoRender;
			}
			return null;
		}

		/// <summary>Das Spiel sucht Druckvorlagen nur in den eigenen Dateien.</summary>
		[HarmonyPatch(typeof(DV.Booklets.BookletCreator_StaticRenderBooklet), "Render")]
		private static class RenderPatch
		{
			private static bool Prefix(GameObject existingBooklet, string renderPrefabName, ref RenderedTexturesBase __result)
			{
				var prefab = Render(renderPrefabName);
				if (prefab == null)
					return true;
				var place = SingletonBehaviour<DV.RenderTextureSystem.RenderTextureSystem>.Instance.transform.position;
				var render = Object.Instantiate(prefab, place, Quaternion.identity).GetComponent<StaticTextureRenderBase>();
				__result = existingBooklet.GetComponent<RenderedTexturesBase>();
				__result.RegisterTexturesGeneratedEvent(render);
				render.GenerateStaticPagesTextures();
				return false;
			}
		}

		/// <summary>
		/// Gespeicherte Gegenstände lädt das Spiel (und der SkinManager) nach Namen aus den Spieldateien. Unser Blatt entsteht deshalb
		/// aus dem der DE2 und bekommt danach Namen, Symbol und Druck unserer Lok.
		/// </summary>
		[HarmonyPatch(typeof(StartingItemsController), "InstantiateItem")]
		private static class LoadItemPatch
		{
			[HarmonyPriority(Priority.First)]
			private static void Prefix(StorageItemData itemData, ref string? __state)
			{
				string name = __state = itemData.itemPrefabName;
				loading = Array.Find(All, l => l.type != null && (name == l.ItemName || name == l.InfoName));
				if (loading != null)
					itemData.itemPrefabName = (name == loading.ItemName ? template.licensePrefab : template.licenseInfoPrefab).name;
			}

			private static void Postfix(GameObject __result, string? __state)
			{
				if (loading == null || __result == null)
					return;
				var own = __state == loading.ItemName ? loading.type!.licensePrefab : loading.type!.licenseInfoPrefab;
				var source = own.GetComponent<InventoryItemSpec>();
				__result.name = own.name;
				loading.Label(__result, own.name, source.localizationKeyName, source.ItemIconSprite);
			}

			private static void Finalizer(StorageItemData itemData, string? __state)
			{
				if (loading == null)
					return;
				itemData.itemPrefabName = __state;
				loading = null;
			}
		}

		/// <summary>
		/// Gekaufte WE2-Lizenzen überstehen Runden ohne Oberleitungs-Mod: Das Spiel wirft unbekannte Lizenzen beim Laden weg,
		/// hier werden sie gemerkt und beim Speichern wieder dazugeschrieben.
		/// </summary>
		[HarmonyPatch(typeof(LicenseManager))]
		private static class KeepPatch
		{
			private const string Key = "Licenses_General";
			private static string[] kept = Array.Empty<string>();

			[HarmonyPrefix, HarmonyPatch("LoadData")]
			private static void Load(SaveGameData data)
			{
				var saved = data?.GetStringArray(Key) ?? Array.Empty<string>();
				kept = All.Where(l => l.type == null && saved.Contains(l.id)).Select(l => l.id).ToArray();
				if (kept.Length > 0)
					ModLog.Info("Lizenzen ruhen ohne Oberleitungs-Mod: " + string.Join(", ", kept));
			}

			[HarmonyPostfix, HarmonyPatch("SaveData")]
			private static void Save(SaveGameData data)
			{
				if (kept.Length == 0)
					return;
				var saved = data.GetStringArray(Key) ?? Array.Empty<string>();
				if (kept.Any(id => !saved.Contains(id)))
					data.SetStringArray(Key, saved.Union(kept).ToArray());
			}
		}

		/// <summary>Karriere-Manager: Die Liste der Lizenzen ist fest hinterlegt, unsere stehen hinter der DE2 (sonst am Ende).</summary>
		[HarmonyPatch(typeof(CareerManagerLicensesScreen), "Awake")]
		private static class ListPatch
		{
			private static readonly FieldInfo Order = Field(typeof(CareerManagerLicensesScreen), "licensesDisplayOrder");

			private static void Prefix(CareerManagerLicensesScreen __instance)
			{
				if (!(Order.GetValue(__instance) is IList list))
					return;
				var entryType = Order.FieldType.GetGenericArguments()[0];
				var general = Field(entryType, "generalLicense");
				var listed = list.Cast<object>().Select(e => general.GetValue(e) as GeneralLicenseType_v2).ToList();
				int at = listed.FindIndex(l => l != null && l.v1 == GeneralLicenseType.DE2) + 1;
				if (at == 0)
					at = list.Count;
				foreach (var license in All)
				{
					if (license.type == null || listed.Contains(license.type))
						continue;
					var entry = Activator.CreateInstance(entryType, true);
					general.SetValue(entry, license.type);
					list.Insert(at++, entry);
				}
			}
		}
	}
}
