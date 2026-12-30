//FILE:		NewCab.cs

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DV.CabControls.Spec;
using DV.HUD;
using DV.Interaction;
using DV.KeyboardInput;
using DV.Openables;
using DV.Rain;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using DV.Simulation.Ports;
using DV.ThingTypes;
using LocoSim.Definitions;
using UnityEngine;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>
	/// Führerstand der WE2-922 mit zwei Pulten. Alle Bedienteile der DE2 bleiben mit ihren Anschlüssen erhalten (Tastatur, Bildschirm-
	/// Anzeige, Speichern, Multiplayer): Sie ziehen auf Pult 1 um oder verschwinden unter dem Boden, wo eine Taste sie ersetzt.
	/// Pult 2 bekommt Kopien am selben Anschluss, deshalb bewegen sich die Hebel beider Pulte gemeinsam.
	/// Bewegliche Anzeigen und Leuchttasten steuert CabDesk.
	/// </summary>
	internal sealed class NewCab
	{
		/// <summary>Handrad der Handbremse an der Lok; dreht von -165 bis 165 Grad um seine z-Achse wie das im Führerstand.</summary>
		public const string HandWheelOut = "De2_922_Handbrake";
		public const float HandWheelRange = 330f;

		public const string Desk1 = "De2_922_Desk1", Desk2 = "De2_922_Desk2", Labels = "Labels", Screen = "Screen";

		private static readonly Vector3 Centre = new(0f, 1.54f, -0.4675f);		// Mitte des Führerstands auf dem Boden
		private static readonly Quaternion Turned = Quaternion.Euler(0f, 180f, 0f);

		private static Material? room, deskMaterial, deco, decoCab, blind, stair;
		private Material? shards;			// gebrochenes Glas der DE2
		// Beschriftung: Grundzustand (Instrumente beleuchtet oder nicht), leuchtende Tasten, Bildschirme aus
		internal static Material LampDark = null!, LampLit = null!;		// Decken- und Leselampen aus und an
		internal static Material LabelsDark = null!, LabelsLight = null!, LabelsLit = null!, ScreenDark = null!;

		// Zusätzliche Bedienteile mit eigenem Anschluss in der Simulation: Speichern, Aus- und Einsteigen und Multiplayer macht damit
		// das Spiel selbst. NIE ändern: stehen im Spielstand
		public const string CabinetPipes = "cabinetPipes", CabinetSmall = "cabinetSmall", Cabinet2 = "cabinet2",
			WindowRight = "windowRight", WindowLeft = "windowLeft", Blind1 = "sunBlind1", Blind2 = "sunBlind2",
			DeskLamp1 = "deskLamp1", DeskLamp2 = "deskLamp2", Lights1 = "lightSelect1", Lights2 = "lightSelect2", RadioKey = "radioKey", RadioState = "radioState", StairLight = "stairLight",
			WipersRear = "wipersRear", RadioSpeed = "radioSpeed", LightFrontOn = "lightFrontOn", LightRearOn = "lightRearOn", Equalize = "brakeEqualize",
			BrakeRelease = "brakeRelease", Master = "masterLever", DynamicBrake = "dynamicBrake", Asleep = "electricsAsleep", LampTest = "lampTest", LampDamageFront = "lampDamageFront", LampDamageRear = "lampDamageRear", CabLampFault = "cabLampFault", In = ".EXT_IN";
		public const float BlindWay = 0.5f, WindowWay = 0.69f;		// Meter
		public const float CabinetAngle = 110f;
		/// <summary>Freigabe der Funkfernsteuerung: ohne sie lässt sich die Lok nicht koppeln.</summary>
		public const string RadioFuse = "fusebox.RADIO";
		public const string RadioLens = "De2_922_RadioLens", ReadLamp = "De2_922_ReadLamp", StairLens = "De2_922_StairLens";
		public const string BlindOut = "De2_922_BlindOut", ClothOut = "De2_922_ClothOut";
		private const float SelectorRange = 157.5f;		// Lichtwahlschalter: acht Stellungen je 45°

		private readonly LocoAssets assets;
		private readonly Material exterior;

		public NewCab(LocoAssets assets, Material exterior)
		{
			this.assets = assets;
			this.exterior = exterior;
		}

		public static IEnumerable<SimComponentDefinition> Ports(Transform sim)
		{
			foreach (string id in new[] { CabinetPipes, CabinetSmall, Cabinet2, WindowRight, WindowLeft, Blind1, Blind2, DeskLamp1, DeskLamp2, Lights1, Lights2, RadioKey, RadioState, StairLight, WipersRear, RadioSpeed, LightFrontOn, LightRearOn, Equalize, BrakeRelease, Master, DynamicBrake, Asleep, LampTest, LampDamageFront, LampDamageRear, CabLampFault }.Concat(CabFaults.Counters))
			{
				var go = new GameObject(id);
				go.transform.SetParent(sim, false);
				var control = go.AddComponent<ExternalControlDefinition>();
				control.ID = id;
				control.saveState = id != RadioState && id != StairLight && id != Equalize && id != BrakeRelease && id != Master && id != LampTest;		// Funkbetrieb nach dem Laden neu bestätigen; 30-s-Licht und Angleichen sind dann aus
				if (id == Master)
					control.defaultValue = 0.5f;			// Mitte, folgt danach Fahrschalter und Bremse (CabMaster)
				if (id == DynamicBrake)
				{
					// als dynamische Bremse des Spiels anmelden: Tastatur, Bildschirm-Anzeige und MU-Kabel wie bei der DE6
					var brake = go.AddComponent<DynamicBrakeControl>();
					brake.portId = id + In;
					LocoBuilder.Field(typeof(BaseControlsOverrider), "dynamicBrake").SetValue(sim.GetComponent<BaseControlsOverrider>(), brake);
				}
				yield return control;
			}
			ElectricBrake(sim);
			var box = Need(sim, "fusebox").GetComponent<IndependentFusesDefinition>();
			box.fuses = box.fuses.Append(new FuseDefinition(RadioFuse.Split('.')[1], false)).ToArray();
		}

		private const float BrakePower = 612000f, BrakeForce = 75000f, BrakeAmps = 700f;
		/// <summary>Bis zu dieser Geschwindigkeit (m/s) wächst die größte elektrische Bremskraft, darüber fällt sie bei gleicher Leistung wieder.</summary>
		public const float BrakeCorner = BrakePower / BrakeForce;

		/// <summary>Elektrische Bremse der Fahrmotoren: Bremsleistung wie die Fahrleistung, höchstens 75 kN; unter Schrittgeschwindigkeit fast ohne Wirkung.</summary>
		private static void ElectricBrake(Transform sim)
		{
			var motors = sim.GetComponentInChildren<TractionMotorSetDefinition>(true);
			motors.dynamicBrakeMaxCurrent = BrakeAmps;
			motors.dynamicBrakeGridResistance = BrakePower / (motors.numberOfTractionMotors * BrakeAmps * BrakeAmps);
			motors.dynamicBrakePeakForceRpm = BrakeCorner / 0.5025f * sim.GetComponentInChildren<TransmissionFixedGearDefinition>(true).gearRatio * 30f / Mathf.PI;
			sim.GetComponent<SimConnectionDefinition>().portReferenceConnections.First(c => c.portReferenceId == "tm.DYNAMIC_BRAKE").portId = ElectricCab.BrakeDemandPort;
		}

		public void Build(TrainCarLivery livery)
		{
			Transform root = livery.prefab.transform, cab = livery.interiorPrefab.transform, outside = livery.externalInteractablesPrefab.transform;
			Materials(cab);
			var fan = Need(cab, "DashCluster/CabFan/FanBlades");
			fan.gameObject.SetActive(false);

			// Schalter, Handrad und Absperrhahn behalten ihr Aussehen, alles andere der DE2 wird unsichtbar
			var kept = new HashSet<Renderer>(new[] { "RightCluster/BreakerElectrics", "RightCluster/" + SourceSwitch.Group, "RightCluster/BreakerTM",
				"RightCluster/BrakeIsolationValveInteriorBase", "Handbrake" }
				.SelectMany(p => Need(cab, p).GetComponentsInChildren<Renderer>(true)));
			foreach (var r in cab.GetComponentsInChildren<Renderer>(true))
				if (!kept.Contains(r))
					r.enabled = false;

			Room(cab, true);
			var desk1 = Desk(cab, Desk1, Quaternion.identity);
			var desk2 = Desk(cab, Desk2, Turned);
			Controls(cab, desk1, desk2);
			Unpaint(cab, "De2_922_");
			Fuses(cab);
			foreach (var desk in new[] { desk1, desk2 })
				Displays(desk);
			CabScreens.Jingle = OwnSound.Single(assets.Pack, "startton.wav");
			CabScreens.Loco = assets.Texture("Screen_loco.png");
			CabScreens.Bow = assets.Texture("Screen_panto.png");
			CabScreens.Boot = new[] { assets.Texture("Screen_start1.jpg"), assets.Texture("Screen_start2.jpg") };
			CabScreens.Glass = new[] { assets.Texture("Screen_glas1.png"), assets.Texture("Screen_glas2.png") };
			CabScreens.Panel = new[] { assets.Texture("Screen_defekt1.png"), assets.Texture("Screen_defekt2.png") };
			foreach (string name in new[] { CabScreens.Main, CabScreens.Service })
			{
				var screen = new GameObject(name) { layer = cab.gameObject.layer }.transform;
				screen.SetParent(desk1, false);
				Settle(screen, name);
				// Bildfläche: 1 Pixel = 1 Zeichenmaß der Beschriftung, Blick entlang der Flächennormale
				screen.localRotation *= Quaternion.LookRotation(Vector3.down, Vector3.forward);
				screen.localScale = Vector3.one * (assets.CabPlaces[name][4] / (name == CabScreens.Main ? CabScreens.MainSize : CabScreens.ServiceSize).x);
			}
			cab.gameObject.AddComponent<CabDesk>();
			cab.gameObject.AddComponent<CabScreens>();
			cab.gameObject.AddComponent<CabLevers>();

			shards = Need(root, "LocoDE2_Body/brokenWindows").GetComponent<Renderer>().sharedMaterial;
			Doors(outside);
			var movable = new List<InteractablePortFeeder>();
			Cabinets(Need(outside, "DoorsWindows/C_DoorF").gameObject, desk1, desk2, movable);
			Windows(root);
			Blinds(root);
			Slides(cab, desk1, desk2, movable);
			var feeders = cab.GetComponent<InteractablePortFeedersController>();
			feeders.entries = movable.Concat(feeders.entries).ToArray();
			Wipers(root);
			Surroundings(root, cab);
			Outside(root);
			Stairs(root, outside, desk1);
			// Kopplung mit dem Funkgerät nur mit gedrehtem Schlüssel
			root.GetComponent<DV.RemoteControls.RemoteControllerModule>().powerFuseId = RadioFuse;
			root.gameObject.AddComponent<CabExtras>();
		}

		// ---- Material ----

		private void Materials(Transform cab)
		{
			if (room != null)
				return;
			room = Surface("Cab_Room");
			deskMaterial = Surface("Cab_Pult");
			foreach (var normal in new[] { (room, "Cab_Room"), (deskMaterial, "Cab_Pult") })
			{
				var demo = new Material(normal.Item1) { name = normal.Item1.name + "_trad", mainTexture = assets.Texture(normal.Item2 + "_trad_d.jpg") };
				var relic = new Material(normal.Item1) { name = normal.Item1.name + "_wrack", mainTexture = assets.Texture(normal.Item2 + "_wrack_d.jpg") };
				var rough = assets.Texture(normal.Item2 + "_wrack_s.png", true);
				relic.SetTexture("_MetallicGlossMap", rough);
				relic.SetTexture("_OcclusionMap", rough);
				CabPaint.Add(normal.Item1, demo, relic);
			}
			// Rollostoff: eigene Kachel, die mit der Länge mitläuft (siehe CabDesk)
			blind = new Material(room) { name = "De2_922_Blind", mainTexture = assets.Texture("Cab_Blind_d.png") };
			foreach (string map in new[] { "_MetallicGlossMap", "_OcclusionMap", "_BumpMap" })
				blind.SetTexture(map, null);
			blind.SetFloat("_Metallic", 0f);
			blind.SetFloat("_Glossiness", 0.05f);
			blind.DisableKeyword("_METALLICGLOSSMAP");
			blind.DisableKeyword("_NORMALMAP");
			LocoBuilder.Clean(blind);
			var stickers = ElectricCab.Stickers ?? throw new InvalidDataException("Material der Instrumente fehlt");
			LabelsDark = Label("Dark", "dunkel_d", null);
			LabelsLight = Label("Light", "dunkel_d", "dial_e");
			LabelsLit = Label("Lit", "hell_d", "e");
			LampDark = new Material(LabelsDark) { name = "De2_922_LampDark", mainTexture = assets.Texture("Cab_Lamp_aus.png") };
			LampLit = new Material(LabelsLit) { name = "De2_922_LampLit", mainTexture = assets.Texture("Cab_Lamp_an.png") };
			LampLit.SetTexture("_EmissionMap", assets.Texture("Cab_Lamp_an.png"));
			LampLit.SetColor("_EmissionColor", new Color(0.95f, 0.95f, 0.95f));
			ScreenDark = Label("ScreenDark", "dunkel_d", null);
			ScreenDark.color = new Color(0.06f, 0.06f, 0.06f);
			// Taster an den Treppen: leuchten, aber schwächer als die Tasten am Pult, sonst überstrahlt ihn nachts der Lichthof
			stair = new Material(LabelsLit) { name = "De2_922_CabLabelsStair" };
			stair.SetColor("_EmissionColor", new Color(0.42f, 0.42f, 0.42f));

			Material Surface(string file)
			{
				var gloss = assets.Texture(file + "_s.png", true);
				var m = LocoBuilder.Clean(new Material(exterior) { name = "De2_922_" + file, mainTexture = assets.Texture(file + "_d.png"), color = Color.white });
				m.SetTexture("_MetallicGlossMap", gloss);
				m.SetTexture("_OcclusionMap", gloss);
				m.SetTexture("_BumpMap", assets.Texture(file + "_n.png", true));
				// feines Lackkorn über allen Flächen, eine Kachel = 14 cm (Texturdichte: Pult 0,17 und Raum 0,121 je Meter)
				float tiles = 1f / (0.14f * (file == "Cab_Room" ? 0.121f : 0.17f));
				m.SetTexture("_DetailAlbedoMap", assets.Texture("Cab_Detail_d.png"));
				m.SetTexture("_DetailNormalMap", assets.Texture("Cab_Detail_n.png", true));
				m.SetTextureScale("_DetailAlbedoMap", new Vector2(tiles, tiles));
				m.SetFloat("_DetailNormalMapScale", 1f);
				m.SetFloat("_UVSec", 0f);
				m.SetTexture("_DetailMask", null);
				m.EnableKeyword("_DETAIL_MULX2");
				return m;
			}

			Material Label(string name, string file, string? glow)
			{
				var m = new Material(stickers) { name = "De2_922_CabLabels" + name, mainTexture = assets.Texture("Cab_Labels_" + file + ".png") };
				m.SetTexture("_EmissionMap", glow == null ? null : assets.Texture("Cab_Labels_" + glow + ".png"));
				m.SetColor("_EmissionColor", glow == null ? Color.black : Color.white);
				if (glow != null)
					m.EnableKeyword("_EMISSION");
				foreach (string map in new[] { "_MetallicGlossMap", "_SpecGlossMap", "_BumpMap", "_OcclusionMap" })
					if (m.HasProperty(map))
						m.SetTexture(map, null);
				return m;
			}
		}

		/// <summary>Feste Teile: Raum, Pulte, Rohre. Im Führerstand selbst und als Ansicht durch die Fenster, solange er nicht geladen ist.</summary>
		private List<Renderer> Room(Transform parent, bool inside)
		{
			if (deco == null)
			{
				deco = Decor("Interior");
				decoCab = Decor("InteriorCab");
				foreach (var m in new[] { deco, decoCab })
					CabPaint.Add(m, m, new Material(m) { name = m.name + "_wrack", color = new Color(0.62f, 0.48f, 0.37f) });
			}
			var list = new List<Renderer>
			{
				Part(parent, "De2_922_Room", "S_Room", room!),
				Part(parent, "De2_922_Consoles", "S_Desk", deskMaterial!),
				Part(parent, "De2_922_Pipes", "S_DE2_InteriorCab", decoCab!),
				Part(parent, "De2_922_Motors", "S_DE2_Interior", deco),
				Part(parent, "De2_922_" + Labels, "S_Labels", LabelsDark),
				Part(parent, "De2_922_" + Screen, "S_Screen", ScreenDark),
			};
			if (!inside)
			{
				// ohne geladenen Führerstand fehlen die beweglichen Teile, die Schranktüren fallen von außen auf
				foreach (var (door, turned) in new[] { ("Cabinet_Pipes", false), ("Cabinet_Small", false), ("Cabinet_2", true) })
				{
					var r = Part(parent, "De2_922_" + door, door, deskMaterial!);
					var place = assets.CabPlaces[door];
					var turn = turned ? Turned : Quaternion.identity;
					r.transform.localPosition = Centre + turn * new Vector3(place[0], place[1], place[2]);
					r.transform.localRotation = turn;
					list.Add(r);
				}
			}
			return list;

			Material Decor(string file)
			{
				var gloss = assets.Texture(file + "_s.png", true);
				var m = LocoBuilder.Clean(new Material(exterior) { name = "De2_922_Cab" + file, mainTexture = assets.Texture(file + "_d.png"), color = Color.white });
				m.SetTexture("_MetallicGlossMap", gloss);
				m.SetTexture("_OcclusionMap", gloss);
				m.SetTexture("_BumpMap", null);
				return m;
			}
		}

		// ---- Bedienung ----

		private static Transform Desk(Transform cab, string name, Quaternion turn)
		{
			var desk = new GameObject(name) { layer = cab.gameObject.layer }.transform;
			desk.SetParent(cab, false);
			desk.localPosition = Centre;
			desk.localRotation = turn;
			return desk;
		}

		private void Controls(Transform cab, Transform desk1, Transform desk2)
		{
			var copies = new List<InteractablePortFeeder>();

			// Hebel
			// Kombihebel: Mitte senkrecht = 0, nach vorn Fahren, nach hinten elektrische Bremse. Dahinter arbeiten unsichtbar der Fahrschalter
			// der DE2 und eine dynamische Bremse weiter, die Tastatur und Bildschirm-Anzeige bedienen (Verbindung: CabMaster)
			var throttle = Need(cab, "DashCluster/Throttle");
			var master = Object.Instantiate(throttle.gameObject, throttle.parent, false).transform;
			master.name = "MasterLever";
			NoKeyboard(master);
			foreach (var names in master.GetComponentsInChildren<ControlNameHolderBase>(true))
				Object.DestroyImmediate(names);
			var masterLever = Need(master, "C_Throttle").GetComponent<Lever>();
			masterLever.notches = 2 * masterLever.notches - 1;
			masterLever.GetComponent<InteractablePortFeeder>().portId = Master + In;
			copies.Add(masterLever.GetComponent<InteractablePortFeeder>());
			masterLever.gameObject.AddComponent<MasterName>();
			masterLever.gameObject.AddComponent<GlideLever>();
			var dynamic = Object.Instantiate(throttle.gameObject, throttle.parent, false).transform;
			dynamic.name = "BrakeDynamic";
			foreach (var input in dynamic.GetComponentsInChildren<MouseScrollKeyboardInput>(true))
				input.scrollAction.name = "DynamicBrakeIncremental";
			foreach (var input in dynamic.GetComponentsInChildren<AnalogSetValueJoystickInput>(true))
				input.action.name = "DynamicBrakeAbsolute";
			var dynamicFeeder = Need(dynamic, "C_Throttle").GetComponent<InteractablePortFeeder>();
			dynamicFeeder.portId = DynamicBrake + In;
			copies.Add(dynamicFeeder);
			// auch die beiden dahinter ohne Stufen, sonst rasten sie und ziehen den Kombihebel mit
			foreach (var hidden in new[] { throttle, dynamic })
				Need(hidden, "C_Throttle").gameObject.AddComponent<GlideLever>();
			var keyboard = cab.GetComponent<DV.CabControls.InteractablesKeyboardControl>();
			keyboard.entries = keyboard.entries.Concat(dynamic.GetComponentsInChildren<AKeyboardInput>(true)).ToArray();
			var manager_ = cab.GetComponent<InteriorControlsManager>();
			if (manager_ != null && manager_.reverseDirectionList.Contains(InteriorControlsManager.ControlType.Throttle))
				manager_.reverseDirectionList.Add(InteriorControlsManager.ControlType.DynamicBrake);
			Bury(dynamic);
			Bury(throttle);
			Lever("DashCluster/MasterLever", "C_Throttle", "Throttle", 60f, -30f, 1f, false);
			// Bremsen: gelöst nach vorn bzw. senkrecht, angelegt zum Lokführer hin
			Lever("RightCluster/BrakeTrain", "C_BrakeTrain", "TrainBrake", 60f, 37f, 1f, true);
			Lever("RightCluster/BrakeIndependent", "C_BrakeIndependent", "LocoBrake", 35f, 0f, 0.62f, true);

			// Scheibenwischer: 0, Intervall, I, II und A (Automatik, siehe CabExtras)
			// Pult 1 schaltet die Wischer vorn, Pult 2 die hinten
			Knob("DashCluster/Wipers", "C_Wipers", "Switch", 0.022f);
			// Kleiner Knopf darüber: Helligkeit der Leselampe, für jedes Pult eigen
			var source = Need(cab, "DashCluster/HeadlightsRear").gameObject;
			foreach (var (desk, port) in new[] { (desk1, DeskLamp1), (desk2, DeskLamp2) })
			{
				var dimmer = Object.Instantiate(source, desk, false).transform;
				dimmer.name = "Dimmer";
				Settle(dimmer, "Knob");
				NoKeyboard(dimmer);
				var knob = Need(dimmer, "C_Headlights");
				Turnable(knob, "Knob", 0.018f, 11, -135f, 135f, 0f);
				var feeder = knob.GetComponent<InteractablePortFeeder>();
				feeder.portId = port + In;
				copies.Add(feeder);
			}

			// Lichtwahlschalter (nur Pult 1) und Schlüsselschalter der Funkfernsteuerung (Wirkung: CabLights, CabRadio)
			// ohne Endanschlag: von der letzten Stellung geht es weiter auf 0
			Extra(desk1, "LightSwitch", Lights1, 8, -SelectorRange, SelectorRange, SelectorRange, 0.020f, new[] { "0", "1", "2", "3", "4", "5", "6", "7" });
			Extra(desk1, "RemoteKey", RadioKey, 2, 0f, 90f, 0f, 0.020f, new[] { "0", "1" });
			Extra(desk1, "RemoteSpeed", RadioSpeed, 11, -150f, 150f, 150f, 0.020f, new[] { "0", "3", "4", "5", "6", "7", "8", "9", "10", "11", ">11" });

			void Extra(Transform desk, string mesh, string port, int notches, float min, float max, float zero, float radius, string[] names)
			{
				var group = Object.Instantiate(source, desk, false).transform;
				group.name = mesh;
				Settle(group, mesh);
				NoKeyboard(group);
				var knob = Need(group, "C_Headlights");
				Turnable(knob, mesh, radius, notches, min, max, zero);
				(knob.GetComponent<NotchedControlCustomNames>() ?? knob.gameObject.AddComponent<NotchedControlCustomNames>()).customNames = names;
				if (port == Lights1)
					knob.GetComponent<StepKnob>().Endless = true;
				var feeder = knob.GetComponent<InteractablePortFeeder>();
				feeder.portId = port + In;
				copies.Add(feeder);
			}

			// Tasten mit eigenem Anschluss: Sanden, Kabinenlicht, Stromabnehmer, Hauptschalter
			var sander = Need(cab, "DashCluster/Sander");
			Put(sander, "Key_Sand");
			var key = Need(sander, "C_Sander");
			Look(key, "Key_Sand", LabelsDark);
			var button = key.GetComponent<Button>();
			button.useJoints = false;
			button.pushLocalOffset = new Vector3(0f, -0.002f, 0f);
			NoArea(button);
			var box = button.colliderGameObjects[0].GetComponent<BoxCollider>();
			box.transform.localPosition = new Vector3(0f, 0.008f, 0f);
			box.transform.localRotation = Quaternion.identity;
			box.transform.localScale = Vector3.one;
			box.center = Vector3.zero;
			box.size = new Vector3(0.036f, 0.022f, 0.030f);
			Copy(sander, "Key_Sand");
			foreach (var desk in new[] { desk1, desk2 })
			{
				Key(desk, "Key_CabLight", "cabLightControl.EXT_IN");
				Key(desk, "Key_Pantograph", ElectricCab.PantographPort);
				Key(desk, "Key_MainBreaker", ElectricCab.BreakerPort);
				// Tasten ohne eigenen Anschluss, siehe CabKey
				foreach (string name in new[] { CabKey.Forward, CabKey.Neutral, CabKey.Reverse, CabKey.Release, CabKey.LightFront, CabKey.LightRear, CabKey.FarLight, CabKey.Horn, CabKey.Equalize, CabKey.LampTest })
					Key(desk, name, null);
			}
			Key(desk1, CabKey.Radio, null);
			foreach (string name in CabKey.Diagnosis)
				Key(desk1, name, null);

			// Durch Tasten ersetzt; die Griffe selbst arbeiten unsichtbar weiter (Tastatur und Bildschirm-Anzeige bedienen sie)
			foreach (string path in new[] { "DashCluster/Reverser", "DashCluster/Horn", "DashCluster/HeadlightsFront", "DashCluster/HeadlightsRear",
				"DashCluster/CabFan", "DashCluster/FuelCutoff", "RightCluster/Starter", "RightCluster/BreakerCabLight", "RightCluster/BreakerDashLight" })
				Bury(Need(cab, path));

			// Kopien zuerst: Bei mehreren Griffen am selben Anschluss nimmt das Spiel für Tastatur und Anzeige den letzten
			var feeders = cab.GetComponent<InteractablePortFeedersController>();
			feeders.entries = copies.Concat(feeders.entries).ToArray();

			// lean: Neigung in Ruhe, Grad nach vorn; towards: bewegt sich zum Lokführer hin
			void Lever(string path, string control, string mesh, float angle, float lean, float size, bool towards)
			{
				var group = Need(cab, path);
				Put(group, mesh);
				var lever = Need(group, control);
				Look(lever, mesh, deskMaterial!);
				if (mesh == "TrainBrake")
					Part(lever, CabDesk.BrakeScale, CabDesk.BrakeScale, LabelsDark);		// Skala läuft mit dem Hebel mit
				var spec = lever.GetComponent<Lever>();
				spec.jointAxis = towards ? Vector3.left : Vector3.right;
				spec.jointLimitMin = 0f;
				spec.jointLimitMax = angle;
				if (mesh == "Throttle")
				{
					spec.scrollWheelHoverScroll = Mathf.Abs(spec.scrollWheelHoverScroll);		// Mausrad hoch = nach vorn
				}
				if (towards)
				{
					// Mausrad zu sich = Hebel zu sich = Bremse anlegen; Tasten und Bildschirm-Anzeige behalten ihre Richtung
					spec.scrollWheelHoverScroll = -Mathf.Abs(spec.scrollWheelHoverScroll);
					Turn(mesh == "TrainBrake" ? InteriorControlsManager.ControlType.TrainBrake : InteriorControlsManager.ControlType.IndBrake);
				}

				void Turn(InteriorControlsManager.ControlType type)
				{
					foreach (var input in lever.GetComponents<MouseScrollKeyboardInput>())
						input.scrollAction.flip = !input.scrollAction.flip;
					var manager = cab.GetComponent<InteriorControlsManager>();
					if (manager != null && !manager.reverseDirectionList.Remove(type))
						manager.reverseDirectionList.Add(type);
				}
				var along = Quaternion.Euler(lean, 0f, 0f) * Vector3.up * size;
				Vector3 foot = along * 0.120f, top = along * 0.212f;		// nur der Griff, damit man daneben vorbeikommt
				var grip = spec.colliderGameObjects[0].GetComponent<CapsuleCollider>();
				grip.transform.localPosition = (foot + top) / 2f;
				grip.transform.localRotation = Quaternion.FromToRotation(Vector3.up, top - foot);
				grip.transform.localScale = Vector3.one;
				grip.direction = 1;
				grip.center = Vector3.zero;
				grip.height = (top - foot).magnitude + 0.02f;
				grip.radius = 0.018f;
				// Feste Greifzone über den ganzen Weg des Hebels: Er bleibt unter dem Mauszeiger, auch wenn er sich bewegt und die Lok schaukelt.
				// Tasten dahinter gehen vor (LeverZone)
				var zone = new Bounds(foot, Vector3.zero);
				for (int i = 0; i <= 4; i++)
				{
					var swing = Quaternion.AngleAxis(angle * i / 4f, spec.jointAxis);
					zone.Encapsulate(swing * foot);
					zone.Encapsulate(swing * top);
				}
				var area = spec.nonVrStaticInteractionArea.transform;
				area.localPosition = Vector3.zero;
				area.localRotation = Quaternion.identity;
				area.localScale = Vector3.one;
				var ball = area.GetComponentInChildren<SphereCollider>(true);
				ball.transform.localPosition = Vector3.zero;
				ball.transform.localRotation = Quaternion.identity;
				ball.transform.localScale = Vector3.one;
				var field = ball.gameObject.AddComponent<BoxCollider>();
				field.isTrigger = true;
				field.center = zone.center;
				field.size = new Vector3(0.044f, zone.size.y + 0.024f, zone.size.z + 0.040f);
				field.gameObject.AddComponent<GrabberRaycastPassThrough>();
				field.gameObject.AddComponent<LeverZone>();
				Object.DestroyImmediate(ball);
				if (mesh != "LocoBrake")
				{
					// Walze: Die Kuppe über der Platte sieht in jeder Stellung gleich aus, deshalb steht ihre Greiffläche fest
					var drum = new GameObject("De2_922_Drum") { layer = field.gameObject.layer }.transform;
					drum.SetParent(area, false);
					var cap = drum.gameObject.AddComponent<MeshCollider>();
					cap.convex = true;
					cap.isTrigger = true;
					cap.sharedMesh = mesh == "Throttle" ? Drum(-0.0265f, 0.0265f) : Drum(-0.0285f, 0.0232f);
				}
				if (spec.interactionPoint != null)
					spec.interactionPoint.localPosition = Vector3.Lerp(foot, top, 0.8f);
				Copy(group, mesh);
			}

			void Knob(string path, string control, string mesh, float radius)
			{
				var group = Need(cab, path);
				Put(group, mesh);
				var knob = Need(group, control);
				Turnable(knob, mesh, radius, 5, -90f, 90f, 0f);
				(knob.GetComponent<NotchedControlCustomNames>() ?? knob.gameObject.AddComponent<NotchedControlCustomNames>()).customNames = new[] { "0", "INT", "I", "II", "A" };
				foreach (var feeder in Copy(group, mesh))
					feeder.portId = WipersRear + In;
			}

			// zero: So weit ist der Strich schon gedreht, wenn das Gelenk auf 0° steht
			void Turnable(Transform knob, string mesh, float radius, int notches, float min, float max, float zero)
			{
				Look(knob, mesh, deskMaterial!).transform.localRotation = Quaternion.Euler(0f, zero, 0f);
				var spec = knob.GetComponent<Rotary>();
				knob.gameObject.AddComponent<StepKnob>();
				NoArea(spec);
				spec.notches = notches;
				spec.jointLimitMin = min;
				spec.jointLimitMax = max;
				var ball = spec.colliderGameObjects[0].GetComponent<SphereCollider>();
				ball.transform.localPosition = new Vector3(0f, 0.012f, 0f);
				ball.radius = radius;
			}

			// Zweites Bedienteil auf Pult 2 am selben Anschluss, ohne Tastatur
			InteractablePortFeeder[] Copy(Transform group, string place)
			{
				var copy = Object.Instantiate(group.gameObject, desk2, false).transform;
				copy.name = group.name;
				Settle(copy, place);
				NoKeyboard(copy);
				var own = copy.GetComponentsInChildren<InteractablePortFeeder>(true);
				copies.AddRange(own);
				return own;
			}

			void Key(Transform desk, string name, string? port)
			{
				var place = new GameObject(name) { layer = desk.gameObject.layer }.transform;
				place.SetParent(desk, false);
				Settle(place, name);
				var control = Object.Instantiate(key.gameObject, place, false);
				control.name = "C_Key";
				NoKeyboard(control.transform);
				Need(control.transform, "De2_922_Model").GetComponent<MeshFilter>().sharedMesh = Mesh(name);
				var spec = control.GetComponent<Button>();
				if (CabKey.Diagnosis.Contains(name))
				{
					// flache runde Tasten im Rahmen des Diagnosedisplays
					spec.pushLocalOffset = new Vector3(0f, -0.0008f, 0f);
					var small = spec.colliderGameObjects[0].GetComponent<BoxCollider>();
					small.transform.localPosition = new Vector3(0f, 0.004f, 0f);
					small.size = new Vector3(0.022f, 0.012f, 0.022f);
				}
				var feeder = control.GetComponent<InteractablePortFeeder>();
				if (port != null)
				{
					spec.isToggle = true;
					feeder.portId = port;
					copies.Add(feeder);
					return;
				}
				Object.DestroyImmediate(feeder);
				spec.isToggle = spec.isTogglingBack = name is CabKey.Horn or CabKey.Release or CabKey.Equalize or CabKey.LampTest;		// wirken nur, solange sie gedrückt sind
				control.AddComponent<CabKey>();
			}

			void Put(Transform group, string place)
			{
				var p = assets.CabPlaces[place];
				group.localPosition = Centre + new Vector3(p[0], p[1], p[2]);
				group.localRotation = Quaternion.Euler(p[3], 0f, 0f);
			}
		}

		private void Settle(Transform t, string place)
		{
			var p = assets.CabPlaces[place];
			t.localPosition = new Vector3(p[0], p[1], p[2]);
			t.localRotation = Quaternion.Euler(p[3], 0f, 0f);
		}

		private Renderer Look(Transform control, string mesh, Material material)
		{
			foreach (var r in control.GetComponentsInChildren<Renderer>(true))
				r.enabled = false;
			// Netz am Griff selbst austauschen: Die Hervorhebung des Spiels zeichnet dessen Umriss, sonst den alten der DE2
			var old = control.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault(r => r.transform != control && r.GetComponent<MeshFilter>() != null);
			if (old == null || old.transform.childCount > 0)
				return Part(control, "De2_922_Model", mesh, material);
			old.name = "De2_922_Model";
			old.transform.SetParent(control, false);
			old.transform.localPosition = Vector3.zero;
			old.transform.localRotation = Quaternion.identity;
			old.transform.localScale = Vector3.one;
			old.GetComponent<MeshFilter>().sharedMesh = Mesh(mesh);
			old.sharedMaterials = new[] { material };
			old.enabled = true;
			return old;
		}

		/// <summary>Die unbewegliche Greifzone der DE2 passt nicht zu den kleineren Bedienteilen.</summary>
		/// <summary>Kuppe der Walze unter einem Hebel, so weit sie durch die Pultplatte ragt (Maße wie in cab.bin, Ursprung = Drehpunkt).</summary>
		private static Mesh Drum(float left, float right)
		{
			const float radius = 0.085f, plate = 0.0615f;
			const int steps = 10;
			float end = Mathf.Acos(plate / radius);
			var points = new Vector3[2 * (steps + 1)];
			var faces = new List<int>();
			for (int i = 0; i <= steps; i++)
			{
				float a = Mathf.Lerp(-end, end, i / (float)steps);
				points[2 * i] = new Vector3(left, radius * Mathf.Cos(a), radius * Mathf.Sin(a));
				points[2 * i + 1] = new Vector3(right, points[2 * i].y, points[2 * i].z);
				int next = 2 * ((i + 1) % (steps + 1));
				faces.AddRange(new[] { 2 * i, next, 2 * i + 1, 2 * i + 1, next, next + 1 });
				if (i > 0 && i < steps)
					faces.AddRange(new[] { 0, next, 2 * i, 1, 2 * i + 1, next + 1 });
			}
			return new Mesh { name = "De2_922_Drum", vertices = points, triangles = faces.ToArray() };
		}

		private static void NoArea(ControlSpec spec)
		{
			switch (spec)
			{
				case Lever lever: lever.nonVrStaticInteractionArea = null; break;
				case Rotary rotary: rotary.nonVrStaticInteractionArea = null; break;
				case Button button: button.nonVrStaticInteractionArea = null; break;
				case ToggleSwitch toggle: toggle.nonVrStaticInteractionArea = null; break;
			}
		}

		private static void NoKeyboard(Transform control)
		{
			foreach (var input in control.GetComponentsInChildren<AKeyboardInput>(true))
				Object.DestroyImmediate(input);
		}

		internal static void Bury(Transform group)
		{
			group.localPosition = new Vector3(group.localPosition.x * 0.5f, 1.25f, Centre.z);
			foreach (var spec in group.GetComponentsInChildren<ControlSpec>(true))
				NoArea(spec);
			foreach (var c in group.GetComponentsInChildren<Collider>(true))
				c.gameObject.AddComponent<GrabberRaycastPassThrough>();
		}

		// ---- Sicherungskasten und Absperrhahn: Schalter und Schilder der DE2 an ihren neuen Plätzen im Pult vorn, um 90° gedreht ----

		private static void Fuses(Transform cab)
		{
			// Kasten der DE2 im Modell (kasten.py), Schalter und Schilder mit derselben Umrechnung: von der rechten Wand ins Pult, um 90° gedreht
			const float size = 0.88f;
			var from = new Vector3(1.35f, 2.3787f, -0.76845f);			// Mitte der Schalterreihe in der DE2
			var to922 = Centre + new Vector3(1.1925f, 0.5320f, 0.392f);
			var turn = Quaternion.Euler(0f, -90f, 0f);
			var right = Need(cab, "RightCluster");

			foreach (string name in new[] { "BreakerElectrics", SourceSwitch.Group, "BreakerTM" })
			{
				var breaker = Need(right, name);
				Fit(breaker);
				foreach (var r in breaker.GetComponentsInChildren<Renderer>(true))
					r.enabled = true;
			}
			foreach (Transform label in Need(cab, "Labels"))
			{
				// "Starter" und "BreakerElectrics" gibt es doppelt, gemeint sind die Schilder am Sicherungskasten
				bool wall = label.localPosition.x > 1.3f && label.localPosition.y < 2.4f, used = true;
				if (label.name == SourceSwitch.Label || wall && (label.name == "BreakerElectrics" || label.name == "Starter" || label.name == "BreakerTM"))
					Fit(label);
				else if (label.name == "BrakeCutout")
					Move(label, new Vector3(0.807f, 0.572f, 0.603f));
				else
					used = false;
				label.gameObject.SetActive(used);
				if (used)
					foreach (var r in label.GetComponentsInChildren<Renderer>(true))
						r.enabled = true;
			}
			// Hahn sitzt im Hauptluftrohr über dem schwarzen Zylinder, wie bei der DE2
			Move(Need(right, "BrakeIsolationValveInteriorBase"), new Vector3(0.807f, 0.470f, 0.667f));
			// Ruhelage (Wert 0, so steht die Lok beim Spawnen): waagerecht nach links = abgesperrt. Nach unten (Wert 1) = offen
			NoArea(Need(right, "BrakeIsolationValveInteriorBase/C_BrakeIsolationValve").GetComponent<Lever>());
			Need(cab, "Handbrake").localPosition = Centre + new Vector3(-1.115f, 0.95f, -0.7925f);

			void Fit(Transform t)
			{
				var p = (t.localPosition - from) * size;
				Move(t, to922 + new Vector3(-p.z, p.y, p.x) - Centre);
			}

			void Move(Transform t, Vector3 to)
			{
				t.localPosition = Centre + to;
				t.localRotation = turn * t.localRotation;
				t.localScale *= size;
			}
		}

		// ---- Anzeigen ----

		private void Displays(Transform desk)
		{
			foreach (string name in CabDesk.Needles.Concat(CabDesk.Pointers).Concat(CabDesk.Lamps))
				Settle(Part(desk, name, name, LabelsDark).transform, name);
		}

		/// <summary>Leuchttaster für das Kabinenlicht an den vier Treppen (Stelle auf der Schürze, Blick nach außen).</summary>
		private void Stairs(Transform root, Transform outside, Transform desk1)
		{
			// mittig unter den runden Deckeln der Schwelle
			var places = new[] { new Vector3(1.480f, 0.905f, 2.278f), new Vector3(-1.480f, 0.905f, 2.274f), new Vector3(1.480f, 0.905f, -3.190f), new Vector3(-1.480f, 0.905f, -3.206f) };
			for (int i = 0; i < places.Length; i++)
			{
				// Y der Taste zeigt nach außen, Z nach oben
				var turn = Quaternion.LookRotation(Vector3.up, places[i].x > 0f ? Vector3.right : Vector3.left);
				Place(Part(root, "De2_922_StairRing" + i, "StairRing", deskMaterial!).transform);
				Place(Part(root, StairLens + i, "StairLens", stair!).transform);

				var key = new GameObject(CabKey.Stair) { layer = outside.gameObject.layer }.transform;
				key.SetParent(outside, false);
				Place(key);
				var control = Object.Instantiate(Need(desk1, CabKey.Forward + "/C_Key").gameObject, key, false);
				control.name = "C_Key";
				// Ring und Linse hängen an der Lok, hier ist nur die Greifzone: Bedienteile sitzen nach dem Einfedern bis zu 1 cm daneben
				Object.DestroyImmediate(Need(control.transform, "De2_922_Model").gameObject);
				control.GetComponent<Button>().colliderGameObjects[0].GetComponent<BoxCollider>().size = new Vector3(0.055f, 0.030f, 0.055f);

				void Place(Transform t)
				{
					t.localPosition = places[i];
					t.localRotation = turn;
				}
			}
		}

		/// <summary>Außen an der Lok, auch ohne geladenen Führerstand zu sehen: Leselampen und Kennleuchten der Funkfernsteuerung.</summary>
		private void Outside(Transform root)
		{
			foreach (var (name, turn) in new[] { (ReadLamp + "1", Quaternion.identity), (ReadLamp + "2", Turned) })
			{
				var lens = Part(root, name, "ReadLens", LampDark).transform;
				var p = assets.CabPlaces["ReadLens"];
				lens.localPosition = Centre + turn * new Vector3(p[0], p[1], p[2]);
				lens.localRotation = turn;
				lens.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				var beam = new GameObject("Light") { layer = root.gameObject.layer };
				beam.SetActive(false);					// CabExtras ergänzt noch die Lichtverwaltung des Spiels
				beam.transform.SetParent(lens, false);
				beam.transform.localPosition = new Vector3(0f, -0.02f, 0f);
				beam.transform.localRotation = Quaternion.LookRotation(new Vector3(0.02f, -1.15f, 0.05f), Vector3.forward);
				var light = beam.AddComponent<Light>();
				light.type = LightType.Spot;
				light.range = 2.4f;
				light.spotAngle = 68f;
				light.color = new Color(1f, 0.87f, 0.68f);
				light.intensity = 0f;
				light.shadows = LightShadows.None;
				light.enabled = false;
			}

			var lamps = Part(Need(root, "LocoDE2_Body"), RadioLens, "RadioLens", LabelsDark);
			lamps.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			foreach (var (side, z) in new[] { ("FrontSide", 0.505f), ("RearSide", -1.436f) })
				foreach (float x in new[] { -1.345f, 1.345f })
				{
					var glare = Object.Instantiate(Need(root, "[headlights_de2]/" + side + "/HeadlightLeftLow/Glare").gameObject, lamps.transform, true);
					glare.name = "Glare";
					glare.transform.position = root.TransformPoint(new Vector3(x, 3.42f, z));
					glare.transform.localScale *= 0.45f;
					glare.SetActive(false);
				}
		}

		// ---- Türen ----

		private void Doors(Transform outside)
		{
			var place = assets.CabPlaces["Door"];
			foreach (var (name, side, inner) in new[] { ("C_DoorF", 1f, "2"), ("C_DoorR", -1f, "1") })
			{
				var door = Need(outside, "DoorsWindows/" + name);
				var turn = side > 0f ? Quaternion.identity : Turned;
				float y = door.localPosition.y;
				door.localPosition = Centre + turn * new Vector3(place[0], 0f, place[2]) + new Vector3(0f, y - Centre.y, 0f);
				Skin("ext cab_door" + inner + "a", "DoorOut", null);
				Skin("ext cab_door" + inner + "a_LOD", "DoorOut", null);
				Skin("cab_door" + inner + "b", "DoorIn", room);
				Skin("cab_door" + inner + "b_window", "DoorGlass", null);
				var glass = Need(door, "cab_door" + inner + "b_window");
				var shattered = Part(glass.parent, "De2_922_Shards", "Shards_Door" + inner, shards!).transform;
				shattered.localPosition = glass.localPosition;
				shattered.localRotation = glass.localRotation;
				Shatter.Add(door.gameObject, new() { glass.gameObject }, new() { shattered.gameObject });

				var window = door.GetComponentInChildren<Window>(true);
				window.transform.localPosition = turn * new Vector3(-0.289f, Centre.y + 1.06f - y, 0.0165f);
				Pane(window, 0.394f, 1.48f, 0f);

				void Skin(string part, string mesh, Material? material)
				{
					var t = Need(door, part);
					t.localPosition = new Vector3(0f, Centre.y - y, 0f);
					t.localRotation = turn;
					t.localScale = Vector3.one;
					t.GetComponent<MeshFilter>().sharedMesh = Mesh(mesh);
					if (material != null)
						t.GetComponent<Renderer>().sharedMaterial = material;
				}
			}
			// Die Innenseite hängt sonst am Lack des DE2-Führerstands
			Unpaint(outside, "cab_door");
		}

		/// <summary>Teile mit diesem Namensanfang aus den Lackier-Komponenten nehmen.</summary>
		private static void Unpaint(Transform outside, string start)
		{
			foreach (var paint in outside.GetComponents<DV.Customization.Paint.TrainCarPaint>())
				foreach (var set in (DV.Customization.Paint.TrainCarPaint.MaterialSet[])LocoBuilder.Field(typeof(DV.Customization.Paint.TrainCarPaint), "sets").GetValue(paint))
					set.renderers = set.renderers.Where(r => !(r.renderer != null && r.renderer.name.StartsWith(start))).ToArray();
		}

		/// <summary>Schranktüren unter den Pulten zum Öffnen, Mechanik der Führerstandstür.</summary>
		private void Cabinets(GameObject source, Transform desk1, Transform desk2, List<InteractablePortFeeder> movable)
		{
			foreach (var (desk, name, port, size) in new[] { (desk1, "Cabinet_Pipes", CabinetPipes, new Vector2(0.41f, 0.555f)),
				(desk1, "Cabinet_Small", CabinetSmall, new Vector2(0.42f, 0.25f)), (desk2, "Cabinet_2", Cabinet2, new Vector2(0.225f, 0.555f)) })
			{
				var door = Object.Instantiate(source, desk, false).transform;
				door.name = "C_" + name;
				foreach (var child in door.Cast<Transform>().ToArray())
					Object.DestroyImmediate(child.gameObject);
				foreach (var c in door.GetComponents<MonoBehaviour>().Where(c => c is not DV.CabControls.Spec.Lever).ToArray())
					Object.DestroyImmediate(c);
				Settle(door, name);
				Part(door, "De2_922_Model", name, deskMaterial!);
				var grip = new GameObject("collider") { layer = door.gameObject.layer };
				grip.transform.SetParent(door, false);
				var box = grip.AddComponent<BoxCollider>();
				box.center = new Vector3(size.x / 2f, 0.08f + size.y / 2f, 0f);
				box.size = new Vector3(size.x, size.y, 0.022f);
				var lever = door.GetComponent<Lever>();
				lever.colliderGameObjects = new[] { grip };
				lever.interactionPoint = grip.transform;
				lever.rigidbodyMass = 5f;
				lever.jointAxis = Vector3.up;
				lever.jointLimitMin = 0f;
				lever.jointLimitMax = CabinetAngle;
				movable.Add(Feeder(door.gameObject, port));
			}
		}

		private static InteractablePortFeeder Feeder(GameObject control, string port)
		{
			var feeder = control.AddComponent<InteractablePortFeeder>();
			feeder.portId = port + In;
			return feeder;
		}

		// ---- Schiebefenster und Rollos ----

		private void Slides(Transform cab, Transform desk1, Transform desk2, List<InteractablePortFeeder> movable)
		{
			var sound = Need(cab, "DashCluster/Throttle/C_Throttle").GetComponent<Lever>();
			// Fenster: Rahmen und Glas hängen an der Lok (siehe Windows), hier ist nur der unsichtbare Griff
			foreach (var (name, port, x) in new[] { ("WindowRight", WindowRight, 1.335f), ("WindowLeft", WindowLeft, -1.335f) })
			{
				var control = Slide(cab, name, Centre + new Vector3(x, 1.485f, -0.0675f), Quaternion.Euler(-90f, 0f, 0f), WindowWay, port);
				Grip(control, new Vector3(0f, 0f, 0f), new Vector3(0.10f, 0.06f, 0.34f));
			}
			foreach (var (desk, port) in new[] { (desk1, Blind1), (desk2, Blind2) })
			{
				var p = assets.CabPlaces["Blind"];
				// nur der Griff; Stange und Tuch hängen an der Lok (siehe Blinds), sonst flackern sie beim Laden des Führerstands
				var control = Slide(desk, CabDesk.Blind, new Vector3(p[0], p[1], p[2]), Quaternion.identity, BlindWay, port);
				Grip(control, new Vector3(0f, -0.004f, 0f), new Vector3(1.78f, 0.030f, 0.030f));

				// Kugel an der Kette: ein Klick rollt ganz ein
				var ball = Object.Instantiate(Need(desk1, CabKey.Forward + "/C_Key").gameObject, control, false);
				ball.name = "C_Ball";
				ball.transform.localPosition = new Vector3(0f, -0.051f, 0f);
				ball.transform.localRotation = Quaternion.identity;
				Object.DestroyImmediate(ball.GetComponent<CabKey>());
				Object.DestroyImmediate(Need(ball.transform, "De2_922_Model").gameObject);
				var button = ball.GetComponent<Button>();
				button.isToggle = button.isTogglingBack = false;
				button.pushLocalOffset = Vector3.zero;
				var box = button.colliderGameObjects[0].GetComponent<BoxCollider>();
				box.transform.localPosition = Vector3.zero;
				box.size = Vector3.one * 0.040f;
				box.isTrigger = true;
				ball.AddComponent<BlindBall>();
			}

			// Laufgeräusch und Anschlag der Schiebefenster spielt CabExtras an der Scheibe ab
			CabExtras.SlideSound = sound.drag;
			CabExtras.SlideStop = sound.limitHit;

			// Bewegung entlang der eigenen -y-Achse, 0 bis way
			Transform Slide(Transform parent, string name, Vector3 position, Quaternion rotation, float way, string port)
			{
				var rail = new GameObject(name) { layer = cab.gameObject.layer }.transform;
				rail.SetParent(parent, false);
				rail.localPosition = position;
				rail.localRotation = rotation;
				var middle = new GameObject("middle").transform;
				middle.SetParent(rail, false);
				middle.localPosition = new Vector3(0f, -way / 2f, 0f);
				var control = new GameObject("C_" + name) { layer = cab.gameObject.layer };
				control.SetActive(false);
				control.transform.SetParent(rail, false);
				var spec = control.AddComponent<Puller>();
				spec.rigidbodyMass = 2f;
				spec.rigidbodyDrag = 60f;				// bleibt beim Anfahren und Bremsen stehen
				spec.useCustomConnectionAnchor = true;
				spec.connectionAnchor = middle;
				spec.linearLimit = way / 2f;
				spec.scrollWheelHoverScroll = 0.05f;
				spec.handPosesOverride = sound.handPosesOverride;
				spec.drag = port == Blind1 || port == Blind2 ? sound.drag : null;
				spec.limitHit = port == Blind1 || port == Blind2 ? sound.limitHit : null;
				control.AddComponent<SlideGrip>();
				movable.Add(Feeder(control, port));
				return control.transform;
			}

			void Grip(Transform control, Vector3 centre, Vector3 size)
			{
				var grip = new GameObject("collider") { layer = control.gameObject.layer };
				grip.transform.SetParent(control, false);
				var box = grip.AddComponent<BoxCollider>();
				box.center = centre;
				box.size = size;
				box.isTrigger = true;			// nur zum Greifen, soll nirgends anstoßen
				control.GetComponent<Puller>().colliderGameObjects = new[] { grip };
				control.gameObject.SetActive(true);
			}
		}

		/// <summary>Sonnenrollos fest an der Lok, CabExtras zieht sie mit den Griffen im Führerstand mit.</summary>
		private void Blinds(Transform root)
		{
			for (int i = 0; i < 2; i++)
				foreach (var (name, mesh) in new[] { (BlindOut, "Blind"), (ClothOut, "BlindCloth") })
				{
					var part = Part(root, name + (i + 1), mesh, name == BlindOut ? room! : blind!).transform;
					var p = assets.CabPlaces[mesh];
					var turn = i == 0 ? Quaternion.identity : Turned;
					part.localPosition = Centre + turn * new Vector3(p[0], p[1], p[2]);
					part.localRotation = turn;
				}
		}

		// ---- Fenster, Regen, Scheibenwischer ----

		private void Windows(Transform root)
		{
			var panes = Need(root, "LocoDE2_Body/windows");
			Glass("window_02", "Glass_Front");
			Glass("window_05", "Glass_Rear");
			Glass("window_04", "Glass_Right");
			Glass("window_03", "Glass_RightLow");
			Glass("window_07", "Glass_Left");
			Glass("window_08", "Glass_LeftLow");
			Glass("GaugesGlass", "Glass_Desk");
			foreach (string unused in new[] { "window_01", "window_06", "window_09" })
				Glass(unused, null);
			// zerbrochene Scheiben: eigene Scherben und gesprungene Instrumentengläser im Glas der DE2. Dieses Teil und "windows" schaltet das Spiel selbst um
			var broken = Need(root, "LocoDE2_Body/brokenWindows");
			broken.SetPositionAndRotation(root.position, root.rotation);
			broken.GetComponent<MeshFilter>().sharedMesh = Mesh("Shards");
			var darkShards = new Material(shards) { name = "De2_922_ShardsDark", color = shards!.color * new Color(0.5f, 0.5f, 0.5f, 1f) };
			Part(broken, "De2_922_Shards", "ShardsDark", darkShards);
			var whole = new List<GameObject>();				// was außerhalb davon liegt, siehe Shatter
			var pieces = new List<GameObject>();

			var optional = Need(root, "StuffThatCanBeDisabledWhenNotClose");
			var front = Place("WindowFR", new Vector3(0.335f, 3.0625f, 0.486f), Quaternion.identity);
			Pane(front, 1.99f, 0.675f, 0.105f);
			front.wipers = new[] { Need(optional, "Wipers/WiperDriverFR/wiper_FR").GetComponent<Wiper>(), Need(optional, "Wipers/WiperDriverFL/wiper_FL").GetComponent<Wiper>() };
			var back = Place("WindowRC", new Vector3(-0.335f, 3.0625f, -1.421f), Turned);
			Pane(back, 1.99f, 0.675f, 0.105f);
			var right = Place("WindowSR", new Vector3(1.355f, 3.0465f, -0.535f), Need(optional, "WindowSR").localRotation);
			Pane(right, 1.445f, 0.77f, 0f);
			right.visuals = right.visuals.Where(v => v.name == "window_04").ToArray();
			var left = Place("WindowSL", new Vector3(-1.355f, 3.0465f, -0.535f), Need(optional, "WindowSL").localRotation);
			Pane(left, 1.445f, 0.77f, 0f);
			left.visuals = left.visuals.Where(v => v.name == "window_07").ToArray();
			// Schiebeteil: Rahmen, Glas, Kollision. Wie an der DH4 mit eigener Regenscheibe, die mitfährt (CabExtras): Unter der festen verschmieren die Tropfen, sobald das Fenster offen ist. Dazu dunkle Tönung für alle Seitenscheiben, auch die dreieckigen
			var tint = new Material(Need(panes, "GaugesGlass").GetComponent<Renderer>().sharedMaterial) { name = "De2_922_Tint", color = new Color(0.012f, 0.016f, 0.018f, 0.42f) };
			foreach (var (name, window, low) in new[] { ("Right", right, "window_03"), ("Left", left, "window_08") })
			{
				var slide = new GameObject(CabExtras.Slide + name).transform;
				slide.SetParent(root, false);
				Part(slide, "Frame", "Slide_" + name, room!);
				var pane = Object.Instantiate(Need(panes, low == "window_03" ? "window_04" : "window_07").gameObject, slide, false);
				pane.name = "De2_922_Wet";
				pane.transform.localPosition = Vector3.zero;
				pane.transform.localRotation = Quaternion.identity;
				pane.transform.localScale = Vector3.one;
				// Regenscheiben zeichnen das Bild dahinter neu. Im Führerstand müssen sie nach dessen Aufnahme an der Reihe sein, sonst malen sie das
				// eigene Bild vom letzten Mal weiter und alles verschmiert. Die festen Scheiben ordnet das Spiel, diese hängt nicht bei ihnen.
				var group_ = pane.AddComponent<UnityEngine.Rendering.SortingGroup>();
				var order = root.GetComponent<DV.CabinRenderOrdering>();
				order.ordering.Add(new DV.CabinRenderOrdering.OrderingRenderer(group_, order.ordering[0].initialOrder, order.ordering[0].whenInside));
				pane.GetComponent<MeshFilter>().sharedMesh = Mesh("SlideGlass_" + name);
				var moving = Object.Instantiate(window.gameObject, optional, false).GetComponent<Window>();
				moving.name = CabExtras.Slide + name + "Rain";
				moving.transform.localPosition = new Vector3(name == "Right" ? 1.3464f : -1.3464f, 3.0481f, -0.8803f);
				Pane(moving, 0.70f, 0.72f, 0f);
				moving.visuals = new[] { pane.GetComponent<MeshRenderer>() };
				moving.simulate = true;
				moving.duplicates = new Window[0];
				moving.wipers = new Wiper[0];
				moving.mirrorX = moving.mirrorY = false;
				whole.Add(pane);
				pieces.Add(Part(slide, "De2_922_Shards", "Shards_" + name, darkShards).gameObject);
				Tint(slide, "SlideGlass_" + name);
				Tint(root, "Glass_" + name);
				// Dreiecksfenster: eigene kleine Regenscheibe, davor dieselbe Tönung
				var wet = Object.Instantiate(window.gameObject, optional, false).GetComponent<Window>();
				wet.name = window.name + "Low";
				bool right_ = name == "Right";
				wet.transform.localPosition = new Vector3(right_ ? 1.451f : -1.451f, 2.1075f, right_ ? -1.0105f : 0.0755f);
				wet.transform.localRotation = Quaternion.Euler(0f, right_ ? 90f : -90f, 0f);
				Pane(wet, 0.64f, 0.665f, 0f);
				wet.visuals = new[] { Need(panes, low).GetComponent<MeshRenderer>() };
				// eigene Rechnung: Links zeigt die DE2 nur ein Spiegelbild der rechten Seite, eine Kopie davon bekäme nie ein Bild
				wet.simulate = true;
				wet.duplicates = new Window[0];
				wet.mirrorX = wet.mirrorY = false;
				Tint(root, "Glass_" + name + "Low");
				foreach (string group in new[] { "[walkable]", "[items]" })
				{
					var solid = Need(root, "[colliders]/" + group + "/Windows");
					var hit = new GameObject("De2_922_" + name) { layer = solid.gameObject.layer };
					hit.transform.SetParent(solid, false);
					hit.AddComponent<MeshCollider>().sharedMesh = Mesh("SlideGlass_" + name);
					hit.AddComponent<SlideHit>().Port = (name == "Right" ? WindowRight : WindowLeft) + In;
				}
			}
			foreach (string unused in new[] { "WindowFL", "WindowRL", "WindowFR small" })
				Need(optional, unused).gameObject.SetActive(false);

			foreach (string group in new[] { "[walkable]", "[items]" })
				LocoBuilder.Fit(root, Need(root, "[colliders]/" + group + "/Windows").GetComponent<MeshCollider>(), assets.Colliders["CabWindows"]);
			Shatter.Add(root.gameObject, whole, pieces);

			void Tint(Transform parent, string mesh)
			{
				var r = Part(parent, "De2_922_Tint", mesh, tint);
				r.gameObject.layer = Need(panes, "window_04").gameObject.layer;
				r.sortingOrder = 11;				// nach der Regenscheibe zeichnen
				r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				whole.Add(r.gameObject);
			}

			void Glass(string name, string? mesh)
			{
				var pane = Need(panes, name);
				pane.SetPositionAndRotation(root.position, root.rotation);
				pane.GetComponent<MeshFilter>().sharedMesh = mesh == null ? null : Mesh(mesh);
				if (mesh == null)
					pane.GetComponent<Renderer>().enabled = false;
			}

			Window Place(string name, Vector3 position, Quaternion rotation)
			{
				var window = Need(optional, name);
				window.localPosition = position;
				window.localRotation = rotation;
				return window.GetComponent<Window>();
			}
		}

		/// <summary>Größe und Ecken der Scheibe (die Ecken halten die Regentropfen auf); eine obere Ecke darf eingerückt sein.</summary>
		private static void Pane(Window window, float width, float height, float cut)
		{
			window.sizeInMeters = new Vector2(width, height);
			float x = width / 2f, y = height / 2f;
			var corners = new[] { new Vector3(-x, y), new Vector3(x - cut, y), new Vector3(x, -y), new Vector3(-x, -y), new Vector3(-x, 0f) };
			for (int i = 0; i < window.windowEdges.Length; i++)
				window.windowEdges[i].localPosition = corners[Mathf.Min(i, corners.Length - 1)];
		}

		/// <summary>Vorn und hinten je zwei Wischer, passend zu den Motoren im Führerstand. Hinten sind es Kopien der vorderen.</summary>
		private static void Wipers(Transform root)
		{
			var group = Need(root, "StuffThatCanBeDisabledWhenNotClose/Wipers");
			Transform right = Need(group, "WiperDriverFR"), left = Need(group, "WiperDriverFL"), old = Need(group, "WiperDriverRC");
			// Drehpunkte links oben (vom Fahrer aus) an ihrer Scheibenhälfte. Ruhelage waagerecht nach rechts, gewischt wird bis senkrecht
			// Das Blatt liegt 23 mm hinter dem Drehpunkt, muss also vor der Wand (0,51) bleiben. Gespiegelt liegt es in Ruhe unter dem Arm
			// Der linke wischt bis an den Fensterrahmen (Blatt senkrecht 8 cm links vom Drehpunkt)
			Vector3 first = new(0.47f, 3.475f, 0.5365f), second = new(-0.565f, 3.475f, 0.5365f);
			foreach (var (driver, position) in new[] { (right, first), (left, second) })
			{
				Set(driver, position, Quaternion.Euler(0f, 0f, 101f));
				var arm = driver.GetComponentInChildren<Wiper>(true).transform;
				arm.localScale = Vector3.Scale(arm.localScale, new Vector3(-1f, 1f, 1f));
				driver.GetComponent<RotaryWiperDriver>().maxAngle = -90f;
			}
			var middle = new Vector3(0f, 0f, 2f * Centre.z);
			Transform right2 = Clone(right, "WiperDriverRR", first), left2 = Clone(left, "WiperDriverRL", second);
			left2.GetComponent<WiperDriver>().master = right2.GetComponent<WiperDriver>();

			var controller = group.GetComponent<WiperController>();
			controller.speeds = new[] { 0f, 1f, 1f, CabExtras.FastWipers, 0f };			// 0, 1 (Intervall), 2, 3, A (stellt CabExtras nach dem Regen ein)
			controller.timeBetweenWipes = new[] { 4f, 4f, 0f, 0f, 4f };
			controller.wiperDrivers = new[] { right.GetComponent<WiperDriver>() };
			// hinten eine eigene Steuerung, geschaltet am Pult 2 (siehe CabExtras)
			var behind = new GameObject(WipersRear);
			behind.transform.SetParent(group, false);
			var second2 = behind.AddComponent<WiperController>();
			second2.speeds = (float[])controller.speeds.Clone();
			second2.timeBetweenWipes = (float[])controller.timeBetweenWipes.Clone();
			second2.wiperDrivers = new[] { right2.GetComponent<WiperDriver>() };
			var before = old.GetComponent<WiperDriver>();
			foreach (var sound in group.GetComponentsInChildren<WiperAudio>(true))
				if (sound.driver == before)
				{
					sound.driver = right2.GetComponent<WiperDriver>();
					sound.wiperController = second2;
				}
			// Klang für jede der fünf Stufen
			foreach (var sound in group.GetComponentsInChildren<WiperAudio>(true))
				if (sound.pitchMultiplierValues.Length < controller.speeds.Length)
					sound.pitchMultiplierValues = sound.pitchMultiplierValues.Concat(Enumerable.Repeat(1f, controller.speeds.Length - sound.pitchMultiplierValues.Length)).ToArray();
			old.gameObject.SetActive(false);
			Need(root, "StuffThatCanBeDisabledWhenNotClose/WindowRC").GetComponent<Window>().wipers =
				new[] { right2.GetComponentInChildren<Wiper>(true), left2.GetComponentInChildren<Wiper>(true) };
			// Nur am rechten Blatt räumt der Shader neben dem Wischfeld (nachgerechnet)
			foreach (var (pane, driver) in new[] { ("WindowFR", right), ("WindowRC", right2) })
				HalfWiper.Add(Need(root, "StuffThatCanBeDisabledWhenNotClose/" + pane).GetComponent<Window>(), driver.GetComponentInChildren<Wiper>(true), driver);

			void Set(Transform driver, Vector3 position, Quaternion rotation)
			{
				driver.localPosition = position;
				driver.localRotation = rotation;
				driver.localScale = Vector3.one * 0.78f;		// Blatt so lang wie die Scheibe hoch
			}

			Transform Clone(Transform source, string name, Vector3 position)
			{
				var copy = Object.Instantiate(source.gameObject, group, false).transform;
				copy.name = name;
				copy.localPosition = Turned * position + middle;
				copy.localRotation = Turned * source.localRotation;
				return copy;
			}
		}

		// ---- Umgebung ----

		private void Surroundings(Transform root, Transform cab)
		{
			// Blick durch die Fenster, solange der Führerstand nicht geladen ist
			var lod = Need(root, "[interior LOD]/InteriorLOD");
			foreach (var r in lod.GetComponentsInChildren<Renderer>(true))
				r.enabled = false;
			var parts = Room(lod, false);
			parts.Add(HandWheel(lod, cab));
			foreach (var r in parts)
				r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
			lod.GetComponent<LODGroup>().SetLODs(new[] { new LOD(0.03f, parts.ToArray()) });

			// Deckenlampe: Glas des neuen Führerstands am Schalter des Spiels
			var lamp = Need(root, "LocoDE2_Body/ceiling_light");
			lamp.SetPositionAndRotation(root.position, root.rotation);
			lamp.GetComponent<MeshFilter>().sharedMesh = Mesh("S_Lamp1");
			var lampGlass = lamp.GetComponent<Renderer>();
			lampGlass.sharedMaterial = LampDark;
			var lampGlass2 = Part(lamp, "De2_922_Lamp2", "S_Lamp2", LampDark);		// eigenes Glas, siehe CabFlicker
			lampGlass2.shadowCastingMode = lampGlass.shadowCastingMode;
			var lights = Need(root, "[cab lights]");
			lights.localPosition = new Vector3(0f, 3.42f, Centre.z);
			var control = lights.GetComponent<CabLightsController>();
			// Licht unter jeder der beiden Leuchten statt in der Mitte: Dort hing es vor dem Lüftungsgitter und warf dessen Schatten an die Decke
			control.lights = control.lights.SelectMany(l =>
			{
				var second = Object.Instantiate(l, l.transform.parent, false);
				second.name = l.name + "2";
				foreach (var (lamp, side) in new[] { (l, 1f), (second, -1f) })
				{
					var light = lamp.GetComponent<Light>();
					bool spot = light.type == LightType.Spot;
					light.intensity *= spot ? 0.8f : 0.4f;			// mehr vom Strahler, der wirft die Schatten
					// z zeigt nach unten: der Strahler dicht unter der Leuchte, das Streulicht tiefer im Raum
					lamp.transform.localPosition = new Vector3(side * 0.768f, 0f, spot ? -0.09f : 0.25f);
				}
				return new[] { l, second };
			}).ToArray();
			control.lightsLit = LampLit;
			control.lightsUnlit = LampDark;
			control.lightRenderers = new[] { lampGlass, lampGlass2 };

			// Innenraum (Klang, Kamera): endet vorn jetzt an der geraden Wand
			var inside = Need(root, "[internal area]");
			var box = inside.GetComponent<BoxCollider>();
			box.size = new Vector3(box.size.x, box.size.y, 1.95f);
			box.center = new Vector3(box.center.x, box.center.y, Centre.z - inside.localPosition.z);
			LocoBuilder.Fit(root, Need(root, "[colliders]/[camera dampening]/Interior").GetComponent<MeshCollider>(), assets.Colliders["CabBody"]);

			// Bohrsperren an Teilen, die es hier nicht mehr gibt
			foreach (string name in new[] { "GaugesGlass", "Electrical Box", "Brake Piping (1)", "Brake Piping (2)" })
				Need(root, "[colliders]/[items]/[drilling disablers]/" + name).gameObject.SetActive(false);
			// dafür an den beiden Bildschirmen: Kasten über Glas und Rahmen, 5 mm vor der Fläche
			var barred = Need(root, "[colliders]/[items]/[drilling disablers]");
			foreach (string name in new[] { CabScreens.Main, CabScreens.Service })
			{
				var p = assets.CabPlaces[name];
				var bar = new GameObject("De2_922_" + name) { layer = Need(barred, "GaugesGlass").gameObject.layer };
				bar.transform.SetParent(barred, false);
				bar.transform.SetPositionAndRotation(root.TransformPoint(Centre + new Vector3(p[0], p[1], p[2])), root.rotation * Quaternion.Euler(p[3], 0f, 0f));
				var area = bar.AddComponent<BoxCollider>();
				area.center = new Vector3(0f, -0.015f, 0f);
				area.size = new Vector3(p[4] + 0.05f, 0.040f, p[5] + 0.05f);
				bar.AddComponent<DV.Customization.Gadgets.DrillingDisabler>();
			}
		}

		/// <summary>Handrad der Handbremse für die Zeit ohne geladenen Führerstand. Es steht wie das echte, siehe CabExtras.</summary>
		private static Renderer HandWheel(Transform lod, Transform cab)
		{
			var group = Need(cab, "Handbrake");
			var lever = Need(group, "C handbrake");
			var model = Need(lever, "handbrake model/HandWheel_02");
			var wheel = new GameObject(HandWheelOut) { layer = lod.gameObject.layer }.transform;
			wheel.SetParent(lod, false);
			wheel.localPosition = group.localPosition;
			wheel.localRotation = group.localRotation * lever.localRotation;
			var copy = new GameObject("Model") { layer = lod.gameObject.layer }.transform;
			copy.SetParent(wheel, false);
			copy.localPosition = lever.InverseTransformPoint(model.position);
			copy.localRotation = Quaternion.Inverse(lever.rotation) * model.rotation;
			copy.localScale = model.localScale;
			copy.gameObject.AddComponent<MeshFilter>().sharedMesh = model.GetComponent<MeshFilter>().sharedMesh;
			var renderer = copy.gameObject.AddComponent<MeshRenderer>();
			renderer.sharedMaterials = model.GetComponent<Renderer>().sharedMaterials;
			return renderer;
		}

		// ---- Helfer ----

		private Mesh Mesh(string name) => assets.Cab.TryGetValue(name, out var mesh) ? mesh : throw new InvalidDataException("Netz fehlt: " + name);

		private MeshRenderer Part(Transform parent, string name, string mesh, Material material)
		{
			var go = new GameObject(name) { layer = parent.gameObject.layer };
			go.transform.SetParent(parent, false);
			go.AddComponent<MeshFilter>().sharedMesh = Mesh(mesh);
			var renderer = go.AddComponent<MeshRenderer>();
			renderer.sharedMaterial = material;
			return renderer;
		}

		private static Transform Need(Transform parent, string path) =>
			parent.Find(path) ?? throw new InvalidDataException("Nicht gefunden: " + parent.name + "/" + path);
	}
}
