//FILE:		Catenary.cs

using System;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace De2_922
{
	/// <summary>
	/// Anbindung an die Oberleitungs-Mod "Catenary-DC" (Knsgf). Nur mit ihr gibt es die E-Loks (Vorgabe),
	/// ohne sie bleibt die Mod bei der DE2-920. Typen und Methoden werden einmal beim Start gesucht, danach nur noch direkt aufgerufen.
	/// </summary>
	internal static class Catenary
	{
		private delegate (float?, float) WireQuery(Transform unit, Transform foot, Transform end1, Transform end2, float amps);

		private static AccessTools.FieldRef<object>? system;
		private static System.Reflection.MethodInfo? method;
		private static object? current;
		private static WireQuery? query;
		private static Func<bool>? cheat;

		/// <summary>Installiert und eingeschaltet. Wird beim Start einmal gefragt; info.json ("LoadAfter") lässt die Oberleitungs-Mod zuerst laden.</summary>
		public static bool Active
		{
			get
			{
				var mod = UnityModManager.FindMod("Catenary-DC");
				return mod != null && mod.Enabled && !mod.ErrorOnLoading && (mod.Active || !mod.Started);
			}
		}

		/// <summary>Fahren ohne Fahrdraht: Schalter "Omnipresent electricity" ist an, oder die Schnittstelle passt nicht mehr.</summary>
		public static bool Everywhere => system == null || cheat != null && cheat();

		public static void Init()
		{
			try
			{
				var type = AccessTools.TypeByName("electric_sim.catenary.overhead_equipment");
				if (type == null)
					throw new TypeLoadException("overhead_equipment nicht gefunden");
				method = AccessTools.Method(type, "relative_wire_height_and_voltage");
				var field = AccessTools.Field(type, "_system");
				if (method == null || field == null)
					throw new MissingMemberException("Schnittstelle der Oberleitung hat sich geändert");
				var option = AccessTools.PropertyGetter(AccessTools.TypeByName("electric_sim.catenary_editor.editor_settings"), "omnipresent_power");
				if (option != null)
					cheat = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), option);
				system = AccessTools.StaticFieldRefAccess<object>(field);
				ModLog.Info("Oberleitung angebunden");
			}
			catch (Exception e)
			{
				system = null;
				ModLog.Error("Oberleitung nicht nutzbar, die E-Loks fahren überall", e);
			}
		}

		/// <summary>Fahrdraht über der Schleifleiste: Höhe über der Schiene (null = keiner) und Spannung in Volt.</summary>
		public static (float? height, float volts) Wire(Transform unit, Transform foot, Transform end1, Transform end2, float amps)
		{
			object? now = system?.Invoke();
			if (now == null)
				return (null, 0f);
			if (!ReferenceEquals(now, current))
			{
				current = now;			// neue Welt geladen
				query = (WireQuery)Delegate.CreateDelegate(typeof(WireQuery), now, method!);
			}
			return query!(unit, foot, end1, end2, amps);
		}
	}
}
