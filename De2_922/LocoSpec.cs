//FILE:		LocoSpec.cs

namespace De2_922
{
	/// <summary>Was die Loks dieser Mod voneinander unterscheidet.</summary>
	internal sealed class LocoSpec
	{
		// Anzeigenamen: DE2-920 (Diesel), WE2-920 (Electric), WE2-921 (Battery), WE2-922 (Modern) – unabhängig von den IDs.
		// NIE ändern: Id und V1 stehen im Spielstand bzw. gehen im Multiplayer über die Leitung.
		// Die E-Lok SBB_We2_922 hieß bis 0.01.24 auch im Spiel so, heute ist sie die WE2-920.
		public static readonly LocoSpec Diesel = new("SBB_De2_922", 922001, Names.TypeKey, Names.LiveryKey) { Front = "De2 " };

		public static readonly LocoSpec Electric = new("SBB_We2_922", 922010, Names.ElectricTypeKey, Names.ElectricLiveryKey)
		{
			IsElectric = true, Mass = 40000f, Power = 520000f, Force = 108000f, MotorStrength = 1.08f,
		};

		// Vorbild Ee 922: 44 t, 612 kW, 120 kN Anfahrzugkraft
		public static readonly LocoSpec Battery = new("SBB_We2_922B", 922020, Names.BatteryTypeKey, Names.BatteryLiveryKey)
		{
			Series = "921 ", IsElectric = true, HasBattery = true, Mass = 44000f, Power = 612000f, Force = 120000f, MotorStrength = 1.2f, Rear = -0.848f,
		};

		// Wie die WE2-921, aber mit eigenem Führerstand (zwei Pulte), passendem Aufbau, doppelter Batterie und 48 t (Vorgabe)
		public static readonly LocoSpec Modern = new("SBB_We2_922C", 922030, Names.ModernTypeKey, Names.ModernLiveryKey)
		{
			Series = "922 ", IsElectric = true, HasBattery = true, NewCab = true, Mass = 48000f, Power = 612000f, Force = 120000f, MotorStrength = 1.2f, Rear = -0.848f,
		};

		public readonly string Id, TypeKey, LiveryKey;
		/// <summary>Baureihe an der Stirnseite ("We2 922") und in der UIC-Nummer.</summary>
		public string Front = "We2 ", Series = "920 ";
		public readonly int V1;
		public bool IsElectric, HasBattery, NewCab;
		/// <summary>Masse (kg), Leistung (W), Anfahrzugkraft (N) und Drehmoment je Ampere² gegenüber der DE2.</summary>
		public float Mass, Power, Force, MotorStrength;
		/// <summary>So weit liegt das hintere Ende weiter hinten als bei der DE2 (m, negativ).</summary>
		public float Rear;

		public bool Long => Rear != 0f;

		private LocoSpec(string id, int v1, string typeKey, string liveryKey)
		{
			Id = id;
			V1 = v1;
			TypeKey = typeKey;
			LiveryKey = liveryKey;
		}
	}
}
