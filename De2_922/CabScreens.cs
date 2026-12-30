//FILE:		CabScreens.cs

using System;
using System.Collections.Generic;
using System.Linq;
using DV.Damage;
using DV.Simulation.Cars;
using DV.TimeKeeping;
using DV.Utils;
using LocoSim.Implementations;
using UnityEngine;
using UnityEngine.UI;

namespace De2_922
{
	/// <summary>
	/// Bildschirme auf Pult 1 der WE2-922. Hauptdisplay: Messbalken, Draufsicht der Lok (Scheinwerfer, Stromabnehmer), Uhrzeit des Spiels
	/// und Verlauf der Schaltvorgänge (CabLog). Service- und Diagnosedisplay: alle anstehenden Störungen (CabFaults) in der Spielsprache mit Fehlercode und Zähler,
	/// mit den Tasten daneben auszuwählen; E zeigt Ursache und Abhilfe.
	/// Beim Einschalten der Elektronik starten beide mit einem Startbild, nach 3 s kommt der Startton; nach dem Ausschalten melden sie sich 10 s lang ab.
	/// Bei zerbrochenen Scheiben der Lok sind auch sie gesprungen.
	/// Gezeichnet mit der Oberfläche von Unity (Canvas), damit Schrift aller Sprachen scharf ist.
	/// </summary>
	internal sealed class CabScreens : MonoBehaviour
	{
		public const string Main = "ScreenMain", Service = "ScreenDiag";
		public static readonly Vector2 MainSize = new(680f, 508f), ServiceSize = new(460f, 300f);		// Bildfläche in Pixeln
		public static Texture2D? Loco, Bow;
		/// <summary>Je Bildschirm: Startbild, gesprungenes Glas (ohne Strom), defekte Anzeige (mit Strom).</summary>
		public static Texture2D[] Boot = null!, Glass = null!, Panel = null!;

		private const float Beat = 0.25f;
		private const float RoofFront = 149f, RoofRear = 226f;		// Dachkanten in der Draufsicht
		private const int LogLines = 6, FaultLines = 9;
		private const float BootMain = 6f, BootService = 9f, DownTime = 10f;		// Sekunden, Hochfahren bei heiler Elektronik (CabExtras.BootSlow)
		private const int Warnings = 3;						// Warntöne beim Ausschalten
		private const float JingleTime = 3f;				// Startton, Sekunden nach dem Einschalten (Vorgabe)
		/// <summary>Startton, siehe NewCab.</summary>
		public static AudioClip? Jingle;

		private enum View { None, Run, Boot, Down, Off }

		/// <summary>Bilder über dem laufenden Betrieb eines Bildschirms.</summary>
		private sealed class Cover
		{
			public GameObject Start = null!, End = null!, Dark = null!;
			public RawImage Crack = null!;
			public readonly List<Image> Cells = new();
			public Text Action = null!, Bye = null!, Name = null!;
			public View View;
			public int Shown = -1;
		}

		private static readonly Color back = new(0.010f, 0.022f, 0.040f), header = new(0.03f, 0.13f, 0.27f), track = new(0.05f, 0.075f, 0.10f), soft = new(0.62f, 0.68f, 0.72f),
			bright = new(0.85f, 0.91f, 0.95f), green = new(0.16f, 0.72f, 0.33f), blue = new(0.42f, 0.66f, 0.80f), yellow = new(0.95f, 0.74f, 0.12f),
			red = new(0.95f, 0.22f, 0.16f), dim = new(0.20f, 0.25f, 0.29f), white = new(1f, 0.97f, 0.86f);

		private static Font? font;

		private TrainCar? car;
		private SimulationFlow? flow;
		private Port? level, pantograph, breaker, rpm;
		private Pantograph? line;
		private Fuse? electronics;
		private Indicator volts = null!, amps = null!;

		private GameObject main = null!, service = null!;
		private Text title = null!, clock = null!, number = null!, serviceTitle = null!, serviceCount = null!;
		private readonly Text[] names = new Text[4], values = new Text[4], log = new Text[LogLines], lines = new Text[FaultLines], codes = new Text[FaultLines], counts = new Text[FaultLines];
		private Text cursor = null!, detailTitle = null!, detailCode = null!, detailText = null!;
		private Image detailDot = null!;
		private GameObject detail = null!;
		private readonly List<CabFaults.Fault> active = new();
		private CabFaults.Fault? selected, open;
		private readonly Dictionary<int, string> texts = new();		// Meldungen in der Spielsprache, nach Nummer
		private readonly Image[] bars = new Image[4], dots = new Image[FaultLines];
		private readonly Image[] lampsFront = new Image[3], lampsRear = new Image[3];		// links, Dach, rechts
		private RawImage bow = null!;
		private string none = "", remote = "";
		private CabRadio.Mode mode;
		private int shownLimit;
		private CabExtras? extras;
		private float next;
		private int shownLog = -1, shownFaults = -1, minute = -1;
		private readonly int[] shownValue = { int.MinValue, int.MinValue, int.MinValue, int.MinValue };
		private bool dirty = true;
		private readonly Cover[] covers = { new(), new() };
		private Text percent = null!;
		private readonly Text[] steps = new Text[5], results = new Text[5];
		private static readonly string[] stepKeys = { "boot.kernel", "boot.memory", "boot.bus", "boot.database", "boot.comm" };
		private WindowsBreakingController? windows;
		private AudioSource? speaker;
		private LampControl? warner;
		private int warned = Warnings;

		// ---- Aufbau ----

		private void Awake()
		{
			var desk = transform.Find(NewCab.Desk1);
			main = desk.Find(Main).gameObject;
			service = desk.Find(Service).gameObject;
			volts = Gauge("Tachometer/I_Tachometer");
			amps = Gauge("Ammeter/I_Ammeter");
			if (font == null)
				font = Font.CreateDynamicFontFromOSFont(new[] { "Arial", "Segoe UI", "Microsoft YaHei", "Microsoft JhengHei", "Yu Gothic", "Malgun Gothic", "Nirmala UI" }, 28);
			var area = Surface(main, MainSize);
			BuildMain(area);
			BuildCover(covers[0], area, MainSize, 0);
			area = Surface(service, ServiceSize);
			BuildService(area);
			BuildCover(covers[1], area, ServiceSize, 1);
			warner = GetComponentsInChildren<LampControl>(true).FirstOrDefault(l => l.warningAudio != null);

			Indicator Gauge(string path) => transform.Find("GaugeCluster/" + path).GetComponent<Indicator>();
		}

		private void OnEnable()
		{
			Loc.LanguageChanged += Translate;
			Translate();
		}

		private void OnDisable() => Loc.LanguageChanged -= Translate;

		/// <summary>Alle festen Texte, nur beim Einsteigen und beim Sprachwechsel.</summary>
		private void Translate()
		{
			title.text = Loc.T("screen.overview").ToUpper();
			serviceTitle.text = Loc.T("screen.service").ToUpper();
			names[0].text = Loc.T("cab.volts");
			names[1].text = Loc.T("screen.effort");
			names[2].text = Loc.T("screen.converter");
			names[3].text = Loc.T("cab.battery");
			none = Loc.T("diag.none");
			covers[0].Action.text = Loc.T("boot.init");
			covers[1].Action.text = Loc.T("boot.connect");
			for (int i = 0; i < steps.Length; i++)
				steps[i].text = Loc.T(stepKeys[i]);
			foreach (var c in covers)
				c.Bye.text = Loc.T("boot.shutdown");
			texts.Clear();
			if (open != null)
				Detail(open);
			mode = CabRadio.Mode.Off;
			dirty = true;
			shownLog = -1;
		}

		private static RectTransform Surface(GameObject go, Vector2 size)
		{
			Vector3 position = go.transform.localPosition, scale = go.transform.localScale;
			var rotation = go.transform.localRotation;
			var canvas = go.AddComponent<Canvas>();
			canvas.renderMode = RenderMode.WorldSpace;
			canvas.overrideSorting = true;
			canvas.sortingOrder = 12;				// nach den Glasscheiben der Instrumente
			go.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;
			var area = (RectTransform)go.transform;
			area.sizeDelta = size;
			area.pivot = new Vector2(0.5f, 0.5f);
			area.localPosition = position;
			area.localRotation = rotation;
			area.localScale = scale;
			Box(area, 0f, 0f, size.x, size.y, back);
			return area;
		}

		private void BuildMain(RectTransform p)
		{
			Box(p, 0f, 0f, 680f, 40f, header);
			title = Label(p, 14f, 0f, 230f, 40f, 24, TextAnchor.MiddleLeft, bright, true);
			clock = Label(p, 240f, 0f, 200f, 40f, 29, TextAnchor.MiddleCenter, Color.white, true);
			number = Label(p, 450f, 0f, 216f, 40f, 24, TextAnchor.MiddleRight, bright, true);
			var colors = new[] { green, blue, green, yellow };
			for (int i = 0; i < 4; i++)
			{
				float y = 62f + i * 64f;
				names[i] = Label(p, 18f, y, 142f, 34f, 22, TextAnchor.MiddleLeft, soft, false);
				Box(p, 166f, y + 2f, 214f, 30f, track);
				bars[i] = Box(p, 166f, y + 2f, 0f, 30f, colors[i]);
				values[i] = Label(p, 386f, y, 88f, 34f, 21, TextAnchor.MiddleRight, bright, false);
			}

			// Draufsicht, vorn ist oben
			Picture(p, 500f, 50f, 160f, 282f, Loco, new Color(0.60f, 0.68f, 0.73f));
			bow = Picture(p, 540f, 136f, 80f, 110f, Bow, dim);
			for (int i = 0; i < 3; i++)
			{
				// die mittlere sitzt an der Dachkante des Führerhauses
				float x = i == 0 ? 519f : i == 1 ? 572f : 625f;
				lampsFront[i] = Box(p, x, i == 1 ? RoofFront : 69f, 16f, 9f, dim);
				lampsRear[i] = Box(p, x, i == 1 ? RoofRear : 305f, 16f, 9f, dim);
			}

			Box(p, 16f, 340f, 648f, 2f, new Color(0.15f, 0.24f, 0.30f));
			for (int i = 0; i < LogLines; i++)
				log[i] = Label(p, 18f, 347f + i * 26f, 644f, 26f, 20, TextAnchor.MiddleLeft, soft, false);
		}

		private void BuildService(RectTransform p)
		{
			Box(p, 0f, 0f, 460f, 34f, header);
			serviceTitle = Label(p, 12f, 0f, 380f, 34f, 20, TextAnchor.MiddleLeft, bright, true);
			serviceCount = Label(p, 390f, 0f, 58f, 34f, 20, TextAnchor.MiddleRight, bright, true);
			for (int i = 0; i < FaultLines; i++)
			{
				float y = 40f + i * 28.5f;
				dots[i] = Box(p, 33f, y + 7f, 13f, 13f, red);
				lines[i] = Label(p, 56f, y, 262f, 28f, 19, TextAnchor.MiddleLeft, bright, false);
				codes[i] = Label(p, 324f, y, 68f, 28f, 18, TextAnchor.MiddleLeft, bright, false);
				counts[i] = Label(p, 398f, y, 52f, 28f, 18, TextAnchor.MiddleRight, bright, false);
			}
			cursor = Label(p, 8f, 40f, 24f, 28f, 22, TextAnchor.MiddleCenter, Color.white, true);
			cursor.text = "\u25BA";

			// Störtext zur gewählten Meldung, liegt über der Liste
			var page = new GameObject("Detail") { layer = p.gameObject.layer }.AddComponent<RectTransform>();
			page.SetParent(p, false);
			page.anchorMin = page.anchorMax = page.pivot = new Vector2(0f, 1f);
			page.anchoredPosition = Vector2.zero;
			page.sizeDelta = ServiceSize;
			Box(page, 0f, 0f, ServiceSize.x, ServiceSize.y, back);
			Box(page, 0f, 0f, ServiceSize.x, 34f, header);
			detailDot = Box(page, 12f, 10f, 14f, 14f, red);
			detailTitle = Label(page, 36f, 0f, 338f, 34f, 20, TextAnchor.MiddleLeft, bright, true);
			detailCode = Label(page, 380f, 0f, 68f, 34f, 20, TextAnchor.MiddleRight, bright, true);
			detailText = Label(page, 14f, 42f, 432f, 250f, 19, TextAnchor.UpperLeft, bright, false);
			detailText.supportRichText = true;
			detail = page.gameObject;
			detail.SetActive(false);
		}

		private static readonly Color boot = new(0.002f, 0.095f, 0.281f), cell = new(0.50f, 0.80f, 1f), blank = new(0.18f, 0.25f, 0.41f), ok = new(0.45f, 0.93f, 0.30f), wait = new(1f, 0.70f, 0.05f);

		private void BuildCover(Cover c, RectTransform p, Vector2 size, int which)
		{
			var start = Layer("Start");
			Box(start, 0f, 0f, size.x, size.y, boot);
			if (which == 0)
			{
				Picture(start, 0f, 0f, 680f, 508f, Boot[0], Color.white);
				c.Name = Label(start, 24f, 52f, 330f, 60f, 56, TextAnchor.MiddleLeft, Color.white, true);
				Label(start, 480f, 0f, 187f, 40f, 19, TextAnchor.MiddleRight, Color.white, true).text = "WE2-922 / ZSG";
				c.Action = Label(start, 200f, 470f, 216f, 30f, 17, TextAnchor.MiddleRight, Color.white, false);
				Bar(424f, 478f, 196f, 15f, 17);
				percent = Label(start, 626f, 470f, 46f, 30f, 18, TextAnchor.MiddleCenter, Color.white, true);
			}
			else
			{
				Picture(start, 0f, 0f, 460f, 170f, Boot[1], Color.white);
				c.Name = Label(start, 17f, 76f, 236f, 44f, 37, TextAnchor.MiddleLeft, Color.white, true);
				Label(start, 320f, 0f, 131f, 27f, 13, TextAnchor.MiddleRight, Color.white, true).text = "WE2-922 / DMI";
				for (int i = 0; i < steps.Length; i++)
				{
					float y = 160f + i * 16.5f;
					steps[i] = Label(start, 17f, y, 190f, 16f, 13, TextAnchor.MiddleLeft, Color.white, false);
					results[i] = Label(start, 214f, y, 80f, 16f, 13, TextAnchor.MiddleLeft, ok, true);
				}
				c.Action = Label(start, 17f, 245f, 426f, 17f, 13, TextAnchor.MiddleLeft, Color.white, false);
				Bar(17f, 264f, 360f, 14f, 22);
				Label(start, 17f, 281f, 200f, 16f, 13, TextAnchor.MiddleLeft, Color.white, true).text = "Embedded Linux";
			}
			c.Start = start.gameObject;

			var end = Layer("End");
			Box(end, 0f, 0f, size.x, size.y, Color.black);
			Box(end, 0f, size.y * 0.438f, size.x, size.y * 0.118f, new Color(0.93f, 0f, 0f));
			c.Bye = Label(end, 10f, size.y * 0.438f, size.x - 20f, size.y * 0.118f, Mathf.RoundToInt(size.y * 0.075f), TextAnchor.MiddleCenter, Color.white, true);
			c.End = end.gameObject;

			var dark = Layer("Dark");
			Box(dark, 0f, 0f, size.x, size.y, new Color(0.004f, 0.005f, 0.006f));
			c.Dark = dark.gameObject;
			c.Crack = Picture(p, 0f, 0f, size.x, size.y, Glass[which], Color.white);
			c.Crack.enabled = false;

			RectTransform Layer(string name)
			{
				var layer = new GameObject(name) { layer = p.gameObject.layer }.AddComponent<RectTransform>();
				layer.SetParent(p, false);
				layer.anchorMin = layer.anchorMax = layer.pivot = new Vector2(0f, 1f);
				layer.anchoredPosition = Vector2.zero;
				layer.sizeDelta = size;
				layer.gameObject.SetActive(false);
				return layer;
			}

			void Bar(float x, float y, float w, float h, int count)
			{
				Box(start, x, y, w, h, Color.white);
				Box(start, x + 1f, y + 1f, w - 2f, h - 2f, boot);
				float step = (w - 4f) / count;
				for (int i = 0; i < count; i++)
					c.Cells.Add(Box(start, x + 2.5f + i * step, y + 2.5f, step - 1f, h - 5f, blank));
			}
		}

		private static T Place<T>(RectTransform parent, float x, float y, float w, float h) where T : Graphic
		{
			var go = new GameObject(typeof(T).Name) { layer = parent.gameObject.layer };
			var r = go.AddComponent<RectTransform>();
			r.SetParent(parent, false);
			r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
			r.anchoredPosition = new Vector2(x, -y);
			r.sizeDelta = new Vector2(w, h);
			var graphic = go.AddComponent<T>();
			graphic.raycastTarget = false;
			return graphic;
		}

		private static Image Box(RectTransform parent, float x, float y, float w, float h, Color color)
		{
			var box = Place<Image>(parent, x, y, w, h);
			box.color = color;
			return box;
		}

		private static RawImage Picture(RectTransform parent, float x, float y, float w, float h, Texture? texture, Color color)
		{
			var picture = Place<RawImage>(parent, x, y, w, h);
			picture.texture = texture;
			picture.color = color;
			return picture;
		}

		private static Text Label(RectTransform parent, float x, float y, float w, float h, int size, TextAnchor anchor, Color color, bool bold)
		{
			var text = Place<Text>(parent, x, y, w, h);
			text.font = font;
			text.fontSize = size;
			text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
			text.alignment = anchor;
			text.color = color;
			// lange Übersetzungen werden kleiner statt abgeschnitten
			text.resizeTextForBestFit = true;
			text.resizeTextMinSize = 9;
			text.resizeTextMaxSize = size;
			text.horizontalOverflow = HorizontalWrapMode.Wrap;
			text.verticalOverflow = VerticalWrapMode.Truncate;
			return text;
		}

		// ---- Betrieb ----

		private void Connect()
		{
			if (car == null)
			{
				car = TrainCar.Resolve(gameObject);
				if (car == null)
					return;
				extras = car.GetComponent<CabExtras>();
				windows = car.GetComponentInChildren<WindowsBreakingController>(true);
				number.text = car.ID;
				// Startbild: Baureihe mit Loknummer, ohne Prüfziffer (Vorgabe)
				foreach (var c in covers)
					c.Name.text = "We2-922 " + new string(car.ID.Where(char.IsDigit).ToArray());
			}
			var sim = car.SimController != null ? car.SimController.SimulationFlow : null;
			if (sim == flow)
				return;
			flow = sim;
			level = Find(ElectricCab.BatteryLevelPort);
			pantograph = Find(ElectricCab.PantographPort);
			breaker = Find(ElectricCab.BreakerPort);
			line = car.GetComponentInChildren<Pantograph>(true);
			rpm = Find("de.RPM_NORMALIZED");
			electronics = Fuse("fusebox.ELECTRONICS_MAIN");

			Port? Find(string id) => flow != null && flow.TryGetPort(id, out var port) ? port : null;
			Fuse? Fuse(string id) => flow != null && flow.TryGetFuse(id, out var fuse) ? fuse : null;
		}

		private void Update()
		{
			if (Time.time < next)
				return;
			next = Time.time + Beat;
			Connect();
			bool power = electronics?.State ?? false;
			Covers(power);
			if (!power)
				return;
			Clock();
			float voltage = volts.Value, effort = line != null && line.FullCurrent > 1f ? Mathf.Abs(amps.Value) / line.FullCurrent : 0f;
			Bar(0, voltage / 2000f, Mathf.RoundToInt(voltage / 10f) * 10, " V");
			Percent(1, effort);
			Percent(2, Value(rpm));
			Percent(3, Value(level));
			Lamps(lampsFront, true);
			Lamps(lampsRear, false);
			Tint(bow, Value(pantograph) < 0.5f ? dim : Value(breaker) > 0.5f ? green : yellow);
			Faults();
		}

		private void Clock()
		{
			var world = SingletonBehaviour<WorldClockController>.Instance;
			if (world == null)
				return;
			var (valid, _, _, time) = world.GetCurrentAnglesAndTimeOfDay();
			if (!valid || time.Hour * 60 + time.Minute == minute)
				return;
			minute = time.Hour * 60 + time.Minute;
			clock.text = time.ToString("HH:mm");
		}

		private void Percent(int row, float value) => Bar(row, value, Mathf.RoundToInt(Mathf.Clamp01(value) * 100f), " %");

		private void Bar(int row, float fill, int shown, string unit)
		{
			var size = new Vector2(Mathf.Round(Mathf.Clamp01(fill) * 214f), 30f);
			if (bars[row].rectTransform.sizeDelta != size)
				bars[row].rectTransform.sizeDelta = size;
			if (shownValue[row] == shown)
				return;
			shownValue[row] = shown;
			values[row].text = shown + unit;
		}

		private void Lamps(Image[] lamps, bool front)
		{
			for (int i = 0; i < lamps.Length; i++)
			{
				int shown = extras != null && !extras.Bulbs.Broken(front) ? extras.Lights.Shown(front, i - 1) : 0;
				var color = shown == 2 ? Color.white : shown == 1 ? white * 0.85f : shown < 0 ? red : dim;
				color.a = 1f;
				Tint(lamps[i], color);
			}
		}

		/// <summary>Start- und Abschaltbild, dunkler oder gesprungener Bildschirm.</summary>
		private void Covers(bool power)
		{
			float on = extras != null ? Time.time - extras.PowerOn : 1000f, off = extras != null ? Time.time - extras.PowerOff : 1000f;
			bool broken = windows != null && windows.windowsBroken;
			for (int i = 0; i < covers.Length; i++)
			{
				var c = covers[i];
				float time = (i == 0 ? BootMain : BootService) * (extras != null ? extras.BootSlow : 1f);
				var view = power ? on < time ? View.Boot : View.Run : off < DownTime ? View.Down : View.Off;
				if (view != c.View)
				{
					c.View = view;
					c.Start.SetActive(view == View.Boot);
					c.End.SetActive(view == View.Down);
					c.Dark.SetActive(view == View.Off);
					c.Shown = -1;
					if (i == 1 && view != View.Run)
					{
						open = null;
						detail.SetActive(false);
					}
				}
				bool lit = view != View.Off;
				var picture = lit ? Panel[i] : Glass[i];
				if (c.Crack.texture != picture)
					c.Crack.texture = picture;
				if (c.Crack.enabled != broken)
					c.Crack.enabled = broken;
				if (view == View.Boot)
					Progress(c, i, Mathf.Clamp01(on / (time - 0.5f)));
			}
			if (power)
				warned = Warnings;
			else if (off < 1f && warned == Warnings && !silent)
				warned = 0;
			silent = !power && off < DownTime;
			// Pause zwischen den Warntönen genau so lang wie der Ton (Vorgabe)
			float beat = warner != null && warner.warningAudio != null ? 2f * warner.warningAudio.length : 1.7f;
			if (warned < Warnings && off >= warned * beat)
			{
				warned++;
				if (warner != null)
					Play(warner.warningAudio);
			}
			if (!power || on < JingleTime)
				rung = false;
			else if (!rung)
			{
				rung = true;
				if (on < JingleTime + 1f)			// wer später einsteigt, hört ihn nicht mehr
					Play(Jingle);
			}
		}

		private bool rung = true;	// Startton schon gespielt
		private bool silent;		// Abschalten läuft schon, Töne nicht noch einmal beginnen

		private void Progress(Cover c, int which, float part)
		{
			int count = c.Cells.Count, full = Mathf.FloorToInt(part * count);
			if (which == 0)
			{
				int shown = Mathf.RoundToInt(part * 100f);
				if (shown == c.Shown)
					return;
				c.Shown = shown;
				percent.text = shown + "%";
			}
			else
			{
				if (full == c.Shown)
					return;
				c.Shown = full;
				float step = part * (steps.Length + 0.6f);
				for (int i = 0; i < steps.Length; i++)
				{
					steps[i].enabled = results[i].enabled = step >= i;
					bool done = step >= i + 1;
					results[i].text = done ? "[ OK ]" : "[ INIT ]";
					results[i].color = done ? ok : wait;
				}
				c.Action.enabled = step >= steps.Length - 1;
			}
			for (int i = 0; i < count; i++)
				Tint(c.Cells[i], i < full ? cell : blank);
		}

		private void Play(AudioClip? clip)
		{
			if (clip == null)
				return;
			if (speaker == null)
			{
				speaker = new GameObject("De2_922_Speaker").AddComponent<AudioSource>();
				speaker.transform.SetParent(main.transform, false);
				speaker.playOnAwake = false;
				speaker.spatialBlend = 1f;
				speaker.minDistance = 1f;
				speaker.maxDistance = 50f;
				speaker.dopplerLevel = 0f;
				if (warner != null)
					speaker.outputAudioMixerGroup = warner.lampAudioMixerGroup;
			}
			speaker.PlayOneShot(clip);
		}

		private static void Tint(Graphic graphic, Color color)
		{
			if (graphic.color != color)
				graphic.color = color;
		}

		private void Faults()
		{
			if (extras != null && extras.Faults.Version != shownFaults)
			{
				shownFaults = extras.Faults.Version;
				dirty = true;
			}
			if (extras != null && (extras.Radio.Now != mode || extras.Radio.Limit != shownLimit))
			{
				mode = extras.Radio.Now;
				shownLimit = extras.Radio.Limit;
				remote = mode == CabRadio.Mode.Off ? "" : Loc.T("remote.mode", Loc.T(CabLog.Modes[mode])) + (mode == CabRadio.Mode.Active ? " (" + shownLimit + " km/h)" : "");
				dirty = true;
			}
			if (dirty)
			{
				dirty = false;
				List();
			}
			if (extras != null && shownLog != extras.Log.Version)
				History();
		}

		private string Title(CabFaults.Fault f)
		{
			if (!texts.TryGetValue(f.Number, out var text))
				texts[f.Number] = text = f.Part == null ? Loc.T(f.Key) : Loc.T(f.Key, Loc.T(f.Part));
			return text;
		}

		/// <summary>Diagnosedisplay: anstehende Störungen mit Fehlercode und Zähler, die schweren zuerst. Der Pfeil zeigt die gewählte.</summary>
		private void List()
		{
			int place = selected != null ? active.IndexOf(selected) : 0;
			active.Clear();
			if (extras != null)
				active.AddRange(extras.Faults.All.Where(f => f.Active));
			if (selected == null || !active.Contains(selected))
				selected = active.Count > 0 ? active[Mathf.Clamp(place, 0, active.Count - 1)] : null;

			// Störung behoben: Ihr Störtext geht von selbst zu
			if (open != null && !open.Active)
				Show(null);

			int row = 0;
			// Betrieb der Funkfernsteuerung steht oben, zählt aber nicht als Störung
			if (mode != CabRadio.Mode.Off)
				Line(row++, remote, bright, mode == CabRadio.Mode.Active ? green : mode is CabRadio.Mode.Lost or CabRadio.Mode.Blocked ? red : blue, null);
			// mehr Meldungen als Zeilen: Die Liste läuft mit der gewählten mit
			int space = FaultLines - row, first = selected != null ? Mathf.Max(0, active.IndexOf(selected) - space + 1) : 0;
			cursor.enabled = selected != null;
			for (int i = first; i < active.Count && row < FaultLines; i++)
			{
				if (active[i] == selected)
					cursor.rectTransform.anchoredPosition = new Vector2(8f, -(40f + row * 28.5f));
				Line(row++, Title(active[i]), bright, active[i].Severe ? red : yellow, active[i]);
			}
			if (active.Count == 0)
				Line(row++, none, green, green, null);
			for (; row < FaultLines; row++)
			{
				lines[row].text = codes[row].text = counts[row].text = "";
				dots[row].enabled = false;
			}
			serviceCount.text = active.Count > 0 ? active.Count.ToString() : "";

			void Line(int at, string text, Color color, Color dot, CabFaults.Fault? fault)
			{
				lines[at].text = text;
				lines[at].color = color;
				dots[at].color = dot;
				dots[at].enabled = true;
				codes[at].text = fault?.Code ?? "";
				counts[at].text = fault != null ? fault.Count.ToString("0000") : "";
			}
		}

		/// <summary>Störtext: Meldung und Fehlercode als Überschrift, darunter Ursache und Abhilfe.</summary>
		private void Detail(CabFaults.Fault f)
		{
			detailTitle.text = Title(f);
			detailCode.text = f.Code;
			detailDot.color = f.Severe ? red : yellow;
			detailText.text = "<b>" + Loc.T("diag.cause") + "</b>\n" + Loc.T(f.Cause) + "\n\n<b>" + Loc.T("diag.help") + "</b>\n" + Loc.T(f.Help);
		}

		/// <summary>Tasten rechts am Diagnosedisplay: hoch und runter wählen eine Meldung, E zeigt den Störtext, C geht zurück.</summary>
		public void Press(string key)
		{
			if (covers[1].View != View.Run)
				return;
			switch (key)
			{
				case CabKey.Back:
					Show(null);
					break;
				case CabKey.Enter:
					if (open == null && selected != null)
						Show(selected);
					break;
				case CabKey.Up:
				case CabKey.Down:
					if (active.Count == 0 || selected == null)
						break;
					int next = active.IndexOf(selected) + (key == CabKey.Down ? 1 : -1);
					selected = active[(next + active.Count) % active.Count];
					if (open != null)
						Show(selected);
					List();
					break;
			}
		}

		private void Show(CabFaults.Fault? f)
		{
			open = f;
			detail.SetActive(f != null);
			if (f != null)
				Detail(f);
		}

		private void History()
		{
			var entries = extras!.Log.Entries;
			shownLog = extras.Log.Version;
			for (int i = 0; i < LogLines; i++)
			{
				bool used = i < entries.Count;
				if (!used)
				{
					log[i].text = "";
					continue;
				}
				var e = entries[i];
				string state = Loc.T(e.State!);
				log[i].text = e.Time + "   " + (e.Key == "remote.mode" ? Loc.T(e.Key, state) : Loc.T(e.Key) + ": " + state);
				log[i].color = i > 0 ? soft : e.On ? green : bright;
			}
		}

		private static float Value(Port? port) => port?.Value ?? 0f;
	}
}
