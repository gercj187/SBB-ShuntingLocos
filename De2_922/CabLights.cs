//FILE:		CabLights.cs

using System.Collections.Generic;
using System.Linq;
using DV.Simulation.Cars;
using DV.Simulation.Controllers;
using LocoSim.Implementations;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Licht der WE2-922: Der Lichtwahlschalter wählt nur vor, welche Lampen brennen sollen; ein- und ausgeschaltet wird mit den Tasten
	/// "Licht vorn" und "Licht hinten", Fernlicht mit einer eigenen Taste. Gestellt werden die Scheinwerfer des Spiels; nur für die Bilder mit einzelnen Lampen
	/// (Stellung 4 und 6) werden Lampen abgedeckt. Den Schalter gibt es einmal, auf Pult 1. "Vorn" heißt in Fahrtrichtung:
	/// Mit dem Richtungswechsel tauschen beide Seiten der Lok ihr Bild, auf N bleibt es, wie es war.
	/// </summary>
	internal sealed class CabLights
	{
		private const float Grace = 1f;			// so lange braucht ein Schaltbefehl höchstens bis zur Lampe
		private const int Far = 5, Off = CabKey.LightOff, White = 4, Red = 1, OneSide = 4, Warning = 6;
		private const float Buried = -500f;		// abgedeckte Lampen: Schein und Kegel tief unter dem Gleis

		// in Fahrtrichtung: vorn, hinten
		private static readonly (int Front, int Rear)[] pictures =
		{
			(Off, Off), (White, Off), (White, Red), (Off, Red), (White, White), (Off, White), (White, Red), (White, White),
		};

		private sealed class Side
		{
			public Port? Step, On;
			public bool Known, Burnt;				// zuletzt gesehener Schaltzustand
			public float Changed;
			public readonly List<(Transform Lamp, int Where)> Lamps = new();
			public Renderer White = null!, Red = null!;
			public Renderer[] WhiteParts = null!, RedParts = null!;		// links, Mitte, rechts (in x)
			public GameObject[] Glow = null!;						// roter Schein links, rechts
			public int Mask = int.MinValue;
		}

		private readonly Side front, rear;
		private Port? selector;
		private int last = -1;
		private int ahead = 1;					// 1 = Seite 1 vorn, -1 = rückwärts
		private float farTime;

		public CabLights(Transform root)
		{
			front = Find(root.Find("[headlights_de2]/FrontSide"), "F");
			rear = Find(root.Find("[headlights_de2]/RearSide"), "R");
		}

		private static Side Find(Transform side, string end)
		{
			var s = new Side();
			foreach (Transform lamp in side)
				if (lamp.name.StartsWith("Headlight") && !lamp.name.StartsWith("HeadlightTop"))
					s.Lamps.Add((lamp, lamp.name.Contains("Roof") ? 0 : lamp.Find("Glare").localPosition.x < 0f ? -1 : 1));
			(s.White, s.WhiteParts) = Parts(side.Find("ext headlights_glass_" + end));
			(s.Red, s.RedParts) = Parts(side.Find("ext headlights_glass_red_" + end));
			s.Glow = new[] { side.Find("RedGlare-1").gameObject, side.Find("RedGlare1").gameObject };
			return s;

			static (Renderer, Renderer[]) Parts(Transform glass)
			{
				var parts = glass.Cast<Transform>().Where(t => t.name.StartsWith(LocoBuilder.LampPart)).OrderBy(t => t.name).Select(t => t.GetComponent<Renderer>()).ToArray();
				return (glass.Cast<Transform>().First(t => !t.name.StartsWith(LocoBuilder.LampPart)).GetComponent<Renderer>(), parts);
			}
		}

		public void Connect(SimulationFlow? flow)
		{
			selector = Port(NewCab.Lights1 + NewCab.In);
			ahead = Direction(Port("reverser.CONTROL_EXT_IN")?.Value ?? 0.5f, 1);
			front.Step = Port("headlightsControlFront.EXT_IN");
			rear.Step = Port("headlightsControlRear.EXT_IN");
			last = -1;
			front.On = Port(NewCab.LightFrontOn + NewCab.In);
			rear.On = Port(NewCab.LightRearOn + NewCab.In);
			foreach (var side in new[] { front, rear })
				if (side.On != null && side.On.Value < 0.5f && CabKey.LightStep(side.Step) != Off)
					side.On.ExternalValueUpdate(1f);
			front.Known = On(true);
			rear.Known = On(false);
			front.Changed = rear.Changed = Time.time;

			Port? Port(string id) => flow != null && flow.TryGetPort(id, out var port) ? port : null;
		}

		private static int Position(Port? port) => port == null ? 0 : Mathf.RoundToInt(port.Value * (pictures.Length - 1));

		/// <summary>Stufe, die der Wahlschalter gerade für diese Seite der Lok vorgibt.</summary>
		private (int Front, int Rear) Picture()
		{
			var p = pictures[Position(selector)];
			return ahead > 0 ? p : (p.Rear, p.Front);
		}

		/// <summary>Ist das Licht dieser Seite eingeschaltet? Was dann brennt, bestimmt der Wahlschalter (Stellung 0: nichts).</summary>
		public bool On(bool frontSide) => Value(frontSide ? front.On : rear.On) > 0.5f;

		/// <summary>Soll auf dieser Seite gerade eine Lampe brennen, egal ob weiß oder rot?</summary>
		public bool Wanted(bool frontSide) => CabKey.LightStep(frontSide ? front.Step : rear.Step) != Off;

		/// <summary>Taste "Licht vorn/hinten": an und aus.</summary>
		public void Toggle(BaseControlsOverrider controls, bool frontSide)
		{
			var side = frontSide ? front : rear;
			bool on = !On(frontSide);
			side.On?.ExternalValueUpdate(on ? 1f : 0f);
			side.Known = on;
			side.Changed = Time.time;
			Apply(controls, frontSide, on, false);
		}

		/// <summary>Was die Lampen einer Seite zeigen, für die Draufsicht im Display. where: -1 links, 0 Dach, 1 rechts (in x). -1 rot, 0 aus, 1 weiß, 2 Fernlicht.</summary>
		public int Shown(bool frontSide, int where)
		{
			var side = frontSide ? front : rear;
			int step = CabKey.LightStep(side.Step), mask = side.Mask == int.MinValue ? 0 : side.Mask;
			if (step == Off)
				return 0;
			if (step < Off)
				return where == 0 ? 0 : -1;
			if (mask == 0 || where == (mask > 0 ? 1 : -1) || where == 0 && Mathf.Abs(mask) == 2)
				return step == Far ? 2 : 1;
			return where != 0 && Mathf.Abs(mask) == 2 ? -1 : 0;
		}

		/// <summary>Taste "Fernlicht": nur in Fahrtrichtung und nur, wenn dort weißes Licht brennt.</summary>
		public void ToggleFar(BaseControlsOverrider controls)
		{
			if (CabKey.LightStep(front.Step) == Far || CabKey.LightStep(rear.Step) == Far)
			{
				Dim(controls, true);
				Dim(controls, false);
				return;
			}
			int way = Way(controls);
			if (way != 0 && Bright(way > 0))
				Set(controls, way > 0, Far);
		}

		private bool Bright(bool frontSide) => CabKey.LightStep(frontSide ? front.Step : rear.Step) > Off;

		private void Dim(BaseControlsOverrider controls, bool frontSide)
		{
			if (CabKey.LightStep(frontSide ? front.Step : rear.Step) == Far)
				Set(controls, frontSide, White);
		}

		private static int Way(BaseControlsOverrider controls) => Direction(controls.Reverser != null ? controls.Reverser.Value : 0.5f, 0);

		private static int Direction(float reverser, int neutral) => reverser > 0.75f ? 1 : reverser < 0.25f ? -1 : neutral;

		private void Apply(BaseControlsOverrider controls, bool frontSide, bool on, bool far)
		{
			var side = frontSide ? front : rear;
			var p = Picture();
			int step = on ? frontSide ? p.Front : p.Rear : Off;
			if (step == White && (far || CabKey.LightStep(side.Step) == Far))
				step = Far;
			if (CabKey.LightStep(side.Step) != step)
				Set(controls, frontSide, step);
		}

		private static float Value(Port? port) => port?.Value ?? 0f;

		private static void Set(BaseControlsOverrider controls, bool frontSide, int step) =>
			((OverridableBaseControl?)(frontSide ? controls.HeadlightsFront : (OverridableBaseControl?)controls.HeadlightsRear))?.Set(step / 5f);

		public void Tick(BaseControlsOverrider? controls)
		{
			if (selector == null)
				return;
			int now = Position(selector), way = controls != null ? Way(controls) : 0;
			bool turned = way != 0 && way != ahead;
			if (last >= 0 && controls != null && (now != last || turned))
			{
				// nur Vorwahl: Ausgeschaltetes bleibt aus. Beim Richtungswechsel wandert das Fernlicht mit nach vorn
				bool far = turned && (CabKey.LightStep(front.Step) == Far || CabKey.LightStep(rear.Step) == Far);
				if (turned)
				{
					ahead = way;
					farTime = Time.time + Grace;
				}
				front.Changed = rear.Changed = Time.time;
				Apply(controls, true, On(true), far && way > 0);
				Apply(controls, false, On(false), far && way < 0);
			}
			last = now;
			Follow(front);
			Follow(rear);
			// Fernlicht wechselt mit der Fahrtrichtung die Seite
			if (way != 0 && CabKey.LightStep(way > 0 ? rear.Step : front.Step) == Far && Time.time > farTime)
			{
				farTime = Time.time + Grace;
				Dim(controls!, way < 0);
				if (Bright(way > 0))
					Set(controls!, way > 0, Far);
			}

			int right = ahead;		// rechts in Fahrtrichtung, als Vorzeichen von x
			Cover(front, now == OneSide ? right : now == Warning && right > 0 ? 2 * right : 0);
			Cover(rear, now == OneSide ? right : now == Warning && right < 0 ? 2 * right : 0);
		}

		/// <summary>Licht mit der Tastatur oder der Bildschirm-Anzeige geschaltet: Der Taster zeigt es mit an.</summary>
		private static void Follow(Side side)
		{
			if (side.On == null || side.Step == null)
				return;
			bool on = side.On.Value > 0.5f, burns = CabKey.LightStep(side.Step) != Off;
			if (on != side.Known)
			{
				side.Known = on;
				side.Changed = Time.time;
			}
			if (Time.time < side.Changed + Grace)
			{
				side.Burnt = burns;
				return;
			}
			if (burns != side.Burnt && burns != on)
				side.On.ExternalValueUpdate(burns ? 1f : 0f);
			side.Burnt = burns;
		}

		/// <summary>0 = alle Lampen, ±1 = nur diese Seite weiß, ±2 = Dach und diese Seite weiß, die andere rot.</summary>
		private static void Cover(Side side, int mask)
		{
			if (CabKey.LightStep(side.Step) <= Off)
				mask = 0;
			bool lit = mask != 0 && side.White.sharedMaterial.name.Contains("WhiteOn");
			if (mask != side.Mask)
			{
				foreach (var (lamp, where) in side.Lamps)
				{
					var p = lamp.localPosition;
					p.y = Shows(where) ? 0f : Buried;
					lamp.localPosition = p;
				}
				side.White.enabled = side.Red.enabled = mask == 0;
				foreach (var r in side.WhiteParts.Concat(side.RedParts))
					r.gameObject.SetActive(mask != 0);
			}
			side.Mask = mask;
			bool red = lit && Mathf.Abs(mask) == 2;
			side.Glow[0].SetActive(red && mask > 0);
			side.Glow[1].SetActive(red && mask < 0);
			if (mask == 0)
				return;
			for (int i = 0; i < 3; i++)
			{
				Material white = lit && Shows(i - 1) ? LocoBuilder.WhiteOn : LocoBuilder.WhiteOff;
				if (side.WhiteParts[i].sharedMaterial != white)
					side.WhiteParts[i].sharedMaterial = white;
			}
			for (int i = 0; i < side.RedParts.Length; i++)
			{
				Material m = red && (i == 0) == (mask > 0) ? LocoBuilder.RedOn : LocoBuilder.RedOff;
				if (side.RedParts[i].sharedMaterial != m)
					side.RedParts[i].sharedMaterial = m;
			}

			bool Shows(int where) => mask == 0 || where == (mask > 0 ? 1 : -1) || (where == 0 && Mathf.Abs(mask) == 2);
		}
	}
}
