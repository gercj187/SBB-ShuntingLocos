//FILE:		LocoBuilder.cs

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DV.Customization.Paint;
using DV.ModularAudioCar;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using DV.Simulation.Ports;
using DV.ThingTypes;
using DV.VFX;
using LocoSim.Definitions;
using UnityEngine;
using VLB;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>Baut die Prefab-Kopien der DE2 zur De2 922 um (einmal beim Start).</summary>
	internal sealed class LocoBuilder
	{
		// Lampen am Modell (links/rechts, Höhe, knapp vor dem Glas)
		private const float WhiteX = 0.89f, RedX = 0.72f, LampY = 1.39f, LampZ = 3.42f, LightZ = 3.55f;

		// Dachlampe: vorne und hinten leicht außermittig, wie am Modell (x und z je Seite gespiegelt bzw. versetzt)
		private const float RoofX = 0.09f, RoofY = 3.733f, RoofFrontZ = 1.42f, RoofRearZ = -1.98f, RoofCut = 0.36f;		// WE2-922: Dach vorn so kurz wie hinten

		private const float PlateRightZ = -0.58f;
		private const float PlateX = 1.462f;		// Verkleidung: 1,458

		// warmes Halogenlicht wie am Vorbild; das Muster des Glases steckt in Lamp_d/Lamp_e.png
		private static readonly Color Halogen = new(1f, 0.84f, 0.58f);
		private static readonly Color HalogenGlass = new(2.6f, 2.45f, 2.2f);
		private static readonly Color HalogenGlare = new(4.6f, 3.5f, 1.9f, 1f);
		// Fernlicht (Stufe 3) blendet deutlich stärker als das Abblendlicht: heller und größer
		private const float HighGlareLight = 2f, HighGlareSize = 1.6f;
		private static readonly Color RedGlass = new(3f, 0.12f, 0.1f);
		private static readonly Color RedLight = new(1f, 0.05f, 0.03f);

		private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		private readonly LocoAssets assets;
		/// <summary>Originalmaterial der DE2 → Ersatz.</summary>
		private readonly Dictionary<Material, Material> swap = new();
		private float rear;			// Versatz des hinteren Endes der Lok, die gerade gebaut wird
		private bool shortRoof;
		private Material? bodyMaterial, plateMaterial, wallMaterial, chassis, door, number, pantograph, wheel;

		public LocoBuilder(LocoAssets assets) => this.assets = assets;

		/// <summary>Nacheinander für alle Loks aufgerufen; Materialien entstehen nur beim ersten Mal.</summary>
		public void Build(TrainCarLivery livery, LocoSpec spec)
		{
			bool electric = spec.IsElectric;
			rear = spec.Rear;
			shortRoof = spec.NewCab;
			var root = livery.prefab.transform;
			var car = root.GetComponent<TrainCar>();
			car.carLivery = livery;
			car.carType = livery.v1;

			var body = SwapBody(root, spec, out var plate);
			Headlights(root, body);
			Colliders(root, spec);
			// Nummerntafeln: Die Verkleidung ist breiter als bei der DE2, die rechte steckte dahinter
			// und saß zu weit vorne: jetzt am hinteren Ende der Seitenwanne (Vorgabe)
			foreach (var (name, x) in new[] { ("[car plate anchor1]", PlateX), ("[car plate anchor2]", -PlateX) })
			{
				var plate2 = Need(root, name);
				plate2.localPosition = new Vector3(x, plate2.localPosition.y, x > 0f ? PlateRightZ + rear : plate2.localPosition.z);
			}
			Ladders(root);
			BrakeRelease(livery.externalInteractablesPrefab.transform);
			Audio(livery, assets.Pack, electric);
			OwnSound.Warning(livery.interiorPrefab.transform, assets.Pack, electric ? "motor_elektrisch.json" : "motor.json");
			Smoke(root);
			if (spec.Long)
				Lengthen(root);
			if (spec.HasBattery)
				ChargePorts(root);

			var exterior = Need(root, "LocoDE2_Body/ext 621_exterior").GetComponent<Renderer>().sharedMaterial;
			// Fahrwerk: unverändert, aber als eigenes Material – sonst würde eine Spraydose nur Achsen und Puffer umlackieren
			if (chassis == null)
			{
				chassis = new Material(exterior) { name = "De2_922_Chassis" };
				Paint.Follow(chassis, exterior, Paint.New, Paint.Relic, Paint.Rusty, Paint.Primer);
			}
			// Türen außen: genau der Ton und Glanz der Führerhauswand daneben
			if (door == null)
			{
				door = Clean(new Material(exterior) { name = "De2_922_Door", mainTexture = null, color = new Color32(24, 24, 24, 255) });
				door.SetTexture("_MetallicGlossMap", assets.Plain("DoorGloss", new Color32(0, 255, 0, 190)));
				door.SetTexture("_OcclusionMap", null);
				Paint.Follow(door, exterior, Paint.Primer);
				Paint.Add(Paint.Rusty, door, new Material(door) { name = "De2_922_Door_wrack", color = new Color32(33, 28, 21, 255) });
			}

			ModernCab(livery);
			if (electric)
				ElectricCab.Build(livery, spec, assets, swap);

			swap[exterior] = chassis;
			Repaint(livery.prefab);
			var paint = body.GetComponentsInChildren<Renderer>(true);
			var parts = new List<(Material, Renderer[])> { (bodyMaterial!, paint.Where(r => r.sharedMaterial == bodyMaterial).ToArray()) };
			if (plate != null)
				parts.Add((plate.sharedMaterial, new[] { plate }));
			if (spec.NewCab)
				parts.Add((wallMaterial!, new[] { Need(body, "Wall").GetComponent<Renderer>() }));
			parts.Add(Running(root, body, spec, exterior));
			Paint.Setup(root, parts.ToArray());
			if (electric)
				Electric(root, spec, exterior);
			// Außenhaut der neuen Türen trägt den Lack der Führerhauswände
			swap[exterior] = spec.NewCab ? wallMaterial! : door;
			Repaint(livery.externalInteractablesPrefab);
			Repaint(livery.interiorPrefab);
			if (spec.NewCab)
				new NewCab(assets, exterior).Build(livery);

			// Betriebsnummer aus der Fahrzeugnummer
			if (number == null)
			{
				number = Clean(new Material(exterior) { name = "De2_922_Number", mainTexture = assets.Texture("Nummern_d.png"), color = Color.white });
				number.SetTexture("_MetallicGlossMap", assets.Plain("NumberGloss", new Color32(0, 255, 0, 120)));
				number.SetTexture("_BumpMap", null);
				number.SetTexture("_OcclusionMap", null);		// Schattenkarte der DE2: Die Ziffern zeigten Stücke davon
				number.DisableKeyword("_NORMALMAP");
			}
			LocoNumber.Add(root, spec, assets, number);
			foreach (var lamp in Need(root, "[cab lights]").GetComponent<CabLightsController>().lights)
				lamp.AddComponent<CabShadow>();
			Burnt.Build(livery, assets, exterior);			// zuletzt: kopiert den fertigen Führerstand
		}

		// ---- Aufbau ----
		private Transform SwapBody(Transform root, LocoSpec spec, out Renderer? plate)
		{
			var bodies = spec.NewCab ? assets.ModernBodies : spec.Long ? assets.LongBodies : spec.IsElectric ? assets.ElectricBodies : assets.Bodies;
			plate = null;
			// Renderer nur ausschalten, nicht löschen: Schaden, Lack und Rauchklappe greifen weiter auf die Objekte zu
			foreach (string path in new[]
			{
				"LocoDE2_Body/ext 621_exterior", "LocoDE2_Body/Clapper",
				"LocoDE2_Body/LocoShunterExterior_lod/ext 621_exterior_LOD1",
				"LocoDE2_Body/LocoShunterExterior_lod/ext 621_exterior_LOD2",
				"LocoDE2_Body/LocoShunterExterior_lod/ext 621_exterior_LOD3",
			})
				Hide(Need(root, path));

			var body = Object.Instantiate(assets.Body, Need(root, "LocoDE2_Body"), false).transform;
			body.name = "De2_922_Body";
			body.localPosition = Vector3.zero;
			body.localRotation = Quaternion.identity;
			// die ständig leuchtenden Gläser des Modells ersetzt Headlights() durch schaltbare
			int replaced = 0;
			foreach (Transform child in body)
			{
				if (child.name.StartsWith("LW") || child.name.StartsWith("LR"))
					child.gameObject.SetActive(false);
				else
				{
					var renderer = child.GetComponent<Renderer>();
					if (bodyMaterial == null)
					{
						var source = renderer.sharedMaterial;
						bodyMaterial = Paint.Create("Body", file => Skin(source, "Body_" + file));
						plateMaterial = Paint.Create("Plate", file => Skin(source, "Plate_" + file));
						// Wände des neuen Führerhauses
						wallMaterial = Paint.Create("Wall", file => Skin(source, "Wall_" + file));
					}
					renderer.sharedMaterial = bodyMaterial;
					foreach (var lod in bodies)
						if (child.name.Contains("_" + lod.Key))
						{
							child.GetComponent<MeshFilter>().sharedMesh = lod.Value;
							replaced++;
						}
				}
			}
			if (replaced != 3)
				ModLog.Warning("Aufbau: " + replaced + " statt 3 Detailstufen ersetzt");
			if (spec.IsElectric)
				plate = Part(body, "Plate", bodies["Plate"], plateMaterial!		/* Aufschrift: LocoNumber */);
			if (spec.NewCab)
				Part(body, "Wall", bodies["Wall"], wallMaterial!);
			return body;
		}

		/// <summary>Lack des Aufbaus: Farbe (_d), Glanz (_s: RGB Glanzfarbe, A Glätte) und Relief (_n: A = x, G = y).</summary>
		private Material Skin(Material source, string file, string? color = null)
		{
			var m = new Material(source) { mainTexture = assets.Texture((color ?? file) + "_d.png") };
			m.SetTexture("_SpecGlossMap", assets.Texture((color ?? file) + "_s.png"));
			m.SetTexture("_BumpMap", assets.Texture(file + "_n.png", true));
			if (file.StartsWith("Plate") || file.StartsWith("Wall"))
				m.SetTexture("_OcclusionMap", null);
			else
				m.SetTexture("_OcclusionMap", assets.Texture("Body_o.png", true));		// Original: schwarz an den neu gemappten Teilen (Griffstangen bei Nacht)
			return m;
		}

		private static MeshRenderer Part(Transform parent, string name, Mesh mesh, Material material)
		{
			var go = new GameObject(name) { layer = parent.gameObject.layer };
			go.transform.SetParent(parent, false);
			go.AddComponent<MeshFilter>().sharedMesh = mesh;
			var renderer = go.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
			return renderer;
		}

		/// <summary>Radsätze mit hellem Radreifen und dunkler Scheibe, goldene Achslagerdeckel, Trittkanten und Sandstreurohre.</summary>
		private (Material, Renderer[]) Running(Transform root, Transform body, LocoSpec spec, Material exterior)
		{
			if (wheel == null)
			{
				wheel = Clean(new Material(exterior) { name = "De2_922_Wheel", mainTexture = assets.Texture("Wheel_d.png"), color = Color.white });
				wheel.SetTexture("_MetallicGlossMap", assets.Texture("Wheel_s.png", true));
				wheel.SetTexture("_BumpMap", null);
				wheel.SetTexture("_OcclusionMap", null);
				wheel.DisableKeyword("_NORMALMAP");
				Paint.Add(Paint.Relic, wheel, new Material(wheel) { name = "De2_922_Wheel_trad", color = new Color(0.82f, 0.77f, 0.70f) });
				Paint.Add(Paint.Rusty, wheel, new Material(wheel) { name = "De2_922_Wheel_wrack", color = new Color(0.58f, 0.44f, 0.33f) });
			}
			var renderers = new List<Renderer> { Part(body, "Fittings", assets.Wheels[spec.Long ? "FittingsLong" : "Fittings"], wheel) };
			foreach (string axle in new[] { "Axle_F", "Axle_R" })
			{
				var t = Need(root, axle + "/bogie_car/[axle]");
				t.GetComponent<MeshFilter>().sharedMesh = assets.Wheels["Axle"];
				var renderer = t.GetComponent<Renderer>();
				renderer.sharedMaterial = wheel;
				renderers.Add(renderer);
			}
			return (wheel, renderers.ToArray());
		}

		// ---- E-Lok ----

		/// <summary>
		/// Die E-Lok behält Führerstand und Fahrmotoren der DE2; aus dem Dieselmotor wird der Umrichter: Er verbraucht weder
		/// Kraftstoff noch Öl und läuft nur mit Spannung aus dem Fahrdraht (siehe Pantograph).
		/// </summary>
		private void Electric(Transform root, LocoSpec spec, Material exterior)
		{
			var motor = Need(root, "[sim]/de").GetComponent<DieselEngineDirectDefinition>();
			motor.fuelInjection = 0f;
			motor.oilConsumptionRate = 0f;
			motor.noOilDamagePerSecond = 0f;
			ElectricCab.Ports(Need(root, "[sim]"), spec);
			// kein Kraftstoff, also auch keine Dieselexplosion (sie sucht den Tank) und keine Tankstutzen
			Object.DestroyImmediate(root.GetComponent<ResourceExplosionBase>());
			Need(root, "[fuel tank cap]").gameObject.SetActive(false);

			if (pantograph == null)
			{
				var maps = assets.Texture("Panto_s.png", true);
				pantograph = Clean(new Material(exterior) { name = "De2_922_Pantograph", mainTexture = assets.Texture("Panto_d.png"), color = Color.white });
				pantograph.SetTexture("_MetallicGlossMap", maps);
				pantograph.SetTexture("_OcclusionMap", maps);
				pantograph.SetTexture("_BumpMap", assets.Texture("Panto_n.png", true));
			}
			var top = new GameObject("De2_922_Pantograph") { layer = Need(root, "LocoDE2_Body").gameObject.layer }.transform;
			top.SetParent(Need(root, "LocoDE2_Body"), false);
			foreach (var part in assets.Pantograph)
				Part(top, part.Key, part.Value, pantograph);
			Mark(top, "Foot", new Vector3(0f, Pantograph.LowerJoint.y, Pantograph.HeadJoint.z));
			var head = Need(top, "Head");
			head.localPosition = Pantograph.HeadJoint;
			Mark(head, "End1", new Vector3(-0.98f, 0.117f, 0f));
			Mark(head, "End2", new Vector3(0.98f, 0.117f, 0f));
			ElectricCab.Arc(root, Mark(head, "Arc", new Vector3(0f, 0.117f, 0f)));
			top.gameObject.AddComponent<Pantograph>();

			// begehbares Dach samt Mulde
			foreach (string group in new[] { "[walkable]", "[items]" })
			{
				var source = Need(root, "[colliders]/" + group + "/MeshCollider");
				var roof = Object.Instantiate(source.gameObject, source.parent, false);
				roof.name = "Roof";
				Fit(root, roof.GetComponent<MeshCollider>(), assets.Colliders[spec.NewCab ? "CabRoof" : "Roof"]);
			}
		}

		private static Transform Mark(Transform parent, string name, Vector3 position)
		{
			var t = new GameObject(name).transform;
			t.SetParent(parent, false);
			t.localPosition = position;
			return t;
		}

		// ---- Licht ----
		private void Headlights(Transform root, Transform body)
		{
			var glass = body.Cast<Transform>().First(t => t.name.StartsWith("LW")).GetComponent<Renderer>().sharedMaterial;
			Material whiteOn = Lens(Glass(glass, "WhiteOn", HalogenGlass), "Lamp"), whiteOff = Lens(Glass(glass, "WhiteOff", Color.black), "Lamp"), redOn = Lens(Glass(glass, "RedOn", RedGlass), "LampRed"), off = Lens(Glass(glass, "Off", Color.black), "LampRed");
			Material? glareMat = null, highGlareMat = null;

			foreach (bool front in new[] { true, false })
			{
				var side = Need(root, front ? "[headlights_de2]/FrontSide" : "[headlights_de2]/RearSide");
				string s = front ? "F" : "R";
				float dir = front ? 1f : -1f;
				var white = LampGlass(Need(side, "ext headlights_glass_" + s), assets.Lamps[(front && shortRoof ? "Short" : "") + Rear(front, "White")], whiteOff);
				var red = LampGlass(Need(side, "ext headlights_glass_red_" + s), assets.Lamps[Rear(front, "Red")], off);
				// die rote Dachlampe bleibt immer dunkel: Schlusslicht nur mit den beiden unteren
				LampGlass(Need(side, "ext headlights_glass_red_" + s), assets.Lamps[(front && shortRoof ? "Short" : "") + "RoofRed" + s], off);

				if (shortRoof)
				{
					(WhiteOn, WhiteOff, RedOn, RedOff) = (whiteOn, whiteOff, redOn, off);
					Parts(white, whiteOff, 3);
					Parts(red, off, 2);
				}

				foreach (string name in new[] { "HeadlightLeftHigh", "HeadlightRightHigh", "HeadlightLeftLow", "HeadlightRightLow" })
				{
					var lamp = Need(side, name);
					Connect(lamp.GetComponent<Headlight>(), white, whiteOn, whiteOff);
					var glare = Need(lamp, "Glare");
					glare.localPosition = new Vector3(Mathf.Sign(glare.localPosition.x) * WhiteX, LampY, Along(dir, LampZ));
					var glareRenderer = glare.GetComponent<Renderer>();
					if (glareMat == null)
					{
						glareMat = new Material(glareRenderer.sharedMaterial) { name = "De2_922_Glare" };
						glareMat.SetColor("_TintColor", HalogenGlare);
						highGlareMat = new Material(glareMat) { name = "De2_922_GlareHigh" };
						highGlareMat.SetColor("_TintColor", HalogenGlare * HighGlareLight);
					}
					bool high = name.EndsWith("High");
					glareRenderer.sharedMaterial = high ? highGlareMat : glareMat;
					if (high)
						glare.localScale = Vector3.Scale(glare.localScale, new Vector3(HighGlareSize, HighGlareSize, 1f));

					var beam = Need(lamp, "VolumetricBeam");
					// in der DE2 sitzt der Kegel jeder Lampe auf der falschen Seite; fällt erst auf, wenn nur eine brennt
					beam.localPosition = new Vector3(Mathf.Sign(glare.localPosition.x) * WhiteX, LampY, Along(dir, LampZ));
					beam.GetComponent<VolumetricLightBeam>().color = Halogen * 2f;
				}

				// Schlusslicht: aus der einen Lampe oben werden zwei unten
				var top = Need(side, "HeadlightTop");
				Connect(top.GetComponent<Headlight>(), red, redOn, off);
				Need(top, "Glare").localPosition = new Vector3(RedX, LampY, Along(dir, LampZ));
				RedBeam(top, Need(side, "HeadlightLeftLow/VolumetricBeam"), dir);
				var second = Object.Instantiate(top.gameObject, side, false).transform;
				second.name = "HeadlightTop2";
				Need(second, "Glare").localPosition = new Vector3(-RedX, LampY, Along(dir, LampZ));
				Need(second, "VolumetricBeam").localPosition = new Vector3(-RedX, LampY, Along(dir, LampZ));
				if (shortRoof)
					foreach (int x in new[] { -1, 1 })
					{
						var glow = Object.Instantiate(Need(top, "Glare").gameObject, side, true);
						glow.name = "RedGlare" + x;
						glow.transform.localPosition = new Vector3(x * Mathf.Abs(RedX), LampY, Along(dir, LampZ));
						glow.SetActive(false);
					}
				var redControl = Need(side, "SubControllers/Red").GetComponent<HeadlightsSubControllerBase>();
				redControl.headlights = new[] { top, second }.Select(t => t.GetComponent<Headlight>()).ToArray();
				// ein Licht für beide Lampen: färbt Gleis, Puffer und angekuppelte Wagen rot
				var redLight = SpotLight(Need(side, "LightLow"), "LightRed", new Vector3(0f, LampY, Along(dir, LightZ)), Aim(front, 18f));
				redLight.color = RedLight;
				redLight.range = 8f;
				redLight.spotAngle = 100f;
				redLight.innerSpotAngle = 35f;
				redLight.intensity = 1.2f;
				redLight.renderMode = LightRenderMode.ForcePixel;
				redControl.lightSources = Append(redControl.lightSources, redLight);
			}

			// Lichtquellen: die hinteren saßen bei der DE2 höher und stärker geneigt – hier vorne und hinten gleich
			foreach (string name in new[] { "LightHigh", "LightLow", "HeadlightLeftHigh/VolumetricBeam", "HeadlightRightHigh/VolumetricBeam",
				"HeadlightLeftLow/VolumetricBeam", "HeadlightRightLow/VolumetricBeam" })
			{
				var f = Need(root, "[headlights_de2]/FrontSide/" + name);
				var r = Need(root, "[headlights_de2]/RearSide/" + name);
				r.localRotation = Quaternion.Euler(0f, 180f, 0f) * f.localRotation;
				if (!name.StartsWith("Light"))
					continue;
				f.localPosition = new Vector3(0f, LampY, LightZ);
				r.localPosition = new Vector3(0f, LampY, Along(-1f, LightZ));
				f.GetComponent<Light>().color = r.GetComponent<Light>().color = Halogen;
			}

			RedAlwaysFull(Need(root, "[headlights_de2]").GetComponent<HeadlightsMainController>());
			RoofLamp(Need(root, "[headlights_de2]/FrontSide"), true);
			RoofLamp(Need(root, "[headlights_de2]/RearSide"), false);
		}

		public const string LampPart = "Part";
		internal static Material WhiteOn = null!, WhiteOff = null!, RedOn = null!, RedOff = null!;

		/// <summary>Dieselben Lampengläser einzeln (links, Dach, rechts bzw. links, rechts), für die Bilder des Lichtwahlschalters mit einzelnen Lampen.</summary>
		private static void Parts(Renderer glass, Material off, int count)
		{
			var source = glass.GetComponent<MeshFilter>().sharedMesh;
			var points = source.vertices;
			var all = source.triangles;
			for (int i = 0; i < count; i++)
			{
				var own = new List<int>();
				for (int t = 0; t < all.Length; t += 3)
				{
					float x = (points[all[t]].x + points[all[t + 1]].x + points[all[t + 2]].x) / 3f;
					int where = count == 2 ? (x < 0f ? 0 : 1) : x < -0.4f ? 0 : x > 0.4f ? 2 : 1;
					if (where == i)
						own.AddRange(new[] { all[t], all[t + 1], all[t + 2] });
				}
				var mesh = Object.Instantiate(source);
				mesh.name = source.name + LampPart + i;
				mesh.triangles = own.ToArray();
				var part = Part(glass.transform.parent, LampPart + i, mesh, off);
				part.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				part.gameObject.SetActive(false);
			}
		}

		/// <summary>Stelle auf der Länge der Lok: +1 = nach vorne, -1 = nach hinten gemessen, dort samt Verlängerung.</summary>
		private float Along(float dir, float z) => dir > 0f ? z : rear - z;

		private string Rear(bool front, string lamp) => front ? lamp + "F" : (rear != 0f ? "Long" : "") + lamp + "R";

		/// <summary>
		/// Geriffeltes Glas mit eigenen Karten. Alle Karten des Aufbaus müssen weg: Das Glas zeigt je Lampe eine ganze Textur, sonst
		/// spiegeln sich Aufbau und Aufschriften darin.
		/// </summary>
		private Material Lens(Material glass, string map)
		{
			glass.mainTexture = assets.Texture(map + "_d.png");
			glass.SetTexture("_EmissionMap", assets.Texture(map + "_e.png"));
			glass.SetTexture("_SpecGlossMap", assets.Texture("Lamp_s.png"));
			foreach (string other in new[] { "_BumpMap", "_OcclusionMap", "_MetallicGlossMap", "_DetailAlbedoMap", "_DetailNormalMap", "_DetailMask", "_ParallaxMap" })
				if (glass.HasProperty(other))
					glass.SetTexture(other, null);
			return glass;
		}

		/// <summary>Dritte Lampe auf dem Dach: Schein, Lichtkegel und eigene Lichtquelle für Abblend- und Fernlicht.</summary>
		private void RoofLamp(Transform side, bool front)
		{
			var pos = front ? new Vector3(RoofX, RoofY, RoofFrontZ - (shortRoof ? RoofCut : 0f)) : new Vector3(-RoofX, RoofY, RoofRearZ);
			foreach (string level in new[] { "High", "Low" })
			{
				var lamp = Object.Instantiate(Need(side, "HeadlightLeft" + level).gameObject, side, false).transform;
				lamp.name = "HeadlightRoof" + level;
				Need(lamp, "Glare").localPosition = pos;
				Need(lamp, "VolumetricBeam").localPosition = pos;

				var light = SpotLight(Need(side, "Light" + level), "LightRoof" + level, pos, Aim(front, level == "High" ? 4f : 9f));
				light.intensity = 1.5f;
				light.range = level == "High" ? 150f : 80f;
				light.spotAngle = level == "High" ? 28f : 45f;

				var control = Need(side, "SubControllers/White" + level).GetComponent<HeadlightsSubControllerBase>();
				control.headlights = Append(control.headlights, lamp.GetComponent<Headlight>());
				control.lightSources = Append(control.lightSources, light);
			}
		}

		/// <summary>
		/// Die DE2 lässt in der ersten Schlusslicht-Stufe nur das Glas glimmen. Hier leuchtet das Schlusslicht
		/// in beiden Stufen richtig: Schein, Kegel und Lichtquelle.
		/// </summary>
		private static void RedAlwaysFull(HeadlightsMainController main)
		{
			foreach (string name in new[] { "headlightSetupsFront", "headlightSetupsRear" })
			{
				var setups = (HeadlightsMainController.HeadlightSetup[])Field(typeof(HeadlightsMainController), name).GetValue(main);
				for (int i = 0; i < setups.Length; i++)
					if (setups[i].setting == HeadlightsMainController.HeadlightSetting.HeadlightSetting01 && setups[i].subControllers.Any(c => c.name == "Red"))
						setups[i].setting = HeadlightsMainController.HeadlightSetting.HeadlightSetting02;
			}
		}

		/// <summary>Kurzer roter Kegel an der Schlusslampe (Vorlage: Kegel des Abblendlichts).</summary>
		private void RedBeam(Transform lamp, Transform source, float dir)
		{
			var t = Object.Instantiate(source.gameObject, lamp, false).transform;
			t.name = "VolumetricBeam";
			t.localPosition = new Vector3(RedX, LampY, Along(dir, LampZ));
			t.localRotation = Aim(dir > 0f, 6f);
			var beam = t.GetComponent<VolumetricLightBeam>();
			beam.color = RedLight * 2f;
			beam.spotAngle = 38f;
			beam.coneRadiusStart = 0.06f;
			beam.fallOffEnd = 2.2f;
			beam.depthBlendDistance = 0.5f;
			lamp.GetComponent<Headlight>().beamData = new VolumetricBeamControllerBase.VolumetricBeamData
			{
				beam = beam, intensityInsideMax = 0.08f, intensityOutsideMax = 0.02f,
			};
		}

		/// <summary>Zusatzlicht ohne Schatten (kostet kaum Leistung); beginnt ausgeschaltet.</summary>
		private static Light SpotLight(Transform source, string name, Vector3 position, Quaternion rotation)
		{
			var go = Object.Instantiate(source.gameObject, source.parent, false);
			go.name = name;
			go.transform.localPosition = position;
			go.transform.localRotation = rotation;
			var quality = go.GetComponent<LightShadowQuality>();
			if (quality != null)
				Object.DestroyImmediate(quality);		// würde die Schatten sonst wieder einschalten
			var light = go.GetComponent<Light>();
			light.shadows = LightShadows.None;
			light.enabled = false;
			return light;
		}

		private static Quaternion Aim(bool front, float down) => Quaternion.Euler(down, front ? 0f : 180f, 0f);

		private static T[] Append<T>(T[]? array, T item) => (array ?? Array.Empty<T>()).Concat(new[] { item }).ToArray();

		private static Material Glass(Material source, string name, Color emission)
		{
			var m = new Material(source) { name = "De2_922_" + name };
			m.SetColor("_EmissionColor", emission);
			return m;
		}

		/// <summary>Neues Glas als Kind des alten: so gilt dessen Entfernungs-Abschaltung weiter.</summary>
		private static MeshRenderer LampGlass(Transform old, Mesh mesh, Material off)
		{
			old.GetComponent<Renderer>().enabled = false;
			var go = new GameObject(mesh.name) { layer = old.gameObject.layer };
			go.transform.SetParent(old, false);
			go.AddComponent<MeshFilter>().sharedMesh = mesh;
			var r = go.AddComponent<MeshRenderer>();
			r.sharedMaterial = off;
			r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			return r;
		}

		private static void Connect(Headlight lamp, Renderer glass, Material on, Material off)
		{
			Set(lamp, "headlightRenderer", glass);
			Set(lamp, "emissionMaterialLit", on);
			Set(lamp, "emissionMaterialUnlit", off);
		}

		// ---- Collider ----
		private void Colliders(Transform root, LocoSpec spec)
		{
			var c = Need(root, "[colliders]");
			// Spieler und Gegenstände/Zubehör: echter Aufbau + Führerstand; Fenster-Collider bleiben (die Fenster sind original)
			Fit(root, Need(c, "[walkable]/MeshCollider").GetComponent<MeshCollider>(), assets.Colliders[spec.NewCab ? "CabBody" : spec.Long ? "LongBody" : "Body"]);
			Fit(root, Need(c, "[items]/MeshCollider").GetComponent<MeshCollider>(), assets.Colliders[spec.NewCab ? "CabBody" : spec.Long ? "LongBody" : "Body"]);
			Fit(root, Need(c, "[camera dampening]/Exterior").GetComponent<MeshCollider>(), assets.Colliders[spec.Long ? "LongCamera" : "Camera"]);

			// Bohrsperre auf den Lampengläsern: an die neuen Lampen
			var glass = Need(c, "[items]/[drilling disablers]/Headlight Glass").GetComponents<MeshCollider>();
			var lamps = new[] { shortRoof ? "ShortWhiteF" : "WhiteF", "RedF", Rear(false, "White"), Rear(false, "Red") };
			for (int i = 0; i < glass.Length && i < lamps.Length; i++)
				Fit(root, glass[i], assets.Lamps[lamps[i]]);
			// die Boxen unter [collision] (Zusammenstöße, Fahrzeugmaße) passen auf wenige cm und bleiben
		}

		/// <summary>Setzt das Netz ein; Lage deckungsgleich mit der Lok, egal wo der Collider im Baum hängt.</summary>
		internal static void Fit(Transform root, MeshCollider collider, Mesh mesh)
		{
			collider.transform.SetPositionAndRotation(root.position, root.rotation);
			collider.sharedMesh = mesh;
		}

		/// <summary>
		/// Kletterzonen an die neuen Aufstiege: zwei Ecken haben eine Treppe, die beiden anderen einen Tritt
		/// mit Sprossen dahinter (deshalb dort zwei Zonen übereinander).
		/// </summary>
		private void Ladders(Transform root)
		{
			var l = Need(root, "[colliders]/[walkable]/Ladders");
			Need(l, "Ladder").localPosition = new Vector3(-1.49f, 0.75f, 2.80f);
			Need(l, "Ladder (3)").localPosition = new Vector3(1.49f, 0.75f, Along(-1f, 2.80f));

			foreach (var (name, sign) in new[] { ("Ladder (1)", 1f), ("Ladder (2)", -1f) })
			{
				var lower = Need(l, name);
				lower.localPosition = new Vector3(sign * 1.49f, 0.49f, Along(sign, 2.75f));
				var upper = Object.Instantiate(lower.gameObject, l, false).transform;
				upper.name = name + " Upper";
				upper.localPosition = new Vector3(sign * 1.13f, 1.30f, Along(sign, 2.75f));
			}

			// Stirnseiten: nur noch der Rangiertritt unten, darüber sitzen jetzt Lampen und Geländer
			foreach (var (name, x, z) in new[] { ("Ladder (4)", -1f, 1f), ("Ladder (5)", 1f, 1f), ("Ladder (6)", -1f, -1f), ("Ladder (7)", 1f, -1f) })
				Need(l, name).localPosition = new Vector3(x * 1.10f, 0.28f, Along(z, 3.42f));
		}

		/// <summary>
		/// Bremslösegriffe innen neben die Sprossen der beiden Tritt-Ecken (diagonal gegenüber): unter dem Rahmen kommt
		/// man beim neuen Aufbau nicht mehr heran. Es sind bewusst zwei Teile mit den Namen des Spiels – so erkennt
		/// PhysxSimulationRework, dass schon beide Seiten versorgt sind, und ergänzt keinen dritten.
		/// </summary>
		private void BrakeRelease(Transform controls)
		{
			var first = Need(controls, "BrakeCylinderRelease");
			var second = Object.Instantiate(first.gameObject, controls, false).transform;
			second.name = first.name + " (1)";
			Place(first, 1f, 1.10f, 2.48f);
			// kurze Haube: die Seitenwange der Trittecke steht hier 10 cm weiter außen (z = 2,43–2,48)
			Place(second, -1f, 1.01f, 2.56f);

			void Place(Transform unit, float side, float x, float z)
			{
				// Lagerbock und Zugstange entfallen, sie würden im Rahmen stecken und oben durch das Deck ragen
				Need(unit, "StaticPart").gameObject.SetActive(false);
				// der Griff sitzt im Teil 0,857 m vom Ursprung entfernt; seine Stange kommt aus der Trittwand (x = 1,11)
				float handle = Need(unit, "C brake_cylinder_release").localPosition.z;
				unit.localRotation = Quaternion.Euler(0f, side * 90f, 0f);
				unit.localPosition = new Vector3(side * (x - handle), 1.00f, Along(side, z));
			}
		}

		// ---- Verlängerung und Ladestecker der WE2-921 und WE2-922 ----

		/// <summary>Alles, was am hinteren Ende der DE2 sitzt und nicht schon beim Bau versetzt wurde, wandert mit nach hinten.</summary>
		private void Lengthen(Transform root)
		{
			var back = new Vector3(0f, 0f, rear);
			foreach (string path in new[] { "Axle_R", "[coupler rear]" })
				Need(root, path).localPosition += back;
			foreach (Transform t in Need(root, "[buffers]"))
				if (t.localPosition.z < 0f)
					t.localPosition += back;
			// die Pufferstangen sind ein gemeinsames Netz für vorne und hinten
			var stems = Need(root, "LocoDE2_Body/BufferStems").GetComponent<MeshFilter>();
			stems.sharedMesh = Stretched(stems.sharedMesh);

			// Kasten für Zusammenstöße und Fahrzeugmaße, Laufkreise der Drehgestelle
			Longer(Need(root, "[colliders]/[collision]/body").GetComponent<BoxCollider>());
			foreach (var wheel in Need(root, "[colliders]/[bogies]").GetComponents<CapsuleCollider>())
				if (wheel.center.z < 0f)
					wheel.center += back;

			foreach (Transform t in Need(root, "[colliders]/[walkable]/FallSafety"))
				if (t.localPosition.z < -1f)
					t.localPosition += back;
				else if (Mathf.Abs(t.localPosition.x) > 1f)
					Longer(t.GetComponent<BoxCollider>());

			var shadow = Need(root, "AORectangleBlobPrefab");
			shadow.localPosition += back / 2f;
			shadow.localScale += new Vector3(0f, 0f, -rear * 1.35f);

			void Longer(BoxCollider box)
			{
				box.size -= back;
				box.center += back / 2f;
			}
		}

		private Mesh Stretched(Mesh source)
		{
			if (!source.isReadable)
			{
				ModLog.Warning("Pufferstangen nicht lesbar, hinten ohne");
				return source;
			}
			var mesh = Object.Instantiate(source);
			var points = mesh.vertices;
			for (int i = 0; i < points.Length; i++)
				if (points[i].z < 0f)
					points[i].z += rear;
			mesh.vertices = points;
			mesh.RecalculateBounds();
			return mesh;
		}

		/// <summary>Ladestecker der BE2 beidseitig am Schwellenband, rechts neben der Betriebsnummer (Vorgabe): nahe der Lokmitte, damit das Kabel reicht.</summary>
		private static void ChargePorts(Transform root)
		{
			var be2 = DV.Globals.G.Types.Liveries.First(l => l.v1 == TrainCarType.LocoMicroshunter).prefab.transform;
			var group = new GameObject("[battery charge port]").transform;
			group.SetParent(root, false);
			foreach (Transform source in Need(be2, "[battery charge port]"))
			{
				float side = Mathf.Sign(source.localPosition.x);
				var port = Object.Instantiate(source.gameObject, group, false).transform;
				port.name = source.name;
				port.localPosition = new Vector3(side * 1.478f, 1.09f, side < 0f ? -1.59f : 0.70f);
			}
		}

		// ---- Klang: Dieselmotor plus Fahrmotor; ohne eigene Dateien klingen DE2 und Microshunter (BE2) ----
		// Gleiche Tonhöhe bei gleicher Geschwindigkeit: der BE2 hat kleinere Räder und eine andere Höchstdrehzahl
		// (Übersetzung/Radius/Höchstdrehzahl: 4,133/0,325/1700 gegen 4,0/0,5025/2200)
		private const float Be2Pitch = 4.1333f / 0.325f / 1700f / (4f / 0.5025f / 2200f);

		private static void Audio(TrainCarLivery livery, Pack sounds, bool electric)
		{
			var be2 = DV.Globals.G.Types.Liveries.FirstOrDefault(l => l.v1 == TrainCarType.LocoMicroshunter)?.parentType.audioPrefab;
			var own = livery.parentType.audioPrefab;
			if (be2 == null || own == null)
			{
				ModLog.Warning("Microshunter-Klang nicht gefunden, es bleibt beim Klang der DE2");
				return;
			}
			var engine = Need(own.transform, "[sim] Engine");
			string config = electric ? "motor_elektrisch.json" : "motor.json";
			OwnSound.Apply(engine, sounds, config);
			var place = Need(engine, "ElectricMotor_Layered").localPosition;
			var readers = engine.GetComponent<LayeredAudioSimReadersController>();
			bool ownDrive = false;
			foreach (string name in new[] { "ElectricMotor_Layered", "TMController_Layered" })
			{
				if (ownDrive && name == "TMController_Layered")
					continue;			// das Pfeifen gehört zum Klang des BE2
				var copy = Object.Instantiate(Need(be2.transform, "[sim] Engine/" + name).gameObject, engine, false);
				copy.name = "BE2_" + name;
				copy.transform.localPosition = place;
				if (name == "ElectricMotor_Layered")
					ownDrive = OwnSound.Drive(engine, copy.GetComponent<LayeredAudio>(), sounds, config);
				foreach (var reader in copy.GetComponents<LayeredAudioPortReader>())
				{
					if (reader.updateType == LayeredAudioPortReader.UpdateType.SET_PITCH)
						reader.valueMultiplier *= Be2Pitch;
					else
						reader.absoluteInputValue = true;		// singt auch bei elektrischer Bremse (Strom negativ)
					readers.entries = Append(readers.entries, reader);
				}
			}
		}

		// ---- Rauch ----
		private static void Smoke(Transform root)
		{
			// der neue Aufbau hat keinen Schornstein, die Abgase bleiben unsichtbar
			Need(root, "[particles]/ExhaustEngineSmoke").GetComponent<Renderer>().enabled = false;
			// Qualm bei Überhitzung/Schaden bleibt, der ist eine Warnung
		}

		// ---- Führerstand ----
		private void ModernCab(TrainCarLivery livery)
		{
			var inside = livery.interiorPrefab.transform;
			var cab = Need(inside, "Cab").GetComponent<Renderer>().sharedMaterial;
			var deck = Need(inside, "Deck").GetComponent<Renderer>().sharedMaterial;
			if (!swap.ContainsKey(cab))
			{
				swap[cab] = Interior(cab, "InteriorCab");
				swap[deck] = Interior(deck, "Interior");
				// Grundierung und Traditionslacke: Führerstand wie bei der DE2
				foreach (var m in new[] { cab, deck })
					Paint.Follow(swap[m], m, Paint.Relic, Paint.Rusty, Paint.Primer);
			}

			var gauges = inside.GetComponentsInChildren<Renderer>(true).Select(r => r.sharedMaterial)
				.FirstOrDefault(m => m != null && m.name == "LocoDE2_Gauges");
			if (gauges == null)
			{
				ModLog.Warning("Instrumente nicht gefunden, bleiben wie im Original");
				return;
			}
			if (swap.ContainsKey(gauges))
				return;
			var g = new Material(gauges) { name = "De2_922_Gauges", mainTexture = assets.Texture("Gauges_d.png") };
			g.SetTexture("_EmissionMap", assets.Texture("Gauges_e.png"));
			swap[gauges] = g;
		}

		private Material Interior(Material source, string file)
		{
			var gloss = assets.Texture(file + "_s.png", true);
			var m = Clean(new Material(source) { name = "De2_922_" + file, mainTexture = assets.Texture(file + "_d.png") });
			m.SetTexture("_MetallicGlossMap", gloss);
			m.SetTexture("_OcclusionMap", gloss);
			return m;
		}

		/// <summary>Ohne die Detailtextur „alter Lack".</summary>
		internal static Material Clean(Material m)
		{
			m.SetTexture("_DetailAlbedoMap", null);
			m.SetTexture("_DetailNormalMap", null);
			m.DisableKeyword("_DETAIL_MULX2");
			m.DisableKeyword("_EMISSION");
			return m;
		}

		/// <summary>
		/// Tauscht die Materialien am Prefab und in dessen Lackier-Komponenten. Letztere setzen beim Spawnen ihr
		/// "originalMaterial"; weil kein Spiel-Lack die neuen Materialien kennt, bleibt es dabei
		/// (Ausnahme: der Aufbau, siehe Paint).
		/// </summary>
		private void Repaint(GameObject prefab)
		{
			foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
			{
				var mats = r.sharedMaterials;
				bool changed = false;
				for (int i = 0; i < mats.Length; i++)
					if (mats[i] != null && swap.TryGetValue(mats[i], out var m))
					{
						mats[i] = m;
						changed = true;
					}
				if (changed)
					r.sharedMaterials = mats;
			}

			var original = Field(typeof(TrainCarPaint.MaterialSet), "originalMaterial");
			foreach (var paint in prefab.GetComponents<TrainCarPaint>())
				foreach (var set in (TrainCarPaint.MaterialSet[])Field(typeof(TrainCarPaint), "sets").GetValue(paint))
					if (set.OriginalMaterial != null && swap.TryGetValue(set.OriginalMaterial, out var m))
						original.SetValue(set, m);
		}

		// ---- Helfer ----
		private static void Hide(Transform t)
		{
			foreach (var r in t.GetComponentsInChildren<Renderer>(true))
				r.enabled = false;
		}

		private static Transform Need(Transform parent, string path) =>
			parent.Find(path) ?? throw new InvalidDataException("Nicht gefunden: " + parent.name + "/" + path);

		internal static FieldInfo Field(Type type, string name) =>
			type.GetField(name, Any) ?? throw new MissingFieldException(type.Name, name);

		private static void Set(object target, string field, object value) => Field(target.GetType(), field).SetValue(target, value);
	}
}
