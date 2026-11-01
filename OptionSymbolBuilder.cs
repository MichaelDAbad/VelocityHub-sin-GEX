using System;
using System.Collections.Generic;
using System.Globalization;

namespace VelocityHub
{
	public static class OptionSymbolBuilder
	{
		private static readonly Dictionary<int, string> MonthCodes = new Dictionary<int, string>
		{
			{ 1, "F" },
			{ 2, "G" },
			{ 3, "H" },
			{ 4, "J" },
			{ 5, "K" },
			{ 6, "M" },
			{ 7, "N" },
			{ 8, "Q" },
			{ 9, "U" },
			{ 10, "V" },
			{ 11, "X" },
			{ 12, "Z" }
		};

		public static DateTime GetEasternTime()
		{
			try
			{
				return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
			}
			catch
			{
				return DateTime.Now;
			}
		}

		public static DateTime Get0DteExpiration(DateTime now)
		{
			DateTime expDate = now.Date;
			if (now.Hour >= 18)
			{
				expDate = expDate.AddDays(1.0);
			}
			while (expDate.DayOfWeek == DayOfWeek.Saturday || expDate.DayOfWeek == DayOfWeek.Sunday)
			{
				expDate = expDate.AddDays(1.0);
			}
			return expDate;
		}

		public static DateTime GetNextWednesday(DateTime now)
		{
			DateTime expDate = now.Date;
			if (now.Hour >= 18)
			{
				expDate = expDate.AddDays(1.0);
			}
			while (expDate.DayOfWeek != DayOfWeek.Wednesday)
			{
				expDate = expDate.AddDays(1.0);
			}
			return expDate;
		}

		public static DateTime GetNextFriday(DateTime now)
		{
			DateTime expDate = now.Date;
			if (now.Hour >= 18)
			{
				expDate = expDate.AddDays(1.0);
			}
			while (expDate.DayOfWeek != DayOfWeek.Friday)
			{
				expDate = expDate.AddDays(1.0);
			}
			if (expDate.Year == 2026 && expDate.Month == 4 && expDate.Day == 3)
			{
				expDate = expDate.AddDays(-1.0);
			}
			return expDate;
		}

		public static DateTime GetNextMWF(DateTime now)
		{
			DateTime expDate = now.Date;
			if (now.Hour >= 18)
			{
				expDate = expDate.AddDays(1.0);
			}
			while (expDate.DayOfWeek != DayOfWeek.Monday && expDate.DayOfWeek != DayOfWeek.Wednesday && expDate.DayOfWeek != DayOfWeek.Friday)
			{
				expDate = expDate.AddDays(1.0);
			}
			if (expDate.Year == 2026 && expDate.Month == 4 && expDate.Day == 3)
			{
				expDate = expDate.AddDays(-1.0);
			}
			return expDate;
		}

		public static DateTime GetExpiration(InstrumentPreset preset, DateTime now, int n = 0)
		{
			DateTime current = now;
			for (int i = 0; i <= n; i++)
			{
				if (preset.UsesWednesdayExpiry)
				{
					current = GetNextWednesday(current);
				}
				else if (preset.UsesWeeklyExpiry)
				{
					current = GetNextFriday(current);
				}
				else
				{
					current = ((!preset.UsesMWFExpiry) ? Get0DteExpiration(current) : GetNextMWF(current));
				}
				if (i < n)
				{
					current = current.AddDays(1.0);
				}
			}
			return current;
		}

		public static double CalcATM(double price, double interval)
		{
			if (interval == 0.0)
			{
				return Math.Round(price, MidpointRounding.AwayFromZero);
			}
			return Math.Round(price / interval, MidpointRounding.AwayFromZero) * interval;
		}

		private static bool IsLastBusinessDayOfMonth(DateTime date)
		{
			DateTime nextDay = date.AddDays(1.0);
			while (nextDay.Month == date.Month)
			{
				if (nextDay.DayOfWeek != DayOfWeek.Saturday && nextDay.DayOfWeek != DayOfWeek.Sunday)
				{
					return false;
				}
				nextDay = nextDay.AddDays(1.0);
			}
			return true;
		}

		public static bool IsMonthly(DateTime exp)
		{
			DateTime firstOfMonth = new DateTime(exp.Year, exp.Month, 1);
			int daysUntilFriday = (int)(5 - firstOfMonth.DayOfWeek + 7) % 7;
			DateTime thirdFriday = firstOfMonth.AddDays(daysUntilFriday + 14);
			return exp.Date == thirdFriday.Date;
		}

		public static bool IsVixMonthly(DateTime exp)
		{
			DateTime settlementMonthRef = exp.AddDays(25.0);
			DateTime firstOfNextMonth = new DateTime(settlementMonthRef.Year, settlementMonthRef.Month, 1);
			int daysUntilFriday = (int)(5 - firstOfNextMonth.DayOfWeek + 7) % 7;
			return Math.Abs((firstOfNextMonth.AddDays(daysUntilFriday + 14) - exp).TotalDays - 30.0) < 0.5;
		}

		public static string ComputeEsPrefix(DateTime d)
		{
			string yearSuffix = (d.Year % 100).ToString("D2");
			string monthCode = MonthCodes[d.Month];
			if (IsLastBusinessDayOfMonth(d))
			{
				return "./EW" + monthCode + yearSuffix;
			}
			int dayOfWeek = (int)d.DayOfWeek;
			int weekOfMonth = (int)Math.Ceiling((double)d.Day / 7.0);
			if (dayOfWeek >= 1 && dayOfWeek <= 4)
			{
				char dayCode = (char)(65 + dayOfWeek - 1);
				return $"./E{weekOfMonth}{dayCode}{monthCode}{yearSuffix}";
			}
			return "./EW" + monthCode + yearSuffix;
		}

		public static string ComputeNqPrefix(DateTime d)
		{
			string yearSuffix = (d.Year % 100).ToString("D2");
			string monthCode = MonthCodes[d.Month];
			if (IsLastBusinessDayOfMonth(d))
			{
				return "./QNE" + monthCode + yearSuffix;
			}
			int dayOfWeek = (int)d.DayOfWeek;
			int weekOfMonth = (int)Math.Ceiling((double)d.Day / 7.0);
			if (dayOfWeek >= 1 && dayOfWeek <= 4)
			{
				char dayCode = (char)(65 + dayOfWeek - 1);
				return $"./Q{weekOfMonth}{dayCode}{monthCode}{yearSuffix}";
			}
			return "./QN4" + monthCode + yearSuffix;
		}

		public static string ComputeYmPrefix(DateTime d)
		{
			string yearSuffix = (d.Year % 100).ToString("D2");
			string monthCode = MonthCodes[d.Month];
			if (IsLastBusinessDayOfMonth(d))
			{
				return "./YW" + monthCode + yearSuffix;
			}
			int dayOfWeek = (int)d.DayOfWeek;
			int weekOfMonth = (int)Math.Ceiling((double)d.Day / 7.0);
			if (dayOfWeek >= 1 && dayOfWeek <= 4)
			{
				char dayCode = (char)(65 + dayOfWeek - 1);
				return $"./Y{weekOfMonth}{dayCode}{monthCode}{yearSuffix}";
			}
			return $"./YW{weekOfMonth}{monthCode}{yearSuffix}";
		}

		public static string GetFuturesPrefix(string instrumentName, DateTime expDate)
		{
			return instrumentName switch
			{
				"/NQ" => ComputeNqPrefix(expDate), 
				"/ES" => ComputeEsPrefix(expDate), 
				"/YM" => ComputeYmPrefix(expDate), 
				_ => "", 
			};
		}

		public static string BuildSymbol(InstrumentPreset preset, DateTime expDate, double strike, OptionType optType)
		{
			string optionRight = ((optType == OptionType.Call) ? "C" : "P");
			if (preset.IsFuture)
			{
				string futuresPrefix = GetFuturesPrefix(preset.Name, expDate);
				string strikeStr = ((int)strike).ToString(CultureInfo.InvariantCulture);
				string exchangeSuffix = ((!string.IsNullOrEmpty(preset.Exchange)) ? (":" + preset.Exchange) : "");
				return futuresPrefix + optionRight + strikeStr + exchangeSuffix;
			}
			string expDateStr = expDate.ToString("yyMMdd");
			string formattedStrike = ((preset.StrikeDecimals <= 0 || !(Math.Abs(strike % 1.0) > 0.001)) ? ((int)strike).ToString(CultureInfo.InvariantCulture) : strike.ToString($"F{preset.StrikeDecimals}", CultureInfo.InvariantCulture));
			string symbolRoot = ((!string.IsNullOrEmpty(preset.SymbolPrefix)) ? preset.SymbolPrefix : preset.Underlying);
			if (symbolRoot.StartsWith("$"))
			{
				symbolRoot = symbolRoot.Substring(1);
			}
			if (IsMonthly(expDate))
			{
				if (symbolRoot == "SPXW")
				{
					symbolRoot = "SPX";
				}
				else if (symbolRoot == "NDXP")
				{
					symbolRoot = "NDX";
				}
			}
			if (IsVixMonthly(expDate) && symbolRoot == "VIXW")
			{
				symbolRoot = "VIX";
			}
			return $".{symbolRoot}{expDateStr}{optionRight}{formattedStrike}";
		}

		public static List<OptionContract> GenerateChain(InstrumentPreset preset, DateTime expDate, double atmStrike, int numStrikes)
		{
			List<OptionContract> contracts = new List<OptionContract>();
			HashSet<double> strikes = new HashSet<double>();
			if (preset.StrikeInterval == 0.0)
			{
				int fallbackSpan = Math.Max(numStrikes, 60);
				double[] candidateIntervals = new double[4] { 0.5, 1.0, 2.5, 5.0 };
				foreach (double intervalStep in candidateIntervals)
				{
					for (int j = -fallbackSpan; j <= fallbackSpan; j++)
					{
						double strikeCandidate = Math.Round(atmStrike / 0.5) * 0.5;
						strikeCandidate += (double)j * intervalStep;
						strikes.Add(strikeCandidate);
					}
				}
			}
			else
			{
				for (int k = -numStrikes; k <= numStrikes; k++)
				{
					strikes.Add(atmStrike + (double)k * preset.StrikeInterval);
				}
			}
			foreach (double strike in strikes)
			{
				bool isATM = Math.Abs(strike - atmStrike) < 0.1;
				contracts.Add(new OptionContract
				{
					Symbol = BuildSymbol(preset, expDate, strike, OptionType.Call),
					Strike = strike,
					Type = OptionType.Call,
					IsATM = isATM,
					IsITM = (strike < atmStrike)
				});
				contracts.Add(new OptionContract
				{
					Symbol = BuildSymbol(preset, expDate, strike, OptionType.Put),
					Strike = strike,
					Type = OptionType.Put,
					IsATM = isATM,
					IsITM = (strike > atmStrike)
				});
			}
			return contracts;
		}
	}
}
