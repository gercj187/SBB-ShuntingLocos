//FILE:		Main.cs

using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityModManagerNet;

namespace De2_922
{
	public static class Main
	{
		public static UnityModManager.ModEntry Mod = null!;

		private static Harmony? harmony;

		public static bool Load(UnityModManager.ModEntry modEntry)
		{
			Mod = modEntry;
			ModLog.Init();
			ModLog.Info("Version " + modEntry.Info.Version);
			Loc.Init(modEntry.Path);
			modEntry.OnLateUpdate += LateInit;

			try
			{
				bool electric = Catenary.Active;
				ModLog.Info(electric ? "Oberleitungs-Mod aktiv: DE2-920, WE2-920, WE2-921 und WE2-922"
					: "Oberleitungs-Mod fehlt oder ist aus: nur die DE2-920, keine E-Loks und keine WE2-Lizenzen");
				// Fahrzeugtyp muss angelegt sein, bevor Hauptmenü und Spielstand geladen werden
				LocoType.Register(new Pack(Path.Combine(modEntry.Path, "De2_922.bin")), electric);
				harmony = new Harmony(modEntry.Info.Id);
				harmony.PatchAll(Assembly.GetExecutingAssembly());		// genau einmal
			}
			catch (Exception e)
			{
				ModLog.Error("Lok konnte nicht angelegt werden", e);
				return false;
			}
			return true;
		}

		/// <summary>Multiplayer erst, wenn alle Mods geladen sind.</summary>
		private static void LateInit(UnityModManager.ModEntry modEntry, float dt)
		{
			modEntry.OnLateUpdate -= LateInit;
			Names.Ensure();
			if (LocoType.Electric != null)
				Catenary.Init();
			Paint.RegisterSkinManager(LocoType.All);
			Mp.Init(modEntry);
		}
	}
}
