//FILE:		Pack.cs

using System;
using System.Collections.Generic;
using System.IO;

namespace De2_922
{
	/// <summary>
	/// De2_922.bin: Modelle, Texturen und Klänge in einer Datei. Entsteht beim Bauen aus den Ordnern Assets und Sounds (Ziel "PackAssets"
	/// in De2_922.csproj). Aufbau: Kennung, Version, Anzahl, je Eintrag Name, Position, Länge – danach die Dateien unverändert.
	/// </summary>
	internal sealed class Pack
	{
		private const int Magic = 0x32394544;		// "DE92"

		public readonly string File;
		private readonly Dictionary<string, (long at, int length)> entries = new(StringComparer.OrdinalIgnoreCase);

		public Pack(string file)
		{
			File = file;
			using var r = new BinaryReader(System.IO.File.OpenRead(file));
			if (r.ReadInt32() != Magic || r.ReadInt32() != 1)
				throw new InvalidDataException(Path.GetFileName(file) + " ist beschädigt oder passt nicht zur Mod");
			for (int n = r.ReadInt32(); n > 0; n--)
			{
				string name = r.ReadString();
				entries[name] = (r.ReadInt64(), r.ReadInt32());
			}
			foreach (var e in entries)
				if (e.Value.at + e.Value.length > r.BaseStream.Length)
					throw new InvalidDataException(Path.GetFileName(file) + " ist unvollständig: " + e.Key);
		}

		public bool Has(string? name) => !string.IsNullOrEmpty(name) && entries.ContainsKey(name!);

		public long Position(string name) => Find(name).at;

		public byte[] Read(string name)
		{
			var (at, length) = Find(name);
			using var f = System.IO.File.OpenRead(File);
			f.Seek(at, SeekOrigin.Begin);
			var data = new byte[length];
			for (int done = 0, n; done < length; done += n)
				if ((n = f.Read(data, done, length - done)) <= 0)
					throw new EndOfStreamException(name);
			return data;
		}

		private (long at, int length) Find(string name) =>
			entries.TryGetValue(name, out var e) ? e : throw new FileNotFoundException(name + " fehlt in " + Path.GetFileName(File));
	}
}
