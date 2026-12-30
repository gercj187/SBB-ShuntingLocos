//FILE:		Mp.cs

using System;
using System.IO;
using System.Reflection;
using UnityModManagerNet;

namespace De2_922
{
	/// <summary>Schnittstelle zur optionalen De2_922.Multiplayer.dll – nur einfache Typen.</summary>
	public interface IMpBridge
	{
		void Init(string modId);
		bool IsClient();
	}

	/// <summary>Weiche zur Multiplayer-Mod. Ohne sie wird die Zusatz-DLL nie angefasst.</summary>
	public static class Mp
	{
		private const string Dll = "De2_922.Multiplayer.dll";
		private static IMpBridge? bridge;
		private static bool tried;

		public static bool IsClient => bridge != null && bridge.IsClient();

		public static void Register(IMpBridge impl) => bridge = impl;

		public static void Init(UnityModManager.ModEntry modEntry)
		{
			if (tried)
				return;
			tried = true;
			var mp = UnityModManager.FindMod("Multiplayer");
			bool available = mp != null && mp.Enabled && mp.Active;
			ModLog.Info("Multiplayer available: " + available);
			if (!available)
				return;
			try
			{
				var asm = Assembly.LoadFrom(Path.Combine(modEntry.Path, Dll));
				asm.GetType("De2_922.Multiplayer.Entry", true).GetMethod("Init")!.Invoke(null, null);
				if (bridge == null)
					throw new InvalidOperationException("Multiplayer-DLL hat sich nicht angemeldet");
				bridge.Init(modEntry.Info.Id);
			}
			catch (Exception e)
			{
				bridge = null;
				ModLog.Error("Multiplayer-Anbindung fehlgeschlagen", e);
			}
		}
	}
}
