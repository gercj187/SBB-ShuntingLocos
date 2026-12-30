using MPAPI;
using MPAPI.Types;

namespace De2_922.Multiplayer
{
	/// <summary>Einstieg: wird von De2_922.dll nur aufgerufen, wenn die Multiplayer-Mod aktiv ist.</summary>
	public static class Entry
	{
		public static void Init() => Mp.Register(new Bridge());
	}

	/// <summary>
	/// Die Lok selbst synchronisiert die Multiplayer-Mod wie jede andere (Fahrzeug-ID "SBB_De2_922").
	/// Es braucht keine eigenen Pakete: Das Spawnen macht nur der Host, alles andere ist reine Optik.
	/// </summary>
	public sealed class Bridge : IMpBridge
	{
		public void Init(string modId)
		{
			if (MultiplayerAPI.IsMultiplayerLoaded)
				MultiplayerAPI.Instance.SetModCompatibility(modId, MultiplayerCompatibility.All);
		}

		public bool IsClient() => MultiplayerAPI.IsMultiplayerLoaded && MultiplayerAPI.Instance.IsConnected && !MultiplayerAPI.Instance.IsHost;
	}
}
