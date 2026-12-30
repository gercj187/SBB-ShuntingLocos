//FILE:		OwnSound.cs

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DV.ModularAudioCar;
using DV.Simulation.Controllers;
using DV.Simulation.Ports;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace De2_922
{
	/// <summary>
	/// Eigener Lokklang (Ordner Sounds, gepackt in De2_922.bin): motor.json beschreibt die Motorstufen (Lautstärke und Abspielrate über der Drehzahl,
	/// 0 = Leerlauf, 1 = Höchstdrehzahl), dazu kommen die WAV-Dateien. Fehlt eine Motorstufe, bleibt der Klang der DE2.
	/// </summary>
	internal static class OwnSound
	{
		private const string Folder = "Sounds/";

		private static bool Has(Pack pack, string? file) => !string.IsNullOrEmpty(file) && pack.Has(Folder + file);

		private static JObject Json(Pack pack, string file) => JObject.Parse(Encoding.UTF8.GetString(pack.Read(Folder + file)).TrimStart('\uFEFF'));

		public static void Apply(Transform engine, Pack pack, string file)
		{
			if (!Has(pack, file))
				return;
			try
			{
				var json = Json(pack, file);
				if (Motor(engine, pack, json))
				{
					// Anlassen und Abstellen gehören zum Motor
					float shot = (float?)json["startStopVolume"] ?? 0.3f;
					StartStop(engine, pack, (string?)json["start"], (string?)json["stop"], shot);
					Swap(engine, "EngineIgnition_Layered", pack, (string?)json["starter"]);
				}
				Horn(engine, pack, (string?)json["hornLow"], (string?)json["hornHigh"], (float?)json["hornVolume"] ?? 0.9f);
				Swap(engine, "Compressor_Layered", pack, (string?)json["compressor"]);
				Swap(engine, "SandFlowLayers", pack, (string?)json["sand"]);
			}
			catch (Exception e)
			{
				ModLog.Warning("Eigener Klang nicht ladbar: " + e.Message);
			}
		}

		/// <summary>Warnton der Meldelampen (Temperatur, Sand, Kraftstoff, Öl, Bremsleitung) statt der Glocke der DE2.</summary>
		public static void Warning(Transform interior, Pack pack, string settings)
		{
			if (!Has(pack, settings))
				return;
			try
			{
				string? file = (string?)Json(pack, settings)["warning"];
				if (string.IsNullOrEmpty(file) || !Has(pack, file))
					return;
				var clip = Clip(pack, file!);
				foreach (var lamp in interior.GetComponentsInChildren<LampControl>(true))
				{
					if (lamp.warningAudio != null)
						lamp.warningAudio = clip;
				}
			}
			catch (Exception e)
			{
				ModLog.Warning("Warnton nicht ladbar: " + e.Message);
			}
		}

		/// <summary>Einzelner Klang, dessen Datei in den Einstellungen unter "key" steht; null, wenn er fehlt.</summary>
		public static AudioClip? Load(Pack pack, string settings, string key)
		{
			try
			{
				string? file = Has(pack, settings) ? (string?)Json(pack, settings)[key] : null;
				return Has(pack, file) ? Clip(pack, file!) : null;
			}
			catch (Exception e)
			{
				ModLog.Warning(key + " nicht ladbar: " + e.Message);
				return null;
			}
		}

		/// <summary>
		/// Eigener Fahrmotorklang anstelle von BE2 und DE2. Regelung wie beim BE2: lauter mit dem Fahrmotorstrom,
		/// höher mit der Geschwindigkeit.
		/// </summary>
		public static bool Drive(Transform engine, LayeredAudio motor, Pack pack, string settings)
		{
			if (!Has(pack, settings))
				return false;
			try
			{
				var json = Json(pack, settings);
				string? file = (string?)json["drive"];
				if (string.IsNullOrEmpty(file) || !Has(pack, file))
					return false;
				var clip = Clip(pack, file!);
				foreach (var layer in motor.layers)
				{
					layer.source.clip = clip;
					layer.source.pitch = 1f;
				}
				motor.minPitch = (float?)json["drivePitchMin"] ?? 0.4f;
				motor.maxPitch = (float?)json["drivePitchMax"] ?? 2.4f;
				motor.MasterVolume = (float?)json["driveVolume"] ?? 0.3f;

				var old = engine.Find("ElectricMotor_Layered");
				var readers = engine.GetComponent<LayeredAudioSimReadersController>();
				readers.entries = readers.entries.Where(r => r.transform != old).ToArray();
				ModLog.Info("Eigener Fahrmotorklang: " + file);
				return true;
			}
			catch (Exception e)
			{
				ModLog.Warning("Fahrmotorklang nicht ladbar: " + e.Message);
				return false;
			}
		}

		private static bool Motor(Transform engine, Pack pack, JObject json)
		{
			var steps = (JArray?)json["engine"] ?? new JArray();
			var missing = steps.Select(s => (string)s["file"]!).Distinct().Where(f => !Has(pack, f)).ToArray();
			if (steps.Count == 0 || missing.Length > 0)
			{
				ModLog.Info("Kein eigener Motorklang, es fehlen in Sounds: " + string.Join(", ", missing));
				return false;
			}

			// erst alles laden, dann umbauen: bei einer kaputten Datei bleibt der alte Klang heil
			var clips = new Dictionary<string, AudioClip>();
			foreach (string file in steps.Select(s => (string)s["file"]!).Distinct())
				clips[file] = Clip(pack, file);

			var motor = engine.Find("Engine_Layered").GetComponent<LayeredAudio>();
			var old = motor.layers;
			float idle = (float?)json["idle"] ?? 0.3f;
			var layers = new List<LayeredAudio.Layer>();
			foreach (var s in steps)
			{
				var clip = clips[(string)s["file"]!];
				var go = Object.Instantiate(old[0].source.gameObject, motor.transform, false);
				go.name = "De2_922_" + clip.name;
				var source = go.GetComponent<AudioSource>();
				source.clip = clip;
				source.pitch = 1f;
				source.maxDistance = 600f;
				layers.Add(new LayeredAudio.Layer
				{
					name = clip.name,
					source = source,
					clips = Array.Empty<AudioClip>(),
					volumeCurve = Curve(s["volume"]!, idle, 1f, true),
					usePitchCurve = true,
					pitchCurve = Curve(s["hertz"]!, idle, 1f / clip.frequency, false),
				});
			}
			foreach (var layer in old)
				layer.source.gameObject.SetActive(false);
			motor.layers = layers.ToArray();
			motor.MasterVolume = (float?)json["volume"] ?? 0.5f;

			// das Kolbengeräusch der DE2 passt nicht zum neuen Motor
			var piston = engine.Find("EnginePiston_Layered");
			var readers = engine.GetComponent<LayeredAudioSimReadersController>();
			readers.entries = readers.entries.Where(r => r.transform != piston).ToArray();
			piston.gameObject.SetActive(false);
			ModLog.Info("Eigener Motorklang: " + layers.Count + " Stufen");
			return true;
		}

		/// <summary>Anlass- und Auslaufgeräusch genau beim Anspringen bzw. Ausgehen des Motors; Vorlage: Abstellgeräusch der DE2.</summary>
		private static void StartStop(Transform engine, Pack pack, string? start, string? stop, float volume)
		{
			if (string.IsNullOrEmpty(start) || string.IsNullOrEmpty(stop) || !Has(pack, start) || !Has(pack, stop))
				return;
			var shots = engine.GetComponent<AudioClipSimReadersController>();
			var off = shots.entries.OfType<AudioClipPortReader>().First(a => a.portId == "de.RPM");
			AudioClip startClip = Clip(pack, start!), stopClip = Clip(pack, stop!);

			var on = off.gameObject.AddComponent<AudioClipPortReader>();
			on.positionAnchor = off.positionAnchor;
			on.minDistance = off.minDistance;
			on.maxDistance = off.maxDistance;
			on.mixerGroup = off.mixerGroup;
			on.isParented = off.isParented;
			on.clips = new[] { startClip };
			on.playType = AudioClipPortReader.PlayClipType.PLAY_ON_ABOVE_THRESHOLD;
			off.clips = new[] { stopClip };
			off.playType = AudioClipPortReader.PlayClipType.PLAY_ON_BELOW_THRESHOLD;
			foreach (var shot in new[] { on, off })
			{
				shot.portId = "de.ENGINE_ON";
				shot.playAudioThreshold = 0.5f;
				shot.volume = volume;
			}
			shots.entries = shots.entries.Concat(new AAudioClipSimReader[] { on }).ToArray();
		}

		/// <summary>Zweiklanghorn: der Hebel ruht in der Mitte, eine Richtung gibt den tiefen, die andere den hohen Ton.</summary>
		private static void Horn(Transform engine, Pack pack, string? low, string? high, float volume)
		{
			if (string.IsNullOrEmpty(low) || string.IsNullOrEmpty(high) || !Has(pack, low) || !Has(pack, high))
				return;
			AudioClip lowClip = Clip(pack, low!), highClip = Clip(pack, high!);
			var horn = engine.Find("Horn_Layered").GetComponent<LayeredAudio>();
			var first = horn.layers[0];
			var second = Object.Instantiate(first.source.gameObject, horn.transform, false).GetComponent<AudioSource>();
			first.source.clip = lowClip;
			second.clip = highClip;
			first.source.pitch = second.pitch = 1f;
			horn.layers = new[]
			{
				HornTone("tief", first.source, new Keyframe(0f, 1f), new Keyframe(0.15f, 1f), new Keyframe(0.4f, 0f), new Keyframe(1f, 0f)),
				HornTone("hoch", second, new Keyframe(0f, 0f), new Keyframe(0.6f, 0f), new Keyframe(0.85f, 1f), new Keyframe(1f, 1f)),
			};
			horn.MasterVolume = 0f;

			// horn.HORN ist nur mit Strom > 0: damit wird das Horn freigegeben, die Hebelrichtung wählt den Ton
			var gate = horn.GetComponent<LayeredAudioPortReader>();
			gate.updateType = LayeredAudioPortReader.UpdateType.SET_MASTER_VOLUME;
			gate.useValueMapper = true;
			gate.inMapMin = 0f;
			gate.inMapMax = 0.2f;
			gate.outMapMin = 0f;
			gate.outMapMax = volume;
			var lever = horn.gameObject.AddComponent<LayeredAudioPortReader>();
			lever.updateType = LayeredAudioPortReader.UpdateType.SET_VOLUME;
			lever.portId = "hornControl.CONTROL";
			var readers = engine.GetComponent<LayeredAudioSimReadersController>();
			readers.entries = readers.entries.Concat(new ALayeredAudioSimReader[] { lever }).ToArray();
			RemoveHornStart(engine);
		}

		private static LayeredAudio.Layer HornTone(string name, AudioSource source, params Keyframe[] keys)
		{
			var curve = new AnimationCurve(keys);
			for (int i = 0; i < keys.Length; i++)
				curve.SmoothTangents(i, 0f);
			return new LayeredAudio.Layer { name = name, source = source, clips = Array.Empty<AudioClip>(), volumeCurve = curve, pitchCurve = new AnimationCurve() };
		}

		/// <summary>Punkte über 0…1 (Leerlauf…Höchstdrehzahl) auf die Drehzahl der Lok umrechnen, gerade Linien dazwischen.</summary>
		private static AnimationCurve Curve(JToken points, float idle, float scale, bool volume)
		{
			var p = points.Select(q => new Vector2(idle + (float)q[0]! * (1f - idle), (float)q[1]! * scale)).ToList();
			// Anlassen/Abstellen: unterhalb des Leerlaufs leiser und tiefer bis zum Stillstand
			if (p[0].x <= idle + 0.0001f && (!volume || p[0].y > 0f))
			{
				if (volume)
					p.Insert(0, new Vector2(idle * 0.6f, 0f));		// darunter übernehmen Anlass- und Auslaufgeräusch
				p.Insert(0, new Vector2(0f, volume ? 0f : p[0].y * 0.4f));
			}
			var keys = new Keyframe[p.Count];
			for (int i = 0; i < keys.Length; i++)
			{
				float before = i > 0 ? Slope(p[i - 1], p[i]) : 0f, after = i + 1 < keys.Length ? Slope(p[i], p[i + 1]) : 0f;
				keys[i] = new Keyframe(p[i].x, p[i].y, before, after);
			}
			return new AnimationCurve(keys) { preWrapMode = WrapMode.ClampForever, postWrapMode = WrapMode.ClampForever };
		}

		private static float Slope(Vector2 a, Vector2 b) => (b.y - a.y) / Mathf.Max(b.x - a.x, 0.0001f);

		private static bool Swap(Transform engine, string name, Pack pack, string? file)
		{
			if (string.IsNullOrEmpty(file) || !Has(pack, file))
				return false;
			try
			{
				var clip = Clip(pack, file!);
				foreach (var layer in engine.Find(name).GetComponent<LayeredAudio>().layers)
				{
					layer.source.clip = clip;
					layer.source.pitch = 1f;
				}
				return true;
			}
			catch (Exception e)
			{
				ModLog.Warning(file + ": " + e.Message);
				return false;
			}
		}

		/// <summary>Der kurze Anfangston der DE2-Hupe gehört zum alten Horn.</summary>
		private static void RemoveHornStart(Transform engine)
		{
			var shots = engine.GetComponent<AudioClipSimReadersController>();
			shots.entries = shots.entries.Where(r => !(r is AudioClipPortReader a && a.portId == "horn.HORN")).ToArray();
		}

		/// <summary>Einzelner Klang, der auch fehlen darf.</summary>
		public static AudioClip? Single(Pack pack, string file)
		{
			try { return Has(pack, file) ? Clip(pack, file) : null; }
			catch (Exception e)
			{
				ModLog.Warning(e.Message);
				return null;
			}
		}

		private static AudioClip Clip(Pack pack, string file)
		{
			WavFile wav;
			try { wav = new WavFile(pack.Read(Folder + file)); }
			catch (Exception e) { throw new InvalidDataException(file + ": " + e.Message); }
			var clip = AudioClip.Create(Path.GetFileNameWithoutExtension(file), wav.Samples.Length, 1, wav.Rate, false);
			clip.SetData(wav.Samples, 0);
			return clip;
		}
	}
}
