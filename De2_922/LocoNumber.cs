//FILE:		LocoNumber.cs

using System.Collections.Generic;
using System.Linq;
using DV.Customization.Paint;
using UnityEngine;

namespace De2_922
{
	/// <summary>
	/// Betriebsnummer aus der Fahrzeugnummer des Spiels: L-090 wird zu "97 85 1 922 090-X CH-SBB" an beiden Seiten und im Führerstand
	/// und zu "We2 922 090-X" an beiden Stirnseiten. Die letzte Ziffer ist die Prüfziffer der UIC-Nummer.
	/// Jede Fahrzeugnummer gibt es nur einmal, also auch jede Betriebsnummer. Geschrieben mit eigenen Ziffern (nummern.bin).
	/// </summary>
	internal sealed class LocoNumber : MonoBehaviour
	{
		private const string Country = "97 85 1 ", Owner = " CH-SBB";
		private const float Gap = 0.11f, Space = 0.26f;		// Abstände, bezogen auf die Schrifthöhe
		private const float Narrow = 0.86f;					// schmale Schrift wie im Original
		private const float Lift = 0.0015f;					// vor der Wand, sonst flimmert die Schrift

		/// <summary>Breite der Zeichen bei Höhe 1.</summary>
		private static readonly Dictionary<char, float> widths = new()
		{
			['0'] = 0.50f, ['1'] = 0.30f, ['2'] = 0.50f, ['3'] = 0.50f, ['4'] = 0.53f, ['5'] = 0.50f, ['6'] = 0.50f, ['7'] = 0.47f, ['8'] = 0.50f, ['9'] = 0.50f,
			['-'] = 0.29f, ['D'] = 0.52f, ['W'] = 0.96f, ['e'] = 0.45f, ['C'] = 0.50f, ['H'] = 0.51f, ['S'] = 0.50f, ['B'] = 0.51f,
		};

		private static readonly Dictionary<char, (Vector3[] Points, Vector2[] Map, int[] Faces)> glyphs = new();

		/// <summary>Traditionslack, Wrack und Grundierung tragen keine Aufschrift.</summary>
		private static readonly string[] bare = { Paint.Relic, Paint.Rusty, Paint.Primer };

		// am Prefab gesetzt, wandert beim Kopieren mit
		[SerializeField] private string front = "", series = "";		// "We2 ", "922 "
		[SerializeField] private float rear;							// Lage der hinteren Tafel
		[SerializeField] private bool newCab;
		[SerializeField] private MeshFilter outer = null!, inner = null!;

		private TrainCar car = null!;
		private TrainCarPaint? paint;
		private string shown = "";
		private Mesh? outerMesh, innerMesh;

		public static void Add(Transform root, LocoSpec spec, LocoAssets assets, Material material)
		{
			if (glyphs.Count == 0)
				foreach (var g in assets.Digits)
					glyphs[(char)int.Parse(g.Key.Substring(1))] = (g.Value.vertices, g.Value.uv, g.Value.triangles);
			var number = root.gameObject.AddComponent<LocoNumber>();
			number.front = spec.Front;
			number.series = spec.Series;
			number.rear = -3.173f + spec.Rear;
			number.newCab = spec.NewCab;
			number.outer = Text("De2_922_Number");
			number.inner = Text("De2_922_CabNumber");

			MeshFilter Text(string name)
			{
				var go = new GameObject(name) { layer = root.Find("LocoDE2_Body").gameObject.layer };
				go.transform.SetParent(root, false);
				var renderer = go.AddComponent<MeshRenderer>();
				renderer.sharedMaterial = material;
				renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
				return go.AddComponent<MeshFilter>();
			}
		}

		private void Awake()
		{
			car = GetComponent<TrainCar>();
			paint = GetComponents<TrainCarPaint>().FirstOrDefault(p => p.TargetArea == TrainCarPaint.Target.Exterior);
			car.LogicCarInitialized += Write;
			if (paint != null)
				paint.OnThemeChanged += Painted;
		}

		private void Start()
		{
			Write();
			Painted(paint);
		}

		private void OnDestroy()
		{
			car.LogicCarInitialized -= Write;
			if (paint != null)
				paint.OnThemeChanged -= Painted;
			Destroy(outerMesh);
			Destroy(innerMesh);
		}

		private void Painted(TrainCarPaint? p)
		{
			if (p != null)
				outer.gameObject.SetActive(p.CurrentTheme == null || !bare.Contains(p.CurrentTheme.AssetName));
		}

		/// <summary>Schreibt die Nummer, sobald das Spiel die Fahrzeugnummer vergeben hat.</summary>
		private void Write()
		{
			string id = car.logicCar != null ? car.ID ?? "" : "";
			if (id.Length == 0 || id == shown)
				return;
			shown = id;
			string digits = new string(id.Where(char.IsDigit).ToArray()).PadLeft(3, '0');
			digits = digits.Substring(digits.Length - 3);
			string uic = Country + series + digits, own = digits + "-" + CheckDigit(uic);
			uic = Country + series + own + Owner;

			Destroy(outerMesh);
			Destroy(innerMesh);
			// Schwelle links und rechts, Tafeln vorn und hinten
			outer.sharedMesh = outerMesh = Build(0f,
				(uic, new Vector3(-1.480f, 1.066f, -0.994f), Vector3.left, Vector3.up, 0.094f),
				(uic, new Vector3(1.480f, 1.066f, 0.104f), Vector3.right, Vector3.up, 0.094f),
				(front + series + own, new Vector3(0f, 1.413f, 3.188f), Vector3.forward, Vector3.up, 0.140f),
				(front + series + own, new Vector3(0f, 1.413f, rear), Vector3.back, Vector3.up, 0.140f));
			// Führerstand: über dem Seitenfenster beider Pulte, bei den anderen Loks über der Frontscheibe
			inner.sharedMesh = innerMesh = newCab
				? Build(0.5f,
					(uic, new Vector3(-1.207f, 3.530f, -0.080f), new Vector3(0.648f, -0.762f, 0f), new Vector3(0.762f, 0.648f, 0f), 0.056f),
					(uic, new Vector3(1.207f, 3.530f, -0.855f), new Vector3(-0.648f, -0.762f, 0f), new Vector3(-0.762f, 0.648f, 0f), 0.056f))
				: Build(0.5f, (uic, new Vector3(0.130f, 3.700f, 0.8253f), Vector3.back, Vector3.up, 0.070f));
		}

		/// <summary>Von rechts abwechselnd mal 2 und mal 1, Quersummen addieren, Rest zur nächsten Zehn.</summary>
		private static int CheckDigit(string number)
		{
			int sum = 0, factor = 2;
			for (int i = number.Length - 1; i >= 0; i--)
			{
				if (!char.IsDigit(number[i]))
					continue;
				int product = (number[i] - '0') * factor;
				sum += product / 10 + product % 10;
				factor = 3 - factor;
			}
			return (10 - sum % 10) % 10;
		}

		/// <summary>Ein Netz aus mehreren Aufschriften. ink: 0 = helle, 0,5 = dunkle Schrift; out: Richtung zum Betrachter.</summary>
		private static Mesh Build(float ink, params (string Text, Vector3 Centre, Vector3 Out, Vector3 Up, float Height)[] lines)
		{
			var points = new List<Vector3>();
			var normals = new List<Vector3>();
			var map = new List<Vector2>();
			var faces = new List<int>();
			foreach (var (text, centre, away, up, height) in lines)
			{
				float width = -Gap;
				foreach (char c in text)
					width += Advance(c);
				var right = Vector3.Cross(up, -away);
				var start = centre + away * Lift - right * (width * Narrow * height / 2f) - up * (height / 2f);
				float x = 0f;
				foreach (char c in text)
				{
					if (glyphs.TryGetValue(c, out var g))
					{
						int first = points.Count;
						foreach (var p in g.Points)
						{
							points.Add(start + right * ((x + p.x) * Narrow * height) + up * (p.y * height));
							normals.Add(away);
						}
						foreach (var uv in g.Map)
							map.Add(new Vector2(uv.x + ink, uv.y));
						foreach (int i in g.Faces)
							faces.Add(first + i);
					}
					x += Advance(c);
				}
			}
			var mesh = new Mesh { name = "De2_922_Number" };
			mesh.SetVertices(points);
			mesh.SetNormals(normals);
			mesh.SetUVs(0, map);
			mesh.SetTriangles(faces, 0);
			mesh.RecalculateTangents();
			mesh.RecalculateBounds();
			mesh.UploadMeshData(true);
			return mesh;

			static float Advance(char c) => widths.TryGetValue(c, out float w) ? w + Gap : Space;
		}
	}
}
