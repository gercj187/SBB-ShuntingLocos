//FILE:		CabLog.cs

using System;
using System.Collections.Generic;
using DV.TimeKeeping;
using DV.Utils;
using LocoSim.Implementations;

namespace De2_922
{
	/// <summary>
	/// Verlauf des Hauptdisplays: was ein- und ausgeschaltet wurde, dazu der Betrieb der Funkfernsteuerung. Läuft an der Lok mit, also auch,
	/// wenn niemand im Führerstand ist. Störungen stehen nur auf dem Diagnosedisplay.
	/// </summary>
	internal sealed class CabLog
	{
		public readonly struct Entry
		{
			public readonly string Time, Key;
			public readonly string? State;			// zweiter Text, wird in den ersten eingesetzt oder angehängt
			public readonly bool On;
			public Entry(string time, string key, string? state, bool on) { Time = time; Key = key; State = state; On = on; }
		}

		private sealed class Item
		{
			public readonly string Key;
			public readonly Func<bool> Read;
			public bool Was;
			public Item(string key, Func<bool> read) { Key = key; Read = read; Was = read(); }
		}

		private const int Keep = 40;
		private const string Electronics = "group.electronics";

		public static readonly Dictionary<CabRadio.Mode, string> Modes = new()
		{
			[CabRadio.Mode.Off] = "log.off", [CabRadio.Mode.Boot] = "remote.boot", [CabRadio.Mode.Wait] = "remote.wait",
			[CabRadio.Mode.Ready] = "remote.ready", [CabRadio.Mode.Active] = "remote.active", [CabRadio.Mode.Lost] = "remote.lost", [CabRadio.Mode.Blocked] = "remote.blocked",
		};

		/// <summary>Neueste zuerst.</summary>
		public readonly List<Entry> Entries = new();
		/// <summary>Zählt jede neue Meldung.</summary>
		public int Version { get; private set; }

		private readonly List<Item> items = new();
		private readonly CabRadio radio;
		private CabRadio.Mode mode;

		public CabLog(CabRadio radio) => this.radio = radio;

		public void Connect(SimulationFlow? flow)
		{
			items.Clear();
			mode = radio.Now;
			if (flow == null)
				return;
			Fuse(Electronics, "fusebox.ELECTRONICS_MAIN");
			Fuse("cab.battery", ElectricCab.BatteryFuse);
			Fuse("cab.motoramps", "fusebox.TM_POWER");
			Port("cab.pantograph", ElectricCab.PantographPort, v => v > 0.5f);
			Port("cab.breaker", ElectricCab.BreakerPort, v => v > 0.5f);
			// Lampen stehen nicht im Verlauf (Vorgabe)

			void Port(string key, string id, Func<float, bool> on)
			{
				if (flow.TryGetPort(id, out var port))
					items.Add(new Item(key, () => on(port.Value)));
			}

			void Fuse(string key, string id)
			{
				if (flow.TryGetFuse(id, out var fuse))
					items.Add(new Item(key, () => fuse.State));
			}
		}

		public void Tick()
		{
			if (items.Count > 0 && items[0].Key == Electronics && !items[0].Was && items[0].Read())
			{
				// Elektronik eben eingeschaltet: neuer Verlauf, auch was ohne Strom geschaltet wurde, erscheint nicht
				Entries.Clear();
				foreach (var item in items)
					item.Was = item.Read();
				mode = radio.Now;
				Add(Electronics, "log.on", true);
				return;
			}
			foreach (var item in items)
			{
				bool now = item.Read();
				if (now == item.Was)
					continue;
				item.Was = now;
				Add(item.Key, now ? "log.on" : "log.off", now);
			}
			var next = radio.Now;
			if (next == mode)
				return;
			mode = next;
			Add("remote.mode", Modes[next], next is not (CabRadio.Mode.Off or CabRadio.Mode.Lost or CabRadio.Mode.Blocked));
		}

		private void Add(string key, string state, bool on)
		{
			Entries.Insert(0, new Entry(Clock(), key, state, on));
			if (Entries.Count > Keep)
				Entries.RemoveAt(Keep);
			Version++;
		}

		private static string Clock()
		{
			var world = SingletonBehaviour<WorldClockController>.Instance;
			if (world == null)
				return "";
			var (valid, _, _, time) = world.GetCurrentAnglesAndTimeOfDay();
			return valid ? time.ToString("HH:mm") : "";
		}
	}
}
