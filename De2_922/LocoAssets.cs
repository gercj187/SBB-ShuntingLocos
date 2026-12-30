//FILE:		LocoAssets.cs

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>Aufbau aus dem AssetBundle, dazu Texturen, Lampengläser und Collider-Netze, alles aus De2_922.bin. Keine eigenen Shader.</summary>
	internal sealed class LocoAssets
	{
		public readonly GameObject Body;
		public readonly Dictionary<string, Mesh> Lamps = new();
		/// <summary>Überarbeiteter Aufbau in drei Detailstufen (Lod0 bis Lod2), ersetzt die Netze aus dem AssetBundle.</summary>
		public readonly Dictionary<string, Mesh> Bodies = new();
		/// <summary>Radsatz ("Axle") sowie Achslagerdeckel, Trittkanten und Sandstreurohre ("Fittings", verlängert "FittingsLong").</summary>
		public readonly Dictionary<string, Mesh> Wheels = new();
		/// <summary>Aufbau der E-Lok (Lod0 bis Lod2) und ihr Nummernschild ("Plate").</summary>
		public readonly Dictionary<string, Mesh> ElectricBodies = new();
		/// <summary>Verlängerter Aufbau der WE2-921 (Lod0 bis Lod2) und ihr Nummernschild ("Plate").</summary>
		public readonly Dictionary<string, Mesh> LongBodies = new();
		/// <summary>Aufbau der WE2-922: wie LongBodies, dazu die neuen Führerhauswände ("Wall").</summary>
		public readonly Dictionary<string, Mesh> ModernBodies = new();
		/// <summary>Führerstand der WE2-922: "S_…" = feste Teile je Material, sonst bewegliche Teile um ihren Drehpunkt.</summary>
		public readonly Dictionary<string, Mesh> Cab = new();
		/// <summary>Lage der beweglichen Teile auf Pult 1: x, y, z und Neigung um x (Grad).</summary>
		public readonly Dictionary<string, float[]> CabPlaces = new();
		/// <summary>Bewegliche Teile des Stromabnehmers, jeweils um ihr Gelenk.</summary>
		public readonly Dictionary<string, Mesh> Pantograph = new();
		/// <summary>"Body" = Aufbau + Führerstand (Spieler, Gegenstände, Zubehör), "Camera" = grobe Hülle, "Roof" = Dach der E-Lok, "Long…" = WE2-921/-922, "Cab…" = WE2-922.</summary>
		public readonly Dictionary<string, Mesh> Colliders = new();
		/// <summary>Zeichen der Betriebsnummer ("c" + Zeichencode), Höhe 1.</summary>
		public readonly Dictionary<string, Mesh> Digits = new();
		public readonly Pack Pack;
		/// <summary>Texturdichte der eigenen Netze: Anteil der Textur je Meter, siehe Burnt.</summary>
		public static readonly Dictionary<Mesh, float> Density = new();
		private readonly Dictionary<string, Texture2D> textures = new();

		public LocoAssets(Pack pack, bool electric)
		{
			Pack = pack;
			var bundle = AssetBundle.LoadFromFile(pack.File, 0u, (ulong)pack.Position("Assets/de2922001g"))
				?? throw new FileNotFoundException("AssetBundle de2922001g nicht ladbar");
			Body = bundle.LoadAsset<GameObject>("Assets/Prefab/De2_922_001_G.prefab");
			bundle.Unload(false);
			if (Body == null)
				throw new InvalidDataException("De2_922_001_G.prefab fehlt im AssetBundle");
			ReadMeshes("lamps.bin", Lamps, false);
			ReadMeshes("body.bin", Bodies, true);
			ReadMeshes("nummern.bin", Digits, false);
			ReadMeshes("wheels.bin", Wheels, true);
			ReadColliders("colliders.bin");
			if (!electric)
				return;
			ReadMeshes("body_e.bin", ElectricBodies, true);
			ReadMeshes("panto.bin", Pantograph, true);
			ReadColliders("colliders_e.bin");
			ReadMeshes("body_b.bin", LongBodies, true);
			LongBodies["Lod1"] = LongBodies["Lod0"];
			ReadColliders("colliders_b.bin");
			ReadMeshes("body_c.bin", ModernBodies, true);
			ModernBodies["Lod1"] = ModernBodies["Lod0"];
			ReadColliders("colliders_c.bin");
			ReadMeshes("cab.bin", Cab, true);
			CabPlaces = JsonConvert.DeserializeObject<Dictionary<string, float[]>>(Encoding.UTF8.GetString(Pack.Read("Assets/cab.json")))!;
			foreach (string lamp in new[] { "WhiteR", "RedR" })
				Lamps["Long" + lamp] = Rearward(Lamps[lamp], LocoSpec.Battery.Rear);
		}

		/// <summary>Jede Datei wird nur einmal geladen, beide Loks teilen sich die Texturen.</summary>
		public Texture2D Texture(string file, bool linear = false)
		{
			if (textures.TryGetValue(file, out var known))
				return known;
			var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = "De2_922_" + Path.GetFileNameWithoutExtension(file) };
			if (!tex.LoadImage(Pack.Read("Assets/" + file), false))
				throw new InvalidDataException(file + " ist keine gültige Textur");
			// Relief und Glanz der glänzenden Lacke bleiben unkomprimiert: Die Blockkompression war dort als Klötzchen zu sehen
			if (!sharp.Contains(file))
				tex.Compress(true);
			tex.anisoLevel = 4;
			tex.Apply(false, true);
			textures[file] = tex;
			return tex;
		}

		private static readonly HashSet<string> sharp = new()
		{
			"Body_neu_n.png", "Body_neu_s.png", "Body_alt_n.png", "Body_alt_s.png", "Body_trad_n.png", "Body_trad_s.png", "Body_trad_d.png",
			"GaugesE_d.png", "GaugesE_e.png", "License.png", "LicenseItem.png",
			"License_de2.png", "LicenseItem_de2.png", "License_b.png", "LicenseItem_b.png", "License_c.png", "LicenseItem_c.png",
			"Cab_Labels_hell_d.png", "Cab_Labels_dunkel_d.png", "Screen_loco.png", "Screen_panto.png",
			"Cab_Pult_n.png", "Cab_Pult_s.png", "Cab_Room_n.png", "Cab_Room_s.png", "Cab_Detail_d.png", "Cab_Detail_n.png",
			"Wall_neu_n.png", "Wall_neu_s.png", "Wall_alt_n.png", "Wall_alt_s.png", "Wall_trad_n.png", "Wall_trad_s.png",
		};

		private BinaryReader Open(string file) => new(new MemoryStream(Pack.Read("Assets/" + file), false));

		/// <summary>Kleine einfarbige Karte (linear).</summary>
		public Texture2D Plain(string name, Color32 color)
		{
			if (textures.TryGetValue(name, out var known))
				return known;
			var tex = new Texture2D(4, 4, TextureFormat.RGBA32, true, true) { name = "De2_922_" + name };
			tex.SetPixels32(Enumerable.Repeat(color, 16).ToArray());
			tex.Apply(true, true);
			textures[name] = tex;
			return tex;
		}

		private void ReadMeshes(string file, Dictionary<string, Mesh> target, bool drawOnly)
		{
			using var r = Open(file);
			for (int n = r.ReadInt32(); n > 0; n--)
			{
				string name = r.ReadString();
				int verts = r.ReadInt32(), indices = r.ReadInt32();
				var v = new Vector3[verts];
				var nor = new Vector3[verts];
				var uv = new Vector2[verts];
				var tri = new int[indices];
				for (int i = 0; i < verts; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
				for (int i = 0; i < verts; i++) nor[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
				for (int i = 0; i < verts; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
				for (int i = 0; i < indices; i++) tri[i] = r.ReadInt32();
				var mesh = new Mesh { name = "De2_922_" + name, indexFormat = verts > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16, vertices = v, normals = nor, uv = uv, triangles = tri };
				Density[mesh] = Dense(v, uv, tri);
				mesh.RecalculateTangents();
				Repair(mesh);
				mesh.RecalculateBounds();
				if (drawOnly && !name.StartsWith("SlideGlass"))		// dient auch als Kollision
					mesh.UploadMeshData(true);		// Kopie im Arbeitsspeicher freigeben
				target[name] = mesh;
			}
		}

		private static float Dense(Vector3[] v, Vector2[] uv, int[] tri)
		{
			double real = 0, map = 0;
			for (int i = 0; i < tri.Length; i += 3)
			{
				int a = tri[i], b = tri[i + 1], c = tri[i + 2];
				Vector2 p = uv[b] - uv[a], q = uv[c] - uv[a];
				real += Vector3.Cross(v[b] - v[a], v[c] - v[a]).magnitude;
				map += Mathf.Abs(p.x * q.y - p.y * q.x);
			}
			return real > 0 ? (float)Math.Sqrt(map / real) : 0f;
		}

		/// <summary>Wo die Textur auf einen Punkt gestaucht ist, findet Unity keine Tangente und die Fläche bliebe schwarz: irgendeine quer zur Normalen genügt.</summary>
		private static void Repair(Mesh mesh)
		{
			var tangents = mesh.tangents;
			var normals = mesh.normals;
			bool changed = false;
			for (int i = 0; i < tangents.Length; i++)
			{
				var t = tangents[i];
				float length = t.x * t.x + t.y * t.y + t.z * t.z;
				if (length > 0.5f && length < 2f)			// auch NaN fällt hier durch
					continue;
				var across = Vector3.Cross(normals[i], Mathf.Abs(normals[i].y) < 0.9f ? Vector3.up : Vector3.right).normalized;
				tangents[i] = new Vector4(across.x, across.y, across.z, 1f);
				changed = true;
			}
			if (changed)
				mesh.tangents = tangents;
		}

		/// <summary>Kopie mit weiter hinten sitzenden unteren Lampen; die Dachlampe bleibt, wo sie ist.</summary>
		private static Mesh Rearward(Mesh source, float offset)
		{
			var mesh = Object.Instantiate(source);
			mesh.name = source.name + "_Long";
			var points = mesh.vertices;
			for (int i = 0; i < points.Length; i++)
				if (points[i].y < 2f)
					points[i].z += offset;
			mesh.vertices = points;
			mesh.RecalculateBounds();
			return mesh;
		}

		private void ReadColliders(string file)
		{
			using var r = Open(file);
			for (int n = r.ReadInt32(); n > 0; n--)
			{
				string name = r.ReadString();
				var v = new Vector3[r.ReadInt32()];
				var tri = new int[r.ReadInt32()];
				for (int i = 0; i < v.Length; i++) v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
				for (int i = 0; i < tri.Length; i++) tri[i] = r.ReadInt32();
				var mesh = new Mesh { name = "De2_922_Collider_" + name, vertices = v, triangles = tri };
				mesh.RecalculateBounds();
				// jetzt vorbereiten, sonst ruckelt es beim ersten Spawnen
				Physics.BakeMesh(mesh.GetInstanceID(), false);
				Colliders[name] = mesh;
			}
		}
	}
}
