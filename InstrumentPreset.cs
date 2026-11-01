using System;

namespace VelocityHub
{
	public class InstrumentPreset
	{
		public string Name;

		public string Underlying;

		public double StrikeInterval;

		public bool IsFuture;

		public string Exchange;

		public int StrikeDecimals;

		public string SymbolPrefix;

		public double ContractMultiplier = 100.0;

		public bool UsesWednesdayExpiry;

		public bool UsesWeeklyExpiry;

		public bool UsesMWFExpiry;

		public static readonly InstrumentPreset[] Presets = new InstrumentPreset[19]
		{
			new InstrumentPreset
			{
				Name = "QQQ",
				Underlying = "QQQ",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0
			},
			new InstrumentPreset
			{
				Name = "SPY",
				Underlying = "SPY",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0
			},
			new InstrumentPreset
			{
				Name = "SPX",
				Underlying = "$SPX",
				StrikeInterval = 5.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				SymbolPrefix = "SPXW",
				ContractMultiplier = 100.0
			},
			new InstrumentPreset
			{
				Name = "NDX",
				Underlying = "$NDX",
				StrikeInterval = 10.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				SymbolPrefix = "NDXP",
				ContractMultiplier = 100.0
			},
			new InstrumentPreset
			{
				Name = "/NQ",
				Underlying = "/NQ",
				StrikeInterval = 10.0,
				IsFuture = true,
				Exchange = "XCME",
				StrikeDecimals = 0,
				ContractMultiplier = 20.0
			},
			new InstrumentPreset
			{
				Name = "/ES",
				Underlying = "/ES",
				StrikeInterval = 5.0,
				IsFuture = true,
				Exchange = "XCME",
				StrikeDecimals = 0,
				ContractMultiplier = 50.0
			},
			new InstrumentPreset
			{
				Name = "/YM",
				Underlying = "/YM",
				StrikeInterval = 50.0,
				IsFuture = true,
				Exchange = "XCME",
				StrikeDecimals = 0,
				ContractMultiplier = 5.0
			},
			new InstrumentPreset
			{
				Name = "DIA",
				Underlying = "DIA",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "XLK",
				Underlying = "XLK",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "NVDA",
				Underlying = "NVDA",
				StrikeInterval = 2.5,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 1,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "MSFT",
				Underlying = "MSFT",
				StrikeInterval = 2.5,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 1,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "AAPL",
				Underlying = "AAPL",
				StrikeInterval = 2.5,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 1,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "UVXY",
				Underlying = "UVXY",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "VIX",
				Underlying = "VIX",
				StrikeInterval = 0.5,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 1,
				SymbolPrefix = "VIXW",
				ContractMultiplier = 100.0,
				UsesWednesdayExpiry = true
			},
			new InstrumentPreset
			{
				Name = "USO",
				Underlying = "USO",
				StrikeInterval = 0.5,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 1,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "XLE",
				Underlying = "XLE",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "XOP",
				Underlying = "XOP",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "OIH",
				Underlying = "OIH",
				StrikeInterval = 1.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 100.0,
				UsesWeeklyExpiry = true
			},
			new InstrumentPreset
			{
				Name = "$TICK/Q",
				Underlying = "$TICK/Q",
				StrikeInterval = 0.0,
				IsFuture = false,
				Exchange = "",
				StrikeDecimals = 0,
				ContractMultiplier = 0.0
			}
		};

		public string GetRtdUnderlying()
		{
			string text = Underlying;
			if (text.StartsWith("$") && text != "$TICK/Q")
			{
				text = text.Substring(1);
			}
			if (!string.IsNullOrEmpty(Exchange))
			{
				return text + ":" + Exchange;
			}
			return text;
		}

		public string GetOptionUnsubscribePrefix()
		{
			if (IsFuture)
			{
				if (Name == "/NQ")
				{
					return "./Q";
				}
				if (Name == "/ES")
				{
					return "./E";
				}
				if (Name == "/YM")
				{
					return "./Y";
				}
				return "./";
			}
			string text = ((!string.IsNullOrEmpty(SymbolPrefix)) ? SymbolPrefix : Underlying);
			if (text.StartsWith("$"))
			{
				text = text.Substring(1);
			}
			switch (text)
			{
			case "SPX":
			case "SPXW":
				return ".SPX";
			case "NDX":
			case "NDXP":
				return ".NDX";
			case "VIX":
			case "VIXW":
				return ".VIX";
			default:
				if (text.Length >= 3)
				{
					return "." + text.Substring(0, 3);
				}
				return "." + text;
			}
		}

		public static InstrumentPreset GetByName(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
			{
				return null;
			}
			if (name.Equals("NQ", StringComparison.OrdinalIgnoreCase))
			{
				name = "/NQ";
			}
			else if (name.Equals("ES", StringComparison.OrdinalIgnoreCase))
			{
				name = "/ES";
			}
			else if (name.Equals("YM", StringComparison.OrdinalIgnoreCase))
			{
				name = "/YM";
			}
			else if (name.Equals("RTY", StringComparison.OrdinalIgnoreCase))
			{
				name = "IWM";
			}
			InstrumentPreset[] presets = Presets;
			foreach (InstrumentPreset instrumentPreset in presets)
			{
				if (instrumentPreset.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || instrumentPreset.Underlying.Equals(name, StringComparison.OrdinalIgnoreCase))
				{
					return instrumentPreset;
				}
			}
			return new InstrumentPreset
			{
				Name = name.ToUpper(),
				Underlying = name.ToUpper(),
				StrikeInterval = 0.0,
				IsFuture = name.StartsWith("/"),
				ContractMultiplier = (name.StartsWith("/") ? 20 : 100),
				UsesWeeklyExpiry = !name.StartsWith("/"),
				StrikeDecimals = 1
			};
		}
	}
}
