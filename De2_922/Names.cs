//FILE:		Names.cs

using I2.Loc;

namespace De2_922
{
	/// <summary>Anzeigename der Lok im Spiel, passend zur "DE2-480" des Spiels. Eigenname, deshalb in allen Sprachen gleich.</summary>
	internal static class Names
	{
		public const string TypeKey = "de2_922/type";
		// Schilder am Pult der E-Loks (übersetzt, Texte in lang\)
		public const string PantographKey = "we2_922/pantograph", BreakerKey = "we2_922/breaker", VoltsKey = "we2_922/volts",
			MotorAmpsKey = "we2_922/motoramps", LineAmpsKey = "we2_922/lineamps", BatteryKey = "we2_922/battery";

		// Lizenz der WE2-920
		public const string ElectricLicenseKey = "we2_920/license", ElectricLicenseTextKey = "we2_920/license_desc",
			ElectricLicenseItemKey = "we2_920/license_item", ElectricLicenseInfoKey = "we2_920/license_info";

		// Lizenz der WE2-921 (Schlüssel aus der Zeit, als sie noch WE2-922 hieß)
		public const string BatteryLicenseKey = "we2_922/license", BatteryLicenseTextKey = "we2_922/license_desc",
			BatteryLicenseItemKey = "we2_922/license_item", BatteryLicenseInfoKey = "we2_922/license_info";

		// Lizenz der WE2-922
		public const string ModernLicenseKey = "we2_922c/license", ModernLicenseTextKey = "we2_922c/license_desc",
			ModernLicenseItemKey = "we2_922c/license_item", ModernLicenseInfoKey = "we2_922c/license_info";

		public const string DieselLicenseKey = "de2_922/license", DieselLicenseTextKey = "de2_922/license_desc",
			DieselLicenseItemKey = "de2_922/license_item", DieselLicenseInfoKey = "de2_922/license_info";

		public const string LiveryKey = "de2_922/livery";
		public const string ElectricTypeKey = "we2_920/type", ElectricLiveryKey = "we2_920/livery";
		public const string BatteryTypeKey = "we2_922/type", BatteryLiveryKey = "we2_922/livery";
		public const string ModernTypeKey = "we2_922c/type", ModernLiveryKey = "we2_922c/livery";

		/// <summary>Trägt die Namen in die Sprachquelle des Spiels ein (mehrfacher Aufruf schadet nicht).</summary>
		public static void Ensure()
		{
			LocalizationManager.InitializeIfNeeded();
			if (LocalizationManager.Sources.Count == 0)
				return;
			var source = LocalizationManager.Sources[0];
			Add(source, TypeKey, "DE2-920");
			Add(source, LiveryKey, "DE2-920");
			Add(source, ElectricTypeKey, "WE2-920");
			Add(source, ElectricLiveryKey, "WE2-920");
			Add(source, BatteryTypeKey, "WE2-921");
			Add(source, BatteryLiveryKey, "WE2-921");
			Add(source, ModernTypeKey, "WE2-922");
			Add(source, ModernLiveryKey, "WE2-922");
			Add(source, DieselLicenseKey, "DE2-920");
			Translate(source, DieselLicenseTextKey, "license.de2.text");
			Translate(source, DieselLicenseItemKey, "license.de2.item");
			Translate(source, DieselLicenseInfoKey, "license.de2.info");
			Add(source, ElectricLicenseKey, "WE2-920");
			Translate(source, ElectricLicenseTextKey, "license.we920.text");
			Translate(source, ElectricLicenseItemKey, "license.we920.item");
			Translate(source, ElectricLicenseInfoKey, "license.we920.info");
			Add(source, ModernLicenseKey, "WE2-922");
			Translate(source, ModernLicenseTextKey, "license.we922.text");
			Translate(source, ModernLicenseItemKey, "license.we922.item");
			Translate(source, ModernLicenseInfoKey, "license.we922.info");
			Add(source, BatteryLicenseKey, "WE2-921");
			Translate(source, BatteryLicenseTextKey, "license.text");
			Translate(source, BatteryLicenseItemKey, "license.item");
			Translate(source, BatteryLicenseInfoKey, "license.info");
			Translate(source, PantographKey, "cab.pantograph");
			Translate(source, BreakerKey, "cab.breaker");
			Translate(source, VoltsKey, "cab.volts");
			Translate(source, MotorAmpsKey, "cab.motoramps");
			Translate(source, LineAmpsKey, "cab.lineamps");
			Translate(source, BatteryKey, "cab.battery");
		}

		/// <summary>Alle Sprachen auf einmal: Beim Sprachwechsel tauscht das Spiel die Schilder dann selbst.</summary>
		private static void Translate(LanguageSourceData source, string key, string text)
		{
			Add(source, key, Loc.In("en", text));
			var term = source.GetTermData(key);
			for (int i = 0; i < source.mLanguages.Count; i++)
				term.Languages[i] = Loc.In(source.mLanguages[i].Code, text);
		}

		private static void Add(LanguageSourceData source, string key, string text)
		{
			var term = source.GetTermData(key) ?? source.AddTerm(key, eTermType.Text, false);
			if (term.Languages.Length < source.mLanguages.Count)
				System.Array.Resize(ref term.Languages, source.mLanguages.Count);
			for (int i = 0; i < term.Languages.Length; i++)
				term.Languages[i] = text;
		}
	}
}
