//FILE:		WavFile.cs

using System;
using System.IO;
using System.Text;

namespace De2_922
{
	/// <summary>Liest unkomprimierte WAV-Dateien (8/16/24/32 Bit, Mono/Stereo) und schneidet auf den markierten Schleifenbereich.</summary>
	internal sealed class WavFile
	{
		public readonly float[] Samples;
		public readonly int Rate;

		public WavFile(byte[] d)
		{
			if (d.Length < 12 || Tag(d, 0) != "RIFF" || Tag(d, 8) != "WAVE")
				throw new InvalidDataException("keine WAV-Datei");

			int format = 0, channels = 0, bits = 0, start = -1, size = 0;
			long from = 0, to = -1;
			for (int p = 12; p + 8 <= d.Length;)
			{
				string tag = Tag(d, p);
				int len = BitConverter.ToInt32(d, p + 4), b = p + 8;
				if (len < 0 || b + (long)len > d.Length)
					len = d.Length - b;
				if (tag == "fmt " && len >= 16)
				{
					format = BitConverter.ToUInt16(d, b);
					channels = BitConverter.ToUInt16(d, b + 2);
					Rate = BitConverter.ToInt32(d, b + 4);
					bits = BitConverter.ToUInt16(d, b + 14);
					if (format == 0xFFFE && len >= 26)
						format = BitConverter.ToUInt16(d, b + 24);
				}
				else if (tag == "data" && start < 0)
				{
					start = b;
					size = len;
				}
				else if (tag == "smpl" && len >= 60 && BitConverter.ToInt32(d, b + 28) > 0)
				{
					from = BitConverter.ToUInt32(d, b + 44);
					to = BitConverter.ToUInt32(d, b + 48) + 1L;
				}
				else if (tag == "cue " && to < 0 && len >= 52 && BitConverter.ToInt32(d, b) >= 2)
				{
					// Train Simulator: die ersten beiden Marken sind Anfang und Ende der Schleife
					long a = BitConverter.ToUInt32(d, b + 24), e = BitConverter.ToUInt32(d, b + 48);
					from = Math.Min(a, e);
					to = Math.Max(a, e);
				}
				p = b + len + (len & 1);
			}

			if (start < 0 || channels < 1 || Rate < 1000)
				throw new InvalidDataException("WAV-Daten unvollständig");
			if (!(format == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32)) && !(format == 3 && bits == 32))
				throw new InvalidDataException("komprimierte WAV (Format " + format + ", " + bits + " Bit) – bitte als 16 Bit PCM speichern");

			int step = bits / 8, frame = step * channels, count = size / frame;
			if (to <= from || to > count || to - from < Rate / 20)
			{
				from = 0;
				to = count;
			}
			if (to <= from)
				throw new InvalidDataException("WAV ist leer");
			Samples = new float[to - from];
			for (int i = 0; i < Samples.Length; i++)
			{
				float sum = 0f;
				for (int c = 0; c < channels; c++)
				{
					int o = start + ((int)from + i) * frame + c * step;
					sum += bits switch
					{
						8 => (d[o] - 128) / 128f,
						16 => BitConverter.ToInt16(d, o) / 32768f,
						24 => ((d[o] << 8 | d[o + 1] << 16 | d[o + 2] << 24) >> 8) / 8388608f,
						_ => format == 3 ? BitConverter.ToSingle(d, o) : BitConverter.ToInt32(d, o) / 2147483648f,
					};
				}
				Samples[i] = sum / channels;
			}
		}

		private static string Tag(byte[] d, int p) => Encoding.ASCII.GetString(d, p, 4);
	}
}
