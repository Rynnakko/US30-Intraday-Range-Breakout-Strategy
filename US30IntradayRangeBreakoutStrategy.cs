// =====================================================================================
//  US30 Intraday Range Breakout Strategy  -  cTrader cBot (C#, cAlgo API)
//  Release 0.1
//
//  THE IDEA
//  Each trading day the bot measures the highest and the lowest price of the US30
//  index CFD during a fixed morning window (the zone). When the window has closed it
//  places a buy stop above the zone and a sell stop below it. The first order to fill
//  is the day's trade and the other is cancelled. If that trade is stopped out, a
//  larger recovery trade in the opposite direction tries to win the loss back. Take
//  profits are set in proportion to the zone's height, and trades still open are
//  closed at the end of the session.
//  On top of this, dozens of optional skip filters (the D-rules) can keep the bot out
//  of the market on chosen days: economic releases and central-bank events, holidays,
//  volatility spikes, bond-yield and macro moves, moves in other markets, unusual
//  zones and streaks.
//
//  THE SETTINGS ARE INTENTIONALLY BLANK
//  Every number in the settings is zero, every switch is off and every text field is
//  empty: this file shows the strategy's structure without its tuned values. Enter
//  your own values and test them thoroughly before any use. While a core setting is
//  blank or impossible the bot places no orders: a start-up check writes each such
//  setting to the log and sends an alert. The built-in date lists of the private
//  version (its own trading days, research results and market-data back-ups) are
//  empty here as well.
//
//  ABOUT THIS VERSION
//  It is the bot as it is today. Its known issues and limits are listed in the
//  README - read them before any use.
//
//  DISCLAIMER
//  For education and research only - not financial advice. Trading leveraged products
//  such as CFDs carries a high risk of losing money. Use entirely at your own risk.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using cAlgo.API;

[Robot(TimeZone = TimeZones.GTBStandardTime, AccessRights = AccessRights.FullAccess)]
public class US30IntradayRangeBreakoutStrategy : Robot
{

    [Parameter("Use Trading Days List  (Yes = trade only the dates in the built-in list)", Description = "When on, the bot trades only on the dates in its built-in trading-days list and ignores the skip filters. The list is empty in this public version, so with this on the bot does not trade.", DefaultValue = false, Group = "Trading Days List")]
    public bool UseWhitelist { get; set; }

    [Parameter("Margin-Aware Sizing Mode  (-1=Disabled 0=Off 1=On)", Description = "Reduces the order sizes when the account's free margin would not cover the planned normal and recovery orders.", DefaultValue = 0, Group = "Margin Safety")]
    public int MarginAwareSizingMode { get; set; }

    [Parameter("Margin Safety Buffer %", Description = "Share of the free margin held back when margin-aware sizing is on.", DefaultValue = 0.0, Group = "Margin Safety")]
    public double MarginSafetyBufferPct { get; set; }

    [Parameter("Normal Trade Risk ($)", Description = "Money risked on the day's normal (first) trade. The lot size follows from this amount and the distance to the stop loss.", DefaultValue = 0.0, Group = "Risk")]
    public double NormRisk { get; set; }

    [Parameter("Risk Mode  (1=Simple 2=PipValueAware 3=FixedLots)", Description = "How the normal lot size is worked out: from the risk amount and the zone, also using the symbol's pip value, or a fixed lot size taken from the minimum-lots setting.", DefaultValue = 0, Group = "Risk")]
    public int RiskMode { get; set; }

    [Parameter("Recovery Multiplier (x normal lots)", Description = "Size of the recovery trade as a multiple of the normal trade's lots.", DefaultValue = 0, Group = "Risk")]
    public int RecovMultiplier { get; set; }

    [Parameter("Max Normal Lots Per Trade  (0=uncapped)", Description = "Upper limit for the normal trade's lots; zero means no limit.", DefaultValue = 0, Group = "Risk")]
    public int MaxLots { get; set; }

    [Parameter("Min Normal Lots Per Trade  (0=no minimum)", Description = "Lower limit for the normal trade's lots; zero means no minimum. Also the fixed size in the fixed-lots risk mode.", DefaultValue = 0.0, Group = "Risk")]
    public double MinNormalLots { get; set; }

    [Parameter("Single-Date Override - Zone Range  (0=use bars)", Description = "For one historical date whose one-minute data is incomplete: a zone height to use instead of the bars (zero = use the bars).", DefaultValue = 0.0, Group = "Date Overrides")]
    public double Jan2RangeOverride { get; set; }

    [Parameter("Single-Date Override - Zone Start Hour", Description = "For one historical date whose one-minute data is incomplete: the zone's start hour on that date.", DefaultValue = 0, Group = "Date Overrides")]
    public int Jan2StartHour { get; set; }

    [Parameter("Single-Date Override - Zone Start Minute", Description = "For one historical date whose one-minute data is incomplete: the zone's start minute on that date.", DefaultValue = 0, Group = "Date Overrides")]
    public int Jan2StartMin { get; set; }

    [Parameter("Single-Date Override - Zone End Hour", Description = "For one historical date whose one-minute data is incomplete: the zone's end hour on that date.", DefaultValue = 0, Group = "Date Overrides")]
    public int Jan2EndHour { get; set; }

    [Parameter("Single-Date Override - Zone End Minute", Description = "For one historical date whose one-minute data is incomplete: the zone's end minute on that date.", DefaultValue = 0, Group = "Date Overrides")]
    public int Jan2EndMin { get; set; }

    [Parameter("Single-Date Override - Zone High  (0=use bars)", Description = "For one historical date whose one-minute data is incomplete: a zone high to use instead of the bars (zero = use the bars).", DefaultValue = 0.0, Group = "Date Overrides")]
    public double Jan2ZoneHigh { get; set; }

    [Parameter("Single-Date Override - Zone Low  (0=use bars)", Description = "For one historical date whose one-minute data is incomplete: a zone low to use instead of the bars (zero = use the bars).", DefaultValue = 0.0, Group = "Date Overrides")]
    public double Jan2ZoneLow { get; set; }

    [Parameter("Normal Entry Offset (pts)", Description = "Points beyond the zone high or low at which the normal buy stop or sell stop is placed.", DefaultValue = 0.0, Group = "Spread — Normal")]
    public double NormEntryOffset { get; set; }

    [Parameter("Normal SL Offset (pts)", Description = "Points beyond the opposite zone edge at which the normal trade's stop loss sits.", DefaultValue = 0.0, Group = "Spread — Normal")]
    public double NormSLOffset { get; set; }

    [Parameter("Recovery Entry Offset (pts)", Description = "Points beyond the zone edge at which the recovery stop order (the reverse trade) is placed.", DefaultValue = 0.0, Group = "Spread — Recovery")]
    public double RecovEntryOffset { get; set; }

    [Parameter("Recovery SL Offset (pts)", Description = "Points beyond the other zone edge at which the recovery trade's stop loss sits.", DefaultValue = 0.0, Group = "Spread — Recovery")]
    public double RecovSLOffset { get; set; }

    [Parameter("Recovery SL Spread Buffer (pts added to SL offset for bid-ask protection, 0=none)", Description = "Extra points added to the recovery stop loss to allow for the bid-ask spread (zero = none).", DefaultValue = 0.0, Group = "Spread — Recovery")]
    public double RecovSLSpreadBuffer { get; set; }

    [Parameter("Normal TP K", Description = "The normal trade's take profit as a multiple of the zone's height.", DefaultValue = 0.0, Group = "TP")]
    public double NormTPK { get; set; }

    [Parameter("Recovery TP K", Description = "The recovery trade's take profit as a multiple of the zone's height.", DefaultValue = 0.0, Group = "TP")]
    public double RecovTPK { get; set; }

    [Parameter("Use Bar-Close Take Profit  (strict, no wick fills)", Description = "Take profit only when a candle closes beyond the target, so a brief wick does not close the trade.", DefaultValue = false, Group = "TP")]
    public bool UseBarCloseTakeProfit { get; set; }

    [Parameter("Min Zone Coverage %  (0=off)", Description = "Skips the day when too few of the zone window's one-minute bars exist (protects against gaps in the data). Zero turns the check off.", DefaultValue = 0, Group = "Session")]
    public int MinZoneCoveragePct { get; set; }

    [Parameter("Fed Speaker CSV Path  (path to fed_speakers.csv — leave blank to disable)", Description = "Full local path to the fed_speakers.csv file written by the companion Python script (fed_calendar_updater.py).", DefaultValue = "", Group = "Live Calendar")]
    public string FedSpeakerCsvPath { get; set; }

    [Parameter("Fed Chair CSV Path  (path to fed_chair_speeches.csv — leave blank to disable)", Description = "Full local path to the fed_chair_speeches.csv file written by the companion Python script (fed_calendar_updater.py).", DefaultValue = "", Group = "Live Calendar")]
    public string FedChairCsvPath { get; set; }

    [Parameter("Finnhub API Key  (leave blank to use hardcoded dates only)", DefaultValue = "", Group = "Live Calendar")]
    public string FinnhubApiKey { get; set; }

    [Parameter("RapidAPI Key — Trader Calendar  (leave blank to use hardcoded dates only)", Description = "Free tier, separate from and independent of the existing paid Finnhub economic-calendar subscription.", DefaultValue = "", Group = "Live Calendar")]
    public string RapidApiKey { get; set; }

    [Parameter("RapidAPI Key — Economic Calendar API  (leave blank to use hardcoded dates only)", Description = "Origin: found while researching a live-detection source for D61's CPI surprise data (actual vs. forecast) — separate from the RapidApiKey above (Trader Calendar), which does not include these numeric fields.", DefaultValue = "", Group = "Live Calendar")]
    public string EconCalendarApiKey { get; set; }

    [Parameter("Econ Calendar API — Max Consecutive Retries Before Alert", Description = "Origin: found while verifying D113a/D113b's own live data path — the Econ Calendar CPI fetch (unlike Finnhub's own calendar) originally had no retry at all; a single failed attempt at rollover meant no CPI data for the rest of that day, with no way to self-recover.", DefaultValue = 0, Group = "Live Calendar")]
    public int EconCalendarMaxRetries { get; set; }

    [Parameter("Econ Calendar API — Manual Retry Trigger (set true, then false, to force a retry now)", Description = "Set this to TRUE, then back to FALSE, to immediately reset the automated retry count and force a fresh fetch attempt on the very next tick — bypassing EconCalendarMaxRetries's own daily cap.", DefaultValue = false, Group = "Live Calendar")]
    public bool EconCalendarManualRetryTrigger { get; set; }

    [Parameter("Econ Calendar API — Manual Retry Minimum Cooldown (minutes)", Description = "MINIMUM TIME BETWEEN HONORED USES of EconCalendarManualRetryTrigger above.", DefaultValue = 0, Group = "Live Calendar")]
    public int EconCalendarManualRetryMinCooldownMinutes { get; set; }

    [Parameter("Calendar Fetch Days Ahead", DefaultValue = 0, Group = "Live Calendar")]
    public int CalendarDaysAhead { get; set; }

    [Parameter("FRED API Key  (free at fred.stlouisfed.org/docs/api/)", Description = "Your FRED API key from the St.", DefaultValue = "", Group = "FRED API")]
    public string FredApiKey { get; set; }

    [Parameter("FRED US 10-Year Treasury Series ID", Description = "FRED series code for US 10-Year Treasury yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredUS10YSeries { get; set; }

    [Parameter("FRED US 5-Year Treasury Series ID", Description = "FRED series code for US 5-Year Treasury yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredUS5YSeries { get; set; }

    [Parameter("FRED US 30-Year Treasury Series ID", Description = "FRED series code for US 30-Year Treasury yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredUS30YSeries { get; set; }

    [Parameter("FRED UK 10-Year Gilt Series ID", Description = "FRED series code for UK 10-Year Gilt yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredUK10YSeries { get; set; }

    [Parameter("FRED UK 30-Year Gilt Series ID", Description = "FRED series code for UK long-maturity Gilt yield.", DefaultValue = "", Group = "FRED API")]
    public string FredUK30YSeries { get; set; }

    [Parameter("FRED Germany 10-Year Bund Series ID", Description = "FRED series code for German 10-Year Bund yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredDE10YSeries { get; set; }

    [Parameter("FRED Germany 30-Year Bund Series ID", Description = "FRED series code for German long-maturity Bund yield.", DefaultValue = "", Group = "FRED API")]
    public string FredDE30YSeries { get; set; }

    [Parameter("FRED US 2-Year Treasury Series ID", Description = "FRED series code for US 2-Year Treasury yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredUS2YSeries { get; set; }

    [Parameter("US Treasury XML Feed Fallback  (0=Off  1=On, no API key needed)", Description = "Free — no API key required.", DefaultValue = 0, Group = "FRED API")]
    public int UseTreasuryXmlFallback { get; set; }

    [Parameter("FRED UK 2-Year Gilt Series ID", Description = "FRED series code for UK 2-Year Gilt yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredUK2YSeries { get; set; }

    [Parameter("FRED Germany 2-Year Schatz Series ID", Description = "FRED series code for German 2-Year Schatz yield rate.", DefaultValue = "", Group = "FRED API")]
    public string FredDE2YSeries { get; set; }

    [Parameter("FRED Credit Spread Series ID", Description = "FRED series for D53 credit spread monitoring.", DefaultValue = "", Group = "FRED API")]
    public string FredCreditSpreadSeries { get; set; }

    [Parameter("FRED Financial Stress Index Series ID", Description = "Louis Fed Financial Stress Index (D57).", DefaultValue = "", Group = "FRED API")]
    public string FredSTLFSISeries { get; set; }

    [Parameter("FRED AMERIBOR Series ID  (D58 — FRED's id: AMERIBOR)", Description = "FRED series for AMERIBOR — the primary signal for D58.", DefaultValue = "", Group = "FRED API")]
    public string FredAMERIBORSeries { get; set; }

    [Parameter("FRED SOFR Overnight Series ID  (D58 — FRED's id: SOFR)", Description = "FRED series for overnight SOFR — the secured baseline in D58.", DefaultValue = "", Group = "FRED API")]
    public string FredSOFROvernightSeries { get; set; }

    [Parameter("FRED PPI Final Demand Series ID  (D61 — FRED's id: PPIFID)", Description = "FRED series for Producer Price Index: Final Demand, used by D61.", DefaultValue = "", Group = "FRED API")]
    public string FredPPISeries { get; set; }

    [Parameter("FRED Fed Funds Rate Series ID  (D61 — FRED's id: DFEDTARU)", Description = "FRED series for the Federal Funds target rate, used by D61.", DefaultValue = "", Group = "FRED API")]
    public string FredFedFundsSeries { get; set; }

    [Parameter("FRED Longer-Run Neutral Rate Series ID  (D61 — FRED's id: FEDTARMDLR)", Description = "FRED series for the FOMC's own published longer-run neutral rate estimate, used by D61.", DefaultValue = "", Group = "FRED API")]
    public string FredNeutralRateSeries { get; set; }

    [Parameter("FRED — BOJ Policy Rate Series", Description = "FRED series ID for the Bank of Japan central bank policy rate.", DefaultValue = "", Group = "FRED API")]
    public string FredBOJRateSeries { get; set; }

    [Parameter("ECB DE30Y Series Key  (no API key needed)", Description = "ECB data portal series key for daily German 30-year Bund yield.", DefaultValue = "", Group = "FRED API")]
    public string EcbDE30YKey { get; set; }

    [Parameter("Bundesbank DE30Y Series Key  (no API key needed)", Description = "Bundesbank sdmx API key for daily German 30-year Bund yield.", DefaultValue = "", Group = "FRED API")]
    public string BundesbankDE30YKey { get; set; }

    [Parameter("BoE UK30Y Series Code", Description = "Bank of england iadb series code used for UK 30-year Gilt yield.", DefaultValue = "", Group = "FRED API")]
    public string BoEUK30YCode { get; set; }

    [Parameter("BoE UK10Y Series Code  (CONFIRMED — IUDMNPY)", Description = "Bank of england iadb series code for daily UK 10-year Gilt yield.", DefaultValue = "", Group = "FRED API")]
    public string BoEUK10YCode { get; set; }

    [Parameter("BoE UK5Y Series Code  (CONFIRMED — IUDSNPY; substitutes for unavailable UK2Y)", Description = "Bank of england iadb series code for daily UK 5-year Gilt yield.", DefaultValue = "", Group = "FRED API")]
    public string BoEUK5YCode { get; set; }

    [Parameter("ECB DE10Y Series Key  (no API key needed)", Description = "ECB data portal series key for daily German 10-year Bund yield.", DefaultValue = "", Group = "FRED API")]
    public string EcbDE10YKey { get; set; }

    [Parameter("ECB DE2Y Series Key  (no API key needed)", Description = "ECB data portal series key for daily German 2-year Schatz yield.", DefaultValue = "", Group = "FRED API")]
    public string EcbDE2YKey { get; set; }

    [Parameter("Health Report Hour", DefaultValue = 0, Group = "Live Calendar")]
    public int HealthCheckHour { get; set; }
    [Parameter("Health Report Minute (EET)", DefaultValue = 0, Group = "Live Calendar")]
    public int HealthCheckMin { get; set; }

    [Parameter("Morning Re-fetch Hour", DefaultValue = 0, Group = "Live Calendar")]
    public int MorningFetchHour { get; set; }
    [Parameter("Morning Re-fetch Minute (EET)", DefaultValue = 0, Group = "Live Calendar")]
    public int MorningFetchMin { get; set; }

    [Parameter("D1 — FOMC Announcement Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the day of an FOMC rate decision announcement.", DefaultValue = 0, Group = "D-Rules")]

    public int FOMCAnnouncementMode { get; set; }

    [Parameter("D1a — FOMC + Wide Zone N% (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D1aFomcWideZoneMode { get; set; }

    [Parameter("D1a — Zone Range Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D1aZoneRangeMin { get; set; }

    [Parameter("D1b — FOMC + Calm VIX + QQQ & Dow Rally (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D1bFomcCalmRallyMode { get; set; }

    [Parameter("D1b — VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D1bVixCeiling { get; set; }

    [Parameter("D1b — QQQ N-Day Rise Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D1bQqqRiseMin { get; set; }

    [Parameter("D1b — Dow N-Day Rise Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D1bDowRiseMin { get; set; }

    [Parameter("D1c — FOMC Two-Tier: D1a OR D1b (-1=Disabled 0=Off 1=On)", Description = "Skips an FOMC day if EITHER the D1a wide-zone condition OR the D1b calm-VIX-rally condition holds.", DefaultValue = 0, Group = "D-Rules")]
    public int D1cFomcTwoTierMode { get; set; }

    [Parameter("D1d — FOMC + Calm VIX + QQQ Rally only (-1=Disabled 0=Off 1=On)", Description = "Kept in the code for reference and comparison against D1b.", DefaultValue = 0, Group = "D-Rules")]
    public int D1dFomcCalmQqqOnlyMode { get; set; }

    [Parameter("D1e — FOMC + Wide Zone N% strict (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D1eFomcStrictZoneMode { get; set; }

    [Parameter("D1e — Zone Range Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D1eZoneRangeMin { get; set; }

    [Parameter("D2 — Day-After FOMC Rate-Change Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "For maximum protection on rate-change days, enable this.", DefaultValue = 0, Group = "D-Rules")]
    public int FOMCDayAfterRateChangeMode { get; set; }

    [Parameter("D2a — Day After Rate-Change FOMC + Wide Zone (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D2aRateChangeWideZoneMode { get; set; }

    [Parameter("D2a — Zone Range Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D2aZoneRangeMin { get; set; }

    [Parameter("D2b — Day After Hold FOMC + Zone N% (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D2bHoldZoneMode { get; set; }

    [Parameter("D2b — Zone Range Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D2bZoneRangeMin { get; set; }

    [Parameter("D2c — Day After Hold FOMC + Zone N% (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D2cHoldZoneMode { get; set; }

    [Parameter("D2c — Zone Range Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D2cZoneRangeMin { get; set; }

    [Parameter("D2d — Day After FOMC, Both Halves Sharpened (-1=Disabled 0=Off 1=On)", Description = "Uses those rules' own thresholds, so it works whether or not they are themselves enabled.", DefaultValue = 0, Group = "D-Rules")]
    public int D2dBothHalvesMode { get; set; }

    [Parameter("D2e — Irregular Fed Action (FRED) Alert + Skip (-1=Disabled 0=Off 1=On)", Description = "A scheduled FOMC meeting ends on a Wednesday and its new rate takes effect on the Thursday.", DefaultValue = 0, Group = "D-Rules")]
    public int D2eIrregularFedActionMode { get; set; }

    [Parameter("D2e — Trading Days to Skip After the New Rate Takes Effect", Description = "How many trading days D2e skips after the date an irregular rate change took effect.", DefaultValue = 0, Group = "D-Rules")]
    public int D2eSkipDaysAfter { get; set; }

    [Parameter("D2f — Day After SEP Meeting + Big Nasdaq Move (-1=Disabled 0=Off 1=On)", Description = "FULLY AUTOMATIC: an SEP meeting is recognised as an FOMC meeting in March, June, September or December that falls on a WEDNESDAY.", DefaultValue = 0, Group = "D-Rules")]
    public int D2fSepNasdaqMoveMode { get; set; }

    [Parameter("D2f — Minimum Meeting-Day QQQ Move %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D2fQqqMoveMin { get; set; }

    [Parameter("D2g — Day After FOMC, Full Coverage Set (-1=Disabled 0=Off 1=On)", Description = "D2c and D2d are already contained in these.", DefaultValue = 0, Group = "D-Rules")]
    public int D2gFullCoverageMode { get; set; }

    [Parameter("D2h — Day After Irregular (Non-Wednesday) FOMC Meeting (-1=Disabled 0=Off 1=On)", Description = "Every scheduled meeting ends on a Wednesday, so this catches emergency and rescheduled meetings automatically.", DefaultValue = 0, Group = "D-Rules")]
    public int D2hIrregularMeetingMode { get; set; }
    [Parameter("D2 — Day-After FOMC No-Change Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skips the day after EVERY hold (no rate change) FOMC meeting, unconditionally.", DefaultValue = 0, Group = "D-Rules")]
    public int FOMCDayAfterNoChangeMode { get; set; }

    [Parameter("D3 — NFP Friday Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the monthly non-farm payrolls (NFP) release day.", DefaultValue = 0, Group = "D-Rules")]
    public int NFPSkipMode { get; set; }

    [Parameter("D4 — CPI Day Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the monthly US CPI (consumer price index) release day.", DefaultValue = 0, Group = "D-Rules")]
    public int CPISkipMode { get; set; }

    [Parameter("D6 — Pre-Holiday Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the last trading day before a US market holiday.", DefaultValue = 0, Group = "D-Rules")]
    public int PreHolidaySkipMode { get; set; }

    [Parameter("D62 — Presidents Day + N Days After Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on US presidents day and the following trading day.", DefaultValue = 0, Group = "D-Rules")]
    public int PresidentsDaySkipMode { get; set; }

    [Parameter("D79 — N Trading Days Before Presidents Day (-1=Disabled 0=Off 1=On)", Description = "Left available for reference.", DefaultValue = 0, Group = "D-Rules")]
    public int D79PrePresidentsDayMode { get; set; }

    [Parameter("D80 — VIX Rapid De-Escalation Guard, Nov/Dec (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D80VixDeclineMode { get; set; }

    [Parameter("D80 — VIX Decline Threshold, points over N days", DefaultValue = 0.0, Group = "D-Rules")]
    public double D80VixDeclinePts { get; set; }

    [Parameter("D81 — Post-Relief-Rally Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D81PostRallySkipMode { get; set; }

    [Parameter("D81 — Post-Rally Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D81PostRallyThresholdPct { get; set; }

    [Parameter("D82 — Post-Rally Compound Guard, N-day + prior decline (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D82PostRallyCompoundMode { get; set; }

    [Parameter("D82 — N-Day Rally Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D82RallyThresholdPct { get; set; }

    [Parameter("D82 — Prior Decline Floor %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D82PriorDeclineFloorPct { get; set; }

    [Parameter("D83 — V-Shaped Intraday Reversal Guard (-1=Disabled 0=Off 1=On)", Description = "Built anyway because the signal is genuinely strong on its own merits: a violent intraday selloff that fully reverses by the close is a real signal of market exhaustion that tends to carry into the next session.", DefaultValue = 0, Group = "D-Rules")]
    public int D83VReversalMode { get; set; }

    [Parameter("D83 — Drop-From-Open Threshold %", Description = "Minimum intraday drop (open to low) for yesterday to qualify as a violent selloff worth checking for a reversal.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D83DropThresholdPct { get; set; }

    [Parameter("D83 — Recovery Floor % (close vs own open)", Description = "Minimum close-vs-own-open for yesterday to count as a full reversal, not just a volatile day.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D83RecoveryFloorPct { get; set; }

    [Parameter("D84 — N-Day Large-Range Streak Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D84StreakSkipMode { get; set; }

    [Parameter("D63 — Election Debate Night Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading the night of a US presidential or vp debate, and the next trading day.", DefaultValue = 0, Group = "D-Rules")]
    public int DebateNightSkipMode { get; set; }

    [Parameter("D63 — Manual Debate Dates  (type future debate dates here yourself — see Description for format)", Description = "Type future debate dates here yourself — no automatic detection.", DefaultValue = "", Group = "D-Rules")]
    public string DebateExtraDates { get; set; }

    [Parameter("D63 — Debate Season Warning: Days Ahead", Description = "How many days before a known debate date the daily health report starts mentioning it.", DefaultValue = 0, Group = "D-Rules")]
    public int D63WarnDaysAhead { get; set; }

    [Parameter("D64 — On/Off  (-1=Disabled  0=Off  1=On — Large Daily Box-Range Move Skip)", DefaultValue = 0, Group = "D-Rules")]
    public int D64LargeMoveSkipMode { get; set; }

    [Parameter("D64 — Box Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D64ThresholdPct { get; set; }

    [Parameter("D64 — Direction  (0=Either direction  1=Rise only  2=Fall only)", Description = "Which direction the window net-moved, for the D64 direction filter.", DefaultValue = 0, Group = "D-Rules")]
    public int D64Direction { get; set; }

    [Parameter("D64 — Skip Days After Trigger  (1 = just the next trading day)", Description = "How many future trading days to skip after a qualifying D64 move.", DefaultValue = 0, Group = "D-Rules")]
    public int D64SkipDaysAfter { get; set; }

    [Parameter("D65 — On/Off  (-1=Disabled  0=Off  1=On — XLV Sector-ETF Large Move Skip)", Description = "Skip future trading days after a large single-day move in XLV (the health care select sector spdr etf).", DefaultValue = 0, Group = "D-Rules")]
    public int D65LargeMoveSkipMode { get; set; }

    [Parameter("D65 — Measurement Method  (0=Close-to-Close  1=Daily Box Range High-Low)", Description = "How XLV's daily move is measured.", DefaultValue = 0, Group = "D-Rules")]
    public int D65MeasurementMethod { get; set; }

    [Parameter("D65 — Move Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D65ThresholdPct { get; set; }

    [Parameter("D65 — Direction  (0=Either direction  1=Rise only  2=Fall only)", Description = "WHICH DIRECTION OF XLV's MOVE COUNTS TOWARD THE D65 THRESHOLD.", DefaultValue = 0, Group = "D-Rules")]
    public int D65Direction { get; set; }

    [Parameter("D65 — Skip Days After Trigger  (1 = just the next trading day)", Description = "How many future trading days to skip after a qualifying D65 move.", DefaultValue = 0, Group = "D-Rules")]
    public int D65SkipDaysAfter { get; set; }

    [Parameter("D65 — XLV Broker Symbol  (tried first)", Description = "Broker symbol for XLV, tried first via standard daily bar loading.", DefaultValue = "", Group = "D-Rules")]
    public string D65Symbol { get; set; }

    [Parameter("D65 — Finnhub Fallback Symbol", DefaultValue = "", Group = "D-Rules")]
    public string D65FinnhubSymbol { get; set; }

    [Parameter("Twelve Data API Key  (third-tier fallback for D23/D60/D65, used only if broker AND Finnhub both fail)", DefaultValue = "", Group = "D-Rules")]
    public string TwelveDataApiKey { get; set; }

    [Parameter("D23/D31 — Twelve Data Fallback Symbol", DefaultValue = "", Group = "D-Rules")]
    public string NasdaqTwelveDataSymbol { get; set; }

    [Parameter("D60 — Twelve Data Fallback Symbol", DefaultValue = "", Group = "D-Rules")]
    public string D60TwelveDataSymbol { get; set; }

    [Parameter("D65 — Twelve Data Fallback Symbol", DefaultValue = "", Group = "D-Rules")]
    public string D65TwelveDataSymbol { get; set; }

    [Parameter("D94 — Broker Symbol for XLU  (try your broker's own naming first)", Description = "Broker symbol for the utilities select sector spdr etf (XLU).", DefaultValue = "", Group = "D-Rules")]
    public string D94Symbol { get; set; }

    [Parameter("D94 — Finnhub Fallback Symbol", DefaultValue = "", Group = "D-Rules")]
    public string D94FinnhubSymbol { get; set; }

    [Parameter("D94 — Twelve Data Fallback Symbol", DefaultValue = "", Group = "D-Rules")]
    public string D94TwelveDataSymbol { get; set; }

    [Parameter("D100 — Broker Symbol for XLF  (try your broker's own naming first)", DefaultValue = "", Group = "D-Rules")]
    public string D100Symbol { get; set; }

    [Parameter("D100 — Finnhub Fallback Symbol for XLF", DefaultValue = "", Group = "D-Rules")]
    public string D100FinnhubSymbol { get; set; }

    [Parameter("D100 — Twelve Data Fallback Symbol for XLF", DefaultValue = "", Group = "D-Rules")]
    public string D100TwelveDataSymbol { get; set; }

    [Parameter("D85 — Sector Rotation + VIX Guard (-1=Disabled 0=Off 1=On)", Description = "Built anyway as deliberate defense-in-depth, same reasoning as D74/D75/D78's mutual overlap.", DefaultValue = 0, Group = "D-Rules")]
    public int D85SectorRotationMode { get; set; }

    [Parameter("D85 — Sector Dispersion Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D85DispersionThresholdPct { get; set; }

    [Parameter("D85 — VIX Floor", Description = "As coded it is YESTERDAY's VIX close.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D85VixFloor { get; set; }

    [Parameter("D85 — Sector Symbols", DefaultValue = "", Group = "D-Rules")]
    public string D85SectorSymbols { get; set; }

    [Parameter("D86 — Consumer Sentiment Low + VIX Guard (-1=Disabled 0=Off 1=On)", Description = "Watches FRED's UMCSENT (University of Michigan Consumer Sentiment) series for a new monthly reading.", DefaultValue = 0, Group = "D-Rules")]
    public int D86SentimentGuardMode { get; set; }

    [Parameter("D86 — VIX Floor", Description = "Minimum VIX close on the release day for D86 to arm its skip window.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D86VixFloor { get; set; }

    [Parameter("D86 — Lookback Years for 'New Low'", Description = "How many trailing years of monthly readings to compare against when deciding whether a new reading counts as a low.", DefaultValue = 0, Group = "D-Rules")]
    public int D86LookbackYears { get; set; }

    [Parameter("D86 — UMCSENT FRED Series ID", DefaultValue = "", Group = "D-Rules")]
    public string D86SeriesId { get; set; }

    [Parameter("D86 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D86BacktestReplayMode { get; set; }

    [Parameter("XLV Move Notice — On/Off  (0=Off  1=On — separate from D65's skip behavior)", Description = "Send a separate alert when XLV moves a large % in a box-like manner, independent of whether D65 itself skips any trading day.", DefaultValue = 0, Group = "D-Rules")]
    public int XLVMoveNoticeMode { get; set; }

    [Parameter("XLV Move Notice — Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double XLVMoveNoticeThresholdPct { get; set; }

    [Parameter("D66 — On/Off  (-1=Disabled  0=Off  1=On — Circuit Breaker Level Skip)", Description = "WHY THIS IS DIFFERENT FROM D64/D65: those rules use a reasoned, estimated threshold calibrated against incomplete data for one specific historical day.", DefaultValue = 0, Group = "D-Rules")]
    public int D66CircuitBreakerMode { get; set; }

    [Parameter("D66 — Trigger Level %", Description = "Minimum intraday drop from yesterday's close to trigger D66.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D66LevelPct { get; set; }

    [Parameter("D66 — Skip Days After Trigger", Description = "How many future trading days to skip after a D66 trigger, on top of today (which is already cancelled same-day).", DefaultValue = 0, Group = "D-Rules")]
    public int D66SkipDaysAfter { get; set; }

    [Parameter("D66a — Circuit Breaker N% variant (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D66aMode { get; set; }
    [Parameter("D66a — Drop Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D66aLevelPct { get; set; }
    [Parameter("D66b — Circuit Breaker N% variant (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D66bMode { get; set; }
    [Parameter("D66b — Drop Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D66bLevelPct { get; set; }

    [Parameter("D73 — On/Off  (-1=Disabled  0=Off  1=On — Intraday Speed-of-Move Recovery Guard)", Description = "Cancels the pending recovery order if price moves too far, too fast from today's own session open — before that recovery can fire.", DefaultValue = 0, Group = "D-Rules")]
    public int D73RecoveryGuardMode { get; set; }

    [Parameter("D73 — Threshold %", Description = "Minimum session move from today's own open (drop for buy, rise for sell) needed to cancel the pending recovery.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D73ThresholdPct { get; set; }

    [Parameter("D74 — VIX Acceleration Guard, Short Window", Description = "This asks 'did VIX get somewhere fast', unlike D27's 'is VIX extreme right now'.", DefaultValue = 0, Group = "D-Rules")]
    public int D74VixAccelMode { get; set; }

    [Parameter("D75 — VIX Acceleration Guard, Long Window", DefaultValue = 0, Group = "D-Rules")]
    public int D75VixAccelMode { get; set; }

    [Parameter("D74/D75 — VIX Acceleration Threshold", Description = "One setting for both rules.", DefaultValue = 0.0, Group = "D-Rules")]
    public double VixAccelThresholdPts { get; set; }

    [Parameter("D77 — Negative Oil Price Guard (-1=Disabled 0=Off 1=On)", Description = "This is a risk-asymmetry decision, same reasoning as the UK recession rule — by the time oil trades negative, several other things have already gone badly wrong simultaneously; the cost of a false-trigger skip is small next to trading through whatever caused a benchmark commodity to go below zero.", DefaultValue = 0, Group = "D-Rules")]
    public int D77OilNegativeMode { get; set; }

    [Parameter("D77 — Oil Broker Symbol", Description = "Broker symbol for WTI crude oil, used as the primary data source for D77.", DefaultValue = "", Group = "D-Rules")]
    public string OilSymbolName { get; set; }

    [Parameter("D77 — Skip Days After Trigger", Description = "Adjust based on your own judgment of how long you want to stay out of the market after a trigger this severe.", DefaultValue = 0, Group = "D-Rules")]
    public int D77SkipDaysAfter { get; set; }

    [Parameter("D78 — Zone-Window Range Guard (-1=Disabled 0=Off 1=On)", Description = "The result is not driven by COVID or by timing artifacts.", DefaultValue = 0, Group = "D-Rules")]
    public int D78ZoneRangeMode { get; set; }

    [Parameter("D78 — Zone-Window Range Threshold %", Description = "Minimum zone-formation-window range (as % of zone open) to skip the day.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D78ZoneRangeThresholdPct { get; set; }

    [Parameter("D67 — On/Off  (-1=Disabled  0=Off  1=SkipAll  2=ListDays — Day After Triple Witching)", Description = "STANDARD CONVENTION — same as every other D-rule: 1 = the skip condition is active, 0 = it is not.", DefaultValue = 0, Group = "D-Rules")]
    public int D67DayAfterTWSkipMode { get; set; }

    [Parameter("D68 — On/Off  (-1=Disabled  0=Off=SKIP triple witching  1=On=ALLOW trading on it  2=ListDays)", DefaultValue = 0, Group = "D-Rules")]
    public int D68TripleWitchingMode { get; set; }

    [Parameter("Triple Witching Notice — On/Off  (0=Off  1=On — separate from D67/D68's skip behavior)", Description = "Its only job is to tell you a triple-witching date is approaching or has arrived, so you're aware regardless of how D67/D68 are configured.", DefaultValue = 0, Group = "D-Rules")]
    public int TripleWitchingNoticeMode { get; set; }

    [Parameter("D69 — On/Off  (-1=Disabled  0=Off  1=On — Zone-Formation Range % Skip)", Description = "Skip trading if the zone-formation range (zone high minus zone low) is too large as a percentage of price.", DefaultValue = 0, Group = "D-Rules")]
    public int D69ZoneRangePctMode { get; set; }

    [Parameter("D69 — Zone Range Threshold %", Description = "Minimum zone-formation range, as a percentage of zone low, to trigger D69.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D69RangePct { get; set; }

    [Parameter("D70 — UK Recession Skip Mode  (-1=Disabled 0=Off 1=SkipAll)", Description = "Skip trading on UK technical recession announcement day and after.", DefaultValue = 0, Group = "D-Rules")]
    public int UKRecessionSkipMode { get; set; }

    [Parameter("D70 — UK Recession Skip Days", Description = "HOW MANY ADDITIONAL TRADING DAYS TO SKIP AFTER THE UK RECESSION ANNOUNCEMENT DAY (not counting the announcement day itself).", DefaultValue = 0, Group = "D-Rules")]
    public int UKRecessionSkipDays { get; set; }

    [Parameter("D70 — UK Recession Dates  (comma-separated yyyy-MM-dd announcement dates)", Description = "Manually-maintained list of UK technical recession announcement dates.", DefaultValue = "", Group = "D-Rules")]
    public string UKRecessionDates { get; set; }

    [Parameter("D71a — FAJO Shock + Volume Confirmation  (-1=Disabled 0=Off 1=On)", Description = "As coded, the COVID crash gives one skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D71aFajoVolumeShockMode { get; set; }

    [Parameter("D71a — Box Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D71aBoxThreshold { get; set; }

    [Parameter("D71a — Trailing N-Day Avg Max %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D71aTrailingAvgMax { get; set; }

    [Parameter("D71a — Day+N Zone-Open Bounce-Back Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D71aDay1BounceBackMax { get; set; }

    [Parameter("D71a — Volume Ratio Minimum", Description = "D71b uses this same value.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D71aVolumeRatioMin { get; set; }

    [Parameter("D71b — FAJO Shock + Volume Confirmation, COVID Window Excluded  (-1=Disabled 0=Off 1=On)", Description = "With D71a ON it never skips a day: every D71b day is also a D71a day, and D71a is checked first.", DefaultValue = 0, Group = "D-Rules")]
    public int D71bFajoVolumeShockCovidExcludedMode { get; set; }

    [Parameter("D72 — FAJO Rule A, Rebuilt  (-1=Disabled  0=Off  1=On)", Description = "REBUILT Rule A with FAJO month filter, moderate-move ceiling, and tightened trailing-calm requirement — replaces this rule's own original, flawed formula entirely (see this parameter's own full code-comment above for the complete rebuild history).", DefaultValue = 0, Group = "D-Rules")]
    public int D72FAJOGapSkipMode { get; set; }

    [Parameter("D72 — Box Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D72BoxThreshold { get; set; }

    [Parameter("D72 — Down-Day Move Floor %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D72C2CFloor { get; set; }

    [Parameter("D72 — Trailing N-Day Avg Max %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D72TrailingAvgMax { get; set; }

    [Parameter("D72 — Day+N Zone-Open Bounce-Back Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D72Day1BounceBackMax { get; set; }

    [Parameter("D7 — Catholic Easter Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading around the catholic/western Easter holiday weekend.", DefaultValue = 0, Group = "D-Rules")]
    public int CatholicEasterSkipMode { get; set; }

    [Parameter("D7a — Easter + Quiet Zone Guard  (-1=Disabled 0=Off 1=On)", Description = "On Easter Monday European exchanges are closed, so the zone barely forms and a breakout from a thin, illiquid zone is not trustworthy.", DefaultValue = 0, Group = "D-Rules")]
    public int D7aEasterQuietZoneMode { get; set; }

    [Parameter("D7a — Zone Range Maximum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D7aZoneRangeMax { get; set; }

    [Parameter("D7b — European Closure + Extreme Zone  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D7bEuClosureExtremeZoneMode { get; set; }

    [Parameter("D7b — Thin Zone Maximum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D7bThinZoneMax { get; set; }

    [Parameter("D7b — Wide Zone Minimum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D7bWideZoneMin { get; set; }

    [Parameter("D7c — European Closure + Thin Zone  (-1=Disabled 0=Off 1=On)", Description = "While D7b is ON, D7c adds no dates of its own.", DefaultValue = 0, Group = "D-Rules")]
    public int D7cEuClosureThinZoneMode { get; set; }

    [Parameter("D7c — Thin Zone Maximum %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D7cThinZoneMax { get; set; }

    [Parameter("D7 EU — London holiday date 1 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate1 { get; set; }
    [Parameter("D7 EU — London holiday date 2 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate2 { get; set; }
    [Parameter("D7 EU — London holiday date 3 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate3 { get; set; }
    [Parameter("D7 EU — London holiday date 4 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate4 { get; set; }
    [Parameter("D7 EU — London holiday date 5 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate5 { get; set; }
    [Parameter("D7 EU — London holiday date 6 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate6 { get; set; }
    [Parameter("D7 EU — London holiday date 7 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate7 { get; set; }
    [Parameter("D7 EU — London holiday date 8 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate8 { get; set; }
    [Parameter("D7 EU — London holiday date 9 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate9 { get; set; }
    [Parameter("D7 EU — London holiday date 10 (yyyy-MM-dd) — check https://www.gov.uk/bank-holidays", Description = "Enter the upcoming dates you see, one per slot.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuExtraHolidayDate10 { get; set; }
    [Parameter("D7 EU — Cancelled regular London holiday 1 (yyyy-MM-dd) — OPTIONAL — https://www.gov.uk/bank-holidays", Description = "Occasionally skipping one extra day is preferred to missing a moved holiday.", DefaultValue = "", Group = "D-Rules")]
    public string D7EuRemovedHolidayDate1 { get; set; }

    [Parameter("D7 EU — Automatic UK bank-holiday feed (0=Off 1=On) — https://www.gov.uk/bank-holidays.json", Description = "Downloads the UK government's official bank-holiday list (https://www.gov.uk/bank-holidays.json) at start-up and every night, and uses its England and Wales dates as D7b/D7c's London closures.", DefaultValue = 0, Group = "D-Rules")]
    public int D7EuGovFeedMode { get; set; }

    [Parameter("D8 — Orthodox Easter Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading around the orthodox Easter holiday weekend.", DefaultValue = 0, Group = "D-Rules")]
    public int OrthodoxEasterSkipMode { get; set; }

    [Parameter("D8 — Box-Range Sub-Rule Mode (0=Off 1=On)", Description = "Turns the box-range sub-rule (below) on or off independently of D8's own SkipAll/ListDays mode.", DefaultValue = 0, Group = "D-Rules")]
    public int D8BoxRangeSubRuleMode { get; set; }

    [Parameter("D8 — Box-Range Sub-Rule Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D8BoxRangeThresholdPct { get; set; }

    [Parameter("D12 — DST Spring Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "SKIP EVERY TRADING DAY INSIDE THE US/EU SPRING GAP — from the Monday after the US switch (second Sunday of March) until the EU switch (last Sunday of March).", DefaultValue = 0, Group = "D-Rules")]
    public int DSTSpringSkipMode { get; set; }

    [Parameter("D13 — DST Autumn Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading during the autumn daylight-saving transition window.", DefaultValue = 0, Group = "D-Rules")]
    public int DSTAutumnSkipMode { get; set; }

    [Parameter("D13 — DST Autumn Window Start Day", Description = "D13 now skips every trading day after the EU switch (last Sunday of October) and before the US switch (first Sunday of November), calculated automatically.", DefaultValue = 0, Group = "D-Rules")]
    public int DSTAutumnStartDay { get; set; }

    [Parameter("D14 — Min Zone Range Points  (skip if ZH-ZL below this, 0=disabled)", Description = "Skip trading if today's zone range (high minus low) is too narrow.", DefaultValue = 0.0, Group = "D-Rules")]
    public double MinZoneRangePts { get; set; }

    [Parameter("D15 — Max Zone Range Points  (skip if ZH-ZL above this, 0=disabled)", Description = "Skip trading if today's zone range (high minus low) is too wide.", DefaultValue = 0.0, Group = "D-Rules")]
    public double MaxZoneRangePts { get; set; }

    [Parameter("D17 — Year-End Break Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading during the year-end/new-year low-liquidity window.", DefaultValue = 0, Group = "D-Rules")]
    public int YearEndSkipMode { get; set; }

    [Parameter("D17 — Year-End Break Start Day", Description = "Day of December when the D17 year-end skip window begins.", DefaultValue = 0, Group = "D-Rules")]
    public int YearEndBreakStartDay { get; set; }

    [Parameter("D17a — December N Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D17aDec31GuardMode { get; set; }

    [Parameter("D17b — December N Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D17bDec16GuardMode { get; set; }

    [Parameter("D17c — December N Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D17cDec20GuardMode { get; set; }

    [Parameter("D17d — Mid-December FOMC/Quad-Witching Window Guard (-1=Disabled 0=Off 1=On)", Description = "See this parameter's own full code-comment above.", DefaultValue = 0, Group = "D-Rules")]
    public int D17dMidDecWindowGuardMode { get; set; }

    [Parameter("D17d — Window Start Day of December", Description = "FIRST DAY OF DECEMBER (inclusive) the D17d window covers.", DefaultValue = 0, Group = "D-Rules")]
    public int D17dWindowStartDay { get; set; }

    [Parameter("D17d — Window End Day of December", Description = "LAST DAY OF DECEMBER (inclusive) the D17d window covers.", DefaultValue = 0, Group = "D-Rules")]
    public int D17dWindowEndDay { get; set; }

    [Parameter("D18 — Powell Speech Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on days when the Fed chair (Powell) gives a non-FOMC public speech or appearance.", DefaultValue = 0, Group = "D-Rules")]
    public int PowellSpeechSkipMode { get; set; }

    [Parameter("D19a — Thanksgiving Wednesday Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the Wednesday before US Thanksgiving.", DefaultValue = 0, Group = "D-Rules")]
    public int ThanksgivingWednesdaySkipMode { get; set; }
    [Parameter("D19b — Black Friday Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the day after US Thanksgiving (black Friday).", DefaultValue = 0, Group = "D-Rules")]
    public int BlackFridaySkipMode { get; set; }

    [Parameter("D20 — Catholic Holy Thursday Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the Thursday before western (catholic) good Friday.", DefaultValue = 0, Group = "D-Rules")]
    public int CatholicHolyThursdaySkipMode { get; set; }

    [Parameter("D21 — Pre-MLK Friday Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the Friday before martin luther king jr.", DefaultValue = 0, Group = "D-Rules")]
    public int PreMLKSkipMode { get; set; }

    [Parameter("D22 — Orthodox Holy Days Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on orthodox good Friday plus the day immediately before it.", DefaultValue = 0, Group = "D-Rules")]
    public int OrthodoxHolyDaysSkipMode { get; set; }

    [Parameter("D23 — Nasdaq Correction Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListPeriods)", DefaultValue = 0, Group = "D-Rules")]
    public int NasdaqCorrectionSkipMode { get; set; }
    [Parameter("D23 — Nasdaq Symbol", DefaultValue = "", Group = "D-Rules")]
    public string NasdaqSymbol { get; set; }
    [Parameter("D23/D31 — Nasdaq Finnhub Fallback Symbol", Description = "REQUIRES FinnhubApiKey to be configured.", DefaultValue = "", Group = "D-Rules")]
    public string NasdaqFinnhubSymbol { get; set; }
    [Parameter("D23 — Nasdaq Drop Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double NasdaqDropThresholdPct { get; set; }
    [Parameter("D23 — Nasdaq Lookback Days", Description = "Number of trading days over which the Nasdaq drop is measured.", DefaultValue = 0, Group = "D-Rules")]
    public int NasdaqDropLookbackDays { get; set; }

    [Parameter("D24 — Inauguration Eve Skip", Description = "Skip trading on the day before a US presidential inauguration.", DefaultValue = 0, Group = "D-Rules")]
    public int InaugurationEveSkip { get; set; }

    [Parameter("D27 — VIX Zone Skip Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListPeriods)", Description = "Master mode for the VIX-during-zone-formation skip rule.", DefaultValue = 0, Group = "D-Rules")]
    public int VIXZoneSkipMode { get; set; }
    [Parameter("D27 — VIX Symbol Name  (at the broker)", Description = "Broker symbol for the VIX index.", DefaultValue = "", Group = "D-Rules")]
    public string VixSymbolName { get; set; }
    [Parameter("D27 — VIX Skip Level", Description = "VIX level above which the bot skips trading during zone formation.", DefaultValue = 0.0, Group = "D-Rules")]
    public double VixSkipLevel { get; set; }

    [Parameter("D28 — September Skip Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListSatOut)", DefaultValue = 0, Group = "D-Rules")]
    public int SeptemberSkipMode { get; set; }

    [Parameter("D29 — Bond Yield Skip  (-1=Disabled 0=Off 1=Enabled)", Description = "Skip trading when a monitored bond yield hits a new 1-year extreme.", DefaultValue = 0, Group = "D-Rules")]
    public int BondYieldSkipEnabled { get; set; }
    [Parameter("D29 — US 10yr Treasury Symbol", Description = "Broker symbol for the US 10-year Treasury (price, not yield directly).", DefaultValue = "", Group = "D-Rules")]
    public string BondUSSymbol { get; set; }
    [Parameter("D29 — UK 10yr Gilt Symbol", Description = "Broker symbol for the UK 10-year Gilt (price, not yield directly).", DefaultValue = "", Group = "D-Rules")]
    public string BondUKSymbol { get; set; }
    [Parameter("D29 — EU Bund 10yr Symbol", Description = "Broker symbol for the German 10-year Bund (price, not yield directly).", DefaultValue = "", Group = "D-Rules")]
    public string BondEUSymbol { get; set; }
    [Parameter("D29 — 1-Year Lookback Bars", Description = "Number of daily bars used to define the '1-year' high/low window.", DefaultValue = 0, Group = "D-Rules")]
    public int BondYearBars { get; set; }
    [Parameter("D29 — Skip Days After Extreme  (stay out N days after detection)", DefaultValue = 0, Group = "D-Rules")]
    public int BondYieldSkipDaysAfter { get; set; }

    [Parameter("D30 — Post-FOMC Skip Days (No Rate Change)", Description = "How many trading days to skip after an FOMC meeting that held rates unchanged.", DefaultValue = 0, Group = "D-Rules")]
    public int FOMCPostSkipNoChange { get; set; }
    [Parameter("D30 — Post-FOMC Skip Days (Rate Change)", Description = "How many trading days to skip after an FOMC meeting that actually changed rates.", DefaultValue = 0, Group = "D-Rules")]
    public int FOMCPostSkipRateChange { get; set; }

    [Parameter("D30b — FOMC Pre-Skip Mode  (-1=Disabled 0=None 1=Day1 2=Day1+Prior 3=ListDays 4=Prior+Day1+Day2)", Description = "Controls skipping trading days before an upcoming FOMC meeting.", DefaultValue = 0, Group = "D-Rules")]
    public int FOMCPreSkipMode { get; set; }

    [Parameter("D31 — Nasdaq N%+ Drop Skip  (-1=Disabled 0=Off 1=Enabled)", DefaultValue = 0, Group = "D-Rules")]
    public int NasdaqDropEnabled { get; set; }
    [Parameter("D31 — Nasdaq Drop Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double NasdaqDrop2DayPct { get; set; }
    [Parameter("D31 — Skip Days After N-Day Drop", Description = "The count includes the day the drop is found (the day after it).", DefaultValue = 0, Group = "D-Rules")]
    public int NasdaqDropSkipDays { get; set; }

    [Parameter("D23 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D23BacktestReplayMode { get; set; }

    [Parameter("D87 — Banking Crash + VIX Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D87BankingCrashVixMode { get; set; }

    [Parameter("D87 — Drop Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D87DropThresholdPct { get; set; }

    [Parameter("D87 — VIX Floor", Description = "Minimum VIX close (on the day being evaluated) for D87's compound condition to trigger, alongside the drop threshold above.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D87VixFloor { get; set; }

    [Parameter("D88 — Banking Crash + Weak Close Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D88BankingWeakCloseMode { get; set; }

    [Parameter("D88 — Drop Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D88DropThresholdPct { get; set; }

    [Parameter("D88 — Close Position Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D88ClosePositionCeiling { get; set; }

    [Parameter("D60 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D60BacktestReplayMode { get; set; }

    [Parameter("D87 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D87BacktestReplayMode { get; set; }

    [Parameter("D88 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D88BacktestReplayMode { get; set; }

    [Parameter("D80 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D80BacktestReplayMode { get; set; }

    [Parameter("D89 — Sustained Crisis Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D89SustainedCrisisMode { get; set; }

    [Parameter("D90 — FOMC Rate-Change Decision Day Guard (-1=Disabled 0=Off 1=On)", Description = "The shared manual fields are how a genuinely upcoming meeting gets covered live: enter its decision-day date there (based on your own FedWatch check) and D90 will apply its own VIX floor to that date exactly as it does for the hardcoded ones.", DefaultValue = 0, Group = "D-Rules")]
    public int D90FomcRateHikeDecisionMode { get; set; }

    [Parameter("D90 — VIX Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D90VixFloor { get; set; }

    [Parameter("D91 — FOMC Rate-Change Day-After Guard (-1=Disabled 0=Off 1=On)", Description = "Built independently of D2 — does not require D2 to be enabled or in any particular mode.", DefaultValue = 0, Group = "D-Rules")]
    public int D91FomcRateHikeDayAfterMode { get; set; }

    [Parameter("D91 — VIX Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D91VixFloor { get; set; }

    [Parameter("D92 — Relief-Rally-In-Crisis Guard (-1=Disabled 0=Off 1=On)", Description = "A relief rally happening DURING an elevated, declining regime, not a genuine turn.", DefaultValue = 0, Group = "D-Rules")]
    public int D92RelieFRallyGuardMode { get; set; }

    [Parameter("D92 — VIX Sustained Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D92VixSustainedFloor { get; set; }

    [Parameter("D92 — VIX Sustained Days", DefaultValue = 0, Group = "D-Rules")]
    public int D92VixSustainedDays { get; set; }

    [Parameter("D92 — Zone-Range Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D92ZoneRangeFloor { get; set; }

    [Parameter("D92 — Trend Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D92TrendCeilingPct { get; set; }

    [Parameter("D92 — Trend Lookback Days", DefaultValue = 0, Group = "D-Rules")]
    public int D92TrendLookbackDays { get; set; }

    [Parameter("D93 — Minimum Activity Guard (-1=Disabled 0=Off 1=On)", Description = "None fall in the spring/autumn clock-change gaps that corrupted D66.", DefaultValue = 0, Group = "D-Rules")]
    public int D93MinActivityGuardMode { get; set; }

    [Parameter("D93 — Zone-Range Ceiling %", Description = "Maximum allowed zone-window range for D93 to fire — must be at or below this value (lower = quieter day).", DefaultValue = 0.0, Group = "D-Rules")]
    public double D93ZoneRangeCeiling { get; set; }

    [Parameter("D94 — Utilities Stress Guard (-1=Disabled 0=Off 1=On)", Description = "This is the only rule in the bot built around bond-proxy sector sensitivity.", DefaultValue = 0, Group = "D-Rules")]
    public int D94UtilitiesStressGuardMode { get; set; }

    [Parameter("D94 — XLU Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D94XluBoxRangeThreshold { get; set; }

    [Parameter("D94 — VIX Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D94VixFloor { get; set; }

    [Parameter("D94 — Trend Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D94TrendCeilingPct { get; set; }

    [Parameter("D94 — Trend Lookback Days", DefaultValue = 0, Group = "D-Rules")]
    public int D94TrendLookbackDays { get; set; }

    [Parameter("D96 — July FOMC Minutes Guard (-1=Disabled 0=Off 1=On)", Description = "Genuinely computed from the bot's existing live FOMC calendar (_allFOMCDates) — correctly identifies future July minutes-release dates automatically, not a frozen historical estimate.", DefaultValue = 0, Group = "D-Rules")]
    public int D96JulyFomcMinutesMode { get; set; }

    [Parameter("D97 — Quarter-End Rebalancing Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D97QuarterEndRebalanceMode { get; set; }

    [Parameter("D97 — Quarter-To-Date Return Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D97QtdReturnThreshold { get; set; }

    [Parameter("D98 — Moderate Acceleration Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D98ModerateAccelGuardMode { get; set; }

    [Parameter("D98 — VIX Acceleration Threshold (pt)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D98VixAccelThreshold { get; set; }

    [Parameter("D98 — Zone-Range Floor %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D98ZoneRangeFloor { get; set; }

    [Parameter("D99 — Tight Consolidation Breakout Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D99BreakoutConsolidationMode { get; set; }

    [Parameter("D99 — Consolidation Lookback Days", Description = "How many prior trading days form the consolidation range that yesterday must break out of.", DefaultValue = 0, Group = "D-Rules")]
    public int D99ConsolidationLookbackDays { get; set; }

    [Parameter("D99 — Consolidation Tightness %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D99ConsolidationTightness { get; set; }

    [Parameter("D100 — Financials-Confirmed Breakout Guard (-1=Disabled 0=Off 1=On)", Description = "Neither D99 nor D100 is claimed as the definitively correct confirming factor; both are offered as independently-reasoned options.", DefaultValue = 0, Group = "D-Rules")]
    public int D100FinancialsBreakoutMode { get; set; }

    [Parameter("D100 — Consolidation Lookback Days", Description = "How many prior trading days form the consolidation range that yesterday must break out of.", DefaultValue = 0, Group = "D-Rules")]
    public int D100ConsolidationLookbackDays { get; set; }

    [Parameter("D100 — Consolidation Tightness %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D100ConsolidationTightness { get; set; }

    [Parameter("D100 — XLF Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D100XlfThreshold { get; set; }

    [Parameter("D101 — Day-of-Week + Financials Confirmed Breakout Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D101DayOfWeekFinancialsMode { get; set; }

    [Parameter("D101 — Consolidation Lookback Days", DefaultValue = 0, Group = "D-Rules")]
    public int D101ConsolidationLookbackDays { get; set; }

    [Parameter("D101 — Consolidation Tightness %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D101ConsolidationTightness { get; set; }

    [Parameter("D101 — XLF Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D101XlfThreshold { get; set; }

    [Parameter("D102 — May CPI Reaction Guard (-1=Disabled 0=Off 1=On)", Description = "Skips today if today is the trading day immediately after a CPI release AND that CPI release date falls within the calendar month of May.", DefaultValue = 0, Group = "D-Rules")]
    public int D102MayCpiReactionMode { get; set; }

    [Parameter("D103 — Low-VIX Day-After-CPI Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D103LowVixDayAfterCpiMode { get; set; }

    [Parameter("D103 — VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D103VixCeiling { get; set; }

    [Parameter("D104 — Minimum Point-Range Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D104MinPointRangeGuardMode { get; set; }

    [Parameter("D104 — Point-Range Ceiling (pts)", Description = "Maximum today's own zone-window point range (not percentage) for D104 to fire.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D104PointRangeCeiling { get; set; }

    [Parameter("D106 — Pre-Jackson-Hole Week Guard (-1=Disabled 0=Off 1=On)", Description = "This plain version is built instead: fully automatic, not dependent on a threshold chosen from so few data points.", DefaultValue = 0, Group = "D-Rules")]
    public int D106JacksonHoleWeekMode { get; set; }

    [Parameter("D106 — Jackson Hole Start Date This Year  (yyyy-MM-dd, leave blank if unused)", Description = "The Jackson Hole Economic Symposium's START date for the CURRENT or upcoming year, once announced by the Kansas City Fed (typically many months ahead).", DefaultValue = "", Group = "D-Rules")]
    public string D106ManualStartDate { get; set; }

    [Parameter("D106 — Jackson Hole End Date This Year  (yyyy-MM-dd, leave blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D106ManualEndDate { get; set; }

    [Parameter("D107 — July NFP Reaction Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D107JulyNfpGuardMode { get; set; }

    [Parameter("D108a — N-Day Peak-to-Trough Decline Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D108DeclineThreshold { get; set; }

    [Parameter("D108a — Fresh Decline + VIX Stress + All-N-Days-Down  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D108aFreshDeclineVixGuardMode { get; set; }

    [Parameter("D108a — VIX Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D108aVixFloor { get; set; }

    [Parameter("D108b — Fresh Decline + VIX Stress  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D108bFreshDeclineVixGuardMode { get; set; }

    [Parameter("D109 — Deep Decline + VIX Stress, Rebuilt  (-1=Disabled  0=Off  1=On)", Description = "REBUILT deep multi-day decline guard with a decision-time-valid VIX confirmation and a down-close requirement — replaces this rule's own original, flawed formula entirely (see this parameter's own full code-comment above for the complete rebuild history).", DefaultValue = 0, Group = "D-Rules")]
    public int D109DeepDeclineGuardMode { get; set; }

    [Parameter("D109 — N-Day Peak-to-Trough Decline Threshold %", Description = "Also reused directly by D109a, since the decline magnitude itself was never independently varied for that narrower variant.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D109DeclineThreshold { get; set; }

    [Parameter("D109 — VIX Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D109VixFloor { get; set; }

    [Parameter("D109b — Deep Decline + VIX Stress + Down-Close + Largest Range  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D109bDeepDeclineVixLargestRangeGuardMode { get; set; }

    [Parameter("D109c — Deep Decline + VIX Stress + Down-Close + Largest Range + VIX New High  (-1=Disabled 0=Off 1=On)", Description = "This is a narrower refinement of D109b, not independent additional coverage.", DefaultValue = 0, Group = "D-Rules")]
    public int D109cDeepDeclineVixNewHighGuardMode { get; set; }

    [Parameter("D109a — Deep Decline + VIX Stress + Down-Close + Q1  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D109aDeepDeclineVixQ1GuardMode { get; set; }

    [Parameter("D110 — All-Months NFP Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D110AllMonthsNfpGuardMode { get; set; }

    [Parameter("D111 — Fresh Yield Spike + 10Y Confirmation Guard, RETIRED (-1=Disabled 0=Off 1=On)", Description = "RETIRED — defaulted to Disabled.", DefaultValue = 0, Group = "D-Rules")]
    public int D111FreshYieldSpikeGuardMode { get; set; }

    [Parameter("D111 — 5-Year Yield Symbol Name", Description = "Broker symbol for the 5-year Treasury yield.", DefaultValue = "", Group = "D-Rules")]
    public string FiveYearYieldSymbolName { get; set; }

    [Parameter("D111 — 5-Year Yield Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D111YieldThreshold { get; set; }

    [Parameter("D111 — Fresh-High Lookback Days", Description = "Yesterday's 5-year yield high must be the highest of this many trailing days for D111 to consider it a genuinely fresh spike.", DefaultValue = 0, Group = "D-Rules")]
    public int D111LookbackDays { get; set; }

    [Parameter("D111 — 10-Year Yield N-Day Rise Threshold (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D111TenYearRiseThreshold { get; set; }

    [Parameter("D111a — Fresh 5Y Close Spike + 10Y Confirmation (Treasury.gov)  (-1=Disabled 0=Off 1=On)", Description = "A separate rule (D111b) is intended for that gap, not yet built.", DefaultValue = 0, Group = "D-Rules")]
    public int D111aFreshCloseVixGuardMode { get; set; }

    [Parameter("D111b — 2Y Rise + 10Y Rise Confirmation (Treasury.gov)  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D111bTwoYearRiseGuardMode { get; set; }

    [Parameter("D111b — 2-Year Rise Window (trading days)", DefaultValue = 0, Group = "D-Rules")]
    public int D111bTwoYearRiseWindowDays { get; set; }

    [Parameter("D111b — 2-Year Rise Threshold (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D111bTwoYearRiseThreshold { get; set; }

    [Parameter("D111b — 10-Year Confirmation Threshold (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D111bTenYearRiseThreshold { get; set; }

    [Parameter("D111c — 2Y+10Y Confirmation + VIX Range Proxy  (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D111cVixRangeProxyGuardMode { get; set; }

    [Parameter("D111c — VIX Intraday Range Floor (%)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D111cVixRangeFloor { get; set; }

    [Parameter("D111d — Fresh Intraday Yield High + 10Y Confirmation (-1=Disabled 0=Off 1=On)", Description = "ORIGIN: restores the ORIGINAL D111 concept — a genuine intraday yield high, not a close-only approximation (D111a) or a correlated proxy (D111c).", DefaultValue = 0, Group = "D-Rules")]
    public int D111dFreshIntradayHighGuardMode { get; set; }

    [Parameter("D111d — Broker Symbol (leave blank until a real Treasury instrument is available)", Description = "Broker symbol for a genuine, tradeable Treasury yield or bond instrument with real intraday data.", DefaultValue = "", Group = "D-Rules")]
    public string D111dSymbolName { get; set; }

    [Parameter("D111d — Fresh-High Lookback Days", Description = "The lookback itself was not varied.", DefaultValue = 0, Group = "D-Rules")]
    public int D111dLookbackDays { get; set; }

    [Parameter("D112 — Rally + 10Y Decline + Prior Pullback Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D112FreshRallyLowVixGuardMode { get; set; }

    [Parameter("D112 — N-Day Peak-to-Trough Rise Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D112RiseThreshold { get; set; }

    [Parameter("D112 — 10-Year Yield Decline Threshold (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D112TenYearDeclineThreshold { get; set; }

    [Parameter("D112 — Prior N-Day Decline Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D112PriorDeclineThreshold { get; set; }

    [Parameter("D112b — Sharp Rally After Genuine Pullback Guard (-1=Disabled 0=Off 1=On)", Description = "See this parameter's own full code-comment above for the complete origin and verification history.", DefaultValue = 0, Group = "D-Rules")]
    public int D112bSharpRallyAfterPullbackGuardMode { get; set; }

    [Parameter("D112b — N-Day Peak-to-Trough Rise Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D112bRiseThreshold { get; set; }

    [Parameter("D112b — Prior N-Day Decline Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D112bPriorDeclineThreshold { get; set; }

    [Parameter("D113 — Day-After Cooling-CPI Guard, RETIRED (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D113CoolingCpiGuardMode { get; set; }

    [Parameter("D113 — YoY Drop Threshold (pp)", Description = "Reused directly by D113b.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D113YoYDropThreshold { get; set; }

    [Parameter("D113a — Cooling CPI + Long Decline Streak Guard (-1=Disabled 0=Off 1=On)", Description = "See this parameter's own full code-comment above for the complete search and verification history, including a direct, honest comparison against its own sibling rule D113b.", DefaultValue = 0, Group = "D-Rules")]
    public int D113aStreakGuardMode { get; set; }

    [Parameter("D113a — YoY Drop Threshold (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D113aYoYDropThreshold { get; set; }

    [Parameter("D113a — Consecutive Decline Streak Threshold (months)", DefaultValue = 0, Group = "D-Rules")]
    public int D113aStreakThreshold { get; set; }

    [Parameter("D113b — Cooling CPI + Low Resulting Level Guard (-1=Disabled 0=Off 1=On)", Description = "ORIGIN: found while searching for a genuine confirming factor alongside D113a (see that parameter's own full code-comment for the shared search history).", DefaultValue = 0, Group = "D-Rules")]
    public int D113bLevelGuardMode { get; set; }

    [Parameter("D113b — Resulting Level Threshold (%)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D113bLevelThreshold { get; set; }

    [Parameter("D114 — N-Day Rally + Quiet Zone + VIX Guard (-1=Disabled 0=Off 1=On)", Description = "SHARPENED: this rule's own original history claimed VIX didn't help — re-checking that specific claim directly found it was WRONG.", DefaultValue = 0, Group = "D-Rules")]
    public int D114FiveDayRallyQuietZoneGuardMode { get; set; }

    [Parameter("D114 — N-Day Peak-to-Trough Rise Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D114RiseThreshold { get; set; }

    [Parameter("D114 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D114ZoneRangeCeiling { get; set; }

    [Parameter("D114 — Yesterday's VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D114VixCeiling { get; set; }

    [Parameter("D115 — N-Day Rally + Quiet Zone + VIX Guard, Safer Variant (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D115FiveDayRallyQuietZoneSaferGuardMode { get; set; }

    [Parameter("D115 — N-Day Peak-to-Trough Rise Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D115RiseThreshold { get; set; }

    [Parameter("D115 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D115ZoneRangeCeiling { get; set; }

    [Parameter("D115 — Yesterday's VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D115VixCeiling { get; set; }

    [Parameter("D115b — Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard (-1=Disabled 0=Off 1=On)", Description = "See this parameter's own full code-comment above for the complete, unusually thorough verification history — this exclusion-band shape was treated with real, explicit suspicion for overfitting risk before being trusted, not accepted at face value.", DefaultValue = 0, Group = "D-Rules")]
    public int D115bExclusionBandGuardMode { get; set; }

    [Parameter("D115b — 10Y Exclusion Band Lower Bound (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D115bExclusionBandLower { get; set; }

    [Parameter("D115b — 10Y Exclusion Band Upper Bound (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D115bExclusionBandUpper { get; set; }

    [Parameter("D116 — FOMC Day1 + Long Streak Guard (-1=Disabled 0=Off 1=On)", Description = "That original search was wrong.", DefaultValue = 0, Group = "D-Rules")]
    public int D116FomcDay1LongStreakGuardMode { get; set; }

    [Parameter("D116 — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D116StreakThreshold { get; set; }

    [Parameter("D117 — Long Streak + Quiet Zone Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D117LongStreakQuietZoneGuardMode { get; set; }

    [Parameter("D117 — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D117StreakThreshold { get; set; }

    [Parameter("D117 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D117ZoneRangeCeiling { get; set; }

    [Parameter("D118 — Long Streak Guard, Standalone (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D118LongStreakGuardMode { get; set; }

    [Parameter("D118 — Consecutive Up-Day Streak Threshold", Description = "MINIMUM CONSECUTIVE UP-DAY STREAK (close above the previous day's close, ending yesterday) FOR D118 TO FIRE — the sole condition for this rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D118StreakThreshold { get; set; }

    [Parameter("D118e — Long Streak + Tech-Sector Confirmation Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D118eTechSectorGuardMode { get; set; }

    [Parameter("D118e — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D118eStreakThreshold { get; set; }

    [Parameter("D118e — XLK Minimum Same-Day Change %", Description = "MINIMUM SAME-DAY PERCENTAGE RISE IN XLK (technology sector) FOR D118e TO FIRE, ON TOP OF THE STREAK CONDITION.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D118eXlkMinChange { get; set; }

    [Parameter("D118e — XLK Broker Symbol", Description = "BROKER SYMBOL FOR XLK (the technology-sector ETF) that D118e needs.", DefaultValue = "", Group = "D-Rules")]
    public string D118eXlkSymbolName { get; set; }

    [Parameter("D118f — Long Streak + Relative Quiet Zone Guard (-1=Disabled 0=Off 1=On)", Description = "Differs from D117, which uses an ABSOLUTE zone-range ceiling — this uses a RELATIVE one, so 'quiet' adapts to the prevailing volatility regime.", DefaultValue = 0, Group = "D-Rules")]
    public int D118fRelativeQuietZoneGuardMode { get; set; }

    [Parameter("D118f — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D118fStreakThreshold { get; set; }

    [Parameter("D118f — Zone-Range Ratio Maximum", DefaultValue = 0.0, Group = "D-Rules")]
    public double D118fZoneRatioMax { get; set; }

    [Parameter("D118f — Zone-Range Averaging Window (days)", Description = "NUMBER OF TRAILING TRADING DAYS used to compute the average zone-range that D118f compares today against.", DefaultValue = 0, Group = "D-Rules")]
    public int D118fZoneAvgWindow { get; set; }

    [Parameter("D118g — Long Streak + Calm Pre-Streak Period Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D118gCalmPreStreakGuardMode { get; set; }

    [Parameter("D118g — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D118gStreakThreshold { get; set; }

    [Parameter("D118g — Pre-Streak Lookback Window (days)", Description = "The window ends the day before the day the streak grew from - one day earlier than 'immediately BEFORE the streak' reads; on these data the days are the same.", DefaultValue = 0, Group = "D-Rules")]
    public int D118gPreStreakWindow { get; set; }

    [Parameter("D118g — Maximum Pre-Streak Down Days", Description = "MAXIMUM NUMBER OF DOWN DAYS allowed within the pre-streak window for D118g to fire — a lower count means the streak emerged from a calmer, more one-directional period.", DefaultValue = 0, Group = "D-Rules")]
    public int D118gMaxDownDays { get; set; }

    [Parameter("D118h — Long Streak + Fading Volume Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D118hFadingVolumeGuardMode { get; set; }

    [Parameter("D118h — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D118hStreakThreshold { get; set; }

    [Parameter("D118h — Volume Ratio Maximum", Description = "MAXIMUM RATIO of yesterday's own TickVolume to its own trailing average TickVolume, for D118h to fire.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D118hVolumeRatioMax { get; set; }

    [Parameter("D118h — Volume Averaging Window (days)", Description = "NUMBER OF TRAILING TRADING DAYS used to compute the average TickVolume that D118h compares yesterday against.", DefaultValue = 0, Group = "D-Rules")]
    public int D118hVolumeAvgWindow { get; set; }

    [Parameter("D119 — Long Streak + Quiet Zone Guard, Extended (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D119LongStreakQuietZoneExtendedGuardMode { get; set; }

    [Parameter("D119 — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D119StreakThreshold { get; set; }

    [Parameter("D119 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D119ZoneRangeCeiling { get; set; }

    [Parameter("D120 — Tech Earnings Day + Long Streak Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D120TechEarningsLongStreakGuardMode { get; set; }

    [Parameter("D120 — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D120StreakThreshold { get; set; }

    [Parameter("D120 — Manual Future Earnings Date 1  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate1 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 2  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate2 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 3  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate3 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 4  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate4 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 5  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate5 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 6  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate6 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 7  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate7 { get; set; }
    [Parameter("D120 — Manual Future Earnings Date 8  (yyyy-MM-dd)", DefaultValue = "", Group = "D-Rules")]
    public string D120ManualEarningsDate8 { get; set; }

    [Parameter("D121 — China Market Shock + VIX/Zone Confirmation Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D121ChinaShockGuardMode { get; set; }

    [Parameter("D121 — China-Market Symbol Name  (broker: confirmed as China50)", Description = "Broker symbol for the China-market instrument.", DefaultValue = "", Group = "D-Rules")]
    public string ChinaShockSymbolName { get; set; }

    [Parameter("D121 — China50 Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D121FxiBoxRangeThreshold { get; set; }

    [Parameter("D121 — Yesterday's VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D121VixCeiling { get; set; }

    [Parameter("D121 — Yesterday's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D121ZoneRangeCeiling { get; set; }

    [Parameter("D122 — Multi-Day Decline + Broad Stress Guard (SOFR variant) (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D122MultiStressGuardMode { get; set; }

    [Parameter("D122 — Down-Streak Threshold (days)", DefaultValue = 0, Group = "D-Rules")]
    public int D122StreakThreshold { get; set; }

    [Parameter("D122 — QQQ Symbol Name  (at the broker)", Description = "Broker symbol for the Nasdaq confirmation piece.", DefaultValue = "", Group = "D-Rules")]
    public string D122QqqSymbolName { get; set; }

    [Parameter("D122 — Yesterday's QQQ Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D122QqqThreshold { get; set; }

    [Parameter("D122 — Yesterday's VIX Threshold", DefaultValue = 0.0, Group = "D-Rules")]
    public double D122VixThreshold { get; set; }

    [Parameter("D122 — Yesterday's SOFR Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D122SofrThreshold { get; set; }

    [Parameter("D123 — China Shock + Rally + Yield + QQQ Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D123ChinaRallyYieldQqqGuardMode { get; set; }

    [Parameter("D123 — China50 Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D123ChinaThreshold { get; set; }

    [Parameter("D123 — Up-Streak Threshold (days)", DefaultValue = 0, Group = "D-Rules")]
    public int D123StreakThreshold { get; set; }

    [Parameter("D123 — Yesterday's 10-Year Yield Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D123TenYearThreshold { get; set; }

    [Parameter("D123 — Yesterday's QQQ Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D123QqqThreshold { get; set; }

    [Parameter("D124 — N-Day Range + Elevated Yield Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D124RangeYieldGuardMode { get; set; }

    [Parameter("D124 — N-Day Peak-to-Trough Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D124RangeThreshold { get; set; }

    [Parameter("D124 — Yesterday's 10-Year Yield Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D124TenYearThreshold { get; set; }

    [Parameter("D125 — CPI Day + Quiet Zone Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D125CpiQuietZoneGuardMode { get; set; }

    [Parameter("D125 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D125ZoneRangeCeiling { get; set; }

    [Parameter("D126 — CPI Day + Quiet Zone + Streak Guard (-1=Disabled 0=Off 1=On)", Description = "Same result on the official Dow closes.", DefaultValue = 0, Group = "D-Rules")]
    public int D126CpiZoneStreakGuardMode { get; set; }

    [Parameter("D126 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D126ZoneRangeCeiling { get; set; }

    [Parameter("D126 — Consecutive Up-Day Streak Threshold", DefaultValue = 0, Group = "D-Rules")]
    public int D126StreakThreshold { get; set; }

    [Parameter("D127 — Standalone Quiet Zone Guard (-1=Disabled 0=Off 1=On)", Description = "The underlying idea — an unusually quiet zone-window session on its own — was then tested standalone and found genuinely strong.", DefaultValue = 0, Group = "D-Rules")]
    public int D127QuietZoneGuardMode { get; set; }

    [Parameter("D127 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D127ZoneRangeCeiling { get; set; }

    [Parameter("D128 — Memorial Day Guard (-1=Disabled 0=Off 1=On)", Description = "Skips today if today is Memorial Day (the last Monday of May), computed algorithmically via the same LastWeekdayOfMonth helper already used by the bot's own US holiday calendar — works correctly for any future year, not a hardcoded date list.", DefaultValue = 0, Group = "D-Rules")]
    public int D128MemorialDayGuardMode { get; set; }

    [Parameter("D129 — Fresh N-Day Decline Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D129Fresh2DayDeclineGuardMode { get; set; }

    [Parameter("D129 — N-Day Decline Threshold %", Description = "The figures below are with the option Off.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D129DeclineThreshold { get; set; }

    [Parameter("D129 — Leave US-holiday bars out of the N-day window  (0=Off  1=On)", Description = "The highs are still the broker's daily highs, not the Dow's official prices.", DefaultValue = 0, Group = "D-Rules")]
    public int D129SkipUsHolidayBarsMode { get; set; }

    [Parameter("D130 — Day Before Independence Day Guard (-1=Disabled 0=Off 1=On)", Description = "Computed each year, not a hardcoded date list.", DefaultValue = 0, Group = "D-Rules")]
    public int D130DayBeforeJuly4thGuardMode { get; set; }

    [Parameter("D131 — Day Before Independence Day + Confirmation Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D131DayBeforeJuly4thConfirmedGuardMode { get; set; }

    [Parameter("D131 — Yesterday's QQQ Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D131QqqThreshold { get; set; }

    [Parameter("D132 — Tech Earnings + Quiet Zone + Moderate Yield Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D132TechEarningsQuietZoneYieldGuardMode { get; set; }

    [Parameter("D132 — Today's Zone-Range Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D132ZoneRangeCeiling { get; set; }

    [Parameter("D132 — Yesterday's 10-Year Yield Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D132TenYearCeiling { get; set; }

    [Parameter("D133 — Tech Earnings + VIX Guard, Simpler Variant (-1=Disabled 0=Off 1=On)", Description = "It reads only the broker's daily VIX bars; where the broker has none it sends a data-missing alert and cannot fire.", DefaultValue = 0, Group = "D-Rules")]
    public int D133TechEarningsVixGuardMode { get; set; }

    [Parameter("D133 — Yesterday's VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D133VixCeiling { get; set; }

    [Parameter("D134 — Oil Shock + Volatile Zone Guard (-1=Disabled 0=Off 1=On)", Description = "KEY DESIGN CHOICE: uses oil's own reaction as an objective proxy, the same general-purpose approach as D65/D121 — not tied to Soleimani specifically, so this should also catch other genuine oil-shock days for unrelated reasons.", DefaultValue = 0, Group = "D-Rules")]
    public int D134OilShockGuardMode { get; set; }

    [Parameter("D134 — Oil Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D134OilBoxRangeThreshold { get; set; }

    [Parameter("D134 — Today's Zone-Range Floor %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D134ZoneRangeFloor { get; set; }

    [Parameter("D135 — Gold Shock + Volatile Zone + Calm-Baseline Guard (-1=Disabled 0=Off 1=On)", Description = "Adding the prior-VIX condition eliminated all of them.", DefaultValue = 0, Group = "D-Rules")]
    public int D135GoldShockGuardMode { get; set; }

    [Parameter("D135 — Gold Symbol Name", Description = "Mirrors VixSymbolName's/OilSymbolName's own pattern — your broker must offer this symbol for D135 to function.", DefaultValue = "", Group = "D-Rules")]
    public string D135GoldSymbolName { get; set; }

    [Parameter("D135 — Gold Box-Range Threshold %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D135GoldBoxRangeThreshold { get; set; }

    [Parameter("D135 — Today's Zone-Range Floor %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D135ZoneRangeFloor { get; set; }

    [Parameter("D135 — Prior N-Day Average VIX Ceiling", DefaultValue = 0.0, Group = "D-Rules")]
    public double D135PriorVixCeiling { get; set; }

    [Parameter("D136 — Last Trading Day of Year + Low-Rate Regime Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D136LastTradingDayLowRateGuardMode { get; set; }

    [Parameter("D136 — Yesterday's 10-Year Yield Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D136TenYearCeiling { get; set; }

    [Parameter("D137 — Last Trading Day of Year + Strong Year + Residual Vol Guard (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D137StrongYearResidualVolGuardMode { get; set; }

    [Parameter("D137 — Yesterday's VIX Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D137VixFloor { get; set; }

    [Parameter("D105 — Day-Before FOMC Rate-Change Guard (-1=Disabled 0=Off 1=On)", Description = "Skips today if today is the trading day immediately before a KNOWN FOMC rate-change decision (not any FOMC meeting — specifically one where the Fed actually changed rates).", DefaultValue = 0, Group = "D-Rules")]
    public int D105DayBeforeRateChangeMode { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 1  (yyyy-MM-dd, blank if unused)", Description = "OPTIONAL: the DECISION DAY date (the actual FOMC announcement day itself, NOT the day before) of a specific upcoming meeting you've judged yourself, based on checking FedWatch or another source.", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate1 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 2  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate2 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 3  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate3 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 4  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate4 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 5  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate5 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 6  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate6 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 7  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate7 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 8  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate8 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 9  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate9 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 10  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate10 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 11  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate11 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 12  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate12 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 13  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate13 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 14  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate14 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 15  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate15 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 16  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate16 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 17  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate17 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 18  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate18 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 19  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate19 { get; set; }

    [Parameter("D105/D90 — Manual FOMC DECISION DAY (not day before!) 20  (yyyy-MM-dd, blank if unused)", DefaultValue = "", Group = "D-Rules")]
    public string D105ManualFomcDecisionDate20 { get; set; }

    [Parameter("D105 — Send FOMC Upcoming Alerts (0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D105SendFomcAlerts { get; set; }

    [Parameter("D105 — Alert Days Ahead", DefaultValue = 0, Group = "D-Rules")]
    public int D105AlertDaysAhead { get; set; }

    [Parameter("D6 Holiday Calendar: Live Validation + Bounded Override (0=Off 1=On)", Description = "You get an alert whenever this happens.", DefaultValue = 0, Group = "D-Rules")]
    public int HolidayCalendarValidationMode { get; set; }

    [Parameter("D89 — VIX Sustained Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D89VixSustainedFloor { get; set; }

    [Parameter("D89 — VIX Sustained Days", DefaultValue = 0, Group = "D-Rules")]
    public int D89VixSustainedDays { get; set; }

    [Parameter("D89 — Zone-Range Floor", DefaultValue = 0.0, Group = "D-Rules")]
    public double D89ZoneRangeFloor { get; set; }

    [Parameter("D89 — Trend Ceiling %", DefaultValue = 0.0, Group = "D-Rules")]
    public double D89TrendCeilingPct { get; set; }

    [Parameter("D89 — Trend Lookback Days", DefaultValue = 0, Group = "D-Rules")]
    public int D89TrendLookbackDays { get; set; }

    [Parameter("D65 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D65BacktestReplayMode { get; set; }

    [Parameter("D74 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D74BacktestReplayMode { get; set; }

    [Parameter("D75 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D75BacktestReplayMode { get; set; }

    [Parameter("D77 — Backtest Historical Replay (-1=Disabled 0=Off 1=On)", DefaultValue = 0, Group = "D-Rules")]
    public int D77BacktestReplayMode { get; set; }

    [Parameter("D32a — Day Before CPI Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the day before a monthly CPI release.", DefaultValue = 0, Group = "D-Rules")]
    public int CPIDayBeforeSkipMode { get; set; }
    [Parameter("D32b — Day After CPI Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on the day(s) after a monthly CPI release.", DefaultValue = 0, Group = "D-Rules")]
    public int CPIDayAfterSkipMode { get; set; }

    [Parameter("D32b — Days After CPI to Skip", Description = "How many trading days after a CPI release the D32b rule stays active.", DefaultValue = 0, Group = "D-Rules")]
    public int CPIDayAfterCount { get; set; }

    [Parameter("D33 — Election Post-Skip Days", Description = "Markets can see elevated uncertainty for days or weeks afterward depending on how quickly the result is clear.", DefaultValue = 0, Group = "D-Rules")]
    public int ElectionPostSkipDays { get; set; }

    [Parameter("D34 — Fed Chair Testimony Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading on days the Fed chair gives scheduled congressional testimony.", DefaultValue = 0, Group = "D-Rules")]
    public int TestimonySkipMode { get; set; }
    [Parameter("D34 — Extra Testimony Dates  (comma-separated, for upcoming dates)", Description = "Manually add known testimony dates not yet captured elsewhere.", DefaultValue = "", Group = "D-Rules")]
    public string TestimonyExtraDates { get; set; }

    [Parameter("D35 — BOJ Surprise Skip Mode  (-1=Disabled 0=Off 1=Enabled)", Description = "Skip trading after an unexpected bank of japan policy action.", DefaultValue = 0, Group = "D-Rules")]
    public int BOJSurpriseSkipMode { get; set; }
    [Parameter("D35 — BOJ Surprise Skip Days", Description = "How many trading days to skip after a detected BOJ surprise, including the surprise day itself.", DefaultValue = 0, Group = "D-Rules")]
    public int BOJSurpriseSkipDays { get; set; }
    [Parameter("D35 — BOJ Manual Surprise Dates  (comma-separated, add new surprises here)", Description = "Manually-entered BOJ surprise dates, for events Finnhub might not clearly flag as a rate/policy change.", DefaultValue = "", Group = "D-Rules")]
    public string BOJManualSurpriseDates { get; set; }

    [Parameter("D41 — Treasury Yield Extreme Mode  (-1=Dis 0=Off 1=On 2=ListDays 3=SelfDetermined)", Description = "Skip trading when the US 10-year Treasury yield hits a new historical extreme (high or low) within a configurable lookback window.", DefaultValue = 0, Group = "D-Rules")]
    public int D41YieldExtremeMode { get; set; }

    [Parameter("D41 — Bond Symbol for Yield  (daily bars)", Description = "Broker symbol for the US 10-year Treasury used by D41 (daily bars).", DefaultValue = "", Group = "D-Rules")]
    public string D41BondSymbol { get; set; }

    [Parameter("D41 — Lookback Days for mode 1", Description = "Lookback window in trading days for D41 mode 1 (on).", DefaultValue = 0, Group = "D-Rules")]
    public int D41LookbackDays { get; set; }

    [Parameter("D41 — Self-Determined Lookback Days (mode 3 only)", DefaultValue = 0, Group = "D-Rules")]
    public int D41SelfDeterminedDays { get; set; }

    [Parameter("D41 — Hourly Intraday Check  (0=Off  1=On: monitors H1 bars during zone window)", Description = "Adds a real-time hourly check on top of D41's daily-bar check.", DefaultValue = 0, Group = "D-Rules")]
    public int D41IntraCheck { get; set; }

    [Parameter("D42 — Bitcoin Crash Mode  (-1=Disabled 0=Off 1=On)", Description = "Skip trading after bitcoin suffers a sharp single-day crash.", DefaultValue = 0, Group = "D-Rules")]
    public int D42BTCCrashMode { get; set; }

    [Parameter("D42 — BTC Symbol", Description = "Broker symbol for bitcoin used by D42 (daily bars).", DefaultValue = "", Group = "D-Rules")]
    public string D42BTCSymbol { get; set; }

    [Parameter("D42 — Drop Threshold %", Description = "Minimum single-day BTC drop (%) to trigger the D42 skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D42DropThresholdPct { get; set; }

    [Parameter("D42 — Skip Days After Crash", DefaultValue = 0, Group = "D-Rules")]
    public int D42SkipDaysAfterCrash { get; set; }

    [Parameter("D42 — Drop Calculation  (0=Open→Close body  1=High→Low full box)", Description = "How the daily BTC drop percentage is calculated.", DefaultValue = 0, Group = "D-Rules")]
    public int D42DropCalcMethod { get; set; }

    [Parameter("D43 — December FOMC Day+N Skip", Description = "Every December the FOMC holds its last rate decision of the year.", DefaultValue = 0, Group = "D-Rules")]
    public int D43DecFOMCDay3Mode { get; set; }

    [Parameter("D44 — 2Y Yield Move Mode  (0=Off  1=On)", Description = "Skip trading after a large single-day move in the US 2-year Treasury yield.", DefaultValue = 0, Group = "D-Rules")]
    public int D44YieldMoveMode { get; set; }

    [Parameter("D44 — US 2-Year Yield Symbol", Description = "Broker symbol for the US 2-year Treasury yield instrument.", DefaultValue = "", Group = "D-Rules")]
    public string D44Yield2YSymbol { get; set; }

    [Parameter("D44 — Move Threshold %", Description = "Minimum single-day move (as % of instrument price) in the 2-year yield instrument to trigger the D44 skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D44YieldMoveThresholdPct { get; set; }

    [Parameter("D44 — Skip Days After Large Move", DefaultValue = 0, Group = "D-Rules")]
    public int D44SkipDaysAfter { get; set; }

    [Parameter("D44 — Move Measurement  (0=Range High-Low  1=Directional Close-Open)", Description = "How the daily 2Y yield move is measured.", DefaultValue = 0, Group = "D-Rules")]
    public int D44MoveMeasurement { get; set; }

    [Parameter("D45 - Option A: Pre-emptive Skip", Description = "Option a - pre-emptive skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D45OptionA { get; set; }

    [Parameter("D45 - Option B: VIX Reaction Skip", Description = "Option b - reaction-based skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D45OptionB { get; set; }

    [Parameter("D45 - Skip Days After Event", Description = "How many trading days to skip after the event.", DefaultValue = 0, Group = "D-Rules")]
    public int D45SkipDaysAfter { get; set; }

    [Parameter("D45 - VIX Measure Method", Description = "HOW TO MEASURE VIX MOVEMENT DURING THE EVENT WINDOW  (Option B only).", DefaultValue = 0, Group = "D-Rules")]
    public int D45VixMeasureMethod { get; set; }

    [Parameter("D45 - VIX Threshold Unit", Description = "UNIT FOR THE VIX REACTION THRESHOLD  (Option B only).", DefaultValue = 0, Group = "D-Rules")]
    public int D45VixThresholdUnit { get; set; }

    [Parameter("D45 - VIX Threshold Value", Description = "THE REACTION SIZE THAT TRIGGERS A POST-EVENT SKIP  (Option B only).", DefaultValue = 0.0, Group = "D-Rules")]
    public double D45VixThresholdValue { get; set; }

    [Parameter("D46 — Stress Level Break Mode", Description = "Master on/off for D46 stress level break rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D46Mode { get; set; }

    [Parameter("D46 — Instrument Symbol", Description = "Which instrument D46 monitors.", DefaultValue = "", Group = "D-Rules")]
    public string D46Symbol { get; set; }

    [Parameter("D46 — Skip Days After Trigger", DefaultValue = 0, Group = "D-Rules")]
    public int D46SkipDaysAfter { get; set; }

    [Parameter("D46 — Type A: Level Trigger  (0=Off  1=On)", Description = "Enable type a — nominal price level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D46LevelEnabled { get; set; }

    [Parameter("D46 — Type A: Level Value", Description = "The price line for the level trigger.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D46LevelValue { get; set; }

    [Parameter("D46 — Type A: Level Direction", Description = "Which direction of the level break triggers the skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D46LevelDirection { get; set; }

    [Parameter("D46 — Type B: Move Trigger  (0=Off  1=On)", Description = "Enable type b — rapid percentage move trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D46MoveEnabled { get; set; }

    [Parameter("D46 — Type B: Move Threshold %", Description = "How large the percentage move must be to trigger the skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D46MovePct { get; set; }

    [Parameter("D46 — Type B: Move Lookback Days", Description = "How many trading days to measure the percentage move over.", DefaultValue = 0, Group = "D-Rules")]
    public int D46MoveLookbackDays { get; set; }

    [Parameter("D46 — Type B: Move Direction", Description = "Which direction of move triggers the skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D46MoveDirection { get; set; }

    [Parameter("D47 — Nasdaq Drop Mode", Description = "Master mode for D47 Nasdaq/tech drop rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D47Mode { get; set; }

    [Parameter("D47 — Nasdaq Symbol", Description = "Symbol for the Nasdaq / tech sector instrument.", DefaultValue = "", Group = "D-Rules")]
    public string D47Symbol { get; set; }

    [Parameter("D47 — Drop Threshold %", Description = "Minimum drop percentage to trigger the skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D47DropPct { get; set; }

    [Parameter("D47 — Drop Measurement Method", Description = "How to measure the Nasdaq drop.", DefaultValue = 0, Group = "D-Rules")]
    public int D47Measurement { get; set; }

    [Parameter("D47 — Skip Days After (Option 1 only)", Description = "HOW MANY TRADING DAYS TO SKIP AFTER YESTERDAY'S DROP  (Mode 1 and 3 only).", DefaultValue = 0, Group = "D-Rules")]
    public int D47SkipDaysAfter { get; set; }

    [Parameter("D48 — UK 10Y Gilt Extreme Mode  (0=Off  1=On)", Description = "Skip when UK 10-year Gilt yield hits a new n-year high or low.", DefaultValue = 0, Group = "D-Rules")]
    public int D48UK10YMode { get; set; }

    [Parameter("D48 — UK 10Y Lookback Days", Description = "Number of daily bars to look back for UK 10Y Gilt extreme detection.", DefaultValue = 0, Group = "D-Rules")]
    public int D48UK10YLookbackDays { get; set; }

    [Parameter("D48 — UK 10Y Skip Days After Extreme", Description = "How many trading days to skip after UK 10Y Gilt extreme is detected.", DefaultValue = 0, Group = "D-Rules")]
    public int D48UK10YSkipDays { get; set; }

    [Parameter("D48 — UK 30Y Gilt Extreme Mode  (0=Off  1=On — requires FRED API key)", Description = "Skip when UK 30-year Gilt yield hits a new n-year high or low.", DefaultValue = 0, Group = "D-Rules")]
    public int D48UK30YMode { get; set; }

    [Parameter("D48 — UK 30Y Lookback (data points)", Description = "Lookback window for UK 30Y Gilt extreme detection.", DefaultValue = 0, Group = "D-Rules")]
    public int D48UK30YLookbackPts { get; set; }

    [Parameter("D48 — UK 30Y Skip Days After Extreme", Description = "How many trading days to skip after UK 30Y Gilt extreme is detected.", DefaultValue = 0, Group = "D-Rules")]
    public int D48UK30YSkipDays { get; set; }

    [Parameter("D50 — Yield Movement Lookback (data points)", Description = "Shared lookback window for all D50 yield movement checks.", DefaultValue = 0, Group = "D-Rules")]
    public int D50LookbackPts { get; set; }

    [Parameter("D50 — Skip Days After Move Threshold", Description = "How many trading days to skip after yield move threshold is exceeded.", DefaultValue = 0, Group = "D-Rules")]
    public int D50SkipDaysAfter { get; set; }

    [Parameter("D50 — US 10Y Move  (0=Off  1=On)", Description = "Enable US 10-year Treasury yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50US10YMode { get; set; }

    [Parameter("D50 — US 10Y Move Threshold", Description = "Minimum US 10Y yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50US10YThreshold { get; set; }

    [Parameter("D50 — US 30Y Move  (0=Off  1=On)", Description = "Enable US 30-year Treasury yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50US30YMode { get; set; }

    [Parameter("D50 — US 30Y Move Threshold (pp)", Description = "Minimum US 30Y yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50US30YThreshold { get; set; }

    [Parameter("D50 — UK 10Y Move  (0=Off  1=On)", Description = "Enable UK 10-year Gilt yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50UK10YMode { get; set; }

    [Parameter("D50 — UK 10Y Move Threshold (pp)", Description = "Minimum UK 10Y Gilt yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50UK10YThreshold { get; set; }

    [Parameter("D50 — UK 30Y Move  (0=Off  1=On)", Description = "Enable UK long-maturity Gilt yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50UK30YMode { get; set; }

    [Parameter("D50 — UK 30Y Move Threshold (pp)", Description = "Minimum UK 30Y Gilt yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50UK30YThreshold { get; set; }

    [Parameter("D50 — Germany 10Y Move  (0=Off  1=On)", Description = "Enable German 10-year Bund yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50DE10YMode { get; set; }

    [Parameter("D50 — Germany 10Y Move Threshold (pp)", Description = "Minimum German 10Y Bund yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50DE10YThreshold { get; set; }

    [Parameter("D50 — Germany 30Y Move  (0=Off  1=On)", Description = "Enable German long-maturity Bund yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50DE30YMode { get; set; }

    [Parameter("D50 — Germany 30Y Move Threshold (pp)", Description = "Minimum German 30Y Bund yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50DE30YThreshold { get; set; }

    [Parameter("D51 — Force-Close Mode  (0=Off  1=On: close bot trades when yield threshold hit)", Description = "When ON: if a bot trade is open and a D51 yield level threshold is exceeded, the bot immediately closes all positions and pending orders that it opened (identified by label prefix 'BST_').", DefaultValue = 0, Group = "D-Rules")]
    public int D51ForceCloseMode { get; set; }

    [Parameter("D51 — US 10Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when US 10-year Treasury yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51US10YMode { get; set; }

    [Parameter("D51 — US 10Y Threshold %", Description = "US 10Y yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51US10YThreshold { get; set; }

    [Parameter("D51 — US 10Y Direction  (0=Above: skip when yield>threshold  1=Below: skip when yield<threshold)", Description = "Direction for US 10Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51US10YDirection { get; set; }

    [Parameter("D51 — US 30Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when US 30-year Treasury yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51US30YMode { get; set; }

    [Parameter("D51 — US 30Y Threshold %", Description = "US 30Y yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51US30YThreshold { get; set; }

    [Parameter("D51 — US 30Y Direction  (0=Above  1=Below)", Description = "Direction for US 30Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51US30YDirection { get; set; }

    [Parameter("D51 — UK 10Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when UK 10-year Gilt yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51UK10YMode { get; set; }

    [Parameter("D51 — UK 10Y Threshold %", Description = "UK 10Y Gilt yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51UK10YThreshold { get; set; }

    [Parameter("D51 — UK 10Y Direction  (0=Above  1=Below)", Description = "Direction for UK 10Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51UK10YDirection { get; set; }

    [Parameter("D51 — UK 30Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when UK long-maturity Gilt yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51UK30YMode { get; set; }

    [Parameter("D51 — UK 30Y Threshold %", Description = "UK 30Y Gilt yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51UK30YThreshold { get; set; }

    [Parameter("D51 — UK 30Y Direction  (0=Above  1=Below)", Description = "Direction for UK 30Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51UK30YDirection { get; set; }

    [Parameter("D51 — Germany 10Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when German 10-year Bund yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51DE10YMode { get; set; }

    [Parameter("D51 — Germany 10Y Threshold %", Description = "German 10Y Bund yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51DE10YThreshold { get; set; }

    [Parameter("D51 — Germany 10Y Direction  (0=Above  1=Below)", Description = "Direction for German 10Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51DE10YDirection { get; set; }

    [Parameter("D51 — Germany 30Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when German long-maturity Bund yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51DE30YMode { get; set; }

    [Parameter("D51 — Germany 30Y Threshold %", Description = "German 30Y Bund yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51DE30YThreshold { get; set; }

    [Parameter("D51 — Germany 30Y Direction  (0=Above  1=Below)", Description = "Direction for German 30Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51DE30YDirection { get; set; }

    [Parameter("D50 — US 2Y Move  (0=Off  1=On)", Description = "Enable US 2-year Treasury yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50US2YMode { get; set; }

    [Parameter("D50 — US 2Y Move Threshold (pp)", Description = "Minimum US 2Y yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50US2YThreshold { get; set; }

    [Parameter("D50 — UK 2Y Move  (0=Off  1=On)", Description = "Enable UK 2-year Gilt yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50UK2YMode { get; set; }

    [Parameter("D50 — UK 2Y Move Threshold (pp)", Description = "Minimum UK 2Y Gilt yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50UK2YThreshold { get; set; }

    [Parameter("D50 — Germany 2Y Move  (0=Off  1=On)", Description = "Enable German 2-year Schatz yield movement rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D50DE2YMode { get; set; }

    [Parameter("D50 — Germany 2Y Move Threshold (pp)", Description = "Minimum German 2Y Schatz yield move in percentage points to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D50DE2YThreshold { get; set; }

    [Parameter("D51 — US 2Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when US 2-year Treasury yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51US2YMode { get; set; }

    [Parameter("D51 — US 2Y Threshold %", Description = "US 2Y yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51US2YThreshold { get; set; }

    [Parameter("D51 — US 2Y Direction  (0=Above  1=Below)", Description = "Direction for US 2Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51US2YDirection { get; set; }

    [Parameter("D51 — UK 2Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when UK 2-year Gilt yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51UK2YMode { get; set; }

    [Parameter("D51 — UK 2Y Threshold %", Description = "UK 2Y Gilt yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51UK2YThreshold { get; set; }

    [Parameter("D51 — UK 2Y Direction  (0=Above  1=Below)", Description = "Direction for UK 2Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51UK2YDirection { get; set; }

    [Parameter("D51 — Germany 2Y Level Mode  (0=Off  1=On)", Description = "Skip / force-close when German 2-year Schatz yield reaches threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D51DE2YMode { get; set; }

    [Parameter("D51 — Germany 2Y Threshold %", Description = "German 2Y Schatz yield rate threshold in percent.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D51DE2YThreshold { get; set; }

    [Parameter("D51 — Germany 2Y Direction  (0=Above  1=Below)", Description = "Direction for German 2Y yield level trigger.", DefaultValue = 0, Group = "D-Rules")]
    public int D51DE2YDirection { get; set; }

    [Parameter("D52 — Intraday 2Y Bond Drop Mode  (0=Off  1=On)", Description = "If the bond price drops >= D52-DropPct from the day's opening bar price, the day is cancelled immediately and no orders are placed at the placement time.", DefaultValue = 0, Group = "D-Rules")]
    public int D52Mode { get; set; }

    [Parameter("D52 — US 2Y Symbol", Description = "A symbol that does not load is only printed; D52 then never skips.", DefaultValue = "", Group = "D-Rules")]
    public string D52US2YSymbol { get; set; }

    [Parameter("D52 — GER 2Y Symbol  (M1 bars — check broker symbol list)", Description = "Broker symbol for German 2-year Schatz note (M1 bars required).", DefaultValue = "", Group = "D-Rules")]
    public string D52DE2YSymbol { get; set; }

    [Parameter("D52 — Bond Price Drop Threshold %", Description = "Minimum 2Y bond price drop percentage from day open to trigger skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D52DropPct { get; set; }

    [Parameter("D53 — Credit Spread Mode  (0=Off  1=On)", Description = "Skip when credit spread index exceeds threshold (D53).", DefaultValue = 0, Group = "D-Rules")]
    public int D53Mode { get; set; }

    [Parameter("D53 — Credit Spread Threshold %", Description = "Credit spread level (in %) above which the bot skips trading.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D53Threshold { get; set; }

    [Parameter("D53 — Skip Days After Credit Spread Breach", Description = "How many trading days to skip when credit spread exceeds threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D53SkipDaysAfter { get; set; }

    [Parameter("D55 — December Triple Witching Skip Mode  (0=Off  1=On)", Description = "Skip trading on and after the December triple witching expiry.", DefaultValue = 0, Group = "D-Rules")]
    public int D55DecTWMode { get; set; }

    [Parameter("D55 — Skip Days  (2 = Triple Witching Friday + following Monday)", Description = "How many trading days to sit out starting from triple witching Friday.", DefaultValue = 0, Group = "D-Rules")]
    public int D55SkipDays { get; set; }

    [Parameter("D56 — NFP Rate-Shock Stress Mode", Description = "Master mode for the NFP rate-shock stress convergence rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D56Mode { get; set; }

    [Parameter("D56 — 2Y Yield N-Day Rise Threshold (pp)", DefaultValue = 0.0, Group = "D-Rules")]
    public double D56Yield20dThreshold { get; set; }

    [Parameter("D56 — Nasdaq Correction Depth %", Description = "Uses the same daily Nasdaq bars as D23 (NasdaqSymbol).", DefaultValue = 0.0, Group = "D-Rules")]
    public double D56NasdaqCorrThreshold { get; set; }

    [Parameter("D56 — VIX Level Threshold", Description = "VIX must be ABOVE this level on the previous trading day's close (taken from the last available M1 bar via VixSymbolName from D27).", DefaultValue = 0.0, Group = "D-Rules")]
    public double D56VIXThreshold { get; set; }

    [Parameter("D56 — Require N-Day Yield Still Rising", Description = "This confirms the rate shock is STILL ACCELERATING rather than having already peaked.", DefaultValue = 0, Group = "D-Rules")]
    public int D56Require5dRising { get; set; }

    [Parameter("D57 — Financial Stress Index Mode  (0=Off  1=On)", Description = "This is NOT a general market stress measure.", DefaultValue = 0, Group = "D-Rules")]
    public int D57Mode { get; set; }

    [Parameter("D57 — Financial Stress Threshold", Description = "The index is pre-calibrated: 0 = normal, positive = stress.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D57Threshold { get; set; }

    [Parameter("D57 — Skip Weeks After Threshold Breach  (2 = this week + last week)", Description = "Each unit represents approximately one week.", DefaultValue = 0, Group = "D-Rules")]
    public int D57SkipWeeks { get; set; }

    [Parameter("D58 — AMERIBOR-SOFR Interbank Stress Mode  (0=Off  1=On)", Description = "Skip when AMERIBOR−SOFR spread exceeds threshold with rising direction.", DefaultValue = 0, Group = "D-Rules")]
    public int D58Mode { get; set; }

    [Parameter("D58 — AMERIBOR-SOFR Spread Threshold %", Description = "Spread level in percent above which the direction check activates.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D58Threshold { get; set; }

    [Parameter("D58 — Direction Filter Lookback Days", Description = "Number of trading days for the rising-direction gate.", DefaultValue = 0, Group = "D-Rules")]
    public int D58DirectionLookbackDays { get; set; }

    [Parameter("D58 — Skip Days After Breach", Description = "Provides a trailing protection window.", DefaultValue = 0, Group = "D-Rules")]
    public int D58SkipDaysAfter { get; set; }

    [Parameter("D59 — Yield Regime Re-Entry Mode  (0=Off  1=On)", Description = "Skip when 10Y yield crosses back above a key level after a retreat.", DefaultValue = 0, Group = "D-Rules")]
    public int D59Mode { get; set; }

    [Parameter("D59 — Yield Level Threshold %", Description = "The key level the yield must cross back above to trigger.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D59Level { get; set; }

    [Parameter("D59 — Retreat Buffer (pp)", Description = "This confirms a genuine retreat occurred, not just a minor intraday wobble.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D59RetreatBuffer { get; set; }

    [Parameter("D59 — Retreat Lookback Days", Description = "How many past FRED daily observations to scan for the retreat.", DefaultValue = 0, Group = "D-Rules")]
    public int D59LookbackDays { get; set; }

    [Parameter("D59 — Cooldown Days", Description = "Prevents re-triggering on every subsequent trading day while the yield remains above the threshold.", DefaultValue = 0, Group = "D-Rules")]
    public int D59CooldownDays { get; set; }

    [Parameter("D59 — Skip Days", DefaultValue = 0, Group = "D-Rules")]
    public int D59SkipDays { get; set; }

    [Parameter("D60 — Regional Banking Crash Mode  (0=Off  1=On)", Description = "Fetches daily candle data for the configured symbol via Finnhub API.", DefaultValue = 0, Group = "D-Rules")]
    public int D60Mode { get; set; }

    [Parameter("D60 — Banking ETF Symbol  (for example KRE)", Description = "Finnhub ticker symbol of the banking etf or stock to monitor.", DefaultValue = "", Group = "D-Rules")]
    public string D60Symbol { get; set; }

    [Parameter("D60 — Drop Threshold %", Description = "Minimum daily drop in the banking etf to trigger a skip.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D60DropPct { get; set; }

    [Parameter("D60 — Measurement  (0=Directional close-to-close  1=Box intraday range)", Description = "How to measure the banking etf's daily move.", DefaultValue = 0, Group = "D-Rules")]
    public int D60Measurement { get; set; }

    [Parameter("D60 — Skip Days After Crash", Description = "How many trading days to skip after a banking crash is detected.", DefaultValue = 0, Group = "D-Rules")]
    public int D60SkipDaysAfter { get; set; }

    [Parameter("D61 — Triple Confirmation Risk Mode  (0=Off  1=On)", Description = "This is a TRIPLE-confirmation rule.", DefaultValue = 0, Group = "D-Rules")]
    public int D61Mode { get; set; }

    [Parameter("D61 — CPI Surprise Threshold (pp)", Description = "Minimum CPI upside surprise (actual minus consensus estimate), in percentage points.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D61CPISurpriseThreshold { get; set; }

    [Parameter("D61 — CPI Surprise Convention (0=Month-over-Month 1=Year-over-Year)", Description = "Selects which CPI 'surprise' D61 actually reads — the month-over-month release or the year-over-year release.", DefaultValue = 0, Group = "D-Rules")]
    public int D61CPIConvention { get; set; }

    [Parameter("D61 — PPI MoM Threshold %", Description = "Minimum PPI final demand month-over-month % for the same reference month.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D61PPIThreshold { get; set; }

    [Parameter("D61 — Fed Restrictiveness Gap (pp)", Description = "Minimum gap between the current Fed funds rate and the FOMC's own published longer-run neutral rate estimate, in percentage points.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D61FedNeutralGapThreshold { get; set; }

    [Parameter("D61 — Skip Days", Description = "How many trading days to skip before the PCE release.", DefaultValue = 0, Group = "D-Rules")]
    public int D61SkipDays { get; set; }

    [Parameter("D61 — PCE Date Source  (0=Hardcoded table [backtest]  1=Live Economic Calendar API [live trading])", Description = "Chooses where D61 gets PCE release dates from.", DefaultValue = 0, Group = "D-Rules")]
    public int D61PCEDateSource { get; set; }

    [Parameter("D54 — WHO PHEIC / Pandemic Mode  (0=Off  1=On)", Description = "Skip when WHO formally declares a PHEIC or pandemic.", DefaultValue = 0, Group = "D-Rules")]
    public int D54PHEICMode { get; set; }

    [Parameter("D54 — WHO Disease Outbreak News Mode  (0=Off  1=On)", Description = "Skip when WHO disease outbreak news feed matches severity keywords.", DefaultValue = 0, Group = "D-Rules")]
    public int D54OutbreakMode { get; set; }

    [Parameter("D54 — Skip Days After Detection", Description = "How many trading days to skip after a WHO event is detected.", DefaultValue = 0, Group = "D-Rules")]
    public int D54SkipDaysAfter { get; set; }

    [Parameter("D54 — Outbreak Sensitivity  (0=AND/strict  1=OR/broad)", Description = "Keyword matching sensitivity for the WHO disease outbreak news feed.", DefaultValue = 0, Group = "D-Rules")]
    public int D54OutbreakSensitivity { get; set; }

    [Parameter("D54 — WHO News RSS URL", Description = "URL OF THE WHO MAIN NEWS RSS FEED (used by PHEIC monitor).", DefaultValue = "", Group = "D-Rules")]
    public string D54WHONewsUrl { get; set; }

    [Parameter("D54 — WHO Disease Outbreak News RSS URL", Description = "URL OF THE WHO DISEASE OUTBREAK NEWS RSS FEED (used by DON monitor).", DefaultValue = "", Group = "D-Rules")]
    public string D54WHOOutbreakUrl { get; set; }

    [Parameter("D36 — Range Contraction Mode  (-1=Disabled 0=Off 1=SkipSmall 2=SkipEitherExtreme)", Description = "Skip trading when today's zone range is unusually small or large relative to yesterday's range.", DefaultValue = 0, Group = "D-Rules")]
    public int D36RangeContractMode { get; set; }

    [Parameter("D36 — Range Ratio Threshold", Description = "Ratio threshold for the D36 range contraction check.", DefaultValue = 0.0, Group = "D-Rules")]
    public double D36RangeRatioThreshold { get; set; }

    [Parameter("D37 — Gap Open Mode  (-1=Disabled 0=Off 1=SkipBoth 2=SkipDown 3=SkipUp)", Description = "Skip trading when today opens with a large gap vs yesterday's close.", DefaultValue = 0, Group = "D-Rules")]
    public int D37GapOpenMode { get; set; }

    [Parameter("D37 — Gap Threshold", Description = "Minimum overnight gap size (in points) to trigger the D37 skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D37GapThresholdPts { get; set; }

    [Parameter("D38 — First February Day Mode  (-1=Disabled 0=Off 1=AlwaysSkip)", Description = "Skip the first tradeable weekday of February each year.", DefaultValue = 0, Group = "D-Rules")]
    public int D38FirstFebDayMode { get; set; }

    [Parameter("D39 — Zone Boundary Proximity Mode  (-1=Dis 0=Off 1=Both 2=BelowOnly 3=AboveOnly)", Description = "Checks the current price against the zone high (ZH) and zone low (ZL) at the moment orders would be placed.", DefaultValue = 0, Group = "D-Rules")]
    public int D39ZoneBoundaryMode { get; set; }

    [Parameter("D39 — Outside Zone Threshold", Description = "Distance (in points) beyond the zone boundary required to trigger the D39 skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D39BoundaryThresholdPts { get; set; }

    [Parameter("D40 — Early Session Volatility Mode  (-1=Disabled 0=Off 1=Skip)", Description = "Skip if the first part of the zone-formation window is already unusually volatile.", DefaultValue = 0, Group = "D-Rules")]
    public int D40EarlyVolMode { get; set; }

    [Parameter("D40 — Early Range Threshold", Description = "Width of the early-window high-low range (in points) that triggers the D40 skip.", DefaultValue = 0, Group = "D-Rules")]
    public int D40EarlyRangeThresholdPts { get; set; }

    [Parameter("D40 — Early Window Duration", Description = "Duration of the early measurement window used by D40, in minutes from zone start.", DefaultValue = 0, Group = "D-Rules")]
    public int D40EarlyWindowMinutes { get; set; }

    [Parameter("D11 — Summer Break Mode  (-1=Disabled 0=Off 1=SkipAll 2=ListDays)", Description = "Skip trading during the traditional low-liquidity summer window.", DefaultValue = 0, Group = "D-Rules")]
    public int SummerBreakMode { get; set; }

    [Parameter("VIX Sustained Alert Level", DefaultValue = 0.0, Group = "D-Rules")]
    public double VixSustainedAlertLevel { get; set; }
    [Parameter("VIX Sustained Alert Days", DefaultValue = 0, Group = "D-Rules")]
    public int VixSustainedAlertDays { get; set; }

    [Parameter("Block Date 1  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate1 { get; set; }

    [Parameter("Block Date 2  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate2 { get; set; }

    [Parameter("Block Date 3  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate3 { get; set; }

    [Parameter("Block Date 4  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate4 { get; set; }

    [Parameter("Block Date 5  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate5 { get; set; }

    [Parameter("Block Date 6  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate6 { get; set; }

    [Parameter("Block Date 7  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate7 { get; set; }

    [Parameter("Block Date 8  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate8 { get; set; }

    [Parameter("Block Date 9  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate9 { get; set; }

    [Parameter("Block Date 10  (yyyy-MM-dd, leave blank to disable)", Description = "PERSONAL BLOCK DATE - the bot will not trade on this date (checked before every other rule).", DefaultValue = "", Group = "Personal Block")]
    public string BlockDate10 { get; set; }

    [Parameter("Personal Block — Skip Days After", Description = "Trailing skip window for all personal block dates.", DefaultValue = 0, Group = "Personal Block")]
    public int PersonalBlockSkipDaysAfter { get; set; }

    [Parameter("UK Fiscal Alerts — Enabled  (0=Off  1=On)", Description = "Enable UK fiscal event notification alerts.", DefaultValue = 0, Group = "UK Fiscal Calendar")]
    public int UKFiscalNotifyEnabled { get; set; }

    [Parameter("UK Fiscal Date 1  (yyyy-MM-dd)", Description = "Dates are published at gov.uk/government/collections/budgets and announced by HM Treasury typically weeks or months in advance.", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalDate1 { get; set; }

    [Parameter("UK Fiscal Note 1  (label shown in the alert)", Description = "This text appears in the notification so you know which event it is.", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalNote1 { get; set; }

    [Parameter("UK Fiscal Date 2  (yyyy-MM-dd)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalDate2 { get; set; }

    [Parameter("UK Fiscal Note 2  (label shown in the alert)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalNote2 { get; set; }

    [Parameter("UK Fiscal Date 3  (yyyy-MM-dd)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalDate3 { get; set; }

    [Parameter("UK Fiscal Note 3  (label shown in the alert)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalNote3 { get; set; }

    [Parameter("UK Fiscal Date 4  (yyyy-MM-dd)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalDate4 { get; set; }

    [Parameter("UK Fiscal Note 4  (label shown in the alert)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalNote4 { get; set; }

    [Parameter("UK Fiscal Date 5  (yyyy-MM-dd)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalDate5 { get; set; }

    [Parameter("UK Fiscal Note 5  (label shown in the alert)", DefaultValue = "", Group = "UK Fiscal Calendar")]
    public string UKFiscalNote5 { get; set; }

    [Parameter("Options Expiry — Triple Witching Alerts  (0=Off  1=On)", Description = "Send alert the day before and on triple witching fridays.", DefaultValue = 0, Group = "Options Expiry Alerts")]
    public int TWAlertsEnabled { get; set; }

    [Parameter("Options Expiry — Monthly Expiry Alerts  (0=Off  1=On)", Description = "Send alert the day before and on monthly options expiry fridays.", DefaultValue = 0, Group = "Options Expiry Alerts")]
    public int MEAlertsEnabled { get; set; }

    [Parameter("Save State To Disk  (enables JSON persistence + restart recovery)", DefaultValue = false, Group = "Safety & Alerts")]
    public bool SaveStateToDisk { get; set; }

    [Parameter("Email Alerts Enabled", DefaultValue = false, Group = "Safety & Alerts")]
    public bool EmailAlerts { get; set; }

    [Parameter("Email — To Address", DefaultValue = "", Group = "Safety & Alerts")]
    public string EmailTo { get; set; }

    [Parameter("Email — From Address  (must match cTrader SMTP setting)", DefaultValue = "", Group = "Safety & Alerts")]
    public string EmailFrom { get; set; }

    [Parameter("Discord Alerts Enabled", DefaultValue = false, Group = "Safety & Alerts")]
    public bool DiscordAlerts { get; set; }

    [Parameter("Discord — Webhook URL  (https://discord.com/api/webhooks/…)", DefaultValue = "", Group = "Safety & Alerts")]
    public string DiscordWebhookUrl { get; set; }

    [Parameter("Telegram Alerts Enabled  (free)", DefaultValue = false, Group = "Safety & Alerts")]
    public bool TelegramAlerts { get; set; }

    [Parameter("Telegram — Bot Token  (from @BotFather)", DefaultValue = "", Group = "Safety & Alerts")]
    public string TelegramBotToken { get; set; }

    [Parameter("Telegram — Chat ID  (from getUpdates)", DefaultValue = "", Group = "Safety & Alerts")]
    public string TelegramChatId { get; set; }

    [Parameter("ntfy.sh Alerts Enabled  (free, zero signup)", DefaultValue = false, Group = "Safety & Alerts")]
    public bool NtfyAlerts { get; set; }

    [Parameter("ntfy.sh — Topic Name", DefaultValue = "", Group = "Safety & Alerts")]
    public string NtfyTopic { get; set; }

    [Parameter("Partial Fill — Alert After N occurrences today  (1 = first time)", DefaultValue = 0, Group = "Safety & Alerts")]
    public int PartialFillAlertAfter { get; set; }

    [Parameter("Keep Open Trade When the Bot Is Stopped", Description = "Off: when the bot is stopped, it closes every open position and cancels every pending order of the chart's symbol on this account. On: it cancels that symbol's pending orders but leaves the open positions at the broker under their own stop-loss and take-profit, and sends an alert. Nothing manages those positions while the bot is stopped (no session close, no recovery trade) until it is started again.", DefaultValue = false, Group = "Safety & Alerts")]
    public bool KeepOpenTradeOnStop { get; set; }

    [Parameter("Zone Start Hour (EET)", Description = "Hour (bot time zone, EET) at which the daily zone window starts.", DefaultValue = 0, Group = "Session")]
    public int ZoneStartHour { get; set; }

    [Parameter("Zone Start Minute (EET)", Description = "Minute at which the daily zone window starts.", DefaultValue = 0, Group = "Session")]
    public int ZoneStartMin { get; set; }

    [Parameter("Zone End Hour (EET)", Description = "Hour (EET) of the last minute that belongs to the zone window.", DefaultValue = 0, Group = "Session")]
    public int ZoneEndHour { get; set; }

    [Parameter("Zone End Minute (EET)", Description = "Last minute that belongs to the zone window.", DefaultValue = 0, Group = "Session")]
    public int ZoneEndMin { get; set; }

    [Parameter("Order Placement Hour (EET)", Description = "Hour (EET) at which the day's entry orders are placed - after the zone window has closed.", DefaultValue = 0, Group = "Session")]
    public int PlaceHour { get; set; }

    [Parameter("Order Placement Minute (EET)", Description = "Minute at which the day's entry orders are placed.", DefaultValue = 0, Group = "Session")]
    public int PlaceMinute { get; set; }

    [Parameter("Session Close Hour (EET)", Description = "Hour (EET) at which trades still open and pending orders are closed for the day.", DefaultValue = 0, Group = "Session")]
    public int CloseHour { get; set; }

    [Parameter("Bar UTC Offset — WINTER  (99=auto, else the broker's winter UTC offset in hours)", Description = "How the broker's bar times are turned into the bot's time zone in winter; the automatic option assumes the bars already use the bot's time zone.", DefaultValue = 0, Group = "Session")]
    public int BarUTCOffsetWinter { get; set; }

    [Parameter("Bar UTC Offset — SUMMER  (99=auto, else the broker's summer UTC offset in hours)", Description = "How the broker's bar times are turned into the bot's time zone in summer; the automatic option assumes the bars already use the bot's time zone.", DefaultValue = 0, Group = "Session")]
    public int BarUTCOffsetSummer { get; set; }

    private static readonly HashSet<string> _tradingDays = new HashSet<string>
    { };

    [Parameter("Require Candle Close Past Entry", Description = "Enter only after a candle closes beyond the entry level, so a brief spike does not open the trade.", DefaultValue = false, Group = "Entry Confirmation")]
    public bool UseBarCloseConfirm { get; set; }

    [Parameter("Confirmation Candle Timeframe", Description = "Timeframe of the candle that must close beyond the entry level.", Group = "Entry Confirmation")]
    public TimeFrame ConfirmTimeFrame { get; set; }

    [Parameter("Allow Position Carry-Over on Early-Close Days", Description = "Lets trades and stop orders from an early-close day stay open into the next day. When off, anything left from the day before is closed and cancelled when the new day starts.", DefaultValue = false, Group = "Advanced")]
    public bool AllowCarryOver { get; set; }

    [Parameter("Recovery Placement Mode  0=Deferred  1=PrePlaced  2=PriceCheck", Description = "When the recovery order is placed: after the normal trade fills (deferred), together with the normal orders (pre-placed), or deferred with the stop-loss check done by comparing the normal trade's closing price with its stop and its target (price check).", DefaultValue = 0, Group = "Advanced")]
    public int RecoveryMode { get; set; }

    [Parameter("Force Recovery Entry on Normal SL", Description = "If no recovery order or position can be found when the normal trade closes at its stop loss, the recovery order is placed again - at market if the price has already passed its entry.", DefaultValue = false, Group = "Advanced")]
    public bool ForceRecoveryOnSL { get; set; }

    [Parameter("Recovery On Net Loss  (keep stop alive after normal closes)", Description = "Keeps the pending recovery stop alive after the normal trade closes; it then either fills or is cancelled at the session close.", DefaultValue = false, Group = "Advanced")]
    public bool RecoveryOnNetLoss { get; set; }

    [Parameter("Max Recovery Lots Per Order  (0=uncapped)", Description = "Upper limit for one recovery order; a larger recovery is split into a second order. Zero means no limit.", DefaultValue = 0, Group = "Recovery")]
    public int MaxRecovLots { get; set; }

    [Parameter("Recovery ID Tracking  (fixes carry-over recovery bug)", Description = "Matches the recovery order to its normal trade by position id, so a trade carried over from an earlier day cannot trigger the wrong recovery.", DefaultValue = false, Group = "Recovery")]
    public bool RecoveryIdTracking { get; set; }

    [Parameter("Slippage Recovery Mode  0=Standard  1=FixedRatio  2=FlexRatio", Description = "What happens to the recovery trade's take profit when the recovery fills at a worse price than planned: keep the planned target (standard), or move it so the planned profit-to-risk ratio is kept (fixed ratio). The flex-ratio option works like the standard one.", DefaultValue = 0, Group = "Recovery")]
    public int SlippageRecoveryMode { get; set; }

    [Parameter("Exception Dates (yyyy-MM-dd;...)", Description = "Dates (yyyy-MM-dd, separated by semicolons) on which the carry-over logic treats the session as fully closed.", DefaultValue = "", Group = "Advanced")]
    public string ExceptionDatesParam { get; set; }

    [Parameter("── SETUP GUIDE: Fed Speaker CSV (Option 2) — read only, no effect ──", Description = "HOW TO SET UP fed_calendar_updater.py ON A NEW MACHINE / VPS.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string FedSpeakerCsvSetupGuide { get; set; }

    [Parameter("HAZARD-N TEST: Force Clock-Drift Fault (testing only — leave OFF normally)", Description = "HOW DETECTION WORKS: Server.Time is broker-supplied and delivered in 'GTB Standard Time' (EET/EEST with correct DST rules) via the [Robot(TimeZone=...)] platform attribute at the top of this file — this check does NOT re-derive EET or DST itself, and does not second-guess the platform's own conversion.", DefaultValue = false, Group = "ZZ_Setup Guide (read only)")]
    public bool ForceClockDriftTestMode { get; set; }

    [Parameter("RESERVED: Normal-Order Lot Splitter (not yet built — see description)", Description = "Normal (norm) orders have NO equivalent — both the pending-stop-order path (SafePlaceOrder, in PlaceAllOrders) and the bar-close-confirm market-order path (ExecuteMarketOrder directly, in CheckBarCloseEntry) submit the FULL calculated lot count in a single order.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string NormOrderSplitterReservedNote { get; set; }

    [Parameter("RESERVED: FOMC Projections (SEP) Swing Guard (not built — see description)", Description = "The signal itself is real and strong.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string FomcSepSwingGuardReservedNote { get; set; }

    [Parameter("RESERVED: PCE New-High Inflation Guard (tested and rejected — see description)", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string PceNewHighGuardReservedNote { get; set; }

    [Parameter("RESERVED — Rule Validation Methodology (documentation only, no bot effect)", Description = "If rule X's own validation ever needs to ask 'is this day already explained by rule Y,' that dependency is itself a risk — a future bug or mislabeling in Y can silently distort X's own reported accuracy without X's own logic ever being touched.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string RuleValidationMethodologyReservedNote { get; set; }

    [Parameter("RESERVED — Look-Ahead-Bias Protocol (documentation only, no bot effect)", Description = "Every result computed in between — including numbers already reported as trustworthy — turned out to still be look-ahead biased.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string LookAheadBiasProtocolReservedNote { get; set; }

    [Parameter("RESERVED — Re-Verification Protocol (documentation only, no bot effect)", Description = "Confirming a memory matches itself is not verification.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string ReVerificationProtocolReservedNote { get; set; }

    [Parameter("RESERVED — Bot-Wide OnException() — Considered and Declined (documentation only)", Description = "DECISION MADE: considered during the D108a audit, and explicitly declined — not a future option left open, a closed question with a standing answer.", DefaultValue = "", Group = "ZZ_Setup Guide (read only)")]
    public string OnExceptionHandlerReservedNote { get; set; }

    private static readonly DateTime RoundingChangeDate =
        new DateTime(2024, 2, 12);
    private int PriceDPs =>
        Server.Time.Date >= RoundingChangeDate ? 2 : 1;

    private int _zoneStartTotalMin;
    private int _zoneEndTotalMin;
    private int _placeTotalMin;
    private int _closeTotalMin;
    private int _backstopTotalMin;

    private const string LBL_BUY   = "BST_BUY";
    private const string LBL_SELL  = "BST_SELL";
    private const string LBL_RBUY   = "BST_RBUY";
    private const string LBL_RSELL  = "BST_RSELL";

    private const string LBL_RBUY2  = "BST_RBUY2";
    private const string LBL_RSELL2 = "BST_RSELL2";

    private static readonly Dictionary<string, TradeType> _singleDirDates
        = new Dictionary<string, TradeType>(StringComparer.OrdinalIgnoreCase)
    { };

    private enum State { Idle, WaitingFill, NormOpen, RecovOpen, Done }
    private State  _state     = State.Idle;
    private string _todayKey  = "";
    private bool   _placed    = false;
    private bool   _had22     = false;
    private bool   _carryOver = false;
    private int    _normLots  = 0;
    private string _normDir   = "";

    private int    _recovLots  = 0;
    private double _rSellEntry = 0, _rSellSL = 0, _rSellTP = 0;
    private double _rBuyEntry  = 0, _rBuySL  = 0, _rBuyTP  = 0;
    private int    _lastM1Count = 0;

    private long   _normPositionId = 0L;

    private Bars   _vixBars         = null;
    private bool   _vixTrippedToday = false;

    private bool _d66TrippedToday = false;
    private double _d66YesterdayClose = -1;

    private double _d73SessionOpenPrice = 0;
    private bool   _d73CancelledToday   = false;

    private string _lastHazard2CheckStamp = "";

    private string _lastD105AlertCheckDate = "";

    private string _lastD106StalenessCheckDate = "";

    private string _lastD61StalenessCheckDate = "";

    private const double ClockDriftThresholdMinutes = 5.0;
    private bool   _clockDriftFaultActive  = false;
    private string _lastClockDriftCheckStamp = "";

    private TimeZoneInfo _gtbTimeZoneCached = null;

    private DateTime _lastHazard2UrgentAlert = DateTime.MinValue;
    private System.Collections.Generic.HashSet<string> _d66TriggerDates =
        new System.Collections.Generic.HashSet<string>();
    private bool   _vixAvailable    = false;
    private int    _vixSustainedCount = 0;

    private System.Collections.Generic.HashSet<string> _liveFOMCDates        = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _liveADPDates        = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _liveTechEarningsDates = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _liveFOMCRateDates    = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _liveFOMCMissingDecision = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _fomcMissingDecisionAlerted = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.List<System.Tuple<string,double>> _fedFundsDated =
        new System.Collections.Generic.List<System.Tuple<string,double>>();
    private System.Collections.Generic.HashSet<string> _d2eAlerted = new System.Collections.Generic.HashSet<string>();
    private string _d2eDataAlertDay = "";

    private string _skipLogPath = "";
    private bool   _skipLogFailed = false;
    private System.Collections.Generic.HashSet<string> _liveFOMCDay1Dates    = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _liveCPIDates         = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.Dictionary<string, double> _liveCPISurpriseMoM =
        new System.Collections.Generic.Dictionary<string, double>();
    private System.Collections.Generic.Dictionary<string, double> _liveCPISurpriseYoY =
        new System.Collections.Generic.Dictionary<string, double>();

    private System.Collections.Generic.Dictionary<string, double> _liveCPIYoYActual =
        new System.Collections.Generic.Dictionary<string, double>();

    private System.Collections.Generic.HashSet<string> _livePCEDates =
        new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _liveTestimonyDates   = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _livePowellDates      = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _liveFedSpeakerDates  = new System.Collections.Generic.HashSet<string>();

    private FedSpeakerCalendar _fedCalendar;
    private string _lastCalendarFetch = "";

    private bool _calendarFaultSkipActive = false;

    private bool _fredFaultSkipActive = false;

    private DateTime _lastCalendarRetryAttempt = DateTime.MinValue;
    private const int CalendarRetryIntervalMinutes = 15;

    private bool     _econCalendarFetchDoneToday = false;
    private int      _econCalendarRetryCount = 0;
    private DateTime _lastEconCalendarRetryAttempt = DateTime.MinValue;

    private bool     _lastManualRetryTriggerState = false;

    private DateTime _lastManualRetryHonoredTime = DateTime.MinValue;

    private enum FinnhubFetchResult { Success, AuthError, RateLimited, OtherError, NoApiKey }

    private System.Collections.Generic.HashSet<string> _allFOMCDates         = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allFOMCRateDates     = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allFOMCDay1Dates     = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allCPIDates          = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allTestimonyDates    = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _liveBOJSurpriseDates = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allBOJSurpriseDates  = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allPowellDates       = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _electionSkipDates    = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _inaugEveSet          = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d62PresidentsDaySet  = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _d79PrePresidentsDaySet = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _d70UKRecessionSet = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _d72FAJOSkipSet = new System.Collections.Generic.HashSet<string>();
    private string _d72LastBuildDate = "";
    private System.Collections.Generic.HashSet<string> _d71aSkipSet = new System.Collections.Generic.HashSet<string>();
    private string _d71aLastBuildDate = "";
    private System.Collections.Generic.HashSet<string> _d71bSkipSet = new System.Collections.Generic.HashSet<string>();
    private string _d71bLastBuildDate = "";

    private System.Collections.Generic.HashSet<string> _d67DayAfterTWSet     = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d68TripleWitchingSet = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _allDebateDates       = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _rawDebateDatesOnly   = new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.List<string> _debateDateParseFailures = new System.Collections.Generic.List<string>();

    private int _debateExtraDatesParsedCount = 0;

    private Bars   _bondUSBars = null;
    private Bars   _bondUSH1Bars = null;
    private bool   _d41TrippedToday = false;
    private Bars   _yield2YBars = null;
    private Bars   _d46Bars    = null;
    private Bars   _d47DailyBars = null;
    private Bars   _nasdaqM1Bars = null;
    private bool   _d47TrippedToday = false;
    private int    _d47LastBarCount = 0;

    private readonly Dictionary<string, double>       _fredCurrent = new Dictionary<string, double>();
    private readonly Dictionary<string, List<double>> _fredHistory = new Dictionary<string, List<double>>();
    private readonly Dictionary<string, List<string>> _fredHistoryDates = new Dictionary<string, List<string>>();

    private readonly Dictionary<string, double> _treasury5YCloseByDate = new Dictionary<string, double>();

    private readonly Dictionary<string, double> _treasury2YCloseByDate = new Dictionary<string, double>();
    private bool _treasury5YFetchedThisSession = false;

    private readonly Dictionary<string, string> _lastDailySourceAlertDate = new Dictionary<string, string>();

    private int  _d51TickCount = 0;
    private bool _d51ClosedThisSession = false;

    private Bars _us2YM1Bars  = null;
    private Bars _de2YM1Bars  = null;
    private bool _d52US2YTripped = false;
    private bool _d52DE2YTripped = false;
    private int  _d52US2YLastBarCount = 0;
    private int  _d52DE2YLastBarCount = 0;

    private string _whoLastPHEICDate    = "";
    private string _whoLastOutbreakDate = "";
    private static readonly string _whoDiskPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "US30IntradayRangeBreakoutStrategy", "who_events.txt");
    private Bars   _bondUKBars = null;
    private Bars   _bondEUBars = null;
    private Bars   _yieldBars  = null;
    private Bars   _btcBars    = null;
    private string _bondSkipUntil = "";

    private Bars   _nasdaqBars       = null;

    private Bars   _vixDailyBars     = null;

    private Bars   _d111dYieldDailyBars = null;

    private Bars   _fiveYearYieldDailyBars = null;

    private Bars   _chinaShockDailyBars = null;

    private Bars   _d122QqqDailyBars = null;

    private Bars   _goldDailyBars = null;
    private double _mostRecentZoneRangePct  = -1;
    private double _previousDayZoneRangePct = -1;
    private string _lastZoneSnapshotDate    = "";

    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _nasdaqFinnhubCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _nasdaqFinnhubDataLoaded = false;

    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _nasdaqTwelveDataCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _nasdaqTwelveDataLoaded = false;
    private string _nasdaqSkipUntil  = "";

    private Bars   _oilDailyBars = null;

    private Bars   _d81DailyBars = null;

    private static DateTime DailyBarTradeDate(DateTime dailyBarOpenTime) => dailyBarOpenTime.AddHours(1).Date;

    private Bars   _xlkDailyBars = null;

    private int    _d84ConsecutiveLargeDays = 0;
    private string _d84SkipUntil = "";
    private string _oilSkipUntil = "";

    private System.Collections.Generic.Dictionary<string,DateTime> _faultFirstSeen  = new System.Collections.Generic.Dictionary<string,DateTime>();
    private System.Collections.Generic.Dictionary<string,DateTime> _faultLastAlerted = new System.Collections.Generic.Dictionary<string,DateTime>();
    private bool   _healthReportSentToday = false;
    private bool   _morningFetchDoneToday  = false;

    private string _safetyFolder  = "";
    private string _stateFilePath = "";

    private bool     _diskFaultActive    = false;
    private DateTime _lastDiskFaultAlert = DateTime.MinValue;
    private const int DiskFaultAlertIntervalMinutes = 120;

    private string _fallbackStateFilePath = "";

    private string _logFilePath   = "";
    private int    _partialFillToday = 0;
    private bool   _haltNotified  = false;
    private bool   _stateRestored = false;
    private bool   _startupHealthReported = false;

    private readonly HashSet<int> _alreadyRetriedOrderIds = new HashSet<int>();
    private bool   _isLive        = false;
    private string _d59LastFireDate = null;

    private System.Collections.Generic.HashSet<string> _d64TriggerDates =
        new System.Collections.Generic.HashSet<string>();

    private string _d64LastMeasuredDate = null;

    private Bars _d65Bars = null;
    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _d65FinnhubCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _d65FinnhubDataLoaded = false;
    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _d65TwelveDataCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _d65TwelveDataLoaded = false;

    private Bars _d94Bars = null;
    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _d94FinnhubCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _d94FinnhubDataLoaded = false;
    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _d94TwelveDataCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _d94TwelveDataLoaded = false;

    private Bars _d100Bars = null;
    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _d100FinnhubCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _d100FinnhubDataLoaded = false;
    private System.Collections.Generic.Dictionary<string,
        (double o, double h, double l, double c)> _d100TwelveDataCandles =
        new System.Collections.Generic.Dictionary<string, (double o, double h, double l, double c)>();
    private bool _d100TwelveDataLoaded = false;

    private Dictionary<string, Dictionary<string, double>> _d85SectorCloses =
        new Dictionary<string, Dictionary<string, double>>();
    private bool _d85DataLoaded = false;
    private string _d85LastFetchDate = "";

    private string _d85LastRetryDate = "";

    private bool _d85RetryInProgress = false;

    private double _d86LastSeenValue = double.NaN;
    private string _d86SkipUntil = "";

    private static readonly HashSet<string> D86HistoricalSkipDates = new HashSet<string>
    { };

    private static readonly (string start, string end)[] D23Mode1SkipAllRanges =
    { };
    private static readonly (string start, string end)[] D23Mode2ListPeriodRanges =
    { };

    private static readonly (string start, string end)[] D65HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D74HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D75HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D77HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D60HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D87HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D88HistoricalReplayRanges =
    { };

    private static readonly (string start, string end)[] D80HistoricalReplayRanges =
    { };
    private System.Collections.Generic.HashSet<string> _d65TriggerDates =
        new System.Collections.Generic.HashSet<string>();
    private string _d65LastMeasuredDate = null;
    private Dictionary<string, (double o, double h, double l, double c)>
            _d60Candles = new Dictionary<string, (double, double, double, double)>();
    private bool _d60DataLoaded = false;
    private Dictionary<string, (double o, double h, double l, double c)>
            _d60TwelveDataCandles = new Dictionary<string, (double, double, double, double)>();
    private bool _d60TwelveDataLoaded = false;

    private HashSet<long>   _carryOverStopIds = new HashSet<long>();

    private HashSet<long>   _carryOverPositionIds = new HashSet<long>();
    private HashSet<string> _exceptionDates;

    private Bars _confirmBars;
    private int  _prevConfirmBarCount = 0;

    private Bars _zoneBars;
    private Bars _selfDailyBars;

    private double _normBuyEntry, _normSellEntry;
    private double _normBuySL,    _normSellSL;
    private double _normBuyTP,    _normSellTP;
    private bool   _dayPlaceBuy,  _dayPlaceSell;

    private bool HasOpen(string lbl = null)
    {
        foreach (var p in Positions)
            if (p.SymbolName == SymbolName && (lbl == null || p.Label == lbl))
                return true;
        return false;
    }
    private bool HasPending(string lbl = null)
    {
        foreach (var o in PendingOrders)
            if (o.SymbolName == SymbolName && (lbl == null || o.Label == lbl))
                return true;
        return false;
    }
    private void CancelLabel(string lbl)
    {
        var list = new List<PendingOrder>();
        foreach (var o in PendingOrders)
            if (o.SymbolName == SymbolName && o.Label == lbl) list.Add(o);
        foreach (var o in list) CancelPendingOrder(o);
    }

    private const int FinnhubCallSpacingMs = 1500;
    private void PaceFinnhubCall(string context)
    {
        System.Threading.Thread.Sleep(FinnhubCallSpacingMs);
        Print("IRB |Finnhub call pacing: {0}ms delay before {1}", FinnhubCallSpacingMs, context);
    }

    private void CheckFedCsvConfigured()
    {
        if (_fedCalendar == null) return;
        if (_fedCalendar.CsvConfiguredButEmpty)
            AlertRuleDataMissing("D71/D72 Fed Speaker CSV (Option 2)",
                $"FedSpeakerCsvPath is configured ({FedSpeakerCsvPath}) but produced ZERO " +
                "dates — check the path is correct and that fed_calendar_updater.py has " +
                "actually run. D71/D72 still work via Option 1 (hardcoded) and Option 3 " +
                "(live Finnhub), but Option 2's regional-speaker reliability is currently lost.");
        if (_fedCalendar.ChairCsvConfiguredButEmpty)
            AlertRuleDataMissing("D71/D72 Fed Chair CSV (Option 2)",
                $"FedChairCsvPath is configured ({FedChairCsvPath}) but produced ZERO dates " +
                "— check the path is correct and that fed_calendar_updater.py has actually run.");
    }

    private void CheckFredKeyConfigured()
    {
        if (!string.IsNullOrEmpty(FredApiKey)) return;
        bool anyFredRuleEnabled = BondYieldSkipEnabled > 0 || D41YieldExtremeMode > 0 ||
                                  D51ForceCloseMode > 0;
        if (anyFredRuleEnabled)
            AlertRuleDataMissing("D29/D41/D51 Bond Yield Rules",
                "FredApiKey is BLANK while at least one FRED-dependent rule is enabled " +
                "(BondYieldSkipEnabled, D41YieldExtremeMode, or D51ForceCloseMode). These " +
                "rules have NO live data source at all until a valid key is configured — " +
                "this is different from a wrong/rejected key, which would already produce " +
                "its own separate alert.");
    }

    private void LogNasdaqSymbolProminently()
    {
        if (_nasdaqBars == null || _nasdaqBars.Count == 0) return;
        double lastClose = _nasdaqBars[_nasdaqBars.Count - 1].Close;
        Print("IRB |=== D23/D31 NASDAQ PROXY LOADED: symbol='{0}' latest close={1:F2} — " +
              "VERIFY this is the instrument you intended ===", NasdaqSymbol, lastClose);
        if (_isLive)
            SendAlert($"[{SymbolName}] D23/D31 Nasdaq Proxy Loaded — Please Verify",
                $"NasdaqSymbol is configured as '{NasdaqSymbol}'. The broker just loaded data " +
                $"for that exact symbol, with a latest close of {lastClose:F2}.\n\n" +
                "This is a one-time startup confirmation, not an error — please glance at the " +
                "symbol name and price above and confirm it's actually the Nasdaq-100 instrument " +
                "you intended, not a typo that happens to match a different, unrelated symbol " +
                "your broker also offers. This can't be detected automatically — a wrong-but-" +
                "valid symbol loads successfully and looks identical to the right one.");
    }

    private void CheckClockDrift()
    {
        try
        {

            if (_gtbTimeZoneCached == null)
            {
                try
                {
                    _gtbTimeZoneCached = TimeZoneInfo.FindSystemTimeZoneById("GTB Standard Time");
                }
                catch (Exception ex)
                {

                    Print("IRB |HAZARD-5 GUARD: could not resolve GTB Standard Time for the " +
                          "drift check — skipping this check ({0})", ex.Message);
                    return;
                }
            }

            DateTime serverTimeUnspecified = DateTime.SpecifyKind(Server.Time, DateTimeKind.Unspecified);
            DateTime serverAsUtc = TimeZoneInfo.ConvertTimeToUtc(serverTimeUnspecified, _gtbTimeZoneCached);
            DateTime localUtcNow = DateTime.UtcNow;
            double diffMinutes = Math.Abs((serverAsUtc - localUtcNow).TotalMinutes);

            if (!_isLive) return;

            bool realFault  = diffMinutes > ClockDriftThresholdMinutes;
            bool testForced = ForceClockDriftTestMode;

            if (realFault || testForced)
            {
                _clockDriftFaultActive = true;
                RaiseFaultCritical("ClockDrift",
                    testForced && !realFault
                        ? "TEST MODE — ForceClockDriftTestMode parameter is ON. This is a " +
                          "deliberately simulated fault to verify the pause/alert pathway; " +
                          $"the real measured divergence right now is only {diffMinutes:F1} minutes."
                        : $"Server.Time and the local machine clock differ by {diffMinutes:F1} " +
                          $"minutes (threshold {ClockDriftThresholdMinutes:F0}) — Server.Time as " +
                          $"UTC = {serverAsUtc:yyyy-MM-dd HH:mm:ss}, local UtcNow = " +
                          $"{localUtcNow:yyyy-MM-dd HH:mm:ss}",
                    "CheckClockDrift",
                    "Zone-formation timing and every date-based skip rule cannot be trusted " +
                    "while this persists. New positions are PAUSED until Server.Time and the " +
                    "local clock agree again within " +
                    $"{ClockDriftThresholdMinutes:F0} minutes (or until ForceClockDriftTestMode " +
                    "is turned back OFF, if that is why this fired). This usually means either " +
                    "the VPS clock has drifted (check its NTP sync) or the platform's " +
                    "connection to the broker has gone stale (check the connection).");
            }
            else
            {
                if (_clockDriftFaultActive)
                {
                    _clockDriftFaultActive = false;
                    Print("IRB |HAZARD-5 GUARD: clock drift resolved — Server.Time and the local " +
                          "clock now agree within {0:F1} minutes", diffMinutes);
                }
                ResolveFault("ClockDrift", "CheckClockDrift");
            }
        }
        catch (Exception ex)
        {

            Print("IRB |HAZARD-5 GUARD: clock drift check failed unexpectedly ({0})", ex.Message);
        }
    }

    private void VerifyAndReapplyMissingStops()
    {
        CheckAndReapplyStop(LBL_BUY,    _normBuySL);
        CheckAndReapplyStop(LBL_SELL,   _normSellSL);
        CheckAndReapplyStop(LBL_RBUY,   _rBuySL);
        CheckAndReapplyStop(LBL_RBUY2,  _rBuySL);
        CheckAndReapplyStop(LBL_RSELL,  _rSellSL);
        CheckAndReapplyStop(LBL_RSELL2, _rSellSL);
    }

    private void CheckAndReapplyStop(string label, double intendedSL)
    {
        foreach (var p in Positions)
        {
            if (p.SymbolName != SymbolName || p.Label != label) continue;

            bool hasLiveStop = p.StopLoss.HasValue && p.StopLoss.Value > 0;
            if (hasLiveStop) continue;

            if (intendedSL > 0)
            {
                p.ModifyStopLossPrice(intendedSL);
                Print("IRB |HAZARD-2 GUARD: {0} position (id={1}) found OPEN with NO stop-loss " +
                      "at the broker — re-applied intended SL {2:F2} on reconnect",
                      label, p.Id, intendedSL);
                if (_isLive)
                {
                    LogEvent("SL_REAPPLIED_ON_RECONNECT", $"{label} id={p.Id} SL={intendedSL:F2}");
                    SendAlert($"[{SymbolName}] Stop-Loss Re-Applied On Reconnect",
                        $"{label} position (id={p.Id}) was found open with NO stop-loss set at " +
                        $"the broker after a restart/reconnect. Re-applied the intended SL at " +
                        $"{intendedSL:F2}. This likely means the connection dropped between the " +
                        $"position opening and its stop-loss being confirmed. Please verify " +
                        $"manually that this is correct.");
                }
            }
            else
            {

                Print("IRB |HAZARD-2 GUARD: {0} position (id={1}) OPEN with NO stop-loss AND no " +
                      "known intended SL to re-apply — MANUAL INTERVENTION REQUIRED", label, p.Id);
                if (_isLive && (Server.Time - _lastHazard2UrgentAlert).TotalMinutes >= 60)
                {
                    _lastHazard2UrgentAlert = Server.Time;
                    LogEvent("SL_MISSING_NO_FALLBACK", $"{label} id={p.Id}");
                    SendAlert($"[{SymbolName}] URGENT — Unprotected Position, No Fallback SL",
                        $"{label} position (id={p.Id}) is OPEN with NO stop-loss at the broker, " +
                        $"and no valid intended SL price is available to re-apply automatically " +
                        $"(likely because today's saved state could not be restored). THIS " +
                        $"POSITION IS CURRENTLY UNPROTECTED. Manual intervention is required " +
                        $"immediately.\n\n" +
                        $"HOW TO FIX THIS NOW:\n" +
                        $"  1. Open cTrader and find the {label} position (id={p.Id}) on {SymbolName}.\n" +
                        $"  2. Right-click the position → Modify, and set a stop-loss price " +
                        $"yourself at a level appropriate for current market conditions and your " +
                        $"own risk tolerance. The bot cannot choose this price for you right now " +
                        $"because it has no reliable saved reference for what it should be.\n" +
                        $"  3. Alternatively, if you are unsure what level to use, you can close " +
                        $"the position entirely instead of setting a stop.\n\n" +
                        $"HOW TO STOP THESE MESSAGES:\n" +
                        $"  Once a real stop-loss exists on this position (whether you set it " +
                        $"manually, or the bot's own logic re-applies a valid one on a later " +
                        $"check), this alert stops automatically — no action needed beyond fixing " +
                        $"the position itself. If you take no action, this same message will " +
                        $"repeat once every hour for as long as the position remains open with no " +
                        $"stop-loss, by design — this is intentionally NOT a one-time alert, " +
                        $"since a silently unprotected position is the exact failure mode this " +
                        $"check exists to prevent.");
                }
            }
        }
    }

    private void CloseLabel(string lbl)
    {
        var list = new List<Position>();
        foreach (var p in Positions)
            if (p.SymbolName == SymbolName && p.Label == lbl) list.Add(p);
        foreach (var p in list)
        {
            Print("IRB | CloseLabel({0}) — closing orphaned position at {1:F1}", lbl, p.EntryPrice);
            ClosePosition(p);
        }
    }

    private bool NormalWasStoppedOut()
    {
        for (int i = History.Count - 1; i >= Math.Max(0, History.Count - 10); i--)
        {
            var h = History[i];
            if (h.SymbolName != SymbolName) continue;
            if (h.Label != LBL_BUY && h.Label != LBL_SELL) continue;

            if (RecoveryMode == 2)
            {

                double slPrice = (h.Label == LBL_BUY) ? _normBuySL  : _normSellSL;
                double tpPrice = (h.Label == LBL_BUY) ? _normBuyTP  : _normSellTP;
                double distSL  = Math.Abs(h.ClosingPrice - slPrice);
                double distTP  = Math.Abs(h.ClosingPrice - tpPrice);
                return distSL < distTP;
            }

            return h.NetProfit < 0;
        }
        return false;
    }

    private bool StoppedOutByPrice()
    {
        for (int i = History.Count - 1; i >= Math.Max(0, History.Count - 10); i--)
        {
            var h = History[i];
            if (h.SymbolName != SymbolName) continue;
            if (h.Label != LBL_BUY && h.Label != LBL_SELL) continue;
            double slPrice = (h.Label == LBL_BUY) ? _normBuySL : _normSellSL;
            double tpPrice = (h.Label == LBL_BUY) ? _normBuyTP : _normSellTP;
            return Math.Abs(h.ClosingPrice - slPrice) < Math.Abs(h.ClosingPrice - tpPrice);
        }
        return false;
    }

    private bool StoppedOutByLivePrice()
    {
        if (_normDir == "") return false;
        double slPrice = (_normDir == "BUY") ? _normBuySL : _normSellSL;
        double tpPrice = (_normDir == "BUY") ? _normBuyTP : _normSellTP;

        double livePrice = (_normDir == "BUY") ? Symbol.Bid : Symbol.Ask;

        return Math.Abs(livePrice - slPrice) < Math.Abs(livePrice - tpPrice);
    }

    private bool TodayHasOpen(string lbl)
    {
        foreach (var p in Positions)
        {

            if (p.SymbolName != SymbolName) continue;

            if (p.Label != lbl) continue;

            if (_carryOverPositionIds.Contains(p.Id)) continue;

            return true;
        }
        return false;
    }

    private int NormClosedAtSLById()
    {

        if (_normPositionId == 0L) return 0;

        int start = History.Count - 1;
        int stop  = Math.Max(0, History.Count - 30);
        for (int i = start; i >= stop; i--)
        {
            var h = History[i];

            if (h.PositionId != _normPositionId) continue;

            return (h.NetProfit < 0) ? 1 : -1;
        }

        return 0;
    }

    private void CancelAllPending()
    {
        var list = new List<PendingOrder>();
        foreach (var o in PendingOrders)
            if (o.SymbolName == SymbolName) list.Add(o);
        foreach (var o in list) CancelPendingOrder(o);
    }
    private void CloseAll()
    {
        var list = new List<Position>();
        foreach (var p in Positions)
            if (p.SymbolName == SymbolName) list.Add(p);
        foreach (var p in list) ClosePosition(p);
    }

    protected override void OnStart()
    {

        PendingOrders.Cancelled += OnPendingOrderCancelled;

        _lastManualRetryTriggerState = EconCalendarManualRetryTrigger;

        _fedCalendar = new FedSpeakerCalendar(FedSpeakerCsvPath, FedChairCsvPath);
        string todayInit = Server.Time.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        _fedCalendar.RefreshCsv(todayInit);
        Print("IRB |" + _fedCalendar.DiagnosticSummary());
        CheckFedCsvConfigured();

        _exceptionDates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(ExceptionDatesParam))
            foreach (var s in ExceptionDatesParam.Split(';'))
                if (!string.IsNullOrWhiteSpace(s)) _exceptionDates.Add(s.Trim());

        _zoneStartTotalMin = ZoneStartHour * 60 + ZoneStartMin;
        _zoneEndTotalMin   = ZoneEndHour   * 60 + ZoneEndMin;
        _placeTotalMin     = PlaceHour     * 60 + PlaceMinute;
        _closeTotalMin     = CloseHour     * 60;
        _backstopTotalMin  = _closeTotalMin + 50;

        double normTotalBuf  = NormEntryOffset  + NormSLOffset;
        double recovTotalBuf = RecovEntryOffset + RecovSLOffset;

        Print("US30 Intraday Range Breakout Strategy — CONFIGURATION:");
        Print("  Server.Time = {0} (EET reference)", Server.Time);
        bool isSumNow = EETHoursOffset() == 3;
        int  curOffset = isSumNow ? BarUTCOffsetSummer : BarUTCOffsetWinter;
        Print("  BarUTCOffset winter={0} summer={1} → current adj={2}h ({3})",
              BarUTCOffsetWinter, BarUTCOffsetSummer,
              curOffset == 99 ? 0 : EETHoursOffset() - curOffset,
              isSumNow ? "SUMMER" : "WINTER");
        Print("  Session (EET): Zone {0:D2}:{1:D2}–{2:D2}:{3:D2}  Place {4:D2}:{5:D2}  Close {6:D2}:00",
              ZoneStartHour, ZoneStartMin, ZoneEndHour, ZoneEndMin,
              PlaceHour, PlaceMinute, CloseHour);
        Print("  Normal:   Entry±{0}  SL±{1}  buffer={2}  TPK={3}",
              NormEntryOffset, NormSLOffset, normTotalBuf, NormTPK);
        Print("  Recovery: Entry±{0}  SL±{1}  buffer={2}  TPK={3}  Mult={4}x",
              RecovEntryOffset, RecovSLOffset, recovTotalBuf, RecovTPK, RecovMultiplier);
        Print("  Rounding: 1dp before 2024-02-12 | 2dp from 2024-02-12");
        Print("  Risk: ${0} per normal trade  |  MaxLots: {1}",
              NormRisk, MaxLots > 0 ? MaxLots.ToString() : "uncapped");

        _zoneBars = MarketData.GetBars(TimeFrame.Minute);
        Print("  Zone bars: M1 series loaded ({0} bars)", _zoneBars.Count);
        _selfDailyBars = MarketData.GetBars(TimeFrame.Daily, SymbolName);
        Print("  Self daily bars loaded ({0} days)", _selfDailyBars != null ? _selfDailyBars.Count : 0);

        if (UseBarCloseConfirm)
        {
            _confirmBars = MarketData.GetBars(ConfirmTimeFrame);
            _prevConfirmBarCount = _confirmBars.Count;
            Print("  Entry: CANDLE CLOSE past entry on {0} (bar-close confirmation)",
                  ConfirmTimeFrame);
        }
        else
            Print("  Entry: STOP ORDER (immediate price touch — no candle-close confirmation)");

        string modeDesc = RecoveryMode == 1 ? "1 = PRE-PLACED at the placement time (anti-same-dir guard active)"
                        : RecoveryMode == 2 ? "2 = PRICE COMPARISON (deferred + closing price vs SL)"
                                            : "0 = DEFERRED (default, placed in fill tracker)";
        Print("  RecoveryMode: {0}", modeDesc);
        Print("  ForceRecoveryOnSL: {0}", ForceRecoveryOnSL);

        _isLive = (RunningMode == RunningMode.RealTime);

        if (_isLive)
        {
            StartAlertSender();
            UpdateAlertHold(Server.Time.Hour * 60 + Server.Time.Minute);
        }
        if (_isLive)
        {
            SetupSafetyInfrastructure();

            HandleDiskWriteResult(TestStateFileWritable());

            CheckClockDrift();

            CheckFredKeyConfigured();

            ReconstructFromBrokerState();
        }

        BuildStaticDateSets();

        if (_isLive && !string.IsNullOrEmpty(FinnhubApiKey))
            HandleCalendarFetchResult(FetchFinnhubCalendar());
        if (_isLive && !string.IsNullOrEmpty(RapidApiKey))
            FetchTraderCalendar();
        if (_isLive && !string.IsNullOrEmpty(RapidApiKey) && (D120TechEarningsLongStreakGuardMode == 1 || D132TechEarningsQuietZoneYieldGuardMode == 1 || D133TechEarningsVixGuardMode == 1))
            FetchYahooFinanceEarnings();
        if (_isLive && !string.IsNullOrEmpty(EconCalendarApiKey))

            _econCalendarFetchDoneToday = FetchEconCalendarCPI();
        MergeCalendarSets();
        CheckFomcCalendarCoverage();
        InitElectionAndInaugSets();

        if (D7bEuClosureExtremeZoneMode == 1 || D7cEuClosureThinZoneMode == 1)
        {
            var d7Ok = new System.Collections.Generic.List<string>();
            var d7Bad = new System.Collections.Generic.List<string>();
            int d7Past = 0;
            string d7Today = Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var raw in D7EuExtraHolidayDates())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string n = NormaliseBlockDate(raw);
                DateTime chk;
                if (!DateTime.TryParseExact(n, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out chk)) { d7Bad.Add(raw.Trim()); continue; }
                d7Ok.Add(n);
                if (string.CompareOrdinal(n, d7Today) < 0) d7Past++;
            }
            Print("IRB |REMINDER: " + (D7EuGovFeedMode == 1 ? "the automatic UK holiday feed is ON — one-offs are covered " +
                  "automatically when it loads; the manual slots below are the BACKUP. " : "the automatic UK holiday feed is OFF. ") +
                  "UK bank holidays go in 'D7 EU — London holiday date 1-10'. Check https://www.gov.uk/bank-holidays " +
                  "(England and Wales, 'Upcoming bank holidays'). Entered ({0} of 10): {1}. {2} already passed — " +
                  "clear and reuse those slots. Formats accepted: 2027-05-03, 20270503 or 03.05.2027.",
                  d7Ok.Count, d7Ok.Count == 0 ? "none" : string.Join(", ", d7Ok), d7Past);
            if (d7Bad.Count > 0)
            {
                string m = "UNREADABLE UK holiday date(s): " + string.Join(", ", d7Bad) + ". These are IGNORED " +
                           "until corrected. Use 2027-05-03, 20270503 or 03.05.2027.";
                Print("IRB |" + m);
                SendAlert($"[{SymbolName}] D7 EU holiday date unreadable", m);
            }
        }

        {
            var pbOk = new System.Collections.Generic.List<string>();
            var pbBad = new System.Collections.Generic.List<string>();
            foreach (var raw in new[] { BlockDate1, BlockDate2, BlockDate3, BlockDate4, BlockDate5,
                                        BlockDate6, BlockDate7, BlockDate8, BlockDate9, BlockDate10 })
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string n = NormaliseBlockDate(raw);
                DateTime chk;
                if (!DateTime.TryParseExact(n, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out chk)) { pbBad.Add(raw.Trim()); continue; }
                pbOk.Add(n);
            }
            int pbYear = Server.Time.Year;
            string pbDec31 = pbYear.ToString(CultureInfo.InvariantCulture) + "-12-31";
            DayOfWeek pbDec31Day = new DateTime(pbYear, 12, 31).DayOfWeek;
            string pbDec31Note;
            if (pbDec31Day == DayOfWeek.Saturday || pbDec31Day == DayOfWeek.Sunday)
                pbDec31Note = "falls on a " + pbDec31Day + " - nothing to block.";
            else if (IsPersonallyBlocked(pbDec31))
                pbDec31Note = "blocked.";
            else
                pbDec31Note = "not blocked - to skip it, enter " + pbDec31 + ". " +
                              (D17aDec31GuardMode == 1 ? "D17a is ON and skips it by date anyway."
                                                       : "D17a is NOT on, so no rule skips it.");
            Print("IRB |REMINDER: Personal Block dates entered ({0} of 10): {1}. 31 December {2}: {3}",
                  pbOk.Count, pbOk.Count == 0 ? "none" : string.Join(", ", pbOk), pbYear, pbDec31Note);

            Print("IRB |REMINDER: one-off US market closures (e.g. a national day of mourning - NYSE closed 2025-01-09) are NOT " +
                  "built in. Check https://www.nyse.com/markets/hours-calendars (regular holidays and early closes) and " +
                  "NYSE/ICE news https://ir.theice.com/press/default.aspx (one-off closures, announced a few days ahead), or " +
                  "Finnhub's list https://finnhub.io/api/v1/stock/market-holiday?exchange=US&token=YOUR_KEY - then enter " +
                  "the date in a Personal Block slot if you want that day skipped.");
            if (pbBad.Count > 0)
            {
                string m = "UNREADABLE Personal Block date(s): " + string.Join(", ", pbBad) + ". These are IGNORED - " +
                           "the bot WILL trade on those days - until corrected. Type the date as yyyy-MM-dd, e.g. " +
                           pbDec31 + ".";
                Print("IRB |" + m);
                SendAlert($"[{SymbolName}] Personal Block date unreadable", m);
            }
        }

        FetchGovUkHolidays();

        if (_isLive && !string.IsNullOrEmpty(FredApiKey))
            FetchFredData();

        FetchBundesbankDE30Y().GetAwaiter().GetResult();
        FetchBoEUK30Y().GetAwaiter().GetResult();
        FetchECBDE10Y().GetAwaiter().GetResult();
        FetchECBDE2Y().GetAwaiter().GetResult();
        FetchBoEUK10Y().GetAwaiter().GetResult();
        FetchBoEUK5Y().GetAwaiter().GetResult();

        FetchTreasuryGov5Y();
        if ((D60Mode == 1 || D87BankingCrashVixMode == 1 || D88BankingWeakCloseMode == 1) && !string.IsNullOrEmpty(FinnhubApiKey))
        {
            PaceFinnhubCall("D60 candles (OnStart)");
            FetchD60Candles().GetAwaiter().GetResult();
        }
        if ((D60Mode == 1 || D87BankingCrashVixMode == 1 || D88BankingWeakCloseMode == 1) && !_d60DataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
            FetchD60TwelveDataCandles().GetAwaiter().GetResult();

        if ((D65LargeMoveSkipMode == 1 || XLVMoveNoticeMode == 1) && !string.IsNullOrEmpty(D65Symbol))
        {
            _d65Bars = TryLoadDailyBars(D65Symbol, "D65-XLV");
            if (_d65Bars == null || _d65Bars.Count == 0)
            {
                Print("IRB |D65: broker symbol '{0}' unavailable — falling back to Finnhub", D65Symbol);
                if (!string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(D65FinnhubSymbol))
                {
                    PaceFinnhubCall("D65 fallback candles (OnStart)");
                    FetchD65FinnhubCandles().GetAwaiter().GetResult();
                }
                if (!_d65FinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                    FetchD65TwelveDataCandles().GetAwaiter().GetResult();
            }
        }

        if (D94UtilitiesStressGuardMode == 1 && !string.IsNullOrEmpty(D94Symbol))
        {
            _d94Bars = TryLoadDailyBars(D94Symbol, "D94-XLU");
            if (_d94Bars == null || _d94Bars.Count == 0)
            {
                Print("IRB |D94: broker symbol '{0}' unavailable — falling back to Finnhub", D94Symbol);
                if (!string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(D94FinnhubSymbol))
                {
                    PaceFinnhubCall("D94 fallback candles (OnStart)");
                    FetchD94FinnhubCandles().GetAwaiter().GetResult();
                }
                if (!_d94FinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                    FetchD94TwelveDataCandles().GetAwaiter().GetResult();
            }
        }

        if ((D100FinancialsBreakoutMode == 1 || D101DayOfWeekFinancialsMode == 1) && !string.IsNullOrEmpty(D100Symbol))
        {
            _d100Bars = TryLoadDailyBars(D100Symbol, "D100-XLF");
            if (_d100Bars == null || _d100Bars.Count == 0)
            {
                Print("IRB |D100: broker symbol '{0}' unavailable — falling back to Finnhub", D100Symbol);
                if (!string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(D100FinnhubSymbol))
                {
                    PaceFinnhubCall("D100 fallback candles (OnStart)");
                    FetchD100FinnhubCandles().GetAwaiter().GetResult();
                }
                if (!_d100FinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                    FetchD100TwelveDataCandles().GetAwaiter().GetResult();
            }
        }

        if (_isLive && (D54PHEICMode == 1 || D54OutbreakMode == 1))
            InitWHO();

        if (!string.IsNullOrEmpty(VixSymbolName))
        {
            TryLoadVixSymbol();
            _vixDailyBars = TryLoadDailyBars(VixSymbolName, VixDailyTag);
        }
        TryVixClsFallback();
        if (BondYieldSkipEnabled > 0)
        {
            _bondUSBars = TryLoadDailyBars(BondUSSymbol, "D29-US");
            _bondUKBars = TryLoadDailyBars(BondUKSymbol, "D29-UK");
            _bondEUBars = TryLoadDailyBars(BondEUSymbol, "D29-EU");
        }

        if (D41IntraCheck == 1 && !string.IsNullOrEmpty(D41BondSymbol))
        {
            try
            {
                _bondUSH1Bars = MarketData.GetBars(TimeFrame.Hour, D41BondSymbol);
                if (_bondUSH1Bars != null && _bondUSH1Bars.Count > 0)
                    Print("IRB |D41 H1 bars '{0}' loaded ({1} bars)", D41BondSymbol, _bondUSH1Bars.Count);
                else
                {
                    Print("IRB |D41 H1 bars '{0}' empty — intraday check disabled", D41BondSymbol);
                    AlertRuleDataMissing("D41 Intraday (H1)",
                        $"D41IntraCheck is On but the H1 bars for {D41BondSymbol} loaded empty " +
                        "— the intraday extreme monitor will not run today. The daily-bar D41 " +
                        "check (if also enabled) is unaffected.");
                }
            }
            catch (Exception ex)
            {
                Print("IRB |D41 H1 bars load failed: {0}", ex.Message);
                AlertRuleDataMissing("D41 Intraday (H1)",
                    $"D41IntraCheck is On but loading H1 bars for {D41BondSymbol} threw an " +
                    $"exception: {ex.Message}. The intraday extreme monitor will not run today.");
            }
        }
        if (D41YieldExtremeMode != 0 && D41YieldExtremeMode != -1 && !string.IsNullOrEmpty(D41BondSymbol))
            _yieldBars = TryLoadDailyBars(D41BondSymbol, "D41-yield");
        if (D42BTCCrashMode == 1 && !string.IsNullOrEmpty(D42BTCSymbol))
            _btcBars = TryLoadDailyBars(D42BTCSymbol, "D42-BTC");
        if (D44YieldMoveMode == 1 && !string.IsNullOrEmpty(D44Yield2YSymbol))
            _yield2YBars = TryLoadDailyBars(D44Yield2YSymbol, "D44-2Y");
        if (D46Mode == 1 && !string.IsNullOrEmpty(D46Symbol))
            _d46Bars = TryLoadDailyBars(D46Symbol, "D46-stress");
        if (D47Mode > 0 && !string.IsNullOrEmpty(D47Symbol))
        {
            _d47DailyBars = TryLoadDailyBars(D47Symbol, "D47-daily");
            if (D47Mode == 2 || D47Mode == 3)
            {
                try
                {
                    _nasdaqM1Bars = MarketData.GetBars(TimeFrame.Minute, D47Symbol);
                    Print("IRB |D47 Nasdaq M1 bars '{0}' loaded ({1} bars)", D47Symbol,
                          _nasdaqM1Bars != null ? _nasdaqM1Bars.Count : 0);
                }
                catch (Exception ex) { Print("IRB |D47 M1 load failed: {0}", ex.Message); }
            }
        }
        if (D52Mode == 1)
        {
            if (!string.IsNullOrEmpty(D52US2YSymbol))
                try { _us2YM1Bars = MarketData.GetBars(TimeFrame.Minute, D52US2YSymbol); Print("IRB |D52 US2Y M1 '{0}' loaded ({1} bars)", D52US2YSymbol, _us2YM1Bars?.Count ?? 0); }
                catch (Exception ex) { Print("IRB |D52 US2Y M1 load failed: {0}", ex.Message); }
            if (!string.IsNullOrEmpty(D52DE2YSymbol))
                try { _de2YM1Bars = MarketData.GetBars(TimeFrame.Minute, D52DE2YSymbol); Print("IRB |D52 DE2Y M1 '{0}' loaded ({1} bars)", D52DE2YSymbol, _de2YM1Bars?.Count ?? 0); }
                catch (Exception ex) { Print("IRB |D52 DE2Y M1 load failed: {0}", ex.Message); }
        }

        bool f1NasdaqRulesOn = (NasdaqCorrectionSkipMode > 0 || NasdaqDropEnabled > 0);
        {
            if (!string.IsNullOrEmpty(NasdaqSymbol))
                _nasdaqBars = TryLoadDailyBars(NasdaqSymbol, "D23/D31-NDX");

            if (f1NasdaqRulesOn && _isLive && (_nasdaqBars == null || _nasdaqBars.Count == 0) &&
                !string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(NasdaqFinnhubSymbol))
            {
                FetchD23FinnhubCandles().GetAwaiter().GetResult();
            }
            if (f1NasdaqRulesOn && _isLive && (_nasdaqBars == null || _nasdaqBars.Count == 0) &&
                !_nasdaqFinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
            {
                FetchD23TwelveDataCandles().GetAwaiter().GetResult();
            }

            if (f1NasdaqRulesOn && !string.IsNullOrEmpty(NasdaqSymbol)) LogNasdaqSymbolProminently();

            if (D111FreshYieldSpikeGuardMode == 1 && !string.IsNullOrEmpty(FiveYearYieldSymbolName))
                _fiveYearYieldDailyBars = TryLoadDailyBars(FiveYearYieldSymbolName, "D111-5Y-Yield-Daily");

            if (D111dFreshIntradayHighGuardMode == 1 && !string.IsNullOrEmpty(D111dSymbolName))
                _d111dYieldDailyBars = TryLoadDailyBars(D111dSymbolName, "D111d-Yield-Daily");

            if (!string.IsNullOrEmpty(ChinaShockSymbolName))
                _chinaShockDailyBars = TryLoadDailyBars(ChinaShockSymbolName, "D121-ChinaShock-Daily");

            if (!string.IsNullOrEmpty(D122QqqSymbolName))
                _d122QqqDailyBars = TryLoadDailyBars(D122QqqSymbolName, "D122-QQQ-Daily");

            if (!string.IsNullOrEmpty(OilSymbolName))
                _oilDailyBars = TryLoadDailyBars(OilSymbolName, "D77-Oil-Daily");

            if (!string.IsNullOrEmpty(D135GoldSymbolName))
                _goldDailyBars = TryLoadDailyBars(D135GoldSymbolName, "D135-Gold-Daily");

                _d81DailyBars = TryLoadDailyBars(SymbolName, "D81-SelfDaily");

                if (D118eTechSectorGuardMode == 1 && !string.IsNullOrEmpty(D118eXlkSymbolName))
                    _xlkDailyBars = TryLoadDailyBars(D118eXlkSymbolName, "D118e-XLK");

            if (_isLive && D77OilNegativeMode == 1 &&
                (_oilDailyBars == null || _oilDailyBars.Count == 0) &&
                !string.IsNullOrEmpty(FredApiKey))
            {
                bool oilOk = FetchFredSeriesInto("DCOILWTICO", "DCOILWTICO", "D77 Oil Fallback");
                if (!oilOk)
                    AlertRuleDataMissing("D77 Negative Oil Price Guard",
                        $"Broker oil symbol ('{OilSymbolName}') is unavailable AND the FRED " +
                        "DCOILWTICO fallback also failed to load. D77 cannot evaluate until one " +
                        "of these recovers at the next OnStart or daily rollover.");
            }

            if (_isLive)
            {
                string startupToday = Server.Time.ToString("yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (f1NasdaqRulesOn && !string.IsNullOrEmpty(NasdaqSymbol))
                {
                    CheckNasdaqDrop(startupToday);
                    if (!string.IsNullOrEmpty(_nasdaqSkipUntil))
                        Print("IRB |Startup retrospective D23/D31 check: Nasdaq condition active, skip until {0}",
                              _nasdaqSkipUntil);
                    else
                        Print("IRB |Startup retrospective D23/D31 check: no Nasdaq drop condition currently active");
                }

                if (D77OilNegativeMode == 1)
                {
                    CheckOilNegative(startupToday);
                    if (!string.IsNullOrEmpty(_oilSkipUntil))
                        Print("IRB |Startup retrospective D77 check: negative oil condition active, skip until {0}",
                              _oilSkipUntil);
                }
            }
        }

        if (_isLive) SendStartupHealthReport();

        CheckUKFiscalCalendar();

        CheckOptionsExpiry();

        if (_isLive && D85SectorRotationMode == 1 && !string.IsNullOrEmpty(TwelveDataApiKey))
        {
            int eetMinNow = Server.Time.Hour * 60 + Server.Time.Minute;
            int minutesUntilDecision = _placeTotalMin - eetMinNow;

            if (minutesUntilDecision > 5 || minutesUntilDecision < 0)
            {

                FetchD85SectorData().GetAwaiter().GetResult();
            }
            else if (!_d85RetryInProgress)
            {
                _d85RetryInProgress = true;
                Print("IRB |D85: OnStart is running only {0} minute(s) before today's decision — " +
                      "fetching sector data in the BACKGROUND instead of blocking startup, so " +
                      "nothing else is delayed. D85 may not have data in time for today " +
                      "specifically; everything else proceeds normally.", minutesUntilDecision);
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try { await FetchD85SectorData(); }
                    catch (Exception ex) { Print("IRB |D85: OnStart background fetch threw — {0}", ex.Message); }
                    finally { _d85RetryInProgress = false; }
                });
            }
        }

        RunStartupGuard();
    }

    protected override void OnTick()
    {
        if (_isLive) CheckSymbolHalt();

        CheckD105FomcUpcomingAlert();

        CheckD106JacksonHoleStaleness();

        CheckD61CPIStaleness();

        if (_isLive) RetryVixMinuteBarsBeforeZone();

        if ((_state == State.NormOpen || _state == State.RecovOpen))
        {
            string nowStamp = Server.Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (nowStamp != _lastHazard2CheckStamp)
            {
                _lastHazard2CheckStamp = nowStamp;
                VerifyAndReapplyMissingStops();
            }
        }

        {
            string clockStamp = Server.Time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (clockStamp != _lastClockDriftCheckStamp)
            {
                _lastClockDriftCheckStamp = clockStamp;
                CheckClockDrift();
            }
        }

        if (VIXZoneSkipMode > 0 && _vixAvailable && !_vixTrippedToday && _vixBars != null && _vixBars.Count > 0)
        {
            int m = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m >= _zoneStartTotalMin && m <= _zoneEndTotalMin)
            {
                double vixLevel = _vixBars.ClosePrices.LastValue;
                if (vixLevel >= VixSkipLevel)
                {
                    _vixTrippedToday = true;
                    Print("IRB |D27 VIX {0:F2}≥{1:F0} at {2:HH:mm} — day CANCELLED", vixLevel, VixSkipLevel, Server.Time);
                    if (_isLive) { LogEvent("D27_TRIPPED",$"VIX={vixLevel:F2}"); SendAlert($"[{SymbolName}] D27 VIX Skip",$"VIX hit {vixLevel:F2} (≥{VixSkipLevel:F0}) at {Server.Time:HH:mm} EET. No trade today."); }
                }
            }
        }

        if ((D66CircuitBreakerMode == 1 || D66aMode == 1 || D66bMode == 1) && !_d66TrippedToday && _d66YesterdayClose > 0
            && _zoneBars != null && _zoneBars.Count > 0)
        {
            int m66 = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m66 >= _zoneStartTotalMin && m66 <= _zoneEndTotalMin)
            {
                double currentPrice = _zoneBars.ClosePrices.LastValue;
                double dropPct = (_d66YesterdayClose - currentPrice) / _d66YesterdayClose * 100.0;

                if ((D66CircuitBreakerMode == 1 && dropPct >= D66LevelPct - 1e-9) ||
                    (D66aMode == 1 && dropPct >= D66aLevelPct - 1e-9) ||
                    (D66bMode == 1 && dropPct >= D66bLevelPct - 1e-9))
                {
                    _d66TrippedToday = true;
                    string today66 = dk();
                    _d66TriggerDates.Add(today66);
                    Print("IRB |D66 circuit-breaker level hit: US30 down {0:F2}% from yesterday's " +
                          "close {1:F2} (current {2:F2}) ≥ {3:F2}% threshold at {4:HH:mm} — day " +
                          "CANCELLED, skipping next {5} trading day(s)",
                          dropPct, _d66YesterdayClose, currentPrice, D66LevelPct, Server.Time, D66SkipDaysAfter);
                    if (_isLive)
                    {
                        LogEvent("D66_TRIPPED", $"Drop={dropPct:F2}%");
                        SendAlert($"[{SymbolName}] D66 Circuit Breaker Level Skip",
                            $"US30 dropped {dropPct:F2}% from yesterday's close ({_d66YesterdayClose:F2} " +
                            $"→ {currentPrice:F2}) at {Server.Time:HH:mm} EET — matching a real market-" +
                            $"wide circuit breaker level ({D66LevelPct:F1}%). No trade today, and the " +
                            $"next {D66SkipDaysAfter} trading day(s) will also be skipped.");

                        PersistStateToDisk();
                    }
                }
            }
        }

        if (D73RecoveryGuardMode == 1 && _d73SessionOpenPrice <= 0
            && _zoneBars != null && _zoneBars.Count > 0)
        {
            int m73 = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m73 >= _zoneStartTotalMin && m73 <= _zoneEndTotalMin)
            {
                _d73SessionOpenPrice = _zoneBars.OpenPrices.LastValue;
                Print("IRB |D73 session-open captured: {0:F2} at {1:HH:mm} EET",
                      _d73SessionOpenPrice, Server.Time);
            }
        }

        if (D41IntraCheck == 1 && D41YieldExtremeMode > 0 && !_d41TrippedToday
            && _bondUSH1Bars != null && _bondUSH1Bars.Count > 0)
        {
            int m = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m >= _zoneStartTotalMin && m <= _zoneEndTotalMin)
            {

                int h1Lookback = (D41YieldExtremeMode == 3 ? D41SelfDeterminedDays : D41LookbackDays) * 9;
                if (IsYieldAtNDayExtremeH1(h1Lookback))
                {
                    _d41TrippedToday = true;
                    Print("IRB |D41 H1 yield extreme at {0:HH:mm} — day CANCELLED (lookback={1}h)",
                          Server.Time, h1Lookback);
                    if (_isLive)
                        SendAlert($"[{SymbolName}] D41 Yield H1 Skip",
                                  $"UST10Y H1 bar at new {h1Lookback/9}-day extreme at {Server.Time:HH:mm} EET.");
                }
            }
        }

        if (D51ForceCloseMode == 1 && !_d51ClosedThisSession && HasOpen("BST_"))
        {
            _d51TickCount++;
            if (_d51TickCount % 2 == 0)
            {
                string breachDesc;
                if (IsD51YieldLevelBreached(out breachDesc))
                {
                    ForceCloseAllBotPositionsAndOrders($"D51 yield level: {breachDesc}");
                    _d51ClosedThisSession = true;
                }
            }
        }

        if (D52Mode == 1 && _us2YM1Bars != null && !_d52US2YTripped)
        {
            int m52 = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m52 >= _zoneStartTotalMin && m52 <= _zoneEndTotalMin
                && _us2YM1Bars.Count != _d52US2YLastBarCount)
            {
                _d52US2YLastBarCount = _us2YM1Bars.Count;
                if (CheckD52Intraday(_us2YM1Bars, "US2Y"))
                    _d52US2YTripped = true;
            }
        }

        if (D52Mode == 1 && _de2YM1Bars != null && !_d52DE2YTripped)
        {
            int m52 = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m52 >= _zoneStartTotalMin && m52 <= _zoneEndTotalMin
                && _de2YM1Bars.Count != _d52DE2YLastBarCount)
            {
                _d52DE2YLastBarCount = _de2YM1Bars.Count;
                if (CheckD52Intraday(_de2YM1Bars, "DE2Y"))
                    _d52DE2YTripped = true;
            }
        }

        if ((D47Mode == 2 || D47Mode == 3) && !_d47TrippedToday
            && _nasdaqM1Bars != null && _nasdaqM1Bars.Count > 1)
        {
            int m47 = Server.Time.Hour * 60 + Server.Time.Minute;
            if (m47 >= _zoneStartTotalMin && m47 <= _zoneEndTotalMin
                && _nasdaqM1Bars.Count != _d47LastBarCount)
            {
                _d47LastBarCount = _nasdaqM1Bars.Count;
                CheckD47Intraday();
            }
        }

        if (_fedCalendar != null)
        {
            string today = dk();
            _fedCalendar.RefreshCsv(today);
            CheckFedCsvConfigured();
        }

        if (_isLive && !_morningFetchDoneToday && !string.IsNullOrEmpty(FinnhubApiKey))
        {
            int  hm  = Server.Time.Hour * 60 + Server.Time.Minute;
            bool scheduledTimeReached = hm >= (MorningFetchHour * 60 + MorningFetchMin);

            bool retryDue = _lastCalendarRetryAttempt == DateTime.MinValue ||
                (Server.Time - _lastCalendarRetryAttempt).TotalMinutes >= CalendarRetryIntervalMinutes;

            if (scheduledTimeReached && retryDue)
            {
                _lastCalendarRetryAttempt = Server.Time;
                var result = FetchFinnhubCalendarWithLookback(5);
                HandleCalendarFetchResult(result);

                if (result == FinnhubFetchResult.Success)
                {
                    MergeCalendarSets();
                    _morningFetchDoneToday = true;
                    Print("IRB |Morning calendar re-fetch done at {0:HH:mm} EET — BOJ set: {1}",
                          Server.Time, _allBOJSurpriseDates.Count > 0
                              ? string.Join(",", _allBOJSurpriseDates)
                              : "none");
                }
                else
                {
                    Print("IRB |Morning calendar re-fetch FAILED ({0}) at {1:HH:mm} EET — will " +
                          "retry in {2} min instead of waiting until tomorrow",
                          result, Server.Time, CalendarRetryIntervalMinutes);
                }
            }
        }

        if (_isLive && !string.IsNullOrEmpty(EconCalendarApiKey) && !_econCalendarFetchDoneToday
            && _econCalendarRetryCount < EconCalendarMaxRetries)
        {
            bool econRetryDue = _lastEconCalendarRetryAttempt == DateTime.MinValue ||
                (Server.Time - _lastEconCalendarRetryAttempt).TotalMinutes >= CalendarRetryIntervalMinutes;
            if (econRetryDue)
            {
                _lastEconCalendarRetryAttempt = Server.Time;
                bool econSuccess = FetchEconCalendarCPI();
                if (econSuccess)
                {
                    _econCalendarFetchDoneToday = true;
                    Print("IRB |Econ Calendar CPI fetch succeeded at {0:HH:mm} EET" +
                          (_econCalendarRetryCount > 0
                              ? $" (after {_econCalendarRetryCount} failed attempt(s))" : ""),
                          Server.Time);
                }
                else
                {
                    _econCalendarRetryCount++;
                    Print("IRB |Econ Calendar CPI fetch failed at {0:HH:mm} EET — attempt {1} of " +
                          "{2} for today", Server.Time, _econCalendarRetryCount, EconCalendarMaxRetries);
                }
            }
        }

        if (_isLive)
        {
            bool currentTriggerState = EconCalendarManualRetryTrigger;
            bool freshTransition = currentTriggerState && !_lastManualRetryTriggerState;
            _lastManualRetryTriggerState = currentTriggerState;

            if (freshTransition)
            {
                if (string.IsNullOrEmpty(EconCalendarApiKey))
                {
                    Print("IRB |Econ Calendar manual retry requested, but EconCalendarApiKey is not " +
                          "configured — nothing to retry.");
                }
                else if (_econCalendarFetchDoneToday)
                {
                    Print("IRB |Econ Calendar manual retry requested, but today's own CPI data was " +
                          "already fetched successfully — no action needed.");
                }
                else
                {
                    bool cooldownElapsed = _lastManualRetryHonoredTime == DateTime.MinValue ||
                        (Server.Time - _lastManualRetryHonoredTime).TotalMinutes >=
                            EconCalendarManualRetryMinCooldownMinutes;

                    if (!cooldownElapsed)
                    {
                        double minutesRemaining = EconCalendarManualRetryMinCooldownMinutes -
                            (Server.Time - _lastManualRetryHonoredTime).TotalMinutes;
                        Print("IRB |Econ Calendar manual retry requested too soon after the last " +
                              "one — {0:F1} more minute(s) until it can be used again. Request " +
                              "ignored, not queued.", minutesRemaining);
                    }
                    else
                    {
                        _lastManualRetryHonoredTime = Server.Time;
                        int previousRetryCount = _econCalendarRetryCount;
                        _econCalendarRetryCount = 0;
                        _lastEconCalendarRetryAttempt = DateTime.MinValue;
                        Print("IRB |Econ Calendar manual retry HONORED at {0:HH:mm} EET — retry " +
                              "count reset from {1} (cap is {2} EconCalendarMaxRetries), forcing " +
                              "an immediate fresh attempt on the next tick. This does NOT count " +
                              "against today's own automated retry cap.",
                              Server.Time, previousRetryCount, EconCalendarMaxRetries);
                    }
                }
            }
        }

        if (_isLive && !_healthReportSentToday)
        {
            int hm = Server.Time.Hour * 60 + Server.Time.Minute;
            if (hm == HealthCheckHour * 60 + HealthCheckMin)
            { SendDailyHealthReport(); _healthReportSentToday = true; }
        }

        var eet      = Server.Time;
        var todayStr = eet.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        int eetMin   = eet.Hour * 60 + eet.Minute;

        UpdateAlertHold(eetMin);

        if (todayStr != _todayKey)
        {
            if (_todayKey != "")
            {

                bool wasFullClose = _had22 || _exceptionDates.Contains(todayStr);

                if (wasFullClose || !AllowCarryOver)
                {

                    CloseAll();
                    CancelAllPending();
                    _carryOver = false;
                    _carryOverStopIds.Clear();
                    _carryOverPositionIds.Clear();
                }
                else
                {

                    CancelLabel(LBL_BUY);
                    CancelLabel(LBL_SELL);
                    if (_normDir == "")
                    {

                        CancelLabel(LBL_RBUY);
                        CancelLabel(LBL_RBUY2);
                        CancelLabel(LBL_RSELL);
                        CancelLabel(LBL_RSELL2);
                    }
                    else if (_normDir == "BUY")
                    {
                        CancelLabel(LBL_RBUY);
                        CancelLabel(LBL_RBUY2);

                    }
                    else
                    {
                        CancelLabel(LBL_RSELL);
                        CancelLabel(LBL_RSELL2);

                    }

                    _carryOver = HasOpen() || HasPending(LBL_RBUY) || HasPending(LBL_RSELL) ||
                                              HasPending(LBL_RBUY2) || HasPending(LBL_RSELL2);

                    _carryOverStopIds.Clear();
                    foreach (var o in PendingOrders)
                        if (o.SymbolName == SymbolName &&
                            (o.Label == LBL_RBUY  || o.Label == LBL_RSELL ||
                             o.Label == LBL_RBUY2 || o.Label == LBL_RSELL2))
                            _carryOverStopIds.Add(o.Id);

                    _carryOverPositionIds.Clear();
                    foreach (var p in Positions)
                        if (p.SymbolName == SymbolName)
                            _carryOverPositionIds.Add(p.Id);
                }
            }

            _todayKey       = todayStr;
            _placed         = false;
            _had22          = false;
            _normDir        = "";
            _state          = State.Idle;
            _normPositionId = 0L;
            _partialFillToday = 0;
            _haltNotified     = false;
            _vixTrippedToday  = false;
            _d41TrippedToday  = false;
            _d47TrippedToday  = false;
            _d47LastBarCount  = 0;
            _d51ClosedThisSession = false;
            _d51TickCount     = 0;
            _d52US2YTripped   = false;
            _d52DE2YTripped   = false;
            _d52US2YLastBarCount = 0;
            _d52DE2YLastBarCount = 0;

            FetchGovUkHolidays();

            if (_isLive && !string.IsNullOrEmpty(FredApiKey))
                FetchFredData();

            if (_isLive)
            {
                FetchBundesbankDE30Y().GetAwaiter().GetResult();
                FetchBoEUK30Y().GetAwaiter().GetResult();
                FetchECBDE10Y().GetAwaiter().GetResult();
                FetchECBDE2Y().GetAwaiter().GetResult();
                FetchBoEUK10Y().GetAwaiter().GetResult();
                FetchBoEUK5Y().GetAwaiter().GetResult();

                FetchTreasuryGov5Y();
            }

            if (_isLive && (D60Mode == 1 || D87BankingCrashVixMode == 1 || D88BankingWeakCloseMode == 1) && !string.IsNullOrEmpty(FinnhubApiKey))
            {
                PaceFinnhubCall("D60 candles (rollover)");
                FetchD60Candles().GetAwaiter().GetResult();
            }
            if (_isLive && (D60Mode == 1 || D87BankingCrashVixMode == 1 || D88BankingWeakCloseMode == 1) && !_d60DataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                FetchD60TwelveDataCandles().GetAwaiter().GetResult();

            if (_isLive && (D65LargeMoveSkipMode == 1 || XLVMoveNoticeMode == 1) && !string.IsNullOrEmpty(D65Symbol))
            {
                _d65Bars = TryLoadDailyBars(D65Symbol, "D65-XLV");
                if ((_d65Bars == null || _d65Bars.Count == 0) &&
                    !string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(D65FinnhubSymbol))
                {
                    PaceFinnhubCall("D65 fallback candles (rollover)");
                    FetchD65FinnhubCandles().GetAwaiter().GetResult();
                }
                if ((_d65Bars == null || _d65Bars.Count == 0) &&
                    !_d65FinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                {
                    FetchD65TwelveDataCandles().GetAwaiter().GetResult();
                }
            }

            if (_isLive && D94UtilitiesStressGuardMode == 1 && !string.IsNullOrEmpty(D94Symbol))
            {
                _d94Bars = TryLoadDailyBars(D94Symbol, "D94-XLU");
                if ((_d94Bars == null || _d94Bars.Count == 0) &&
                    !string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(D94FinnhubSymbol))
                {
                    PaceFinnhubCall("D94 fallback candles (rollover)");
                    FetchD94FinnhubCandles().GetAwaiter().GetResult();
                }
                if ((_d94Bars == null || _d94Bars.Count == 0) &&
                    !_d94FinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                {
                    FetchD94TwelveDataCandles().GetAwaiter().GetResult();
                }
            }

            if (_isLive && (D100FinancialsBreakoutMode == 1 || D101DayOfWeekFinancialsMode == 1) && !string.IsNullOrEmpty(D100Symbol))
            {
                _d100Bars = TryLoadDailyBars(D100Symbol, "D100-XLF");
                if ((_d100Bars == null || _d100Bars.Count == 0) &&
                    !string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(D100FinnhubSymbol))
                {
                    PaceFinnhubCall("D100 fallback candles (rollover)");
                    FetchD100FinnhubCandles().GetAwaiter().GetResult();
                }
                if ((_d100Bars == null || _d100Bars.Count == 0) &&
                    !_d100FinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                {
                    FetchD100TwelveDataCandles().GetAwaiter().GetResult();
                }
            }

            if (_isLive && !string.IsNullOrEmpty(NasdaqSymbol))
            {
                bool f1NasdaqRulesOnR = (NasdaqCorrectionSkipMode > 0 || NasdaqDropEnabled > 0);
                _nasdaqBars = TryLoadDailyBars(NasdaqSymbol, "D23/D31-NDX");
                if (f1NasdaqRulesOnR && (_nasdaqBars == null || _nasdaqBars.Count == 0) &&
                    !string.IsNullOrEmpty(FinnhubApiKey) && !string.IsNullOrEmpty(NasdaqFinnhubSymbol))
                {
                    PaceFinnhubCall("D23/D31 Nasdaq fallback candles (rollover)");
                    FetchD23FinnhubCandles().GetAwaiter().GetResult();
                }
                if (f1NasdaqRulesOnR && (_nasdaqBars == null || _nasdaqBars.Count == 0) &&
                    !_nasdaqFinnhubDataLoaded && !string.IsNullOrEmpty(TwelveDataApiKey))
                {
                    FetchD23TwelveDataCandles().GetAwaiter().GetResult();
                }
            }

            if (_isLive && !string.IsNullOrEmpty(VixSymbolName))
                _vixDailyBars = TryLoadDailyBars(VixSymbolName, VixDailyTag);

            if (_isLive && !string.IsNullOrEmpty(VixSymbolName) && (_vixBars == null || _vixBars.Count == 0))
            {
                Print("IRB |VIX minute bars '{0}' missing - retrying at the new day", VixSymbolName);
                TryLoadVixSymbol();
                if (_vixBars != null && _vixBars.Count > 0) ResolveFault("VIX-M1", "rollover retry");
            }

            if (_isLive && D111FreshYieldSpikeGuardMode == 1 && !string.IsNullOrEmpty(FiveYearYieldSymbolName))
                _fiveYearYieldDailyBars = TryLoadDailyBars(FiveYearYieldSymbolName, "D111-5Y-Yield-Daily");

            if (_isLive && D111dFreshIntradayHighGuardMode == 1 && !string.IsNullOrEmpty(D111dSymbolName))
                _d111dYieldDailyBars = TryLoadDailyBars(D111dSymbolName, "D111d-Yield-Daily");

            if (_isLive && !string.IsNullOrEmpty(ChinaShockSymbolName))
                _chinaShockDailyBars = TryLoadDailyBars(ChinaShockSymbolName, "D121-ChinaShock-Daily");

            if (_isLive && !string.IsNullOrEmpty(D122QqqSymbolName))
                _d122QqqDailyBars = TryLoadDailyBars(D122QqqSymbolName, "D122-QQQ-Daily");

            TryVixClsFallback();

            if (_isLive && D86SentimentGuardMode == 1 && !string.IsNullOrEmpty(FredApiKey))
            {
                bool umcsentOk = FetchFredSeriesInto(D86SeriesId, "UMCSENT", "D86 Consumer Sentiment");
                if (!umcsentOk)
                    AlertRuleDataMissing("D86 Consumer Sentiment Low + VIX Guard",
                        $"D86SentimentGuardMode is On but the FRED fetch for {D86SeriesId} failed " +
                        "— D86 cannot evaluate until this resolves at the next OnStart or daily rollover.");
            }

            if (_isLive && !string.IsNullOrEmpty(OilSymbolName))
                _oilDailyBars = TryLoadDailyBars(OilSymbolName, "D77-Oil-Daily");

            if (_isLive && !string.IsNullOrEmpty(D135GoldSymbolName))
                _goldDailyBars = TryLoadDailyBars(D135GoldSymbolName, "D135-Gold-Daily");

            if (_isLive)
                _d81DailyBars = TryLoadDailyBars(SymbolName, "D81-SelfDaily");

                if (D118eTechSectorGuardMode == 1 && !string.IsNullOrEmpty(D118eXlkSymbolName))
                    _xlkDailyBars = TryLoadDailyBars(D118eXlkSymbolName, "D118e-XLK");

            if (_isLive && HolidayCalendarValidationMode == 1)
                _ = ValidateAndOverrideHolidayCalendar();

            if (_isLive && D77OilNegativeMode == 1 &&
                (_oilDailyBars == null || _oilDailyBars.Count == 0) &&
                !string.IsNullOrEmpty(FredApiKey))
            {
                bool oilOk = FetchFredSeriesInto("DCOILWTICO", "DCOILWTICO", "D77 Oil Fallback");
                if (!oilOk)
                    AlertRuleDataMissing("D77 Negative Oil Price Guard",
                        $"Broker oil symbol ('{OilSymbolName}') is unavailable AND the FRED " +
                        "DCOILWTICO fallback also failed to load. D77 cannot evaluate until one " +
                        "of these recovers at the next OnStart or daily rollover.");
            }

            if (_isLive && (D54PHEICMode == 1 || D54OutbreakMode == 1))
                FetchWHOFeeds();

            CheckUKFiscalCalendar();

            CheckOptionsExpiry();

            CheckD64DailyMove(todayStr);

            CheckD65DailyMove(todayStr);

            _d66TrippedToday = _d66TriggerDates.Contains(todayStr);
            _d66YesterdayClose = GetD66PriorClose(todayStr);

            if (_d66YesterdayClose <= 0 && (D66CircuitBreakerMode == 1 || D66aMode == 1 || D66bMode == 1))
                Print($"IRB |{todayStr}|D66 NO-YESTERDAY: no bar found for the previous trading day — D66/D66a/D66b not evaluated today (no skip)");
            _healthReportSentToday = false;
            _morningFetchDoneToday = false;

            _econCalendarFetchDoneToday = false;
            _econCalendarRetryCount = 0;
            _zoneFirstBarLogged    = false;

            _d73SessionOpenPrice = 0;
            _d73CancelledToday   = false;

            bool calendarRefreshed = false;
            if (_isLive && !string.IsNullOrEmpty(FinnhubApiKey))
            {
                PaceFinnhubCall("Economic calendar (rollover)");
                HandleCalendarFetchResult(FetchFinnhubCalendar());
                calendarRefreshed = true;
            }

            if (_isLive && !string.IsNullOrEmpty(RapidApiKey))
            {
                FetchTraderCalendar();
                calendarRefreshed = true;
            }
            if (calendarRefreshed)
            {
                MergeCalendarSets();
                InitElectionAndInaugSets();
            }
            CheckFomcCalendarCoverage();
            if (_isLive && !string.IsNullOrEmpty(RapidApiKey) && (D120TechEarningsLongStreakGuardMode == 1 || D132TechEarningsQuietZoneYieldGuardMode == 1 || D133TechEarningsVixGuardMode == 1))
            {
                FetchYahooFinanceEarnings();
            }

            CheckNasdaqDrop(todayStr);
            if (D77OilNegativeMode == 1) CheckOilNegative(todayStr);

            if (VIXZoneSkipMode > 0 && _vixAvailable && _vixBars != null && _vixBars.Count > 0)
            {
                double vixMid = _vixBars.ClosePrices.LastValue;
                if (vixMid > VixSustainedAlertLevel) { _vixSustainedCount++; if (_vixSustainedCount >= VixSustainedAlertDays && _isLive) SendAlert($"[{SymbolName}] VIX Sustained Day {_vixSustainedCount}",$"VIX above {VixSustainedAlertLevel:F0} for {_vixSustainedCount} consecutive days. Current: {vixMid:F2}."); }
                else _vixSustainedCount = 0;
            }
            if (_isLive) PersistStateToDisk();

            if (_isLive && D85SectorRotationMode == 1 && !string.IsNullOrEmpty(TwelveDataApiKey))
                FetchD85SectorData().GetAwaiter().GetResult();
        }

        if (_carryOver)
        {

            bool coNormOpen  = false;
            bool coRecovOpen = false;
            foreach (var p in Positions)
            {
                if (!_carryOverPositionIds.Contains(p.Id)) continue;
                if (p.Label == LBL_BUY  || p.Label == LBL_SELL)  coNormOpen  = true;
                if (p.Label == LBL_RBUY  || p.Label == LBL_RSELL ||
                    p.Label == LBL_RBUY2 || p.Label == LBL_RSELL2) coRecovOpen = true;
            }

            bool coRecovPend = false;
            foreach (var o in PendingOrders)
                if (_carryOverStopIds.Contains(o.Id)) { coRecovPend = true; break; }

            if (!coNormOpen && coRecovPend && !coRecovOpen
                && _carryOverStopIds.Count > 0)
            {
                var toCancel = new List<PendingOrder>();
                foreach (var o in PendingOrders)
                    if (_carryOverStopIds.Contains(o.Id)) toCancel.Add(o);
                foreach (var o in toCancel) CancelPendingOrder(o);
                _carryOverStopIds.Clear();
                Print("IRB | Carry-over recovery stop cancelled (normal closed at TP)");
            }

            if (!coNormOpen && !coRecovPend && !coRecovOpen)
            {
                _carryOver = false;
                _carryOverStopIds.Clear();
                _carryOverPositionIds.Clear();
            }
        }

        if (_isLive && D85SectorRotationMode == 1 && !_d85DataLoaded &&
            !string.IsNullOrEmpty(TwelveDataApiKey))
        {
            int retryWindowStart = _placeTotalMin - 20;
            if (eetMin >= retryWindowStart && eetMin <= retryWindowStart + 4 &&
                _d85LastRetryDate != todayStr && !_d85RetryInProgress)
            {
                _d85LastRetryDate = todayStr;
                _d85RetryInProgress = true;
                Print("IRB |D85: data not yet loaded — starting a NON-BLOCKING pre-decision " +
                      "retry fetch ({0} minutes before the decision)", _placeTotalMin - eetMin);

                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try { await FetchD85SectorData(); }
                    catch (Exception ex) { Print("IRB |D85: background retry threw — {0}", ex.Message); }
                    finally { _d85RetryInProgress = false; }
                });
            }
        }

        if (!_placed && eetMin >= _placeTotalMin && eetMin <= _placeTotalMin + 4
            && _state == State.Idle)
        {

            {
                double zdO = GetZoneOpen(), zdH = GetZoneHigh(), zdL = GetZoneLow();
                string zdR = zdO > 0 ? ((zdH - zdL) / zdO * 100.0).ToString("F4", CultureInfo.InvariantCulture) : "NA";
                Print("IRB |ZONEDATA|{0}|open={1}|high={2}|low={3}|range%={4}", todayStr,
                      zdO.ToString("F2", CultureInfo.InvariantCulture), zdH.ToString("F2", CultureInfo.InvariantCulture),
                      zdL.ToString("F2", CultureInfo.InvariantCulture), zdR);
            }

            if (_startupGuardBlocked)
            {
                Print("IRB |{0}|START-UP GUARD — no orders: {1}", todayStr, _startupGuardSummary);
                _placed = true; _state = State.Done;
            }

            else if (IsPersonallyBlocked(todayStr))
            {
                Print("IRB |{0}|PersonalBlock — skip", todayStr);
                _placed = true; _state = State.Done;
            }
            else if (!UseWhitelist || _tradingDays.Contains(todayStr))
            {

                PlaceAllOrders();
            }
        }

        UpdateAlertHold(eetMin);

        if (_state == State.WaitingFill)
        {

            bool buyFilled  = RecoveryIdTracking ? TodayHasOpen(LBL_BUY)  : HasOpen(LBL_BUY);
            bool sellFilled = RecoveryIdTracking ? TodayHasOpen(LBL_SELL) : HasOpen(LBL_SELL);

            if (buyFilled)
            {

                CancelLabel(LBL_SELL);
                CloseLabel(LBL_SELL);

                if (RecoveryIdTracking)
                {
                    foreach (var p in Positions)
                    {

                        if (p.SymbolName != SymbolName || p.Label != LBL_BUY) continue;
                        if (_carryOverPositionIds.Contains(p.Id)) continue;
                        _normPositionId = p.Id;
                        break;
                    }
                }

                if (RecoveryMode == 1)
                {

                    CancelLabel(LBL_RBUY);
                    CloseLabel(LBL_RBUY);
                    CancelLabel(LBL_RBUY2);
                    CloseLabel(LBL_RBUY2);
                }
                else
                {

                    PlaceRecovOrders(TradeType.Sell, _recovLots, _rSellEntry,
                                    LBL_RSELL, LBL_RSELL2, _rSellSL, _rSellTP);
                }

                _normDir = "BUY";
                _state   = State.NormOpen;
                if (_isLive) PersistStateToDisk();
            }
            else if (sellFilled)
            {

                CancelLabel(LBL_BUY);
                CloseLabel(LBL_BUY);

                if (RecoveryIdTracking)
                {
                    foreach (var p in Positions)
                    {
                        if (p.SymbolName != SymbolName || p.Label != LBL_SELL) continue;
                        if (_carryOverPositionIds.Contains(p.Id)) continue;
                        _normPositionId = p.Id;
                        break;
                    }
                }

                if (RecoveryMode == 1)
                {

                    CancelLabel(LBL_RSELL);
                    CloseLabel(LBL_RSELL);
                    CancelLabel(LBL_RSELL2);
                    CloseLabel(LBL_RSELL2);
                }
                else
                {

                    PlaceRecovOrders(TradeType.Buy, _recovLots, _rBuyEntry,
                                    LBL_RBUY, LBL_RBUY2, _rBuySL, _rBuyTP);
                }

                _normDir = "SELL";
                _state   = State.NormOpen;
                if (_isLive) PersistStateToDisk();
            }
        }

        if (UseBarCloseConfirm && _placed && _state == State.WaitingFill
            && _confirmBars != null && !_startupGuardBlocked)
        {
            int count = _confirmBars.Count;
            if (count > _prevConfirmBarCount)
            {
                _prevConfirmBarCount = count;
                CheckBarCloseEntry();
            }
        }

        if (D73RecoveryGuardMode == 1 && !_d73CancelledToday && _state == State.NormOpen
            && _d73SessionOpenPrice > 0 && _normDir != "" && _zoneBars != null && _zoneBars.Count > 0)
        {
            double d73CurrentPrice = _zoneBars.ClosePrices.LastValue;
            double d73MovePct = _normDir == "BUY"
                ? (_d73SessionOpenPrice - d73CurrentPrice) / _d73SessionOpenPrice * 100.0
                : (d73CurrentPrice - _d73SessionOpenPrice) / _d73SessionOpenPrice * 100.0;

            bool d73RecoveryPending = HasPending(LBL_RBUY) || HasPending(LBL_RSELL) ||
                                      HasPending(LBL_RBUY2) || HasPending(LBL_RSELL2);
            bool d73RecoveryOpen    = HasOpen(LBL_RBUY) || HasOpen(LBL_RSELL) ||
                                      HasOpen(LBL_RBUY2) || HasOpen(LBL_RSELL2);

            if (d73MovePct >= D73ThresholdPct - 1e-9 && d73RecoveryPending && !d73RecoveryOpen)
            {
                CancelLabel(LBL_RBUY);  CancelLabel(LBL_RBUY2);
                CancelLabel(LBL_RSELL); CancelLabel(LBL_RSELL2);
                _d73CancelledToday = true;
                Print("IRB |D73 speed-of-move guard: {0} session moved {1:F2}% from open {2:F2} " +
                      "(current {3:F2}) ≥ {4:F2}% threshold at {5:HH:mm} — pending recovery " +
                      "CANCELLED for the rest of today",
                      _normDir, d73MovePct, _d73SessionOpenPrice, d73CurrentPrice, D73ThresholdPct, Server.Time);
                if (_isLive)
                {
                    LogEvent("D73_RECOVERY_CANCELLED", $"Move={d73MovePct:F2}% Dir={_normDir}");
                    SendAlert($"[{SymbolName}] D73 Recovery Guard Triggered",
                        $"{_normDir} position's session move reached {d73MovePct:F2}% from today's " +
                        $"open ({_d73SessionOpenPrice:F2} → {d73CurrentPrice:F2}), crossing the " +
                        $"{D73ThresholdPct:F2}% threshold. Pending recovery order cancelled — no " +
                        $"further position will be opened today.");
                    PersistStateToDisk();
                }
            }
        }

        if (_state == State.NormOpen)
        {

            bool normStillOpen;
            if (RecoveryIdTracking && _normPositionId != 0L)
            {

                normStillOpen = false;
                foreach (var p in Positions)
                    if (p.Id == _normPositionId) { normStillOpen = true; break; }
            }
            else
            {

                normStillOpen = HasOpen(LBL_BUY) || HasOpen(LBL_SELL);
            }

            if (!normStillOpen)
            {

                if (HasOpen(LBL_RBUY) || HasOpen(LBL_RSELL) ||
                    HasOpen(LBL_RBUY2) || HasOpen(LBL_RSELL2))
                {

                    AdjustRecovTPForSlippage();
                    _state = State.RecovOpen;
                    if (_isLive) PersistStateToDisk();
                }
                else if (HasPending(LBL_RBUY) || HasPending(LBL_RSELL) ||
                         HasPending(LBL_RBUY2) || HasPending(LBL_RSELL2))
                {

                    bool keepRecovery;

                    if (ForceRecoveryOnSL)
                    {

                        keepRecovery = true;
                    }
                    else if (RecoveryIdTracking)
                    {

                        int idResult = NormClosedAtSLById();
                        if (idResult == 1)
                            keepRecovery = true;
                        else if (idResult == -1)
                            keepRecovery = false;
                        else
                            keepRecovery = true;
                    }
                    else if (RecoveryOnNetLoss && StoppedOutByLivePrice())
                    {

                        keepRecovery = true;
                    }
                    else
                    {

                        keepRecovery = NormalWasStoppedOut();
                    }

                    if (keepRecovery)
                    {
                        _state = State.RecovOpen;
                    if (_isLive) PersistStateToDisk();
                    }
                    else
                    {
                        CancelLabel(LBL_RBUY);
                        CancelLabel(LBL_RBUY2);
                        CancelLabel(LBL_RSELL);
                        CancelLabel(LBL_RSELL2);
                        _state = State.Done;
                        if (_isLive) PersistStateToDisk();
                    }
                }
                else
                {

                    bool shouldReplace = false;

                    if (_d73CancelledToday)
                    {
                        shouldReplace = false;
                    }
                    else if (ForceRecoveryOnSL && StoppedOutByPrice() && _normDir != "")
                    {

                        shouldReplace = true;
                        Print("IRB | {0} | FORCE RECOVERY — SL confirmed by price, re-placing", dk());
                    }
                    else if (RecoveryIdTracking && _normDir != "")
                    {

                        int idResult = NormClosedAtSLById();
                        if (idResult == 1)
                        {
                            shouldReplace = true;
                            Print("IRB | {0} | ID RECOVERY — SL confirmed by History ID, re-placing", dk());
                        }
                    }

                    if (shouldReplace)
                    {

                        if (_normDir == "BUY")

                            PlaceRecovOrders(TradeType.Sell, _recovLots, _rSellEntry,
                                             LBL_RSELL, LBL_RSELL2, _rSellSL, _rSellTP);
                        else

                            PlaceRecovOrders(TradeType.Buy, _recovLots, _rBuyEntry,
                                             LBL_RBUY, LBL_RBUY2, _rBuySL, _rBuyTP);
                        _state = State.RecovOpen;
                        if (_isLive) PersistStateToDisk();
                    }
                    else
                    {
                        _state = State.Done;
                        if (_isLive) PersistStateToDisk();
                    }
                }
            }
        }

        if (_state == State.RecovOpen)
            if (!HasOpen(LBL_RBUY)  && !HasOpen(LBL_RSELL) &&
                !HasOpen(LBL_RBUY2) && !HasOpen(LBL_RSELL2))
            {
                _state = State.Done;
                if (_isLive) PersistStateToDisk();
            }

        if (UseBarCloseTakeProfit && (_state == State.NormOpen || _state == State.RecovOpen))
        {
            int m1Count = _zoneBars.Count;
            if (m1Count != _lastM1Count)
            {
                _lastM1Count = m1Count;
                CheckBarCloseTP();
            }
        }

        if (eetMin >= _closeTotalMin && !_had22)
        {
            _had22 = true;
            CloseAll();
            CancelAllPending();
            _state = State.Done;
            if (_isLive) PersistStateToDisk();
        }

        if (eetMin >= _backstopTotalMin && HasOpen())
        { CloseAll(); CancelAllPending(); }
    }

    private void PlaceAllOrders()
    {
        double zh = GetZoneHigh();
        double zl = GetZoneLow();

        {
            string todayForSnapshot = dk();
            if (todayForSnapshot != _lastZoneSnapshotDate)
            {
                _previousDayZoneRangePct = _mostRecentZoneRangePct;
                _lastZoneSnapshotDate = todayForSnapshot;
                _mostRecentZoneRangePct = -1;
            }
        }

        if (dk() == "2020-01-02")
        {
            if (Jan2ZoneHigh > 0 && Jan2ZoneLow > 0)
            {
                zh = Jan2ZoneHigh;
                zl = Jan2ZoneLow;
            }
            else if (Jan2RangeOverride > 0 && zl > 0)
                zh = Math.Round(zl + Jan2RangeOverride, PriceDPs);
        }
        if (zh <= 0 || zl <= 0 || zh <= zl)
        {

            Print("v20: zone invalid (ZH={0} ZL={1}), skipping day", zh, zl);
            WriteSkipLog(dk(), $"ZONE INVALID — zone could not form (ZH={zh} ZL={zl}); frozen or missing price in the zone window");
            _placed = true;
            _state  = State.Done;
            return;
        }

        {
            double todayOpenForSnapshot = GetZoneOpen();
            if (todayOpenForSnapshot > 0)
                _mostRecentZoneRangePct = (zh - zl) / todayOpenForSnapshot * 100.0;
        }

        {
            string today   = dk();
            int    ws_min, we_min;
            if (today == "2020-01-02")
            {
                ws_min = Jan2StartHour * 60 + Jan2StartMin;
                we_min = Jan2EndHour   * 60 + Jan2EndMin;
            }
            else
            {
                int[] ov = _zoneOverrides.ContainsKey(today) ? _zoneOverrides[today] : null;
                ws_min   = (ov != null)              ? ov[0]                : _zoneStartTotalMin;
                we_min   = (ov != null && ov[1] >= 0)? ov[1]               : _zoneEndTotalMin;
            }

            if (!CheckZoneCoverage(ws_min, we_min))
            {

                _placed = true;
                _state  = State.Done;
                return;
            }
        }

        if (!UseWhitelist)
        {
        string td = dk();
        int    tm = int.Parse(td.Replace("-",""));
        bool   inBacktest = !_isLive;

        void Skip(string rule)
        {
            Print("IRB |{0}|{1} — skip", td, rule);
            LogEvent("DAY_SKIPPED", $"{td} — {rule}");
            WriteSkipLog(td, rule);
            _placed=true; _state=State.Done;
        }

        if (_calendarFaultSkipActive) { Skip("HAZARD-3 Finnhub calendar API fault — paused until fixed"); return; }

        if (_diskFaultActive) { Skip("HAZARD-4 state file write failure — paused until fixed"); return; }

        if (_clockDriftFaultActive) { Skip("HAZARD-5 Server.Time/clock divergence — paused until fixed"); return; }

        if (_fredFaultSkipActive) { Skip("HAZARD-8 FRED data fault — paused until fixed"); return; }

        if (VIXZoneSkipMode > 0 && _vixAvailable && _vixTrippedToday) { Skip("D27 VIX"); return; }

        if (!_isLive && D74BacktestReplayMode == 1)
        {
            foreach (var rangeD74 in D74HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD74.start) >= 0 && td.CompareTo(rangeD74.end) <= 0)
                { Skip("D74 backtest historical replay"); return; }
            }
        }
        if (D74VixAccelMode == 1)
        {
            double? chg74 = GetVixChangeOverWindow(5);
            if (chg74 == null)
                AlertRuleDataMissing("D74 VIX Acceleration Guard (5-day)",
                    $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                    "D74 cannot evaluate today. This rule is silent, not paused, while this " +
                    "persists — all other rules and trading continue normally.");
            else if (chg74.Value >= VixAccelThresholdPts)
            { Skip($"D74 VIX Acceleration Guard: +{chg74.Value:F1}pts over 5 trading days"); return; }
        }

        if (!_isLive && D75BacktestReplayMode == 1)
        {
            foreach (var rangeD75 in D75HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD75.start) >= 0 && td.CompareTo(rangeD75.end) <= 0)
                { Skip("D75 backtest historical replay"); return; }
            }
        }
        if (D75VixAccelMode == 1)
        {
            double? chg75 = GetVixChangeOverWindow(11);
            if (chg75 == null)
                AlertRuleDataMissing("D75 VIX Acceleration Guard (11-day)",
                    $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                    "D75 cannot evaluate today. This rule is silent, not paused, while this " +
                    "persists — all other rules and trading continue normally.");
            else if (chg75.Value >= VixAccelThresholdPts)
            { Skip($"D75 VIX Acceleration Guard: +{chg75.Value:F1}pts over 11 trading days"); return; }
        }

        if (!_isLive && D80BacktestReplayMode == 1)
        {
            foreach (var rangeD80 in D80HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD80.start) >= 0 && td.CompareTo(rangeD80.end) <= 0)
                { Skip("D80 backtest historical replay"); return; }
            }
        }
        if (D80VixDeclineMode == 1)
        {
            int d80Month = Server.Time.Month;
            if (d80Month == 11 || d80Month == 12)
            {
                double? decline2 = GetVixDeclineOverWindow(2);
                if (decline2 == null)
                    AlertRuleDataMissing("D80 VIX Rapid De-Escalation Guard",
                        $"VIX daily data is unavailable (broker symbol '{VixSymbolName}' and the " +
                        "FRED VIXCLS fallback both failed) — D80 cannot evaluate today.");
                else if (decline2.Value >= D80VixDeclinePts)
                { Skip($"D80 VIX Rapid De-Escalation Guard: -{decline2.Value:F1}pts over 2 trading days (Nov/Dec)"); return; }
            }
        }

        if (D81PostRallySkipMode == 1)
        {
            bool? d81Fires = CheckD81PostRally();
            if (d81Fires == null)
                AlertRuleDataMissing("D81 Post-Relief-Rally Guard",
                    $"Own-symbol daily bars unavailable or insufficient ('{SymbolName}') — D81 " +
                    "cannot evaluate today.");
            else if (d81Fires.Value)
            { Skip($"D81 Post-Relief-Rally Guard: 2-day rally >= {D81PostRallyThresholdPct:F1}%"); return; }
        }

        if (D82PostRallyCompoundMode == 1)
        {
            bool? d82Fires = CheckD82PostRallyCompound();
            if (d82Fires == null)
                AlertRuleDataMissing("D82 Post-Rally Compound Guard",
                    $"Own-symbol daily bars unavailable or insufficient ('{SymbolName}') — D82 " +
                    "cannot evaluate today.");
            else if (d82Fires.Value)
            { Skip($"D82 Post-Rally Compound Guard: 3-day rally >= {D82RallyThresholdPct:F1}% " +
                    $"after prior decline >= {D82PriorDeclineFloorPct:F1}%"); return; }
        }

        if (D83VReversalMode == 1)
        {
            bool? d83Fires = CheckD83VReversal();
            if (d83Fires == null)
                AlertRuleDataMissing("D83 V-Shaped Intraday Reversal Guard",
                    $"Own-symbol daily bars unavailable or insufficient ('{SymbolName}') — D83 " +
                    "cannot evaluate today.");
            else if (d83Fires.Value)
            { Skip($"D83 V-Shaped Intraday Reversal Guard: drop >= {D83DropThresholdPct:F1}% " +
                    $"fully reversed by close"); return; }
        }

        if (D85SectorRotationMode == 1)
        {
            bool? d85Fires = CheckD85SectorRotation();
            if (d85Fires == null)
                AlertRuleDataMissing("D85 Sector Rotation + VIX Guard",
                    "Sector data or VIX data unavailable/insufficient — D85 cannot evaluate today.");
            else if (d85Fires.Value)
            { Skip($"D85 Sector Rotation + VIX Guard: dispersion >= {D85DispersionThresholdPct:F1}% " +
                    $"with VIX >= {D85VixFloor:F1}"); return; }
        }

        if (D86SentimentGuardMode == 1)
        {

            if (!_isLive && D86BacktestReplayMode == 1)
            {
                if (D86HistoricalSkipDates.Contains(td))
                { Skip("D86 Consumer Sentiment Low + VIX Guard (backtest historical replay)"); return; }
            }
            else
            {
                bool? d86Fires = CheckD86SentimentGuard(td);
                if (d86Fires == null)
                    AlertRuleDataMissing("D86 Consumer Sentiment Low + VIX Guard",
                        $"UMCSENT data unavailable or insufficient (need {D86LookbackYears * 12 + 1}+ " +
                        "months) — D86 cannot evaluate today.");
                else if (d86Fires.Value)
                { Skip($"D86 Consumer Sentiment Low + VIX Guard: new {D86LookbackYears}-year low, " +
                        $"VIX >= {D86VixFloor:F1} on release"); return; }
            }
        }

        if (D66CircuitBreakerMode == 1 && _d66TrippedToday) { Skip("D66 circuit breaker (same-day)"); return; }
        if (IsD66SkipDay(td)) { Skip("D66 circuit breaker forward-skip"); return; }

        if (D67DayAfterTWSkipMode==1 && _d67DayAfterTWSet.Contains(td)) { Skip("D67 day-after-triple-witching SkipAll"); return; }
        if (D67DayAfterTWSkipMode==2 && _d67ListDays.Contains(td)) { Skip("D67 day-after-triple-witching ListDays"); return; }

        if (_d68TripleWitchingSet.Contains(td))
        {
            if (D68TripleWitchingMode == 0)
            {
                Skip("D68 triple-witching day (Off = cautious skip)");
                return;
            }
            if (D68TripleWitchingMode == 2 && !_d68ListDays.Contains(td))
            {
                Skip("D68 triple-witching day (ListDays mode, not a confirmed traded date)");
                return;
            }

        }

        if (UKRecessionSkipMode == 1 && _d70UKRecessionSet.Contains(td))
        { Skip("D70 UK recession announcement"); return; }

        if (D71aFajoVolumeShockMode == 1 && _d71aSkipSet.Contains(td))
        { Skip("D71a FAJO shock + volume confirmation"); return; }

        if (D71aFajoVolumeShockMode == 1 && _d71aLastBuildDate != td)
        {
            _d71aLastBuildDate = td;
            try
            {
                if (_d81DailyBars != null && _d81DailyBars.Count >= 22)
                {
                    int yIdx = _d81DailyBars.Count - 2;
                    double yo = _d81DailyBars[yIdx].Open, yh = _d81DailyBars[yIdx].High, yl = _d81DailyBars[yIdx].Low;
                    var triggerOpenTime = DailyBarTradeDate(_d81DailyBars[yIdx].OpenTime);
                    int curM138 = triggerOpenTime.Month;
                    bool isFAJOMonth138 = (curM138 == 2 || curM138 == 4 || curM138 == 6 || curM138 == 10);
                    if (isFAJOMonth138 && yo > 0 && yh > yl)
                    {
                        double d138Box = (yh - yl) / yo * 100.0;
                        if (d138Box >= D71aBoxThreshold - 1e-9)
                        {
                            double d138Trailing = ComputeTrailing5DayBoxAvg(td);
                            if (d138Trailing >= 0.0 && d138Trailing <= D71aTrailingAvgMax)
                            {
                                double d138C2C = ComputeCloseToCloseMove(td);
                                if (d138C2C < 0.0)
                                {

                                    double zoneOpen138 = GetZoneOpen();
                                    double yesterdayClose138 = _d81DailyBars[yIdx].Close;
                                    if (zoneOpen138 > 0 && yesterdayClose138 > 0)
                                    {
                                        double d138Day1Proxy = (zoneOpen138 - yesterdayClose138) / yesterdayClose138 * 100.0;
                                        if (d138Day1Proxy <= D71aDay1BounceBackMax + 1e-9)
                                        {

                                            double sumVol138 = 0; int volCount138 = 0;
                                            for (int vi = yIdx - 20; vi < yIdx; vi++)
                                            {
                                                if (vi < 0) continue;
                                                sumVol138 += _d81DailyBars[vi].TickVolume;
                                                volCount138++;
                                            }
                                            double avgVol138 = volCount138 > 0 ? sumVol138 / volCount138 : 0;
                                            double d138VolRatio = avgVol138 > 0
                                                ? _d81DailyBars[yIdx].TickVolume / avgVol138 : 0;
                                            if (d138VolRatio >= D71aVolumeRatioMin - 1e-9)
                                            {
                                                string skipTarget138 = TradingDayOffset(td, 1);
                                                if (skipTarget138 != null)
                                                {
                                                    _d71aSkipSet.Add(skipTarget138);
                                                    Print("IRB |D71a armed: trigger={0} month={1} box={2:F3}% c2c={3:F3}% " +
                                                          "day1proxy={4:F3}% trailing={5:F3}% volRatio={6:F2}x -> skip [{7}]",
                                                          triggerOpenTime.ToString("yyyy-MM-dd"), curM138, d138Box, d138C2C,
                                                          d138Day1Proxy, d138Trailing, d138VolRatio, skipTarget138);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                string failMsg = $"D71a trigger-detection failed on {td}: {ex.Message}. " +
                    "No skip armed from this check — bot continues normally, but this " +
                    "specific evaluation was skipped, not silently retried.";
                LogEvent("D71A_CHECK_FAILED", failMsg);
                Print("IRB |" + failMsg);
                SendAlert($"[{SymbolName}] D71a Check Failed", failMsg);
            }
        }

        if (D71bFajoVolumeShockCovidExcludedMode == 1 && _d71bSkipSet.Contains(td))
        { Skip("D71b FAJO shock + volume confirmation (COVID window excluded)"); return; }

        if (D71bFajoVolumeShockCovidExcludedMode == 1 && _d71bLastBuildDate != td)
        {
            _d71bLastBuildDate = td;
            try
            {
                if (_d81DailyBars != null && _d81DailyBars.Count >= 22)
                {
                    int yIdx71b = _d81DailyBars.Count - 2;
                    double yo71b = _d81DailyBars[yIdx71b].Open, yh71b = _d81DailyBars[yIdx71b].High, yl71b = _d81DailyBars[yIdx71b].Low;
                    var triggerOpenTime71b = DailyBarTradeDate(_d81DailyBars[yIdx71b].OpenTime);
                    string triggerDateStr71b = triggerOpenTime71b.ToString("yyyy-MM-dd");
                    bool inCovidWindow = string.CompareOrdinal(triggerDateStr71b, "2020-02-15") >= 0
                                       && string.CompareOrdinal(triggerDateStr71b, "2020-04-15") <= 0;
                    int curM71b = triggerOpenTime71b.Month;
                    bool isFAJOMonth71b = (curM71b == 2 || curM71b == 4 || curM71b == 6 || curM71b == 10);
                    if (isFAJOMonth71b && !inCovidWindow && yo71b > 0 && yh71b > yl71b)
                    {
                        double box71b = (yh71b - yl71b) / yo71b * 100.0;
                        if (box71b >= D71aBoxThreshold - 1e-9)
                        {
                            double trailing71b = ComputeTrailing5DayBoxAvg(td);
                            if (trailing71b >= 0.0 && trailing71b <= D71aTrailingAvgMax)
                            {
                                double c2c71b = ComputeCloseToCloseMove(td);
                                if (c2c71b < 0.0)
                                {
                                    double zoneOpen71b = GetZoneOpen();
                                    double yesterdayClose71b = _d81DailyBars[yIdx71b].Close;
                                    if (zoneOpen71b > 0 && yesterdayClose71b > 0)
                                    {
                                        double day1Proxy71b = (zoneOpen71b - yesterdayClose71b) / yesterdayClose71b * 100.0;
                                        if (day1Proxy71b <= D71aDay1BounceBackMax + 1e-9)
                                        {
                                            double sumVol71b = 0; int volCount71b = 0;
                                            for (int vi = yIdx71b - 20; vi < yIdx71b; vi++)
                                            {
                                                if (vi < 0) continue;
                                                sumVol71b += _d81DailyBars[vi].TickVolume;
                                                volCount71b++;
                                            }
                                            double avgVol71b = volCount71b > 0 ? sumVol71b / volCount71b : 0;
                                            double volRatio71b = avgVol71b > 0
                                                ? _d81DailyBars[yIdx71b].TickVolume / avgVol71b : 0;
                                            if (volRatio71b >= D71aVolumeRatioMin - 1e-9)
                                            {
                                                string skipTarget71b = TradingDayOffset(td, 1);
                                                if (skipTarget71b != null)
                                                {
                                                    _d71bSkipSet.Add(skipTarget71b);
                                                    Print("IRB |D71b armed: trigger={0} month={1} box={2:F3}% c2c={3:F3}% " +
                                                          "day1proxy={4:F3}% trailing={5:F3}% volRatio={6:F2}x -> skip [{7}]",
                                                          triggerDateStr71b, curM71b, box71b, c2c71b,
                                                          day1Proxy71b, trailing71b, volRatio71b, skipTarget71b);
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                string failMsg71b = $"D71b trigger-detection failed on {td}: {ex.Message}. " +
                    "No skip armed from this check — bot continues normally, but this " +
                    "specific evaluation was skipped, not silently retried.";
                LogEvent("D71B_CHECK_FAILED", failMsg71b);
                Print("IRB |" + failMsg71b);
                SendAlert($"[{SymbolName}] D71b Check Failed", failMsg71b);
            }
        }

        if (D72FAJOGapSkipMode == 1 && _d72FAJOSkipSet.Contains(td))
        { Skip("D72 FAJO Rule A, rebuilt"); return; }

        if (D72FAJOGapSkipMode == 1 && _d72LastBuildDate != td)
        {
            _d72LastBuildDate = td;
            try
            {
                if (_d81DailyBars != null && _d81DailyBars.Count >= 6)
                {
                    int yIdx72 = _d81DailyBars.Count - 2;
                    double yo72 = _d81DailyBars[yIdx72].Open, yh72 = _d81DailyBars[yIdx72].High, yl72 = _d81DailyBars[yIdx72].Low;
                    var triggerOpenTime72 = DailyBarTradeDate(_d81DailyBars[yIdx72].OpenTime);
                    int curM72 = triggerOpenTime72.Month;
                    bool isFAJOMonth72 = (curM72 == 2 || curM72 == 4 || curM72 == 6 || curM72 == 10);
                    if (isFAJOMonth72 && yo72 > 0 && yh72 > yl72)
                    {
                        double d72Box = (yh72 - yl72) / yo72 * 100.0;
                        if (d72Box >= D72BoxThreshold - 1e-9)
                        {
                            double d72Trailing = ComputeTrailing5DayBoxAvg(td);
                            if (d72Trailing >= 0.0 && d72Trailing <= D72TrailingAvgMax)
                            {
                                double d72C2C = ComputeCloseToCloseMove(td);

                                if (d72C2C < 0.0 && d72C2C >= D72C2CFloor)
                                {
                                    double zoneOpen72 = GetZoneOpen();
                                    double yesterdayClose72 = _d81DailyBars[yIdx72].Close;
                                    if (zoneOpen72 > 0 && yesterdayClose72 > 0)
                                    {
                                        double d72Day1Proxy = (zoneOpen72 - yesterdayClose72) / yesterdayClose72 * 100.0;
                                        if (d72Day1Proxy <= D72Day1BounceBackMax + 1e-9)
                                        {
                                            string skipTarget72 = TradingDayOffset(td, 1);
                                            if (skipTarget72 != null)
                                            {
                                                _d72FAJOSkipSet.Add(skipTarget72);
                                                Print("IRB |D72 armed: trigger={0} month={1} box={2:F3}% c2c={3:F3}% " +
                                                      "day1proxy={4:F3}% trailing={5:F3}% -> skip [{6}]",
                                                      triggerOpenTime72.ToString("yyyy-MM-dd"), curM72, d72Box, d72C2C,
                                                      d72Day1Proxy, d72Trailing, skipTarget72);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                string failMsg72 = $"D72 trigger-detection failed on {td}: {ex.Message}. " +
                    "No skip armed from this check — bot continues normally, but this " +
                    "specific evaluation was skipped, not silently retried.";
                LogEvent("D72_CHECK_FAILED", failMsg72);
                Print("IRB |" + failMsg72);
                SendAlert($"[{SymbolName}] D72 Check Failed", failMsg72);
            }
        }

        if (D69ZoneRangePctMode == 1)
        {
            double zoneRangePct = (zh - zl) / zl * 100.0;
            if (zoneRangePct >= D69RangePct)
            {
                Skip($"D69 zone range {zoneRangePct:F2}% ≥ {D69RangePct:F2}% threshold");
                return;
            }
        }

        if (SeptemberSkipMode==1 && Server.Time.Month==9) { Skip("D28 Sep SkipAll"); return; }
        if (SeptemberSkipMode==2 && Server.Time.Month==9 && _listSepSatOut.Contains(td)) { Skip("D28 Sep ListSatOut"); return; }

        int mo = Server.Time.Month;
        if (SummerBreakMode==1 && mo>=5 && mo<=8) { Skip("D11 SkipAll"); return; }
        if (SummerBreakMode==2 && mo>=5 && mo<=8 && !_summerListDays.Contains(td)) { Skip("D11 ListDays"); return; }

        if (FOMCAnnouncementMode==1 && _allFOMCDates.Contains(td)) { Skip("D1 FOMC SkipAll"); return; }
        if (FOMCAnnouncementMode==2 && _d1ListDays.Contains(td))  { Skip("D1 FOMC ListDays"); return; }
        if (FOMCAnnouncementMode==2 && !_d1ListDays.Contains(td) && _allFOMCDates.Contains(td) && td.CompareTo("2024-09-30")>0 && _allFOMCRateDates.Contains(td)) { Skip("D1 FOMC future rate-change"); return; }

        if (D1aFomcWideZoneMode == 1 && IsD1aTriggered())
        { Skip($"D1a FOMC + Wide Zone >= {D1aZoneRangeMin:F2}%"); return; }

        if (D1eFomcStrictZoneMode == 1 && IsD1eTriggered())
        { Skip($"D1e FOMC + Strict Wide Zone >= {D1eZoneRangeMin:F2}%"); return; }

        if (D1cFomcTwoTierMode == 1 && IsD1cTriggered())
        { Skip("D1c FOMC Two-Tier (wide zone OR calm-VIX rally)"); return; }

        if (D1bFomcCalmRallyMode == 1 && IsD1bTriggered())
        { Skip("D1b FOMC + Calm VIX + QQQ/Dow Rally"); return; }

        if (D1dFomcCalmQqqOnlyMode == 1 && IsD1dTriggered())
        { Skip("D1d FOMC + Calm VIX + QQQ Rally"); return; }

        if (_isLive)
        {
            string ydFomc = TradingDayOffset(td, -1);
            if (ydFomc != null && _liveFOMCMissingDecision.Contains(ydFomc)
                && !_allFOMCRateDates.Contains(ydFomc)
                && !_fomcMissingDecisionAlerted.Contains(ydFomc))
            {
                _fomcMissingDecisionAlerted.Add(ydFomc);
                string msg = $"FOMC meeting on {ydFomc}: the economic calendar returned NO rate decision " +
                    "(actual/prev empty), so the bot cannot tell whether rates changed. It is treating " +
                    "the meeting as a HOLD. If the Fed CHANGED rates, enter " + ydFomc + " in one of " +
                    "D105ManualFomcDecisionDate1-20 — otherwise D2a will not fire and D2b/D2c may fire " +
                    "on the wrong basis. If rates were unchanged, no action is needed.";
                LogEvent("FOMC_DECISION_NOT_DETECTED", msg);
                Print("IRB |" + msg);
                SendAlert($"[{SymbolName}] FOMC decision not detected — check manual fields", msg);
            }
        }

        if (FOMCDayAfterRateChangeMode==1 && _d2RCAllDates.Contains(td)) { Skip("D2 RC SkipAll"); return; }

        if (IsD2aTriggered()) { Skip($"D2a Day After Rate-Change FOMC + Zone >= {D2aZoneRangeMin:F2}%"); return; }
        if (IsD2dTriggered()) { Skip("D2d Day After FOMC, Both Halves Sharpened"); return; }
        if (IsD2cTriggered()) { Skip($"D2c Day After Hold FOMC + Zone >= {D2cZoneRangeMin:F2}%"); return; }
        if (IsD2bTriggered()) { Skip($"D2b Day After Hold FOMC + Zone >= {D2bZoneRangeMin:F2}%"); return; }
        if (IsD2eTriggered()) { Skip($"D2e Irregular Fed action (non-Thursday rate change, FRED) — skip {D2eSkipDaysAfter} day(s)"); return; }
        if (IsD2hTriggered()) { Skip("D2h Day after an irregular (non-Wednesday) FOMC meeting"); return; }
        if (IsD2fTriggered()) { Skip($"D2f Day after SEP meeting + QQQ meeting-day move >= {D2fQqqMoveMin:F2}%"); return; }
        if (IsD2gTriggered()) { Skip("D2g Day after FOMC, full coverage set"); return; }
        if (FOMCDayAfterRateChangeMode==2 && _d2RCListDays.Contains(td)) { Skip("D2 RC ListDays"); return; }
        if (FOMCDayAfterRateChangeMode==2 && !_d2RCListDays.Contains(td) && _d2RCAllDates.Contains(td) && td.CompareTo("2024-09-30")>0) { Skip("D2 RC future"); return; }

        if (FOMCDayAfterNoChangeMode==1 && _d2HDAllDates.Contains(td)) { Skip("D2 HD SkipAll"); return; }
        if (FOMCDayAfterNoChangeMode==2 && _d2HDListDays.Contains(td)) { Skip("D2 HD ListDays"); return; }

        if (FOMCPreSkipMode==1 && _allFOMCDay1Dates.Contains(td)) { Skip("D30b Day1"); return; }
        if (FOMCPreSkipMode==2 && (_allFOMCDay1Dates.Contains(td) || _fomcDay1PriorSet.Contains(td))) { Skip("D30b Day1+Prior"); return; }
        if (FOMCPreSkipMode==3 && _d30bListDays.Contains(td)) { Skip("D30b ListDays"); return; }
        if (FOMCPreSkipMode==4 && (_fomcDay1PriorSet.Contains(td) || _allFOMCDay1Dates.Contains(td) || _allFOMCDates.Contains(td))) { Skip("D30b Prior+Day1+Day2"); return; }

        if (CheckFOMCPostSkip(td)) { Skip("D30 post-FOMC"); return; }

        bool isNFP = Server.Time.DayOfWeek==System.DayOfWeek.Friday && Server.Time.Day<=7;
        if (NFPSkipMode==1 && isNFP) { Skip("D3 NFP SkipAll"); return; }
        if (NFPSkipMode==2 && _d3ListDays.Contains(td)) { Skip("D3 NFP ListDays"); return; }

        if (CPISkipMode==1 && _allCPIDates.Contains(td)) { Skip("D4 CPI SkipAll"); return; }
        if (CPISkipMode==2 && _d4ListDays.Contains(td)) { Skip("D4 CPI ListDays"); return; }

        if (CPIDayBeforeSkipMode==1 && _cpiPrevDays.Contains(td)) { Skip("D32a pre-CPI SkipAll"); return; }
        if (CPIDayBeforeSkipMode==2 && _d32aListDays.Contains(td)) { Skip("D32a pre-CPI ListDays"); return; }

        if (CPIDayAfterSkipMode==1 && _cpiNextDays.Contains(td)) { Skip("D32b post-CPI SkipAll"); return; }
        if (CPIDayAfterSkipMode==2 && _d32bListDays.Contains(td)) { Skip("D32b post-CPI ListDays"); return; }

        if (PreHolidaySkipMode==1 && IsPreHoliday(td)) { Skip("D6 pre-hol SkipAll"); return; }
        if (PreHolidaySkipMode==2 && _d6ListDays.Contains(td)) { Skip("D6 pre-hol ListDays"); return; }

        if (PresidentsDaySkipMode==1 && _d62PresidentsDaySet.Contains(td)) { Skip("D62 Presidents Day+1 SkipAll"); return; }
        if (PresidentsDaySkipMode==2 && _d62ListDays.Contains(td)) { Skip("D62 Presidents Day+1 ListDays"); return; }
        if (D79PrePresidentsDayMode==1 && _d79PrePresidentsDaySet.Contains(td)) { Skip("D79 Pre-Presidents Day (2 days before)"); return; }

        if (CatholicEasterSkipMode==1 && IsNearEaster(td, false, -2, 1)) { Skip("D7 Cath Easter SkipAll"); return; }
        if (CatholicEasterSkipMode==2 && _d7ListDays.Contains(td)) { Skip("D7 Cath Easter ListDays"); return; }
        if (IsD7aTriggered()) { Skip($"D7a Easter + quiet zone <= {D7aZoneRangeMax:F2}%"); return; }
        if (IsD7bTriggered()) { Skip("D7b European closure day + extreme zone"); return; }
        if (IsD7cTriggered()) { Skip($"D7c European closure day + thin zone <= {D7cThinZoneMax:F2}%"); return; }

        if (CatholicHolyThursdaySkipMode==1 && IsNearEaster(td, false, -3)) { Skip("D20 Holy Thu SkipAll"); return; }
        if (CatholicHolyThursdaySkipMode==2 && _d20ListDays.Contains(td)) { Skip("D20 Holy Thu ListDays"); return; }

        if (OrthodoxEasterSkipMode==1 && IsNearEaster(td, true, -2, 1)) { Skip("D8 Orth Easter SkipAll"); return; }
        if (OrthodoxEasterSkipMode==2 && _d8ListDays.Contains(td)) { Skip("D8 Orth Easter ListDays"); return; }

        if (IsD8BoxRangeTriggered(td)) { Skip($"D8 box-range sub-rule (prior day own-symbol range >= {D8BoxRangeThresholdPct:F2}%)"); return; }

        if (OrthodoxHolyDaysSkipMode==1 && IsNearEaster(td, true, -3, -2, 1)) { Skip("D22 Orth holy SkipAll"); return; }
        if (OrthodoxHolyDaysSkipMode==2 && _d22ListDays.Contains(td)) { Skip("D22 Orth holy ListDays"); return; }

        DateTime d12Date = Server.Time.Date;
        DateTime d12Us = new DateTime(d12Date.Year, 3, 1);
        while (d12Us.DayOfWeek != DayOfWeek.Sunday) d12Us = d12Us.AddDays(1);
        d12Us = d12Us.AddDays(7);
        bool inDSTSpring = d12Date > d12Us && d12Date < LastSun(d12Date.Year, 3).Date;
        if (DSTSpringSkipMode==1 && inDSTSpring) { Skip("D12 DST spring SkipAll"); return; }
        if (DSTSpringSkipMode==2 && _d12ListDays.Contains(td)) { Skip("D12 DST spring ListDays"); return; }

        DateTime d13Date = Server.Time.Date;
        DateTime d13Us = new DateTime(d13Date.Year, 11, 1);
        while (d13Us.DayOfWeek != DayOfWeek.Sunday) d13Us = d13Us.AddDays(1);
        bool inDSTAut = d13Date > LastSun(d13Date.Year, 10).Date && d13Date < d13Us;
        if (DSTAutumnSkipMode==1 && inDSTAut) { Skip("D13 DST autumn SkipAll"); return; }
        if (DSTAutumnSkipMode==2 && _d13ListDays.Contains(td)) { Skip("D13 DST autumn ListDays"); return; }

        bool inYearEnd = (Server.Time.Month==12 && Server.Time.Day>=YearEndBreakStartDay) || (Server.Time.Month==1 && Server.Time.Day<=4);
        if (YearEndSkipMode==1 && inYearEnd) { Skip("D17 year-end SkipAll"); return; }
        if (YearEndSkipMode==2 && _d17ListDays.Contains(td)) { Skip("D17 year-end ListDays"); return; }

        bool isDec31 = Server.Time.Month==12 && Server.Time.Day==31;
        if (D17aDec31GuardMode==1 && isDec31) { Skip("D17a December 31 Guard"); return; }

        bool isDec16 = Server.Time.Month==12 && Server.Time.Day==16;
        if (D17bDec16GuardMode==1 && isDec16) { Skip("D17b December 16 Guard"); return; }

        bool isDec20 = Server.Time.Month==12 && Server.Time.Day==20;
        if (D17cDec20GuardMode==1 && isDec20) { Skip("D17c December 20 Guard"); return; }

        bool inD17dWindow = Server.Time.Month==12 && Server.Time.Day>=D17dWindowStartDay && Server.Time.Day<=D17dWindowEndDay;
        if (D17dMidDecWindowGuardMode==1 && inD17dWindow) { Skip("D17d Mid-December FOMC/Quad-Witching Window Guard"); return; }

        if (PowellSpeechSkipMode==1 && _allPowellDates.Contains(td)) { Skip("D18 Powell SkipAll"); return; }
        if (PowellSpeechSkipMode==2 && _d18ListDays.Contains(td)) { Skip("D18 Powell ListDays"); return; }

        if (TestimonySkipMode==1 && _allTestimonyDates.Contains(td)) { Skip("D34 testimony SkipAll"); return; }
        if (TestimonySkipMode==2 && _d34ListDays.Contains(td)) { Skip("D34 testimony ListDays"); return; }

        if (DebateNightSkipMode==1 && _allDebateDates.Contains(td)) { Skip("D63 debate night SkipAll"); return; }
        if (DebateNightSkipMode==2 && _d63ListDays.Contains(td)) { Skip("D63 debate night ListDays"); return; }

        if (IsD64SkipDay(td)) { Skip("D64 large move forward-skip"); return; }

        if (!_isLive && D65BacktestReplayMode == 1)
        {
            foreach (var rangeD65 in D65HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD65.start) >= 0 && td.CompareTo(rangeD65.end) <= 0)
                { Skip("D65 backtest historical replay"); return; }
            }
        }
        if (IsD65SkipDay(td)) { Skip("D65 XLV large move forward-skip"); return; }

        if (BOJSurpriseSkipMode==1 && CheckBOJSurpriseSkip(td)) { Skip("D35 BOJ surprise"); return; }

        if (ThanksgivingWednesdaySkipMode==1 && _thanksgivingWedAll.Contains(td)) { Skip("D19a ThanksWed SkipAll"); return; }
        if (ThanksgivingWednesdaySkipMode==2 && _thanksgivingWedAll.Contains(td) && _d19wedListDays.Contains(td)) { Skip("D19a ThanksWed ListDays"); return; }

        if (BlackFridaySkipMode==1 && _blackFridayAll.Contains(td)) { Skip("D19b BlackFri SkipAll"); return; }
        if (BlackFridaySkipMode==2 && _d19bfListDays.Contains(td)) { Skip("D19b BlackFri ListDays"); return; }

        if (PreMLKSkipMode==1 && _preMLKAll.Contains(td)) { Skip("D21 pre-MLK SkipAll"); return; }
        if (PreMLKSkipMode==2 && _d21ListDays.Contains(td)) { Skip("D21 pre-MLK ListDays"); return; }

        if (InaugurationEveSkip > 0 && _inaugEveSet.Contains(td)) { Skip("D24 inauguration eve"); return; }

        if (_electionSkipDates.Contains(td)) { Skip("D33 election skip"); return; }

        if (BondYieldSkipEnabled > 0 && !string.IsNullOrEmpty(_bondSkipUntil) && td.CompareTo(_bondSkipUntil)<0) { Skip("D29 bond yield skip"); return; }
        if (BondYieldSkipEnabled > 0) CheckBondYieldAndSetSkip(td);

        if (!_isLive && D23BacktestReplayMode == 1)
        {
            (string start, string end)[] activeRanges = null;
            if (NasdaqCorrectionSkipMode == 1) activeRanges = D23Mode1SkipAllRanges;
            else if (NasdaqCorrectionSkipMode == 2) activeRanges = D23Mode2ListPeriodRanges;

            if (activeRanges != null)
            {
                foreach (var rangeD23 in activeRanges)
                {
                    if (td.CompareTo(rangeD23.start) >= 0 && td.CompareTo(rangeD23.end) <= 0)
                    { Skip($"D23 backtest historical replay (mode {NasdaqCorrectionSkipMode})"); return; }
                }
            }
        }

        if (NasdaqCorrectionSkipMode > 0 && !string.IsNullOrEmpty(_nasdaqSkipUntil) && td.CompareTo(_nasdaqSkipUntil)<0) { Skip("D23 Nasdaq corr"); return; }

        if (NasdaqDropEnabled > 0 && !string.IsNullOrEmpty(_nasdaqSkipUntil) && td.CompareTo(_nasdaqSkipUntil)<0) { Skip("D31 Nasdaq drop"); return; }

        if (!_isLive && D77BacktestReplayMode == 1)
        {
            foreach (var rangeD77 in D77HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD77.start) >= 0 && td.CompareTo(rangeD77.end) <= 0)
                { Skip("D77 backtest historical replay"); return; }
            }
        }
        if (D77OilNegativeMode == 1 && !string.IsNullOrEmpty(_oilSkipUntil) && td.CompareTo(_oilSkipUntil)<0) { Skip("D77 Negative oil price"); return; }

        if (D78ZoneRangeMode == 1)
        {
            double d78Open = GetZoneOpen();
            double d78High = GetZoneHigh();
            double d78Low  = GetZoneLow();
            if (d78Open > 0 && d78High > 0)
            {
                double d78RangePct = (d78High - d78Low) / d78Open * 100.0;
                if (d78RangePct >= D78ZoneRangeThresholdPct)
                { Skip($"D78 Zone-window range guard: {d78RangePct:F2}% >= {D78ZoneRangeThresholdPct:F2}% threshold"); return; }
            }
        }

        if (D84StreakSkipMode == 1)
        {
            double d84Open = GetZoneOpen();
            double d84High = GetZoneHigh();
            double d84Low  = GetZoneLow();
            if (d84Open > 0 && d84High > 0)
            {
                double d84RangePct = (d84High - d84Low) / d84Open * 100.0;
                if (d84RangePct >= D78ZoneRangeThresholdPct)
                {
                    _d84ConsecutiveLargeDays++;
                    if (_d84ConsecutiveLargeDays == 5)
                    {
                        string until = td;
                        for (int i = 0; i < 3; i++) until = TradingDayOffset(until, +1) ?? until;
                        _d84SkipUntil = until;
                        Print("IRB |D84: 5-day large-range streak reached — skipping until {0}", until);
                        if (_isLive)
                        {
                            LogEvent("D84_STREAK_ARMED", $"skipUntil={until}");
                            SendAlert($"[{SymbolName}] D84 — 5-Day Large-Range Streak",
                                $"5 consecutive days with zone-window range >= {D78ZoneRangeThresholdPct:F2}% " +
                                $"detected. New positions paused through {until} (3 trading days).");
                        }
                    }
                }
                else
                {
                    _d84ConsecutiveLargeDays = 0;
                }
            }

            if (!string.IsNullOrEmpty(_d84SkipUntil) && td.CompareTo(_d84SkipUntil) >= 0)
                _d84SkipUntil = "";
            else if (!string.IsNullOrEmpty(_d84SkipUntil) && td.CompareTo(_d84SkipUntil) < 0)
            { Skip("D84 5-Day Large-Range Streak Guard"); return; }
        }

        if (D36RangeContractMode != 0 && D36RangeContractMode != -1)
        {
            double prevRange  = GetPrevDayRange();
            double todayRange = zh - zl;
            if (prevRange > 0 && todayRange > 0)
            {
                double ratio = todayRange / prevRange;
                bool contracted = ratio < D36RangeRatioThreshold;
                bool expanded   = ratio > (1.0 / D36RangeRatioThreshold);
                bool shouldSkip = D36RangeContractMode == 1 ? contracted
                                : D36RangeContractMode == 2 ? (contracted || expanded)
                                : false;
                if (shouldSkip)
                {
                    Skip($"D36 range contraction ratio={ratio:F2} prev={prevRange:F0}pts today={todayRange:F0}pts");
                    return;
                }
            }
        }

        if (D37GapOpenMode != 0 && D37GapOpenMode != -1)
        {
            double gap = GetOpenGap();
            double absGap = Math.Abs(gap);
            if (absGap > 0)
            {
                bool skipUp   = gap > 0  && absGap >= D37GapThresholdPts;
                bool skipDown = gap < 0  && absGap >= D37GapThresholdPts;
                bool shouldSkip = D37GapOpenMode == 1 ? (skipUp || skipDown)
                                : D37GapOpenMode == 2 ? skipDown
                                : D37GapOpenMode == 3 ? skipUp
                                : false;
                if (shouldSkip)
                {
                    Skip($"D37 gap open {gap:+0.0;-0.0}pts threshold={D37GapThresholdPts}");
                    return;
                }
            }
        }

        if (D38FirstFebDayMode == 1 && IsFirstFebruaryDay())
        {
            Skip("D38 first February day");
            return;
        }

        if (D39ZoneBoundaryMode != 0 && D39ZoneBoundaryMode != -1)
        {
            double dist = GetPriceOutsideZone(zh, zl);
            if (dist != 0)
            {
                bool breakAbove = dist >  0 && dist >= D39BoundaryThresholdPts;
                bool breakBelow = dist <  0 && Math.Abs(dist) >= D39BoundaryThresholdPts;
                bool shouldSkip = D39ZoneBoundaryMode == 1 ? (breakAbove || breakBelow)
                                : D39ZoneBoundaryMode == 2 ? breakBelow
                                : D39ZoneBoundaryMode == 3 ? breakAbove
                                : false;
                if (shouldSkip)
                {
                    Skip($"D39 price outside zone {dist:+0.0;-0.0}pts threshold={D39BoundaryThresholdPts}");
                    return;
                }
            }
        }

        if (D40EarlyVolMode == 1)
        {
            double earlyRange = GetEarlyWindowRange(D40EarlyWindowMinutes);
            if (earlyRange >= 0 && earlyRange > D40EarlyRangeThresholdPts)
            {
                Skip($"D40 early vol range={earlyRange:F0}pts threshold={D40EarlyRangeThresholdPts} window={D40EarlyWindowMinutes}min");
                return;
            }
        }

        if (D41YieldExtremeMode > 0)
        {

            if (_d41TrippedToday) { Skip("D41 yield H1 intraday extreme"); return; }

            if (D41YieldExtremeMode == 2 && _d41ListDays.Contains(td))
            {
                Skip("D41 yield extreme ListDay"); return;
            }
            else if (D41YieldExtremeMode == 1 || D41YieldExtremeMode == 3)
            {
                int lookback = D41YieldExtremeMode == 3 ? D41SelfDeterminedDays : D41LookbackDays;
                if (lookback > 0 && IsYieldAtNDayExtreme(lookback))
                {
                    Skip($"D41 yield at {lookback}-day extreme"); return;
                }
            }
        }

        if (D42BTCCrashMode == 1 && IsWithinBTCCrashWindow())
        {
            Skip($"D42 BTC crash window (threshold={D42DropThresholdPct}% skip={D42SkipDaysAfterCrash}d)");
            return;
        }

        if (D43DecFOMCDay3Mode == 1 && IsDecFOMCDay3())
        {
            Skip("D43 December FOMC day+3 skip");
            return;
        }

        if (D44YieldMoveMode == 1 && IsYield2YLargeMoveInWindow())
        {
            Skip($"D44 2Y yield move ≥{D44YieldMoveThresholdPct:F2}% within {D44SkipDaysAfter}d window");
            return;
        }

        if (D45OptionA == 1)
        {

            if (IsD45EventDay(td, out _, out _)) { Skip("D45-A speech/testimony day"); return; }

            for (int d = 1; d <= D45SkipDaysAfter; d++)
            {
                string past = TradingDayOffset(td, -d);
                if (!string.IsNullOrEmpty(past) && IsD45EventDay(past, out _, out _))
                    { Skip($"D45-A post-event day {d} after {past}"); return; }
            }
        }

        if (D45OptionB == 1 && IsD45VixReactionTriggered())
        {
            Skip($"D45-B VIX reaction ≥{D45VixThresholdValue:F2}{(D45VixThresholdUnit==1?"%":"pts")} — post-event skip");
            return;
        }

        if (D46Mode == 1 && IsD46Triggered())
        {
            string d46LevelPart = D46LevelEnabled == 1 ? D46LevelValue.ToString("F2") : "off";
            string d46MovePart = D46MoveEnabled == 1 ? D46MovePct.ToString("F1") + "%" : "off";
            Skip($"D46 stress break ({D46Symbol}): " +
                 $"level={d46LevelPart} " +
                 $"move={d46MovePart} " +
                 $"skip={D46SkipDaysAfter}d");
            return;
        }

        if (D47Mode > 0)
        {
            bool tripped = false;
            if ((D47Mode == 1 || D47Mode == 3) && IsNasdaqDailyDropExceeded()) tripped = true;
            if ((D47Mode == 2 || D47Mode == 3) && _d47TrippedToday)            tripped = true;
            if (tripped)
            {
                Skip($"D47 Nasdaq drop ≥{D47DropPct:F1}% " +
                     $"({(D47Measurement==0?"directional":"box")}) " +
                     $"mode={D47Mode} sym={D47Symbol}");
                return;
            }
        }

        if (D48UK10YMode == 1)
        {

            if (_bondUKBars != null)
            {
                int n = _bondUKBars.Count;
                for (int i = 1; i <= D48UK10YSkipDays + 1 && n - i >= 0; i++)
                {

                    double pastClose = _bondUKBars[n - i].Close;
                    int refStart = Math.Max(0, n - i - D48UK10YLookbackDays);
                    double hi = double.MinValue, lo = double.MaxValue;
                    for (int j = refStart; j < n - i; j++)
                    {
                        if (_bondUKBars[j].High > hi) hi = _bondUKBars[j].High;
                        if (_bondUKBars[j].Low  < lo) lo = _bondUKBars[j].Low;
                    }
                    if (pastClose >= hi || pastClose <= lo)
                    {
                        Skip($"D48 UK 10Y gilt extreme ({i} bar(s) ago, lookback={D48UK10YLookbackDays}d)");
                        return;
                    }
                }
            }
            else
            {
                AlertRuleDataMissing("D48 UK10Y",
                    $"the UK 10Y bond broker symbol ({BondUKSymbol}) has not loaded any bars " +
                    "(_bondUKBars is null) — check the symbol exists with your broker and that " +
                    "historical data is available.");
            }
        }
        if (D48UK30YMode == 1)
        {
            if (_fredHistory.ContainsKey("UK30Y"))
            {
                if (IsD48UK30YExtreme()) { Skip("D48 UK 30Y gilt extreme (FRED data)"); return; }
            }
            else
            {
                AlertRuleDataMissing("D48 UK30Y",
                    "the UK30Y series has not loaded into _fredHistory — check FRED API key, " +
                    "ECB/BoE/Bundesbank fetch logs, and the FredUK30YSeries fallback series ID.");
            }
        }

        if (D50US10YMode == 1 && IsD50MovementExceeded("US10Y", D50US10YThreshold)) { Skip($"D50 US10Y moved ≥{D50US10YThreshold:F2}pp in {D50LookbackPts} pts"); return; }

        if (D50US30YMode == 1 && IsD50MovementExceeded("US30Y", D50US30YThreshold)) { Skip($"D50 US30Y moved ≥{D50US30YThreshold:F2}pp in {D50LookbackPts} pts"); return; }
        if (D50US2YMode  == 1 && IsD50MovementExceeded("US2Y",  D50US2YThreshold))  { Skip($"D50 US2Y moved ≥{D50US2YThreshold:F2}pp in {D50LookbackPts} pts");  return; }
        if (D50UK10YMode == 1 && IsD50MovementExceeded("UK10Y", D50UK10YThreshold)) { Skip($"D50 UK10Y moved ≥{D50UK10YThreshold:F2}pp in {D50LookbackPts} pts"); return; }
        if (D50UK30YMode == 1 && IsD50MovementExceeded("UK30Y", D50UK30YThreshold)) { Skip($"D50 UK30Y moved ≥{D50UK30YThreshold:F2}pp in {D50LookbackPts} pts"); return; }
        if (D50UK2YMode  == 1 && IsD50MovementExceeded("UK2Y",  D50UK2YThreshold))  { Skip($"D50 UK2Y moved ≥{D50UK2YThreshold:F2}pp in {D50LookbackPts} pts");  return; }
        if (D50DE10YMode == 1 && IsD50MovementExceeded("DE10Y", D50DE10YThreshold)) { Skip($"D50 DE10Y moved ≥{D50DE10YThreshold:F2}pp in {D50LookbackPts} pts"); return; }
        if (D50DE30YMode == 1 && IsD50MovementExceeded("DE30Y", D50DE30YThreshold)) { Skip($"D50 DE30Y moved ≥{D50DE30YThreshold:F2}pp in {D50LookbackPts} pts"); return; }
        if (D50DE2YMode  == 1 && IsD50MovementExceeded("DE2Y",  D50DE2YThreshold))  { Skip($"D50 DE2Y moved ≥{D50DE2YThreshold:F2}pp in {D50LookbackPts} pts");  return; }

        {
            string d51desc;
            if (IsD51YieldLevelBreached(out d51desc)) { Skip($"D51 yield level: {d51desc}"); return; }
        }

        if (D52Mode == 1 && (_d52US2YTripped || _d52DE2YTripped))
        {
            Skip($"D52 2Y bond intraday drop ≥{D52DropPct:F2}% " +
                 $"(US2Y:{_d52US2YTripped} DE2Y:{_d52DE2YTripped})");
            return;
        }

        if (D53Mode == 1 && IsD53CreditSpreadBreached())
        {
            Skip($"D53 credit spread ≥{D53Threshold:F1}% (600bp+) skip={D53SkipDaysAfter}d");
            return;
        }

        if (D55DecTWMode == 1 && IsDecemberTWInWindow())
        {
            Skip($"D55 December Triple Witching window (TW={ThirdFriday(Server.Time.Year,12)} skip={D55SkipDays}d)");
            return;
        }

        if (D56Mode > 0)
        {
            string nfpDate;
            if (IsPreNFPDay(out nfpDate) && IsD56Triggered())
            {
                Skip($"D56 NFP stress convergence: NFP={nfpDate} " +
                     $"2Y-20d≥{D56Yield20dThreshold:F2}pp NDX-{D56NasdaqCorrThreshold:F0}% VIX>{D56VIXThreshold:F0}");
                return;
            }
        }

        if (D57Mode == 1 && IsD57Triggered())
        {
            Skip($"D57 STLFSI4 ≥{D57Threshold:F1} (banking stress) skip={D57SkipWeeks}w");
            return;
        }

        if (D58Mode == 1 && IsD58Triggered())
        {
            Skip($"D58 AMERIBOR-SOFR ≥{D58Threshold:F2}% (interbank stress) " +
                 $"dir={D58DirectionLookbackDays}d skip={D58SkipDaysAfter}d");
            return;
        }

        if (IsD59Triggered())
        {
            Skip($"D59 10Y regime re-entry: yield > {D59Level:F2}% after " +
                 $"{D59RetreatBuffer:F2}pp retreat (cooldown={D59CooldownDays}d)");
            return;
        }

        if (!_isLive && D60BacktestReplayMode == 1)
        {
            foreach (var rangeD60 in D60HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD60.start) >= 0 && td.CompareTo(rangeD60.end) <= 0)
                { Skip("D60 backtest historical replay"); return; }
            }
        }
        if (D60Mode == 1 && IsD60Triggered())
        {
            string d60ModeLabel = D60Measurement == 1 ? "box" : "directional";
            Skip($"D60 {D60Symbol} crash ≥{D60DropPct:F1}% ({d60ModeLabel}) skip={D60SkipDaysAfter}d");
            return;
        }

        if (!_isLive && D87BacktestReplayMode == 1)
        {
            foreach (var rangeD87 in D87HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD87.start) >= 0 && td.CompareTo(rangeD87.end) <= 0)
                { Skip("D87 backtest historical replay"); return; }
            }
        }
        if (D87BankingCrashVixMode == 1 && IsD87Triggered())
        {
            Skip($"D87 {D60Symbol} crash ≥{D87DropThresholdPct:F1}% with VIX ≥{D87VixFloor:F1}");
            return;
        }

        if (!_isLive && D88BacktestReplayMode == 1)
        {
            foreach (var rangeD88 in D88HistoricalReplayRanges)
            {
                if (td.CompareTo(rangeD88.start) >= 0 && td.CompareTo(rangeD88.end) <= 0)
                { Skip("D88 backtest historical replay"); return; }
            }
        }
        if (D88BankingWeakCloseMode == 1 && IsD88Triggered())
        {
            Skip($"D88 {D60Symbol} crash ≥{D88DropThresholdPct:F1}% with weak close " +
                 $"(≤{D88ClosePositionCeiling:F2} of day's range)");
            return;
        }

        if (D89SustainedCrisisMode == 1 && IsD89Triggered())
        {
            Skip($"D89 Sustained Crisis Guard: VIX≥{D89VixSustainedFloor:F1} for " +
                 $"{D89VixSustainedDays}d + zone≥{D89ZoneRangeFloor:F2}% + trend≤{D89TrendCeilingPct:F1}%");
            return;
        }

        if (D90FomcRateHikeDecisionMode == 1 && IsD90Triggered())
        {
            Skip($"D90 FOMC rate-change decision day, VIX≥{D90VixFloor:F1}"); return;
        }

        if (D91FomcRateHikeDayAfterMode == 1 && IsD91Triggered())
        {
            Skip($"D91 day after FOMC rate-change decision, VIX≥{D91VixFloor:F1}"); return;
        }

        if (D96JulyFomcMinutesMode == 1 && IsD96Triggered())
        {
            Skip("D96 July FOMC Minutes Guard"); return;
        }

        if (D97QuarterEndRebalanceMode == 1 && IsD97Triggered())
        {
            Skip($"D97 Quarter-End Rebalancing Guard: QTD≥{D97QtdReturnThreshold:F1}%"); return;
        }

        if (D98ModerateAccelGuardMode == 1 && IsD98Triggered())
        {
            Skip($"D98 Moderate Acceleration Guard: accel≥{D98VixAccelThreshold:F1}pt + " +
                 $"zone≥{D98ZoneRangeFloor:F2}%");
            return;
        }

        if (D99BreakoutConsolidationMode == 1 && IsD99Triggered())
        {
            Skip($"D99 Tight Consolidation Breakout Guard: {D99ConsolidationLookbackDays}-day, " +
                 $"tightness≤{D99ConsolidationTightness:F1}%, Tue/Fri breakout");
            return;
        }

        if (D100FinancialsBreakoutMode == 1 && IsD100Triggered())
        {
            Skip($"D100 Financials-Confirmed Breakout Guard: {D100ConsolidationLookbackDays}-day, " +
                 $"tightness≤{D100ConsolidationTightness:F1}%, XLF≥{D100XlfThreshold:F2}%");
            return;
        }

        if (D101DayOfWeekFinancialsMode == 1 && IsD101Triggered())
        {
            Skip($"D101 Day-of-Week + Financials Confirmed Breakout Guard: " +
                 $"{D101ConsolidationLookbackDays}-day, tightness≤{D101ConsolidationTightness:F1}%, " +
                 $"Tue/Fri, XLF≥{D101XlfThreshold:F2}%");
            return;
        }

        if (D102MayCpiReactionMode == 1 && IsD102Triggered())
        {
            Skip("D102 May CPI Reaction Guard"); return;
        }

        if (D103LowVixDayAfterCpiMode == 1 && IsD103Triggered())
        {
            Skip($"D103 Low-VIX Day-After-CPI Guard: VIX≤{D103VixCeiling:F1}"); return;
        }

        if (D104MinPointRangeGuardMode == 1 && IsD104Triggered())
        {
            Skip($"D104 Minimum Point-Range Guard: ≤{D104PointRangeCeiling:F0}pts"); return;
        }

        if (D106JacksonHoleWeekMode == 1 && IsD106Triggered())
        {
            Skip("D106 Pre-Jackson-Hole Week Guard"); return;
        }

        if (D107JulyNfpGuardMode == 1 && IsD107Triggered())
        {
            Skip("D107 July NFP Reaction Guard"); return;
        }

        if (D110AllMonthsNfpGuardMode == 1 && IsD110Triggered())
        {
            Skip("D110 All-Months NFP Guard"); return;
        }

        if (D108aFreshDeclineVixGuardMode == 1 && IsD108aTriggered())
        {
            Skip($"D108a Fresh Decline + VIX Stress + All-4-Days-Down: " +
                 $"decline≥{D108DeclineThreshold:F1}%, VIX≥{D108aVixFloor:F0}, all 4 days down");
            return;
        }

        if (D108bFreshDeclineVixGuardMode == 1 && IsD108bTriggered())
        {
            Skip($"D108b Fresh Decline + VIX Stress: " +
                 $"decline≥{D108DeclineThreshold:F1}%, VIX≥{D108aVixFloor:F0}");
            return;
        }

        if (D109DeepDeclineGuardMode == 1 && IsD109Triggered())
        {
            Skip($"D109 Deep Decline + VIX Stress: decline≥{D109DeclineThreshold:F1}%, " +
                 $"VIX≥{D109VixFloor:F0}, down-close");
            return;
        }

        if (D109aDeepDeclineVixQ1GuardMode == 1 && IsD109aTriggered())
        {
            Skip($"D109a Deep Decline + VIX Stress + Down-Close + Q1: " +
                 $"decline≥{D109DeclineThreshold:F1}%, VIX≥{D109VixFloor:F0}, down-close, Q1 month");
            return;
        }

        if (D109bDeepDeclineVixLargestRangeGuardMode == 1 && IsD109bTriggered())
        {
            Skip($"D109b Deep Decline + VIX Stress + Down-Close + Largest Range: " +
                 $"decline≥{D109DeclineThreshold:F1}%, VIX≥{D109VixFloor:F0}, down-close, largest range");
            return;
        }

        if (D109cDeepDeclineVixNewHighGuardMode == 1 && IsD109cTriggered())
        {
            Skip($"D109c Deep Decline + VIX Stress + Largest Range + VIX New High: " +
                 $"decline≥{D109DeclineThreshold:F1}%, VIX≥{D109VixFloor:F0}, largest range, VIX new high");
            return;
        }

        if (D111FreshYieldSpikeGuardMode == 1 && IsD111Triggered())
        {
            Skip($"D111 Fresh Yield Spike + 10Y Confirmation Guard: 5Y yield≥" +
                 $"{D111YieldThreshold:F2}%, fresh {D111LookbackDays}-day high, " +
                 $"10Y 3-day rise≥{D111TenYearRiseThreshold:F2}pp");
            return;
        }

        if (D111aFreshCloseVixGuardMode == 1 && IsD111aTriggered())
        {
            Skip($"D111a Fresh 5Y Close Spike + 10Y Confirmation (Treasury.gov): 5Y close≥" +
                 $"{D111YieldThreshold:F2}%, fresh {D111LookbackDays}-day close-high, " +
                 $"10Y 3-day rise≥{D111TenYearRiseThreshold:F2}pp");
            return;
        }

        if (D111bTwoYearRiseGuardMode == 1 && IsD111bTriggered())
        {
            Skip($"D111b 2Y Rise + 10Y Confirmation (Treasury.gov): " +
                 $"2Y {D111bTwoYearRiseWindowDays}-day rise≥{D111bTwoYearRiseThreshold:F2}pp, " +
                 $"10Y 3-day rise≥{D111bTenYearRiseThreshold:F2}pp");
            return;
        }

        if (D111cVixRangeProxyGuardMode == 1 && IsD111cTriggered())
        {
            Skip($"D111c 2Y+10Y Confirmation + VIX Range Proxy: " +
                 $"2Y {D111bTwoYearRiseWindowDays}-day rise≥{D111bTwoYearRiseThreshold:F2}pp, " +
                 $"10Y 3-day rise≥{D111bTenYearRiseThreshold:F2}pp, VIX range≥{D111cVixRangeFloor:F1}%");
            return;
        }

        if (D111dFreshIntradayHighGuardMode == 1 && IsD111dTriggered())
        {
            Skip($"D111d Fresh Intraday Yield High + 10Y Confirmation: " +
                 $"fresh {D111dLookbackDays}-day high on {D111dSymbolName}, " +
                 $"10Y 3-day rise≥{D111bTenYearRiseThreshold:F2}pp");
            return;
        }

        if (D112FreshRallyLowVixGuardMode == 1 && IsD112Triggered())
        {
            Skip($"D112 Rally + 10Y Decline + Prior Pullback Guard: 3-day rise≥" +
                 $"{D112RiseThreshold:F1}%, 10Y 3-day decline≥{D112TenYearDeclineThreshold:F2}pp, " +
                 $"prior 5-day decline≥{D112PriorDeclineThreshold:F1}%");
            return;
        }

        if (D112bSharpRallyAfterPullbackGuardMode == 1 && IsD112bTriggered())
        {
            Skip($"D112b Sharp Rally After Genuine Pullback Guard: 3-day rise≥" +
                 $"{D112bRiseThreshold:F1}%, prior 5-day decline≥{D112bPriorDeclineThreshold:F1}%");
            return;
        }

        if (D113CoolingCpiGuardMode == 1 && IsD113Triggered())
        {
            Skip($"D113 Day-After Cooling-CPI Guard: YoY drop≥{D113YoYDropThreshold:F1}pp");
            return;
        }

        if (D113aStreakGuardMode == 1 && IsD113aTriggered())
        {
            Skip($"D113a Cooling CPI + Long Decline Streak Guard: YoY drop≥" +
                 $"{D113aYoYDropThreshold:F1}pp, decline streak≥{D113aStreakThreshold} months");
            return;
        }

        if (D113bLevelGuardMode == 1 && IsD113bTriggered())
        {
            Skip($"D113b Cooling CPI + Low Resulting Level Guard: YoY drop≥" +
                 $"{D113YoYDropThreshold:F1}pp, resulting level≤{D113bLevelThreshold:F1}%");
            return;
        }

        if (D114FiveDayRallyQuietZoneGuardMode == 1 && IsD114Triggered())
        {
            Skip($"D114 5-Day Rally + Quiet Zone Guard: 5-day rise≥{D114RiseThreshold:F1}%, " +
                 $"today's zone-range≤{D114ZoneRangeCeiling:F2}%");
            return;
        }

        if (D115FiveDayRallyQuietZoneSaferGuardMode == 1 && IsD115Triggered())
        {
            Skip($"D115 5-Day Rally + Quiet Zone + VIX Guard (Safer): 5-day rise≥" +
                 $"{D115RiseThreshold:F1}%, today's zone-range≤{D115ZoneRangeCeiling:F2}%, " +
                 $"yesterday's VIX≤{D115VixCeiling:F1}");
            return;
        }

        if (D115bExclusionBandGuardMode == 1 && IsD115bTriggered())
        {
            Skip($"D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard: 5-day rise≥" +
                 $"{D115RiseThreshold:F1}%, zone-range≤{D115ZoneRangeCeiling:F2}%, VIX≤" +
                 $"{D115VixCeiling:F1}, 10Y 3-day change outside " +
                 $"{D115bExclusionBandLower:F2}-{D115bExclusionBandUpper:F2}pp");
            return;
        }

        if (D116FomcDay1LongStreakGuardMode == 1 && IsD116Triggered())
        {
            Skip($"D116 FOMC Day1 + Long Streak Guard: streak≥{D116StreakThreshold}");
            return;
        }

        if (D117LongStreakQuietZoneGuardMode == 1 && IsD117Triggered())
        {
            Skip($"D117 Long Streak + Quiet Zone Guard: streak≥{D117StreakThreshold}, " +
                 $"today's zone-range≤{D117ZoneRangeCeiling:F2}%");
            return;
        }

        if (D118LongStreakGuardMode == 1 && IsD118Triggered())
        {
            Skip($"D118 Long Streak Guard (Standalone): streak≥{D118StreakThreshold}");
            return;
        }

        if (D118eTechSectorGuardMode == 1 && IsD118eTriggered())
        {
            Skip($"D118e Long Streak + Tech-Sector Confirmation Guard: streak≥" +
                 $"{D118eStreakThreshold}, XLK same-day≥{D118eXlkMinChange:F2}%");
            return;
        }

        if (D118fRelativeQuietZoneGuardMode == 1 && IsD118fTriggered())
        {
            Skip($"D118f Long Streak + Relative Quiet Zone Guard: streak≥" +
                 $"{D118fStreakThreshold}, zone-range ratio≤{D118fZoneRatioMax:F2}");
            return;
        }

        if (D118gCalmPreStreakGuardMode == 1 && IsD118gTriggered())
        {
            Skip($"D118g Long Streak + Calm Pre-Streak Period Guard: streak≥" +
                 $"{D118gStreakThreshold}, ≤{D118gMaxDownDays} down days in the prior " +
                 $"{D118gPreStreakWindow}");
            return;
        }

        if (D118hFadingVolumeGuardMode == 1 && IsD118hTriggered())
        {
            Skip($"D118h Long Streak + Fading Volume Guard: streak≥{D118hStreakThreshold}, " +
                 $"yesterday's TickVolume ratio≤{D118hVolumeRatioMax:F2}");
            return;
        }

        if (D119LongStreakQuietZoneExtendedGuardMode == 1 && IsD119Triggered())
        {
            Skip($"D119 Long Streak + Quiet Zone Guard (Extended): streak≥{D119StreakThreshold}, " +
                 $"today's zone-range≤{D119ZoneRangeCeiling:F2}%");
            return;
        }

        if (D120TechEarningsLongStreakGuardMode == 1 && IsD120Triggered())
        {
            Skip($"D120 Tech Earnings Day + Long Streak Guard: streak≥{D120StreakThreshold}");
            return;
        }

        if (D121ChinaShockGuardMode == 1 && IsD121Triggered())
        {
            Skip($"D121 China Market Shock + VIX/Zone Confirmation Guard: China50≥" +
                 $"{D121FxiBoxRangeThreshold:F1}%, yesterday VIX≤{D121VixCeiling:F1}, " +
                 $"yesterday zone≤{D121ZoneRangeCeiling:F2}%");
            return;
        }

        if (D122MultiStressGuardMode == 1 && IsD122Triggered())
        {
            Skip($"D122 Multi-Day Decline + Broad Stress Guard (SOFR): streak≥" +
                 $"{D122StreakThreshold}, QQQ≥{D122QqqThreshold:F1}%, VIX≥{D122VixThreshold:F1}, " +
                 $"SOFR≥{D122SofrThreshold:F1}");
            return;
        }

        if (D123ChinaRallyYieldQqqGuardMode == 1 && IsD123Triggered())
        {
            Skip($"D123 China Shock + Rally + Yield + QQQ Guard: China50≥" +
                 $"{D123ChinaThreshold:F1}%, streak≥{D123StreakThreshold}, " +
                 $"10Y≥{D123TenYearThreshold:F2}%, QQQ≥{D123QqqThreshold:F1}%");
            return;
        }

        if (D124RangeYieldGuardMode == 1 && IsD124Triggered())
        {
            Skip($"D124 4-Day Range + Elevated Yield Guard: range≥{D124RangeThreshold:F1}%, " +
                 $"yesterday 10Y≥{D124TenYearThreshold:F2}%");
            return;
        }

        if (D125CpiQuietZoneGuardMode == 1 && IsD125Triggered())
        {
            Skip($"D125 CPI Day + Quiet Zone Guard: today's zone-range≤{D125ZoneRangeCeiling:F2}%");
            return;
        }

        if (D126CpiZoneStreakGuardMode == 1 && IsD126Triggered())
        {
            Skip($"D126 CPI Day + Quiet Zone + Streak Guard: zone≤{D126ZoneRangeCeiling:F2}%, " +
                 $"streak≥{D126StreakThreshold}");
            return;
        }

        if (D127QuietZoneGuardMode == 1 && IsD127Triggered())
        {
            Skip($"D127 Standalone Quiet Zone Guard: today's zone-range≤{D127ZoneRangeCeiling:F2}%");
            return;
        }

        if (D128MemorialDayGuardMode == 1 && IsD128Triggered())
        {
            Skip("D128 Memorial Day Guard");
            return;
        }

        if (D129Fresh2DayDeclineGuardMode == 1 && IsD129Triggered())
        {
            Skip($"D129 Fresh 2-Day Decline Guard: decline≥{D129DeclineThreshold:F1}%");
            return;
        }

        if (D130DayBeforeJuly4thGuardMode == 1 && IsD130Triggered())
        {
            Skip("D130 Day Before Independence Day Guard");
            return;
        }

        if (D131DayBeforeJuly4thConfirmedGuardMode == 1 && IsD131Triggered())
        {
            Skip($"D131 Day Before Independence Day + Confirmation Guard: yesterday QQQ≥" +
                 $"{D131QqqThreshold:F1}%");
            return;
        }

        if (D132TechEarningsQuietZoneYieldGuardMode == 1 && IsD132Triggered())
        {
            Skip($"D132 Tech Earnings + Quiet Zone + Moderate Yield Guard: zone≤" +
                 $"{D132ZoneRangeCeiling:F2}%, yesterday 10Y≤{D132TenYearCeiling:F2}%");
            return;
        }

        if (D133TechEarningsVixGuardMode == 1 && IsD133Triggered())
        {
            Skip($"D133 Tech Earnings + VIX Guard (Simpler Variant): yesterday VIX≤" +
                 $"{D133VixCeiling:F1}");
            return;
        }

        if (D134OilShockGuardMode == 1 && IsD134Triggered())
        {
            Skip($"D134 Oil Shock + Volatile Zone Guard: oil≥{D134OilBoxRangeThreshold:F1}%, " +
                 $"zone≥{D134ZoneRangeFloor:F2}%");
            return;
        }

        if (D135GoldShockGuardMode == 1 && IsD135Triggered())
        {
            Skip($"D135 Gold Shock + Volatile Zone + Calm-Baseline Guard: gold≥" +
                 $"{D135GoldBoxRangeThreshold:F1}%, zone≥{D135ZoneRangeFloor:F2}%, prior VIX≤" +
                 $"{D135PriorVixCeiling:F1}");
            return;
        }

        if (D136LastTradingDayLowRateGuardMode == 1 && IsD136Triggered())
        {
            Skip($"D136 Last Trading Day of Year + Low-Rate Regime Guard: yesterday 10Y≤" +
                 $"{D136TenYearCeiling:F2}%");
            return;
        }

        if (D137StrongYearResidualVolGuardMode == 1 && IsD137Triggered())
        {
            Skip($"D137 Last Trading Day of Year + Strong Year + Residual Vol Guard: Dow YTD>0, " +
                 $"yesterday VIX≥{D137VixFloor:F1}");
            return;
        }

        if (D105DayBeforeRateChangeMode == 1 && IsD105Triggered())
        {
            Skip("D105 Day-Before FOMC Rate-Change Guard"); return;
        }

        if (D92RelieFRallyGuardMode == 1 && IsD92Triggered())
        {
            Skip($"D92 Relief-Rally-In-Crisis Guard: VIX≥{D92VixSustainedFloor:F1} for " +
                 $"{D92VixSustainedDays}d + zone≥{D92ZoneRangeFloor:F2}% + trend≤{D92TrendCeilingPct:F1}% + gap-up");
            return;
        }

        if (D93MinActivityGuardMode == 1 && IsD93Triggered())
        {
            Skip($"D93 Minimum Activity Guard: zone-range ≤{D93ZoneRangeCeiling:F2}%"); return;
        }

        if (D94UtilitiesStressGuardMode == 1 && IsD94Triggered())
        {
            Skip($"D94 Utilities Stress Guard: XLU≥{D94XluBoxRangeThreshold:F1}% + " +
                 $"VIX≥{D94VixFloor:F1} + trend≤{D94TrendCeilingPct:F1}%");
            return;
        }

        if (D61Mode == 1 && IsD61Triggered())
        {
            Skip($"D61 triple confirmation: CPI≥{D61CPISurpriseThreshold:F2}pp + " +
                 $"PPI≥{D61PPIThreshold:F2}% + Fed-gap≥{D61FedNeutralGapThreshold:F2}pp before PCE");
            return;
        }

        if ((D54PHEICMode == 1 || D54OutbreakMode == 1) && IsWHOEventInWindow())
        {
            string src = _whoLastPHEICDate.Length > 0
                ? $"PHEIC {_whoLastPHEICDate}"
                : $"DON {_whoLastOutbreakDate}";
            Skip($"D54 WHO health emergency ({src}) skip={D54SkipDaysAfter}d");
            return;
        }

        }

        double range         = zh - zl;

        if (!UseWhitelist && MinZoneRangePts > 0 && range < MinZoneRangePts) { Print("IRB |{0}|D14 range {1:F1}<{2:F1} — skip",dk(),range,MinZoneRangePts); _placed=true; _state=State.Done; return; }

        if (!UseWhitelist && MaxZoneRangePts > 0 && range > MaxZoneRangePts) { Print("IRB |{0}|D15 range {1:F1}>{2:F1} — skip",dk(),range,MaxZoneRangePts); _placed=true; _state=State.Done; return; }
        int    dps           = PriceDPs;
        double normSLDist    = range + NormEntryOffset  + NormSLOffset;
        double recovSLDist   = range + RecovEntryOffset + RecovSLOffset;

        double pipVal = (RiskMode == 2 && Symbol.PipValue > 0) ? Symbol.PipValue : 1.0;
        int    rawNormLots   = (RiskMode == 3)
                             ? (int)Math.Max(1, MinNormalLots > 0 ? MinNormalLots : 1)
                             : (int)Math.Max(1, Math.Floor(NormRisk / (normSLDist * pipVal)));
               _normLots     = (MaxLots > 0) ? Math.Min(rawNormLots, MaxLots) : rawNormLots;

        if (RiskMode != 3 && MinNormalLots > 0)
            _normLots = Math.Max(_normLots, (int)Math.Ceiling(MinNormalLots));
        int    recovLots     = _normLots * RecovMultiplier;

        double buyEntry   = Math.Round(zh + NormEntryOffset,  dps);
        double sellEntry  = Math.Round(zl - NormEntryOffset,  dps);
        double buySL      = Math.Round(zl - NormSLOffset,     dps);
        double sellSL     = Math.Round(zh + NormSLOffset,     dps);
        double buyTP      = Math.Round(buyEntry  + Math.Round(NormTPK  * normSLDist,  dps), dps);
        double sellTP     = Math.Round(sellEntry - Math.Round(NormTPK  * normSLDist,  dps), dps);

        double recovSellSL = Math.Round(zh + RecovSLOffset + RecovSLSpreadBuffer, dps);
        double recovBuySL  = Math.Round(zl - RecovSLOffset - RecovSLSpreadBuffer, dps);

        double rSellEntry = Math.Round(zl - RecovEntryOffset, dps);
        double rBuyEntry  = Math.Round(zh + RecovEntryOffset, dps);
        double rSellSL    = recovSellSL;
        double rBuySL     = recovBuySL;
        double rSellTP    = Math.Round(rSellEntry - Math.Round(RecovTPK * recovSLDist, dps), dps);
        double rBuyTP     = Math.Round(rBuyEntry  + Math.Round(RecovTPK * recovSLDist, dps), dps);

        TradeType? onlyDir = null;
        if (_singleDirDates.TryGetValue(dk(), out var overrideType))
        {
            onlyDir = overrideType;
            Print("IRB | SINGLE-DIR OVERRIDE on {0}: only {1} orders placed", dk(), overrideType);
        }
        bool placeBuy  = (onlyDir == null || onlyDir == TradeType.Buy);
        bool placeSell = (onlyDir == null || onlyDir == TradeType.Sell);

        _recovLots  = recovLots;
        _rSellEntry = rSellEntry; _rSellSL = rSellSL; _rSellTP = rSellTP;
        _rBuyEntry  = rBuyEntry;  _rBuySL  = rBuySL;  _rBuyTP  = rBuyTP;

        _normBuyEntry  = buyEntry;   _normSellEntry = sellEntry;
        _normBuySL     = buySL;      _normSellSL    = sellSL;
        _normBuyTP     = buyTP;      _normSellTP    = sellTP;
        _dayPlaceBuy   = placeBuy;   _dayPlaceSell  = placeSell;

        bool buyBreached  = Symbol.Ask >= buyEntry;
        bool sellBreached = Symbol.Bid <= sellEntry;

        if (buyBreached && sellBreached)
        {
            Print("IRB | {0} | BOTH normal entries breached (Ask={1:F1} Bid={2:F1}) — skip day",
                  dk(), Symbol.Ask, Symbol.Bid);
            _placed = true;
            _state  = State.Done;
            return;
        }

        if (buyBreached && placeBuy && !UseBarCloseConfirm)
        {
            Print("IRB | {0} | BUY entry {1:F1} already breached (Ask={2:F1}) — BUY only, recovery deferred",
                  dk(), buyEntry, Symbol.Ask);
            SafePlaceOrder(TradeType.Buy, _normLots, buyEntry, LBL_BUY, buySL, buyTP);
        }
        else if (sellBreached && placeSell && !UseBarCloseConfirm)
        {
            Print("IRB | {0} | SELL entry {1:F1} already breached (Bid={2:F1}) — SELL only, recovery deferred",
                  dk(), sellEntry, Symbol.Bid);
            SafePlaceOrder(TradeType.Sell, _normLots, sellEntry, LBL_SELL, sellSL, sellTP);
        }
        else if (UseBarCloseConfirm)
        {

            _prevConfirmBarCount = _confirmBars.Count;

            if (buyBreached && placeBuy)
                Print("IRB | {0} | BUY entry {1:F1} breached at the placement time — UseBarCloseConfirm overrides, waiting for candle close",
                      dk(), buyEntry);
            else if (sellBreached && placeSell)
                Print("IRB | {0} | SELL entry {1:F1} breached at the placement time — UseBarCloseConfirm overrides, waiting for candle close",
                      dk(), sellEntry);
            else
                Print("IRB | {0} | BAR-CLOSE mode: waiting for {1} candle close past entry (BUY≥{2:F2}  SELL≤{3:F2})",
                      dk(), ConfirmTimeFrame, buyEntry, sellEntry);
        }
        else
        {

            if (RecoveryMode == 1)
            {

                if (placeBuy)
                {
                    SafePlaceOrder(TradeType.Buy,  _normLots, buyEntry,   LBL_BUY,   buySL,   buyTP);
                    PlaceRecovOrders(TradeType.Sell, recovLots, rSellEntry,
                                    LBL_RSELL, LBL_RSELL2, rSellSL, rSellTP);
                }
                if (placeSell)
                {
                    SafePlaceOrder(TradeType.Sell, _normLots, sellEntry,  LBL_SELL,  sellSL,  sellTP);
                    PlaceRecovOrders(TradeType.Buy, recovLots, rBuyEntry,
                                    LBL_RBUY, LBL_RBUY2, rBuySL, rBuyTP);
                }
            }
            else
            {

                if (placeBuy)
                    SafePlaceOrder(TradeType.Buy,  _normLots, buyEntry,  LBL_BUY,  buySL,  buyTP);
                if (placeSell)
                    SafePlaceOrder(TradeType.Sell, _normLots, sellEntry, LBL_SELL, sellSL, sellTP);
            }
        }

        _placed = true;
        _state  = State.WaitingFill;

        Print("IRB | {0} | ZH={1} ZL={2} Range={3:F1} | dps={4}",
              dk(), zh, zl, range, dps);
        Print("  Normal   | buy entry={0} sell entry={1} | buy SL={2} sell SL={3} | buy TP={4} sell TP={5} | lots={6} SLdist={7:F1}",
              buyEntry, sellEntry, buySL, sellSL, buyTP, sellTP, _normLots, normSLDist);
        Print("  Recovery | buy entry={0} sell entry={1} | buy SL={2} sell SL={3} | buy TP={4} sell TP={5} | lots={6} SLdist={7:F1}",
              rBuyEntry, rSellEntry, rBuySL, rSellSL, rBuyTP, rSellTP, recovLots, recovSLDist);
    }

    private void PlaceRecovOrders(TradeType type, int totalLots,
                                   double entry, string lblPrimary, string lblSecondary,
                                   double sl, double tp)
    {
        if (MaxRecovLots > 0 && totalLots > MaxRecovLots)
        {

            int primary  = MaxRecovLots;
            int residual = totalLots - MaxRecovLots;

            PlaceRecovOrdersAsync(type, primary, residual, entry, lblPrimary, lblSecondary, sl, tp);

            Print("IRB | {0} | SPLIT RECOVERY (async): {1} lots → primary={2} ({3}) + residual={4} ({5})",
                  dk(), totalLots, primary, lblPrimary, residual, lblSecondary);
        }
        else
        {

            SafePlaceOrder(type, totalLots, entry, lblPrimary, sl, tp);
        }
    }

    private readonly HashSet<int> _asyncRecovLegIds = new HashSet<int>();

    private void PlaceRecovOrdersAsync(TradeType type, int primaryLots, int residualLots,
                                        double entry, string lblPrimary, string lblSecondary,
                                        double sl, double tp)
    {
        bool stopIsValid = (type == TradeType.Buy) ? (entry > Symbol.Ask) : (entry < Symbol.Bid);
        if (!stopIsValid)
        {

            Print("IRB |Async recovery split: entry already breached, falling back to synchronous SafePlaceOrder for both legs");
            SafePlaceOrder(type, primaryLots, entry, lblPrimary, sl, tp);
            SafePlaceOrder(type, residualLots, entry, lblSecondary, sl, tp);
            return;
        }

        int adjPrimary = ApplyMarginAwareSizing(type, primaryLots, lblPrimary, entry, sl, tp);
        int adjResidual = ApplyMarginAwareSizing(type, residualLots, lblSecondary, entry, sl, tp);

        double slPips = Math.Abs(entry - sl) / Symbol.PipSize;
        double tpPips = UseBarCloseTakeProfit ? 0 : Math.Abs(tp - entry) / Symbol.PipSize;
        double? tpPipsArg = UseBarCloseTakeProfit ? (double?)null : tpPips;

        LogEvent("ORDER_INTENT", $"{type} {adjPrimary}L {lblPrimary} (async primary) entry={entry:F1} sl={sl:F1} tp={tp:F1}");
        LogEvent("ORDER_INTENT", $"{type} {adjResidual}L {lblSecondary} (async residual) entry={entry:F1} sl={sl:F1} tp={tp:F1}");

        PlaceStopOrderAsync(type, SymbolName, adjPrimary, entry, lblPrimary,
                            slPips, tpPipsArg, OnAsyncRecovPrimaryResult);
        PlaceStopOrderAsync(type, SymbolName, adjResidual, entry, lblSecondary,
                            slPips, tpPipsArg, OnAsyncRecovResidualResult);
    }

    private int ApplyMarginAwareSizing(TradeType type, int lots, string label,
                                       double entry, double sl, double tp)
    {
        if (MarginAwareSizingMode != 1 || lots <= 0) return lots;
        try
        {
            double requestedVolumeUnits = lots * Symbol.LotSize;
            double estimatedMargin = Symbol.GetEstimatedMargin(type, requestedVolumeUnits);
            double availableMargin = Account.FreeMargin * (1.0 - MarginSafetyBufferPct / 100.0);
            if (estimatedMargin > availableMargin && estimatedMargin > 0)
            {
                double scaleFactor = availableMargin / estimatedMargin;
                int adjustedLots = Math.Max(1, (int)(lots * scaleFactor));
                string marginMsg = $"MARGIN-AWARE SIZING: {label} requested {lots}L needs " +
                    $"~{estimatedMargin:F2} margin but only {availableMargin:F2} is available " +
                    $"(after {MarginSafetyBufferPct:F0}% buffer). Reducing to {adjustedLots}L " +
                    "BEFORE submission — no rejection, no delay.";
                LogEvent("MARGIN_AWARE_SIZING_REDUCED", marginMsg);
                Print("IRB |" + marginMsg);
                SendAlert($"[{SymbolName}] Margin-Aware Sizing Reduced Order",
                    marginMsg + $"\nEntry={entry:F1}  SL={sl:F1}  TP={tp:F1}");
                return adjustedLots;
            }
        }
        catch (Exception ex)
        {
            string failMsg = $"MARGIN-AWARE SIZING check itself failed for {label} " +
                $"({lots}L): {ex.Message}. Falling back to the original, unmodified lot " +
                "size — placing the order as if this mode were off.";
            LogEvent("MARGIN_AWARE_SIZING_CHECK_FAILED", failMsg);
            Print("IRB |" + failMsg);
            SendAlert($"[{SymbolName}] Margin-Aware Sizing Check Failed",
                failMsg + $"\nEntry={entry:F1}  SL={sl:F1}  TP={tp:F1}");
        }
        return lots;
    }

    private void OnAsyncRecovPrimaryResult(TradeResult result)
    {
        if (result.IsSuccessful && result.PendingOrder != null)
        {
            _asyncRecovLegIds.Add(result.PendingOrder.Id);
            int actualLots = (int)(result.PendingOrder.VolumeInUnits / Symbol.LotSize);
            LogEvent("ASYNC_RECOV_PRIMARY_ACCEPTED",
                $"{result.PendingOrder.Label} accepted {actualLots}L");
        }
        else
        {
            string err = result.Error.ToString();
            LogEvent("ASYNC_RECOV_PRIMARY_REJECTED", $"Primary recovery leg rejected: {err}");
            Print("IRB |Async recovery PRIMARY leg rejected: {0}", err);

        }
    }

    private void OnAsyncRecovResidualResult(TradeResult result)
    {
        if (result.IsSuccessful && result.PendingOrder != null)
        {
            _asyncRecovLegIds.Add(result.PendingOrder.Id);
            int actualLots = (int)(result.PendingOrder.VolumeInUnits / Symbol.LotSize);
            LogEvent("ASYNC_RECOV_RESIDUAL_ACCEPTED",
                $"{result.PendingOrder.Label} accepted {actualLots}L");
        }
        else
        {
            string err = result.Error.ToString();
            LogEvent("ASYNC_RECOV_RESIDUAL_REJECTED", $"Residual recovery leg rejected: {err}");
            Print("IRB |Async recovery RESIDUAL leg rejected: {0}", err);
        }
    }

    private void AdjustRecovTPForSlippage()
    {
        if (SlippageRecoveryMode != 1) return;
        int dps = PriceDPs;
        foreach (var pos in Positions)
        {
            if (pos.SymbolName != SymbolName) continue;

            bool isBuy = (pos.Label == LBL_RBUY || pos.Label == LBL_RBUY2);
            if (!isBuy && pos.Label != LBL_RSELL && pos.Label != LBL_RSELL2) continue;

            double actualEntry   = pos.EntryPrice;
            double expectedEntry = isBuy ? _rBuyEntry  : _rSellEntry;
            double slPrice       = isBuy ? _rBuySL     : _rSellSL;

            bool slipped = isBuy
                ? actualEntry > expectedEntry
                : actualEntry < expectedEntry;
            if (!slipped) continue;

            double newSLDist = Math.Abs(actualEntry - slPrice);
            double newTP = isBuy
                ? Math.Round(actualEntry + Math.Round(RecovTPK * newSLDist, dps), dps)
                : Math.Round(actualEntry - Math.Round(RecovTPK * newSLDist, dps), dps);

            pos.ModifyTakeProfitPrice(newTP);
            Print("IRB | SlippageAdj Mode1: {0} entry {1:F1}→{2:F1}, newTP={3:F1}",
                  pos.Label, expectedEntry, actualEntry, newTP);
        }
    }

    private void CheckBarCloseTP()
    {
        if (_zoneBars.Count < 2) return;
        double barClose = _zoneBars[_zoneBars.Count - 2].Close;

        var toClose = new System.Collections.Generic.List<Position>();
        foreach (var pos in Positions)
        {
            if (pos.SymbolName != SymbolName) continue;

            if      (pos.Label == LBL_BUY   && barClose >= _normBuyTP)   toClose.Add(pos);
            else if (pos.Label == LBL_SELL   && barClose <= _normSellTP)  toClose.Add(pos);

            else if (pos.Label == LBL_RBUY   && barClose >= _rBuyTP)      toClose.Add(pos);
            else if (pos.Label == LBL_RSELL  && barClose <= _rSellTP)     toClose.Add(pos);

            else if (pos.Label == LBL_RBUY2  && barClose >= _rBuyTP)      toClose.Add(pos);
            else if (pos.Label == LBL_RSELL2 && barClose <= _rSellTP)     toClose.Add(pos);
        }
        foreach (var pos in toClose)
        {
            Print("IRB | BarCloseTP: closing {0} — bar close {1:F1} reached TP",
                  pos.Label, barClose);
            ClosePosition(pos);
        }
    }

    private PendingOrder SafePlaceOrder(TradeType type, int lots, double entry,
                                        string label, double slPrice, double tpPrice)
    {

        LogEvent("ORDER_INTENT",
            $"{type} {lots}L {label} entry={entry:F1} sl={slPrice:F1} tp={tpPrice:F1}");

        lots = ApplyMarginAwareSizing(type, lots, label, entry, slPrice, tpPrice);

        bool stopIsValid = (type == TradeType.Buy)
            ? (entry > Symbol.Ask)
            : (entry < Symbol.Bid);

        bool skipTP  = UseBarCloseTakeProfit;
        double slPips = Math.Abs(entry - slPrice) / Symbol.PipSize;
        double tpPips = skipTP ? 0 : Math.Abs(tpPrice - entry) / Symbol.PipSize;

        if (stopIsValid)
        {

            var stopResult = PlaceStopOrder(type, SymbolName, lots, entry, label,
                                            stopLossPips: slPips,
                                            takeProfitPips: skipTP ? (double?)null : tpPips);
            if (stopResult.IsSuccessful)
            {

                int actualLots = (int)(stopResult.PendingOrder.VolumeInUnits / Symbol.LotSize);
                LogEvent("ORDER_ACCEPTED",
                    $"{type} stop {label} entry={entry:F1} requested={lots}L actual={actualLots}L");

                if (actualLots < lots)
                    HandleBrokerReducedOrder(label, lots, actualLots, entry, slPrice, tpPrice, type, stopResult.PendingOrder);

                return stopResult.PendingOrder;
            }

            string err = stopResult.Error.ToString();
            LogEvent("ORDER_REJECTED", $"Stop {label}: {err}");

            if (stopResult.Error == ErrorCode.NoMoney)
            {
                HandleInsufficientFunds(label, lots, entry, slPrice, tpPrice, type, isStop: true);
                return null;
            }

            Print("IRB | Stop rejected for {0} ({1}) — falling back to market order", label, err);
        }
        else
        {
            Print("IRB | Price past stop entry {0:F1} for {1} (Ask={2:F1} Bid={3:F1}) — market order",
                  entry, label, Symbol.Ask, Symbol.Bid);
            LogEvent("ORDER_FALLBACK_MARKET",
                $"{label} entry={entry:F1} already breached, using market order");
        }

        var mktResult = ExecuteMarketOrder(type, SymbolName, lots, label,
                                           stopLossPips: null, takeProfitPips: null);
        if (mktResult.IsSuccessful && mktResult.Position != null)
        {

            int actualLots = (int)(mktResult.Position.VolumeInUnits / Symbol.LotSize);
            LogEvent("ORDER_FILLED",
                $"Market {label} fill={mktResult.Position.EntryPrice:F1} requested={lots}L actual={actualLots}L");

            mktResult.Position.ModifyStopLossPrice(slPrice);
            if (!skipTP) mktResult.Position.ModifyTakeProfitPrice(tpPrice);

            if (actualLots < lots)
                HandlePartialMarketFill(mktResult.Position, label, lots, actualLots,
                                        slPrice, tpPrice, skipTP);
        }
        else
        {
            string err = mktResult.Error.ToString();
            LogEvent("ORDER_FAILED", $"Market {label}: {err}");
            Print("IRB | Market order FAILED for {0}: {1}", label, err);

            if (mktResult.Error == ErrorCode.NoMoney)
                HandleInsufficientFunds(label, lots, entry, slPrice, tpPrice, type, isStop: false);
            else
                SendAlert($"[{SymbolName}] Order Failed",
                    $"Market order for {label} failed: {err}\n" +
                    $"Requested {lots}L at ~{entry:F1}  SL={slPrice:F1}  TP={tpPrice:F1}");
        }

        return null;
    }

    private void HandleBrokerReducedOrder(string label, int requested, int actual,
        double entry, double sl, double tp, TradeType type, PendingOrder existing)
    {
        int shortfall = requested - actual;
        _partialFillToday++;
        string msg = $"Broker reduced {label}: requested {requested}L → accepted {actual}L " +
                     $"(shortfall {shortfall}L). PartialFills today: {_partialFillToday}";
        LogEvent("PARTIAL_FILL_PENDING", msg);
        Print("IRB | " + msg);

        if (_partialFillToday >= PartialFillAlertAfter)
            SendAlert($"[{SymbolName}] Partial Fill #{_partialFillToday}",
                $"{msg}\nEntry={entry:F1}  SL={sl:F1}  TP={tp:F1}");
    }

    private void HandlePartialMarketFill(Position filled, string label,
        int requested, int actual, double sl, double tp, bool skipTP)
    {
        int remainder = requested - actual;
        _partialFillToday++;
        string msg = $"Partial market fill {label}: got {actual}L of {requested}L — " +
                     $"re-submitting {remainder}L remainder. PartialFills today: {_partialFillToday}";
        LogEvent("PARTIAL_FILL_MARKET", msg);
        Print("IRB | " + msg);

        var retry = ExecuteMarketOrder(filled.TradeType, SymbolName, remainder,
                                       label, stopLossPips: null, takeProfitPips: null);
        if (retry.IsSuccessful && retry.Position != null)
        {
            retry.Position.ModifyStopLossPrice(sl);
            if (!skipTP) retry.Position.ModifyTakeProfitPrice(tp);
            LogEvent("PARTIAL_FILL_RETRY_OK",
                $"Remainder {remainder}L filled at {retry.Position.EntryPrice:F1}");
        }
        else
        {
            LogEvent("PARTIAL_FILL_RETRY_FAILED",
                $"Remainder {remainder}L retry failed: {retry.Error}");
        }

        if (_partialFillToday >= PartialFillAlertAfter)
            SendAlert($"[{SymbolName}] Partial Market Fill #{_partialFillToday}", msg);
    }

    private void HandleInsufficientFunds(string label, int requested,
        double entry, double sl, double tp, TradeType type, bool isStop)
    {
        string msg = $"INSUFFICIENT FUNDS for {label} ({requested}L). " +
                     $"Will try with available margin.";
        LogEvent("INSUFFICIENT_FUNDS", msg);
        Print("IRB | " + msg);
        SendAlert($"[{SymbolName}] Insufficient Funds", msg +
            $"\nEntry={entry:F1}  SL={sl:F1}  TP={tp:F1}  Requested={requested}L");

        int fallbackLots = Math.Max(1, requested / 2);
        LogEvent("INSUFFICIENT_FUNDS_RETRY", $"Retrying {label} with {fallbackLots}L");
        var retry = isStop
            ? PlaceStopOrder(type, SymbolName, fallbackLots, entry, label,
                             Math.Abs(entry-sl)/Symbol.PipSize, null)
            : ExecuteMarketOrder(type, SymbolName, fallbackLots, label, stopLossPips: null, takeProfitPips: null);
        if (retry.IsSuccessful)
            LogEvent("INSUFFICIENT_FUNDS_RETRY_OK", $"{label} placed {fallbackLots}L OK");
        else
            LogEvent("INSUFFICIENT_FUNDS_RETRY_FAILED",
                $"{label} retry {fallbackLots}L also failed: {retry.Error}");
    }

    private void OnPendingOrderCancelled(PendingOrderCancelledEventArgs args)
    {
        if (args.Reason != PendingOrderCancellationReason.Rejected) return;

        var order = args.PendingOrder;
        string label = order.Label;
        bool isOurs = label == LBL_BUY || label == LBL_SELL ||
                      label == LBL_RBUY || label == LBL_RSELL ||
                      label == LBL_RBUY2 || label == LBL_RSELL2;
        if (!isOurs) return;

        try
        {
            int requestedLots = (int)order.Quantity;
            double entry = order.TargetPrice;
            double sl = order.StopLoss ?? entry;
            double tp = order.TakeProfit ?? entry;
            TradeType type = order.TradeType;

            if (_alreadyRetriedOrderIds.Contains(order.Id))
            {
                string msg2 = $"DELAYED REJECTION on a RETRY order for {label} ({requestedLots}L) — " +
                              "not retrying again. This trade's own recovery coverage may now be " +
                              "incomplete for today.";
                LogEvent("DELAYED_REJECTION_RETRY_ALSO_FAILED", msg2);
                Print("IRB |" + msg2);
                SendAlert($"[{SymbolName}] Recovery Order Failed Twice",
                    msg2 + $"\nEntry={entry:F1}  SL={sl:F1}  TP={tp:F1}  Requested={requestedLots}L");
                return;
            }

            string msg = $"DELAYED REJECTION: {label} ({requestedLots}L) was accepted when placed but " +
                         "rejected later when price reached its trigger — this bot's existing " +
                         "HandleInsufficientFunds path only ever catches an IMMEDIATE rejection, " +
                         "not this delayed one. Retrying with reduced lots now.";
            LogEvent("DELAYED_REJECTION", msg);
            Print("IRB |" + msg);
            SendAlert($"[{SymbolName}] Delayed Recovery Order Rejection",
                msg + $"\nEntry={entry:F1}  SL={sl:F1}  TP={tp:F1}  Requested={requestedLots}L");

            var retryFull = PlaceStopOrder(type, SymbolName, requestedLots, entry, label,
                                           Math.Abs(entry - sl) / Symbol.PipSize, null);
            if (retryFull.IsSuccessful && retryFull.PendingOrder != null)
            {
                _alreadyRetriedOrderIds.Add(retryFull.PendingOrder.Id);
                LogEvent("DELAYED_REJECTION_RETRY_FULL_OK", $"{label} re-placed at FULL {requestedLots}L OK");
                return;
            }

            LogEvent("DELAYED_REJECTION_RETRY_FULL_FAILED",
                $"{label} full-size retry {requestedLots}L failed immediately: {retryFull.Error} — " +
                "trying half size next.");
            int fallbackLots = Math.Max(1, requestedLots / 2);
            var retry = PlaceStopOrder(type, SymbolName, fallbackLots, entry, label,
                                       Math.Abs(entry - sl) / Symbol.PipSize, null);
            if (retry.IsSuccessful && retry.PendingOrder != null)
            {
                _alreadyRetriedOrderIds.Add(retry.PendingOrder.Id);
                LogEvent("DELAYED_REJECTION_RETRY_HALF_OK", $"{label} re-placed at HALF {fallbackLots}L OK");
            }
            else
            {
                LogEvent("DELAYED_REJECTION_RETRY_FAILED",
                    $"{label} delayed-rejection retry {fallbackLots}L also failed immediately: " +
                    $"{retry.Error}");
                SendAlert($"[{SymbolName}] Recovery Order Retry Failed",
                    $"{label}'s own retry at FULL {requestedLots}L and HALF {fallbackLots}L both failed: " +
                    $"{retry.Error}\nThis trade's own recovery coverage may now be incomplete for today.");
            }
        }
        catch (Exception ex)
        {

            string critMsg = $"OnPendingOrderCancelled ITSELF failed for {label}: {ex.Message}. " +
                "This trade's own recovery coverage may now be incomplete for today — no retry " +
                "was attempted because the handler failed before it could complete.";
            LogEvent("PENDING_ORDER_CANCELLED_HANDLER_FAILED", critMsg);
            Print("IRB |" + critMsg);
            SendAlert($"[{SymbolName}] Delayed Rejection Handler Failed", critMsg);
        }
    }

    private void CheckBarCloseEntry()
    {
        if (_state != State.WaitingFill || !_placed || _had22) return;

        if (HasOpen(LBL_BUY) || HasOpen(LBL_SELL)) return;

        int eetMin = Server.Time.Hour * 60 + Server.Time.Minute;
        if (eetMin >= _closeTotalMin) return;

        if (_confirmBars.Count < 2) return;
        var bar   = _confirmBars[_confirmBars.Count - 2];
        double cl = bar.Close;

        Print("IRB | {0} | BarClose check: {1} bar closed at {2:F2}  (BUY entry≥{3:F2}  SELL entry≤{4:F2})",
              dk(), ConfirmTimeFrame, cl, _normBuyEntry, _normSellEntry);

        if (_dayPlaceBuy && cl >= _normBuyEntry)
        {
            Print("IRB | {0} | CANDLE CONFIRM BUY — close {1:F2} ≥ entry {2:F2}",
                  dk(), cl, _normBuyEntry);
            var res = ExecuteMarketOrder(TradeType.Buy, SymbolName, _normLots,
                                         LBL_BUY, stopLossPips: null, takeProfitPips: null);
            if (res.IsSuccessful && res.Position != null)
            {
                res.Position.ModifyStopLossPrice(_normBuySL);
                if (!UseBarCloseTakeProfit)
                    res.Position.ModifyTakeProfitPrice(_normBuyTP);
                PlaceRecovOrders(TradeType.Sell, _recovLots, _rSellEntry,
                                LBL_RSELL, LBL_RSELL2, _rSellSL, _rSellTP);
                _normDir        = "BUY";
                _normPositionId = res.Position.Id;
                _state          = State.NormOpen;
            }
            return;
        }

        if (_dayPlaceSell && cl <= _normSellEntry)
        {
            Print("IRB | {0} | CANDLE CONFIRM SELL — close {1:F2} ≤ entry {2:F2}",
                  dk(), cl, _normSellEntry);
            var res = ExecuteMarketOrder(TradeType.Sell, SymbolName, _normLots,
                                         LBL_SELL, stopLossPips: null, takeProfitPips: null);
            if (res.IsSuccessful && res.Position != null)
            {
                res.Position.ModifyStopLossPrice(_normSellSL);
                if (!UseBarCloseTakeProfit)
                    res.Position.ModifyTakeProfitPrice(_normSellTP);
                PlaceRecovOrders(TradeType.Buy, _recovLots, _rBuyEntry,
                                LBL_RBUY, LBL_RBUY2, _rBuySL, _rBuyTP);
                _normDir        = "SELL";
                _normPositionId = res.Position.Id;
                _state          = State.NormOpen;
            }
        }
    }

    private string dk()
        => Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private DateTime BarToEET(DateTime barTime)
    {
        bool isSummer  = EETHoursOffset() == 3;
        int  barOffset = isSummer ? BarUTCOffsetSummer : BarUTCOffsetWinter;
        if (barOffset == 99) return barTime;
        return barTime.AddHours(EETHoursOffset() - barOffset);
    }

    private bool _zoneFirstBarLogged = false;
    private void LogZoneFirstBar(DateTime barTimeEET)
    {
        if (_zoneFirstBarLogged) return;
        bool   isSummer  = EETHoursOffset() == 3;
        int    barOffset = isSummer ? BarUTCOffsetSummer : BarUTCOffsetWinter;
        string season    = isSummer ? "summer" : "winter";
        Print("IRB |ZoneWindow first bar EET={0:HH:mm}  (BarUTCOffset{1}={2})",
              barTimeEET, season == "winter" ? "Winter" : "Summer", barOffset);
        _zoneFirstBarLogged = true;
    }

    private double GetPrevDayRange()
    {
        if (_selfDailyBars == null || _selfDailyBars.Count < 2) return -1;
        return _selfDailyBars[_selfDailyBars.Count - 2].High
             - _selfDailyBars[_selfDailyBars.Count - 2].Low;
    }

    private double GetOpenGap()
    {
        if (_selfDailyBars == null || _selfDailyBars.Count < 2) return 0;
        double prevClose = _selfDailyBars[_selfDailyBars.Count - 2].Close;

        var todayEET = BarToEET(_zoneBars[_zoneBars.Count - 1].OpenTime).Date;
        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date < todayEET) break;
            int m = t.Hour * 60 + t.Minute;
            if (m == _zoneStartTotalMin)
                return _zoneBars[i].Open - prevClose;
        }
        return 0;
    }

    private bool IsFirstFebruaryDay()
    {
        if (Server.Time.Month != 2) return false;

        string today = dk();
        string prev  = TradingDayOffset(today, -1);
        if (string.IsNullOrEmpty(prev)) return true;
        return prev.Substring(5, 2) != "02";
    }

    private double GetPriceOutsideZone(double zh, double zl)
    {
        double mid = (Symbol.Bid + Symbol.Ask) / 2.0;
        if (mid < zl) return mid - zl;
        if (mid > zh) return mid - zh;
        return 0;
    }

    private double GetEarlyWindowRange(int windowMinutes)
    {
        if (_zoneBars == null || _zoneBars.Count == 0) return -1;
        var   todayEET = BarToEET(_zoneBars[_zoneBars.Count - 1].OpenTime).Date;
        int   earlyEnd = _zoneStartTotalMin + windowMinutes;
        double earlyH  = double.MinValue, earlyL = double.MaxValue;

        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date < todayEET) break;
            int m = t.Hour * 60 + t.Minute;
            if (m >= _zoneStartTotalMin && m < earlyEnd)
            {
                if (_zoneBars[i].High > earlyH) earlyH = _zoneBars[i].High;
                if (_zoneBars[i].Low  < earlyL) earlyL = _zoneBars[i].Low;
            }
        }
        return (earlyH == double.MinValue) ? -1 : earlyH - earlyL;
    }

    private double? MeasureD64WindowMove(string targetDateStr, out string measuredDate, out double directionSign)
    {
        measuredDate = null;
        directionSign = 0;
        if (_zoneBars == null || _zoneBars.Count == 0) return null;
        if (!DateTime.TryParseExact(targetDateStr, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime targetDate)) return null;

        const int windowStartMin = 9 * 60;
        const int windowEndMin   = 15 * 60 + 30;

        double openPrice = -1, closePrice = -1;
        double boxHigh = double.MinValue, boxLow = double.MaxValue;
        bool haveOpen = false;

        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date > targetDate) continue;

            if (t.Date < targetDate) break;

            int m = t.Hour * 60 + t.Minute;
            if (m < windowStartMin || m > windowEndMin) continue;

            if (_zoneBars[i].High > boxHigh) boxHigh = _zoneBars[i].High;
            if (_zoneBars[i].Low  < boxLow)  boxLow  = _zoneBars[i].Low;

            if (closePrice < 0) closePrice = _zoneBars[i].Close;
            openPrice = _zoneBars[i].Open;
            haveOpen = true;
        }

        if (!haveOpen || openPrice <= 0 || boxHigh == double.MinValue) return null;
        measuredDate = targetDateStr;
        directionSign = closePrice - openPrice;
        return (boxHigh - boxLow) / openPrice * 100.0;
    }

    private void CheckD64DailyMove(string today)
    {
        if (D64LargeMoveSkipMode != 1) return;

        string lastTradingDay = TradingDayOffsetHolidayAware(today, -1);
        if (lastTradingDay == null) return;
        if (lastTradingDay == _d64LastMeasuredDate) return;

        double? boxRangePct = MeasureD64WindowMove(lastTradingDay, out string measuredDate, out double directionSign);
        if (boxRangePct == null || measuredDate == null) return;
        _d64LastMeasuredDate = measuredDate;

        bool directionOk = D64Direction == 0
            || (D64Direction == 1 && directionSign > 0)
            || (D64Direction == 2 && directionSign < 0);

        if (boxRangePct.Value >= D64ThresholdPct && directionOk)
        {
            _d64TriggerDates.Add(measuredDate);
            Print("IRB |D64 large box-range move {0:F2}% on {1} (09:00-15:30 EET, " +
                  "{2}) ≥ {3:F2}% threshold — skipping next {4} trading day(s) starting tomorrow",
                  boxRangePct.Value, measuredDate, directionSign >= 0 ? "net rise" : "net fall",
                  D64ThresholdPct, D64SkipDaysAfter);
        }
    }

    private bool IsD64SkipDay(string today)
    {
        if (D64LargeMoveSkipMode != 1 || _d64TriggerDates.Count == 0) return false;
        foreach (var triggerDate in _d64TriggerDates)
        {
            string check = triggerDate;
            for (int i = 0; i < D64SkipDaysAfter; i++)
            {
                check = TradingDayOffset(check, +1);
                if (check == null) break;
                if (check == today) return true;
            }
        }
        return false;
    }

    private static readonly System.Collections.Generic.HashSet<string> _d41ListDays =
        new System.Collections.Generic.HashSet<string>
        { };

    private bool IsYieldAtNDayExtreme(int lookbackDays)
    {
        if (_yieldBars == null || _yieldBars.Count < lookbackDays + 2)
        {
            AlertRuleDataMissing("D41 Yield Extreme (daily)",
                _yieldBars == null
                    ? $"D41 is active but the daily bond bars for {D41BondSymbol} never loaded " +
                      "(see the earlier TryLoadDailyBars fault warning for the specific cause)."
                    : $"D41 is active but only {_yieldBars.Count} daily bar(s) are loaded for " +
                      $"{D41BondSymbol}, fewer than the {lookbackDays + 2} needed for the " +
                      $"configured {lookbackDays}-day lookback.");
            return false;
        }
        int    total     = _yieldBars.Count;
        double prevClose = _yieldBars[total - 2].Close;

        int    startIdx  = Math.Max(0, total - 2 - lookbackDays);
        double hi = double.MinValue, lo = double.MaxValue;
        for (int i = startIdx; i < total - 2; i++)
        {
            if (_yieldBars[i].High > hi) hi = _yieldBars[i].High;
            if (_yieldBars[i].Low  < lo) lo = _yieldBars[i].Low;
        }
        return prevClose >= hi || prevClose <= lo;
    }

    private bool IsYieldAtNDayExtremeH1(int h1Lookback)
    {

        if (_bondUSH1Bars == null) return false;
        if (_bondUSH1Bars.Count < h1Lookback + 2)
        {
            AlertRuleDataMissing("D41 Yield Extreme (H1 intraday)",
                $"D41IntraCheck is On but only {_bondUSH1Bars.Count} H1 bar(s) are loaded for " +
                $"{D41BondSymbol}, fewer than the {h1Lookback + 2} needed for the configured " +
                $"{h1Lookback}-hour lookback.");
            return false;
        }
        int    total    = _bondUSH1Bars.Count;
        double lastClose = _bondUSH1Bars[total - 2].Close;

        int    startIdx = Math.Max(0, total - 2 - h1Lookback);
        double hi = double.MinValue, lo = double.MaxValue;
        for (int i = startIdx; i < total - 2; i++)
        {
            if (_bondUSH1Bars[i].High > hi) hi = _bondUSH1Bars[i].High;
            if (_bondUSH1Bars[i].Low  < lo) lo = _bondUSH1Bars[i].Low;
        }
        return lastClose >= hi || lastClose <= lo;
    }

    private bool IsYield2YLargeMoveInWindow()
    {
        if (_yield2YBars == null || _yield2YBars.Count < D44SkipDaysAfter + 2)
        {
            AlertRuleDataMissing("D44 2Y Yield Large Move",
                _yield2YBars == null
                    ? $"D44 is active but the daily bars for {D44Yield2YSymbol} never loaded " +
                      "(see the earlier TryLoadDailyBars fault warning for the specific cause)."
                    : $"D44 is active but only {_yield2YBars.Count} daily bar(s) are loaded for " +
                      $"{D44Yield2YSymbol}, fewer than the {D44SkipDaysAfter + 2} needed for the " +
                      $"configured {D44SkipDaysAfter}-day skip window.");
            return false;
        }
        int n = _yield2YBars.Count;
        for (int i = 1; i <= D44SkipDaysAfter + 1 && n - 1 - i >= 0; i++)
        {
            var bar = _yield2YBars[n - 1 - i];
            double move;
            if (D44MoveMeasurement == 0)

                move = bar.High > 0 ? (bar.High - bar.Low) / bar.High * 100.0 : 0;
            else

                move = bar.Open > 0 ? Math.Abs(bar.Close - bar.Open) / bar.Open * 100.0 : 0;

            if (move >= D44YieldMoveThresholdPct)
            {
                Print("IRB |D44 2Y yield move {0:F3}% ≥ {1:F3}% ({2} bar(s) ago) — skip",
                      move, D44YieldMoveThresholdPct, i);
                return true;
            }
        }
        return false;
    }

    private bool IsD45EventDay(string dayStr, out int startMinEET, out int endMinEET)
    {
        bool isPowell    = _allPowellDates.Contains(dayStr);
        bool isTestimony = _allTestimonyDates.Contains(dayStr);
        if (!isPowell && !isTestimony) { startMinEET = endMinEET = 0; return false; }

        if (isPowell)
        {

            if (_allFOMCDates.Contains(dayStr))
            {
                startMinEET = 21 * 60 + 30;
                endMinEET   = 23 * 60 + 59;
            }
            else
            {

                startMinEET = 17 * 60;
                endMinEET   = 23 * 60 + 59;
            }
        }
        else
        {

            startMinEET = 17 * 60;
            endMinEET   = 20 * 60;
        }
        return true;
    }

    private double GetVixEventMove(System.DateTime targetDate, int startMinEET, int endMinEET)
    {
        if (_vixBars == null || _vixBars.Count < 2) return -1;
        double eventOpen = double.NaN, eventClose = double.NaN;
        double eventHigh = double.MinValue, eventLow = double.MaxValue;

        for (int i = _vixBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_vixBars[i].OpenTime);
            if (t.Date < targetDate) break;
            if (t.Date > targetDate) continue;
            int barMin = t.Hour * 60 + t.Minute;
            if (barMin < startMinEET || barMin > endMinEET) continue;

            if (double.IsNaN(eventClose)) eventClose = _vixBars[i].Close;
            eventOpen = _vixBars[i].Open;
            if (_vixBars[i].High > eventHigh) eventHigh = _vixBars[i].High;
            if (_vixBars[i].Low  < eventLow)  eventLow  = _vixBars[i].Low;
        }

        if (double.IsNaN(eventOpen) || double.IsNaN(eventClose)) return -1;

        double move;
        if (D45VixMeasureMethod == 0)
            move = Math.Abs(eventClose - eventOpen);
        else
            move = (eventHigh == double.MinValue) ? 0 : eventHigh - eventLow;

        if (D45VixThresholdUnit == 1 && eventOpen > 0)
            move = move / eventOpen * 100.0;

        return move;
    }

    private bool IsD45VixReactionTriggered()
    {
        string today = dk();
        for (int daysBack = 1; daysBack <= D45SkipDaysAfter + 1; daysBack++)
        {
            string past = TradingDayOffset(today, -daysBack);
            if (string.IsNullOrEmpty(past)) continue;
            if (!IsD45EventDay(past, out int startMin, out int endMin)) continue;

            var pastDate = System.DateTime.ParseExact(past, "yyyy-MM-dd",
                           System.Globalization.CultureInfo.InvariantCulture).Date;
            double move = GetVixEventMove(pastDate, startMin, endMin);
            if (move < 0)
            {
                AlertRuleDataMissing("D45 VIX Event Reaction",
                    $"{past} was a confirmed speech/testimony event day, but VIX bar data for " +
                    $"that date's event window ({startMin}-{endMin} min EET) could not be " +
                    $"resolved — check VixSymbolName ({VixSymbolName}) loaded enough M1 history " +
                    "to cover that day. D45 cannot confirm or rule out a reaction for this day.");
                continue;
            }
            if (move >= D45VixThresholdValue)
            {
                Print("IRB |D45 VIX reaction {0:F2}{1} on {2} — skip today",
                      move, D45VixThresholdUnit == 1 ? "%" : "pts", past);
                return true;
            }
        }
        return false;
    }

    private static readonly string[] _pheicKeywords =
    {
        "public health emergency of international concern", "pheic",
        "pandemic", "global health emergency"
    };
    private static readonly string[] _donRequiredKeyword  = { "novel" };
    private static readonly string[] _donSecondaryKeywords =
    {
        "human-to-human", "unknown etiology", "unknown cause",
        "international spread", "imported cases", "emergency committee",
        "rapidly spreading", "sustained transmission", "new pathogen"
    };

    private void InitWHO()
    {
        LoadWHOFromDisk();
        FetchWHOFeeds();
    }

    private void LoadWHOFromDisk()
    {
        try
        {
            if (!System.IO.File.Exists(_whoDiskPath)) return;
            foreach (var line in System.IO.File.ReadAllLines(_whoDiskPath))
            {
                var p = line.Split('|');
                if (p.Length != 2) continue;
                if (p[0] == "PHEIC") _whoLastPHEICDate    = p[1].Trim();
                if (p[0] == "DON")   _whoLastOutbreakDate  = p[1].Trim();
            }
            Print("IRB |D54 disk loaded: PHEIC={0} DON={1}",
                  _whoLastPHEICDate.Length > 0 ? _whoLastPHEICDate : "none",
                  _whoLastOutbreakDate.Length > 0 ? _whoLastOutbreakDate : "none");
        }
        catch (Exception ex) { Print("IRB |D54 disk load error: {0}", ex.Message); }
    }

    private void SaveWHOToDisk()
    {
        try
        {
            string dir = System.IO.Path.GetDirectoryName(_whoDiskPath);
            if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
            var lines = new System.Collections.Generic.List<string>();
            if (_whoLastPHEICDate.Length > 0)    lines.Add($"PHEIC|{_whoLastPHEICDate}");
            if (_whoLastOutbreakDate.Length > 0)  lines.Add($"DON|{_whoLastOutbreakDate}");
            System.IO.File.WriteAllLines(_whoDiskPath, lines);
        }
        catch (Exception ex) { Print("IRB |D54 disk save error: {0}", ex.Message); }
    }

    private void FetchWHOFeeds()
    {
        bool updated = false;
        if (D54PHEICMode == 1 && !string.IsNullOrEmpty(D54WHONewsUrl))
        {
            string xml = FetchUrl(D54WHONewsUrl, "D54-PHEIC");
            if (xml.Length > 0)
            {
                var items = ParseWHORssItems(xml);
                foreach (var (date, title) in items.OrderByDescending(x => x.date))
                {
                    if (IsWHOPHEICItem(title))
                    {
                        string d = date.ToString("yyyy-MM-dd");
                        if (d != _whoLastPHEICDate)
                        {
                            _whoLastPHEICDate = d;
                            Print("IRB |D54 PHEIC detected: '{0}' on {1}", title, d);
                            if (_isLive) SendAlert("[US30 IRB] D54 PHEIC", $"WHO PHEIC: {title} ({d})");
                            updated = true;
                        }
                        break;
                    }
                }
            }
            else if (_isLive)
            {

                string fallback = _whoLastPHEICDate.Length > 0
                    ? $"Disk fallback active: last event {_whoLastPHEICDate}"
                    : "⚠ No disk fallback — bot may miss PHEIC events";
                SendAlert($"[{SymbolName}] ⚠ WHO PHEIC Feed Failed",
                          $"Could not fetch WHO news RSS.\nURL: {D54WHONewsUrl}\n{fallback}\n" +
                          "If this persists, verify the URL in D54 parameters.");
            }
        }
        if (D54OutbreakMode == 1 && !string.IsNullOrEmpty(D54WHOOutbreakUrl))
        {
            string xml = FetchUrl(D54WHOOutbreakUrl, "D54-DON");
            if (xml.Length > 0)
            {
                bool andMode = D54OutbreakSensitivity == 0;
                var items = ParseWHORssItems(xml);
                foreach (var (date, title) in items.OrderByDescending(x => x.date))
                {
                    if (IsWHOOutbreakItem(title, andMode))
                    {
                        string d = date.ToString("yyyy-MM-dd");
                        if (d != _whoLastOutbreakDate)
                        {
                            _whoLastOutbreakDate = d;
                            Print("IRB |D54 DON outbreak detected: '{0}' on {1}", title, d);
                            if (_isLive) SendAlert("[US30 IRB] D54 Outbreak", $"WHO DON: {title} ({d})");
                            updated = true;
                        }
                        break;
                    }
                }
            }
            else if (_isLive)
            {
                string fallback = _whoLastOutbreakDate.Length > 0
                    ? $"Disk fallback active: last event {_whoLastOutbreakDate}"
                    : "⚠ No disk fallback — bot may miss outbreak events";
                SendAlert($"[{SymbolName}] ⚠ WHO DON Feed Failed",
                          $"Could not fetch WHO Disease Outbreak News RSS.\nURL: {D54WHOOutbreakUrl}\n{fallback}\n" +
                          "If this persists, verify the URL in D54 parameters.");
            }
        }
        if (updated) SaveWHOToDisk();
    }

    private string FetchUrl(string url, string label)
    {
        try
        {
            using var client = new System.Net.Http.HttpClient();
            client.Timeout = TimeSpan.FromSeconds(15);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
            return client.GetStringAsync(url).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Print("IRB |{0} fetch failed ({1}): {2}", label, url, ex.Message);
            return "";
        }
    }

    private System.Collections.Generic.List<(DateTime date, string title)>
        ParseWHORssItems(string xml)
    {
        var result = new System.Collections.Generic.List<(DateTime, string)>();
        int idx = 0;
        while (true)
        {
            int start = xml.IndexOf("<item>", idx, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            int end = xml.IndexOf("</item>", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0) break;
            string item = xml.Substring(start, end - start);
            idx = end + 7;
            string title   = StripCDATA(ExtractTag(item, "title"));
            string pubDate = ExtractTag(item, "pubDate");
            var dt = ParseRssDate(pubDate);
            if (dt.HasValue && !string.IsNullOrEmpty(title))
                result.Add((dt.Value.Date, title));
        }
        return result;
    }

    private string ExtractTag(string xml, string tag)
    {
        string open = $"<{tag}>", close = $"</{tag}>";
        int s = xml.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        if (s < 0) return "";
        s += open.Length;
        int e = xml.IndexOf(close, s, StringComparison.OrdinalIgnoreCase);
        return e < 0 ? "" : xml.Substring(s, e - s).Trim();
    }

    private string StripCDATA(string s)
    {
        if (s.StartsWith("<![CDATA[") && s.EndsWith("]]>"))
            return s.Substring(9, s.Length - 12).Trim();
        return s;
    }

    private DateTime? ParseRssDate(string pubDate)
    {
        if (string.IsNullOrEmpty(pubDate)) return null;
        if (DateTime.TryParse(pubDate,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var fast)) return fast.Date;
        string[] months = {"Jan","Feb","Mar","Apr","May","Jun","Jul","Aug","Sep","Oct","Nov","Dec"};
        var parts = pubDate.Trim().Split(new[]{' ', ','}, StringSplitOptions.RemoveEmptyEntries);
        try
        {
            int day = -1, mon = -1, yr = -1;
            foreach (var p in parts)
            {
                if (day < 0 && int.TryParse(p, out int d) && d >= 1 && d <= 31) { day = d; continue; }
                if (mon < 0) { int mi = Array.IndexOf(months, p.Length >= 3 ? p.Substring(0,3) : p); if (mi >= 0) { mon = mi + 1; continue; } }
                if (yr  < 0 && int.TryParse(p, out int y) && y >= 2000 && y <= 2100) yr = y;
            }
            if (day > 0 && mon > 0 && yr > 0) return new DateTime(yr, mon, day);
        }
        catch { }
        return null;
    }

    private bool IsWHOPHEICItem(string title)
    {
        string tl = title.ToLowerInvariant();
        return _pheicKeywords.Any(k => tl.Contains(k));
    }

    private bool IsWHOOutbreakItem(string title, bool andMode)
    {
        string tl = title.ToLowerInvariant();
        bool hasNovel     = tl.Contains("novel");
        bool hasSecondary = _donSecondaryKeywords.Any(k => tl.Contains(k));

        return andMode ? (hasNovel && hasSecondary)
                       : (hasNovel || hasSecondary);
    }

    private bool IsWHOEventInWindow()
    {
        string today = dk();
        if (D54PHEICMode == 1 && _whoLastPHEICDate.Length > 0
            && IsWithinNTradingDaysOfEvent(today, _whoLastPHEICDate, D54SkipDaysAfter))
            return true;
        if (D54OutbreakMode == 1 && _whoLastOutbreakDate.Length > 0
            && IsWithinNTradingDaysOfEvent(today, _whoLastOutbreakDate, D54SkipDaysAfter))
            return true;
        return false;
    }

    private bool IsWithinNTradingDaysOfEvent(string today, string eventDate, int n)
    {
        if (string.Compare(today, eventDate, StringComparison.Ordinal) < 0) return false;
        if (today == eventDate) return true;
        for (int d = 1; d <= n; d++)
            if (TradingDayOffset(eventDate, d) == today) return true;
        return false;
    }

    private void SendStartupHealthReport()
    {
        if (!_isLive || _startupHealthReported) return;
        _startupHealthReported = true;

        var lines = new System.Collections.Generic.List<string>();
        bool anyIssue = false;

        if (D54PHEICMode == 1 || D54OutbreakMode == 1)
        {
            string pheic = D54PHEICMode == 0 ? "off"
                         : _whoLastPHEICDate.Length > 0 ? $"✓ last {_whoLastPHEICDate}"
                         : "⚠ no data (feed failed + no disk cache)";
            string don   = D54OutbreakMode == 0 ? "off"
                         : _whoLastOutbreakDate.Length > 0 ? $"✓ last {_whoLastOutbreakDate}"
                         : "⚠ no data (feed failed + no disk cache)";
            lines.Add($"WHO PHEIC: {pheic}");
            lines.Add($"WHO DON:   {don}");
            if (pheic.Contains("⚠") || don.Contains("⚠")) anyIssue = true;
        }
        else lines.Add("WHO D54: both modes off");

        if (string.IsNullOrEmpty(FredApiKey))
        {
            if (D50US10YMode+D50US30YMode+D50US2YMode+D50UK10YMode+D50UK30YMode+D50UK2YMode+
                D50DE10YMode+D50DE30YMode+D50DE2YMode+D51US10YMode+D51US30YMode+D51US2YMode+
                D51UK10YMode+D51UK30YMode+D51UK2YMode+D51DE10YMode+D51DE30YMode+D51DE2YMode+
                D53Mode+D48UK30YMode > 0)
            {
                lines.Add("FRED: ⚠ no API key — yield rules will not fire");
                anyIssue = true;
            }
            else lines.Add("FRED: not configured (no rules enabled that need it)");
        }
        else
        {
            var expected = new (string key, string sid)[]
            {
                ("US10Y",FredUS10YSeries),("US5Y",FredUS5YSeries),("US30Y",FredUS30YSeries),("US2Y",FredUS2YSeries),
                ("UK10Y",FredUK10YSeries),("UK30Y",FredUK30YSeries),("UK2Y",FredUK2YSeries),
                ("DE10Y",FredDE10YSeries),("DE30Y",FredDE30YSeries),("DE2Y",FredDE2YSeries),
                ("CRSPR",FredCreditSpreadSeries),("STLFSI",FredSTLFSISeries),
                ("AMERBR",FredAMERIBORSeries),("SOFROV",FredSOFROvernightSeries),
            };
            int loaded = expected.Count(x => _fredCurrent.ContainsKey(x.key));
            int configured = expected.Count(x => !string.IsNullOrEmpty(x.sid));
            var failed = expected
                .Where(x => !string.IsNullOrEmpty(x.sid) && !_fredCurrent.ContainsKey(x.key))
                .Select(x => x.key).ToList();
            string fredLine = $"FRED: ✓ {loaded}/{configured} series";
            if (failed.Count > 0) { fredLine += $" • ⚠ failed: {string.Join(", ", failed)}"; anyIssue = true; }
            lines.Add(fredLine);
        }

        void CheckBars(string label, object bars, bool ruleOn)
        {
            if (!ruleOn) return;
            bool ok = bars != null;
            lines.Add($"{label}: {(ok ? "✓" : "⚠ failed to load")}");
            if (!ok) anyIssue = true;
        }
        CheckBars($"D41 H1 yield ({D41BondSymbol})",   _bondUSH1Bars, D41IntraCheck == 1);
        CheckBars($"D42 BTC ({D42BTCSymbol})",          _btcBars,      D42BTCCrashMode == 1);
        CheckBars($"D46 stress ({D46Symbol})",          _d46Bars,      D46Mode == 1);
        CheckBars($"D47 Nasdaq daily ({D47Symbol})",    _d47DailyBars, D47Mode > 0);
        CheckBars($"D47 Nasdaq M1",                     _nasdaqM1Bars, D47Mode == 2 || D47Mode == 3);
        CheckBars($"D52 US2Y M1 ({D52US2YSymbol})",    _us2YM1Bars,   D52Mode == 1 && !string.IsNullOrEmpty(D52US2YSymbol));
        CheckBars($"D52 DE2Y M1 ({D52DE2YSymbol})",    _de2YM1Bars,   D52Mode == 1 && !string.IsNullOrEmpty(D52DE2YSymbol));
        CheckBars($"D27/D45 VIX ({VixSymbolName})",    _vixBars,      VIXZoneSkipMode > 0 || D45OptionB == 1);

        lines.Add(string.IsNullOrEmpty(FinnhubApiKey)
            ? "Finnhub: not configured (hardcoded calendar dates only)"
            : "Finnhub: ✓ configured");

        if (_debateDateParseFailures.Count > 0)
        {
            lines.Add($"D63 debate dates: ⚠ {_debateDateParseFailures.Count} entr" +
                      $"{(_debateDateParseFailures.Count == 1 ? "y" : "ies")} in " +
                      "DebateExtraDates could not be parsed and were SKIPPED:");
            foreach (var f in _debateDateParseFailures)
                lines.Add($"    ✗ \"{f}\"");
            lines.Add("    Accepted formats: 2028-09-15  |  September 15, 2028  |  " +
                      "Sep 15 2028  |  15 Sep 2028");
            lines.Add("    Rejected: all-numeric slash/dash dates (09/15/2028, " +
                      "15-09-2028) — ambiguous, spell the month out or use yyyy-MM-dd.");
            anyIssue = true;
        }
        else if (!string.IsNullOrEmpty(DebateExtraDates))
        {
            lines.Add($"D63 debate dates: ✓ all manual entries parsed successfully " +
                      $"({_debateExtraDatesParsedCount} from your input)");
        }

        string header = anyIssue ? "⚠ ISSUES DETECTED — review below" : "✓ All systems OK";
        SendAlert($"[{SymbolName}] IRB Health Report",
                  header + "\n\n" + string.Join("\n", lines));
    }

    private async System.Threading.Tasks.Task<bool> FetchBundesbankDE30YRaw()
    {
        if (string.IsNullOrEmpty(BundesbankDE30YKey)) return false;
        try
        {

            string url = $"https://api.statistiken.bundesbank.de/rest/data/BBSIS/" +
                         $"{BundesbankDE30YKey}?format=csv&startPeriod=2020-01-01";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.Add("Accept", "text/csv,application/csv,*/*");
            string csv = await http.GetStringAsync(url);

            var dates  = new List<string>();
            var values = new List<double>();
            bool inHeader = true;
            int tpCol = -1, obsCol = -1;

            foreach (var rawLine in csv.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

                char delim = line.Contains(';') ? ';' : ',';
                var parts = line.Split(delim);

                if (inHeader)
                {
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string h = parts[i].Trim('"').Trim().ToUpper();
                        if (h == "TIME_PERIOD"  || h == "DATE")   tpCol  = i;
                        if (h == "OBS_VALUE"    || h == "VALUE")  obsCol = i;
                    }
                    if (tpCol >= 0 && obsCol >= 0) inHeader = false;
                    continue;
                }

                if (parts.Length <= Math.Max(tpCol, obsCol)) continue;
                string dateStr = parts[tpCol].Trim('"').Trim();
                string valStr  = parts[obsCol].Trim('"').Trim();

                if (valStr == "." || string.IsNullOrEmpty(valStr)) continue;
                if (dateStr.Length < 10) continue;

                if (!double.TryParse(valStr,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double val)) continue;

                dates.Add(dateStr.Substring(0, 10));
                values.Add(val);
            }

            if (dates.Count > 0)
            {
                _fredHistory["DE30Y"]      = values;
                _fredHistoryDates["DE30Y"] = dates;
                _fredCurrent["DE30Y"]      = values[values.Count - 1];
                Print("IRB |Bundesbank DE30Y: {0} daily obs loaded, latest {1} = {2:F3}%",
                      dates.Count, dates[dates.Count - 1], values[values.Count - 1]);
                return true;
            }
            else
            {
                Print("IRB |Bundesbank DE30Y: connected but no valid rows — key may be unresolved; " +
                      "ECB fallback will run next. Key tried: {0}", BundesbankDE30YKey);
                return false;
            }
        }
        catch (Exception ex)
        {
            Print("IRB |Bundesbank DE30Y fetch failed ({0}) — ECB fallback will run next", ex.Message);
            return false;
        }
    }

    private async System.Threading.Tasks.Task FetchBundesbankDE30Y()
    {
        bool ok = await FetchBundesbankDE30YRaw();
        if (!ok) ok = await FetchECBDE30Y();
        if (!ok)
        {
            AlertDailySourceExhausted("DE30Y",
                $"Bundesbank ({BundesbankDE30YKey}) AND ECB ({EcbDE30YKey}) both failed",
                FredDE30YSeries);
            bool fellBack = FetchFredSeriesInto(FredDE30YSeries, "DE30Y", "DE30Y");
            if (!fellBack)
            {
                SendAlert($"[{SymbolName}] 🔴 DE30Y data fetch FAILED — all sources exhausted",
                    "Bundesbank fetch failed, ECB fallback also failed, AND the FRED monthly " +
                    "IMF proxy fallback also failed.\n\n" +
                    $"Bundesbank key tried: {BundesbankDE30YKey}\n" +
                    $"ECB key tried: {EcbDE30YKey}\n" +
                    $"FRED fallback series tried: {FredDE30YSeries}\n\n" +
                    "D50/D51 DE30Y rules are now running on STALE or MISSING data. " +
                    "Check network connectivity and verify all three series IDs are still valid.");
            }
        }
    }

    private async System.Threading.Tasks.Task<bool> FetchECBDE30Y()
    {
        if (string.IsNullOrEmpty(EcbDE30YKey)) return false;
        try
        {
            string url = "https://data-api.ecb.europa.eu/service/data/YC/" +
                         $"{EcbDE30YKey}?format=csvdata&startPeriod=2020-01-01";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.Add("Accept", "text/csv,application/csv,*/*");
            string csv = await http.GetStringAsync(url);

            var dates  = new List<string>();
            var values = new List<double>();
            bool inHeader = true;
            int tpCol = -1, obsCol = -1;

            foreach (var rawLine in csv.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                char delim = line.Contains(';') ? ';' : ',';
                var parts = line.Split(delim);

                if (inHeader)
                {
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string h = parts[i].Trim('"').Trim().ToUpper();
                        if (h == "TIME_PERIOD") tpCol  = i;
                        if (h == "OBS_VALUE")   obsCol = i;
                    }
                    if (tpCol >= 0 && obsCol >= 0) inHeader = false;
                    continue;
                }

                if (tpCol < 0 || obsCol < 0 || parts.Length <= Math.Max(tpCol, obsCol)) continue;
                string dateStr = parts[tpCol].Trim('"').Trim();
                string valStr  = parts[obsCol].Trim('"').Trim();
                if (dateStr.Length < 10 || string.IsNullOrEmpty(valStr)) continue;

                if (!double.TryParse(valStr,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double val)) continue;

                dates.Add(dateStr.Substring(0, 10));
                values.Add(val);
            }

            if (dates.Count > 0)
            {
                _fredHistory["DE30Y"]      = values;
                _fredHistoryDates["DE30Y"] = dates;
                _fredCurrent["DE30Y"]      = values[values.Count - 1];
                Print("IRB |ECB DE30Y: {0} daily obs loaded, latest {1} = {2:F3}%",
                      dates.Count, dates[dates.Count - 1], values[values.Count - 1]);
                return true;
            }
            else
            {
                Print("IRB |ECB DE30Y: response received but no valid rows — check EcbDE30YKey");
                return false;
            }
        }
        catch (Exception ex)
        {
            Print("IRB |ECB DE30Y fetch failed ({0})", ex.Message);
            return false;
        }
    }

    private void AlertDailySourceExhausted(string seriesLabel, string dailySourcesTried,
                                            string monthlyFallbackSeries)
    {
        Print("IRB |{0}: daily source(s) exhausted — falling back to MONTHLY FRED proxy ({1}). " +
              "Resolution drops from daily to ~1 update/month until the daily source recovers.",
              seriesLabel, monthlyFallbackSeries);

        string today = Server.Time.ToString("yyyy-MM-dd");
        if (_lastDailySourceAlertDate.TryGetValue(seriesLabel, out string lastDate) && lastDate == today)
            return;
        _lastDailySourceAlertDate[seriesLabel] = today;

        SendAlert($"[{SymbolName}] ⚠ {seriesLabel} switching to MONTHLY fallback",
            $"Daily data source(s) for {seriesLabel} failed:\n{dailySourcesTried}\n\n" +
            $"Falling back to the FRED monthly proxy ({monthlyFallbackSeries}).\n\n" +
            "IMPORTANT: monthly resolution means D50/D51 " + seriesLabel + " rules will only see a " +
            "fresh value roughly once a month instead of daily — a fast-moving event (e.g. a " +
            "rate shock or fiscal crisis) could occur and fully resolve again before the next " +
            "monthly update even registers it. This is a genuine reduction in protection, not " +
            "just a data-quality footnote.\n\n" +
            "This alert fires the moment the daily source fails, independent of whether the " +
            "monthly fallback itself succeeds.");
    }

    private void AlertRuleDataMissing(string ruleLabel, string missingDataDescription)
    {
        Print("IRB |{0}: rule is active and trying to evaluate today, but required data is " +
              "missing — {1}. Rule will NOT fire today even if conditions would otherwise " +
              "warrant it.", ruleLabel, missingDataDescription);

        string today = Server.Time.ToString("yyyy-MM-dd");
        string dedupKey = "RULE_" + ruleLabel;
        if (_lastDailySourceAlertDate.TryGetValue(dedupKey, out string lastDate) && lastDate == today)
            return;
        _lastDailySourceAlertDate[dedupKey] = today;

        SendAlert($"[{SymbolName}] 🔴 {ruleLabel} cannot evaluate — data missing",
            $"{ruleLabel} is active today and would normally check for a skip condition, but " +
            $"{missingDataDescription}\n\n" +
            $"This rule will NOT fire today, even if the underlying market condition it " +
            $"watches for is actually present — it is effectively OFF for today only, " +
            $"silently, unless you see this alert.\n\n" +
            $"Check the relevant data source (FRED API key, broker symbol, or external feed) " +
            $"and verify it loaded correctly at the next OnStart or daily rollover.");
    }

    private async System.Threading.Tasks.Task ValidateAndOverrideHolidayCalendar()
    {
        if (!_isLive || HolidayCalendarValidationMode != 1) return;
        try
        {
            int thisYear = Server.Time.Year;
            var mismatches = new List<string>();
            var adoptedChanges = new List<string>();

            foreach (int yr in new[] { thisYear, thisYear + 1 })
            {
                using var http = new System.Net.Http.HttpClient();
                http.Timeout = TimeSpan.FromSeconds(15);
                string url = $"https://date.nager.at/api/v3/PublicHolidays/{yr}/US";
                string json = await http.GetStringAsync(url);

                var fetchedDates = new List<DateTime>();
                var rxMatches = System.Text.RegularExpressions.Regex.Matches(
                    json, "\"date\"\\s*:\\s*\"(\\d{4}-\\d{2}-\\d{2})\"");
                foreach (System.Text.RegularExpressions.Match m in rxMatches)
                    fetchedDates.Add(DateTime.ParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture));

                fetchedDates.RemoveAll(dt =>
                    (dt.Month == 10 && dt.DayOfWeek == DayOfWeek.Monday && dt.Day >= 8 && dt.Day <= 14) ||
                    (dt.Month == 11 && dt.Day == 11));

                var computed = ComputeUSMarketHolidays(yr);
                var finalList = new List<string>();

                foreach (var computedDateStr in computed)
                {
                    var computedDate = DateTime.ParseExact(computedDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture);

                    DateTime? closest = null;
                    double closestDiff = double.MaxValue;
                    foreach (var fd in fetchedDates)
                    {
                        double diff = Math.Abs((fd - computedDate).TotalDays);
                        if (diff < closestDiff) { closestDiff = diff; closest = fd; }
                    }

                    if (closest.HasValue && closestDiff <= 3)
                    {
                        string adopted = closest.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        finalList.Add(adopted);
                        if (adopted != computedDateStr)
                            adoptedChanges.Add($"{yr}: computed {computedDateStr} -> adopted {adopted} " +
                                                $"(Nager.Date, {closestDiff:F0} day(s) different)");
                    }
                    else
                    {

                        finalList.Add(computedDateStr);
                        string detail = closest.HasValue
                            ? $"closest Nager.Date entry was {closest.Value:yyyy-MM-dd}, {closestDiff:F0} days away (beyond the ±3 day bound)"
                            : "no Nager.Date entry found anywhere nearby";
                        mismatches.Add($"{yr}: computed {computedDateStr} kept as-is — {detail}");
                    }
                }

                _d6LiveValidatedHolidays[yr] = finalList;
            }

            if (adoptedChanges.Count > 0)
            {
                SendAlert($"[{SymbolName}] 🟢 D6 holiday calendar auto-adopted a change from Nager.Date",
                    "The following holiday date(s) differed from the bot's own computation by 3 " +
                    "days or less, and were automatically adopted as the more current, live-" +
                    "validated value:\n\n" + string.Join("\n", adoptedChanges) + "\n\n" +
                    "This is D6 (pre-holiday) only — D7/D8/D20/D22 (Easter-derived) are unaffected, " +
                    "since Nager.Date does not carry Easter dates to validate against.");
            }
            if (mismatches.Count > 0)
            {
                SendAlert($"[{SymbolName}] 🟡 D6 holiday calendar: Nager.Date disagreement beyond the safety bound",
                    "The following computed date(s) disagreed with Nager.Date by more than the " +
                    "±3 day safety bound, or had no nearby match at all — treated as a data problem, " +
                    "not a real calendar change, so the bot's own computed value was kept:\n\n" +
                    string.Join("\n", mismatches) + "\n\n" +
                    "Worth a manual look — this may mean Nager.Date had a transient issue, or (less " +
                    "likely, given the size of the gap) a genuinely large, unexpected calendar change.");
            }
            if (adoptedChanges.Count == 0 && mismatches.Count == 0)
                Print("IRB |D6 holiday calendar: fully matches Nager.Date for {0}-{1}, no changes needed", thisYear, thisYear+1);
        }
        catch (Exception ex)
        {

            Print("IRB |D6 holiday calendar validation could not run this time ({0}). Falling back " +
                  "to pure computation — no impact on trading decisions.", ex.Message);
        }
    }

    private bool FetchFredSeriesInto(string seriesId, string storageKey, string label)
    {
        if (string.IsNullOrEmpty(seriesId) || string.IsNullOrEmpty(FredApiKey)) return false;
        try
        {
            string startDate = DateTime.Now.AddYears(-25).ToString("yyyy-MM-dd");
            string url = $"https://api.stlouisfed.org/fred/series/observations" +
                         $"?series_id={seriesId}&api_key={FredApiKey}" +
                         $"&observation_start={startDate}&sort_order=asc&file_type=json";
            using var client = new System.Net.Http.HttpClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            string json = client.GetStringAsync(url).GetAwaiter().GetResult();
            var values = ParseFredObservations(json);
            if (values.Count == 0)
            {
                Print("IRB |FRED fallback {0} ({1}): zero observations parsed", label, seriesId);
                return false;
            }
            _fredHistory[storageKey] = values;
            _fredCurrent[storageKey] = values[values.Count - 1];
            if (storageKey == "FEDFUNDS")
            {
                try { _fedFundsDated = ParseFredObservationsDated(json); }
                catch { _fedFundsDated = new System.Collections.Generic.List<System.Tuple<string,double>>(); }
            }
            Print("IRB |FRED fallback {0} ({1}): {2} observations loaded, latest={3:F3}% " +
                  "(MONTHLY resolution — primary daily source failed)",
                  label, seriesId, values.Count, values[values.Count - 1]);
            return true;
        }
        catch (Exception ex)
        {
            Print("IRB |FRED fallback {0} ({1}) failed: {2}", label, seriesId, ex.Message);
            return false;
        }
    }

    private async System.Threading.Tasks.Task FetchBoEUK30Y()
    {
        bool ok = await FetchBoeYieldGeneric(BoEUK30YCode, "UK30Y", "UK30Y");
        if (!ok)
        {
            AlertDailySourceExhausted("UK30Y", $"BoE IADB ({BoEUK30YCode}) failed", FredUK30YSeries);
            bool fellBack = FetchFredSeriesInto(FredUK30YSeries, "UK30Y", "UK30Y");
            if (!fellBack)
            {
                SendAlert($"[{SymbolName}] 🔴 UK30Y data fetch FAILED — all sources exhausted",
                    "BoE IADB fetch failed AND the FRED monthly IMF proxy fallback also failed.\n\n" +
                    $"BoE code tried: {BoEUK30YCode}\n" +
                    $"FRED fallback series tried: {FredUK30YSeries}\n\n" +
                    "D50/D51 UK30Y rules are now running on STALE or MISSING data. " +
                    "Check network connectivity and verify both series IDs are still valid.");
            }
        }
    }

    private async System.Threading.Tasks.Task FetchBoEUK10Y()
    {
        bool ok = await FetchBoeYieldGeneric(BoEUK10YCode, "UK10Y", "UK10Y");
        if (!ok)
        {
            AlertDailySourceExhausted("UK10Y", $"BoE IADB ({BoEUK10YCode}) failed", FredUK10YSeries);
            bool fellBack = FetchFredSeriesInto(FredUK10YSeries, "UK10Y", "UK10Y");
            if (!fellBack)
            {
                SendAlert($"[{SymbolName}] 🔴 UK10Y data fetch FAILED — all sources exhausted",
                    "BoE IADB fetch failed AND the FRED monthly OECD proxy fallback also failed.\n\n" +
                    $"BoE code tried: {BoEUK10YCode}\n" +
                    $"FRED fallback series tried: {FredUK10YSeries}\n\n" +
                    "D50/D51 UK10Y rules are now running on STALE or MISSING data. " +
                    "Check network connectivity and verify both series IDs are still valid.");
            }
        }
    }

    private async System.Threading.Tasks.Task FetchBoEUK5Y()
    {
        bool ok = await FetchBoeYieldGeneric(BoEUK5YCode, "UK2Y", "UK2Y(5Y-substitute)");
        if (!ok)
        {
            AlertDailySourceExhausted("UK2Y(5Y-substitute)", $"BoE IADB ({BoEUK5YCode}) failed", FredUK2YSeries);
            bool fellBack = FetchFredSeriesInto(FredUK2YSeries, "UK2Y", "UK2Y");
            if (!fellBack)
            {
                SendAlert($"[{SymbolName}] 🔴 UK2Y(5Y-substitute) data fetch FAILED — all sources exhausted",
                    "BoE IADB 5Y fetch failed AND the FRED monthly OECD 2Y proxy fallback also failed.\n\n" +
                    $"BoE code tried: {BoEUK5YCode}\n" +
                    $"FRED fallback series tried: {FredUK2YSeries}\n\n" +
                    "D50/D51 UK2Y-slot rules are now running on STALE or MISSING data. " +
                    "Check network connectivity and verify both series IDs are still valid.");
            }
        }
    }

    private async System.Threading.Tasks.Task<bool> FetchEcbYieldGeneric(
        string ecbKey, string storageKey, string label)
    {
        if (string.IsNullOrEmpty(ecbKey)) return false;
        try
        {
            string url = "https://data-api.ecb.europa.eu/service/data/YC/" +
                         $"{ecbKey}?format=csvdata&startPeriod=2020-01-01";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.Add("Accept", "text/csv,application/csv,*/*");
            string csv = await http.GetStringAsync(url);

            var dates  = new List<string>();
            var values = new List<double>();
            bool inHeader = true;
            int tpCol = -1, obsCol = -1;

            foreach (var rawLine in csv.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;

                char delim = line.Contains(';') ? ';' : ',';
                var parts = line.Split(delim);

                if (inHeader)
                {
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string h = parts[i].Trim('"').Trim().ToUpper();
                        if (h == "TIME_PERIOD") tpCol  = i;
                        if (h == "OBS_VALUE")   obsCol = i;
                    }
                    if (tpCol >= 0 && obsCol >= 0) inHeader = false;
                    continue;
                }

                if (tpCol < 0 || obsCol < 0 || parts.Length <= Math.Max(tpCol, obsCol)) continue;
                string dateStr = parts[tpCol].Trim('"').Trim();
                string valStr  = parts[obsCol].Trim('"').Trim();
                if (dateStr.Length < 10 || string.IsNullOrEmpty(valStr)) continue;

                if (!double.TryParse(valStr,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double val)) continue;

                dates.Add(dateStr.Substring(0, 10));
                values.Add(val);
            }

            if (dates.Count > 0)
            {
                _fredHistory[storageKey]      = values;
                _fredHistoryDates[storageKey] = dates;
                _fredCurrent[storageKey]      = values[values.Count - 1];
                Print("IRB |ECB {0}: {1} daily obs loaded, latest {2} = {3:F3}%",
                      label, dates.Count, dates[dates.Count - 1], values[values.Count - 1]);
                return true;
            }
            else
            {
                Print("IRB |ECB {0}: response received but no valid rows — check key {1}",
                      label, ecbKey);
                return false;
            }
        }
        catch (Exception ex)
        {
            Print("IRB |ECB {0} fetch failed ({1})", label, ex.Message);
            return false;
        }
    }

    private async System.Threading.Tasks.Task<bool> FetchBoeYieldGeneric(
        string boeCode, string storageKey, string label)
    {
        if (string.IsNullOrEmpty(boeCode)) return false;
        try
        {
            string fromDate = "02/Jan/2020";
            string toDate   = DateTime.UtcNow.ToString("dd/MMM/yyyy",
                                  System.Globalization.CultureInfo.InvariantCulture);

            string url = "http://www.bankofengland.co.uk/boeapps/iadb/fromshowcolumns.asp" +
                         $"?csv.x=yes&SeriesCodes={boeCode}" +
                         $"&Datefrom={fromDate}&Dateto={toDate}" +
                         $"&CSVF=TN&UsingCodes=Y&VPD=Y&VFD=N";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.Add("User-Agent",
                "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/54.0.2840.90 Safari/537.36");

            string csv = await http.GetStringAsync(url);

            if (csv.TrimStart().StartsWith("<"))
            {
                Print("IRB |BoE {0}: server returned HTML (invalid series code {1} or " +
                      "maintenance)", label, boeCode);
                return false;
            }

            var dates  = new List<string>();
            var values = new List<double>();
            int rowIdx = 0;

            foreach (var rawLine in csv.Split('\n'))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                rowIdx++;
                if (rowIdx <= 1) continue;

                var parts = line.Split(',');
                if (parts.Length < 2) continue;

                string dateRaw = parts[0].Trim().Trim('"');
                string valRaw  = parts[1].Trim().Trim('"');
                if (string.IsNullOrEmpty(dateRaw) || string.IsNullOrEmpty(valRaw)) continue;

                if (!DateTime.TryParseExact(dateRaw,
                        new[] { "dd/MMM/yyyy", "d/MMM/yyyy", "dd MMM yyyy", "d MMM yyyy" },
                        System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,
                        out DateTime dt)) continue;

                if (!double.TryParse(valRaw,
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double val)) continue;

                dates.Add(dt.ToString("yyyy-MM-dd"));
                values.Add(val);
            }

            if (dates.Count > 0)
            {
                _fredHistory[storageKey]      = values;
                _fredHistoryDates[storageKey] = dates;
                _fredCurrent[storageKey]      = values[values.Count - 1];
                Print("IRB |BoE {0}: {1} daily obs loaded, latest {2} = {3:F3}%",
                      label, dates.Count, dates[dates.Count - 1], values[values.Count - 1]);
                return true;
            }
            else
            {
                Print("IRB |BoE {0}: no valid rows parsed from IADB — code {1} may be incorrect",
                      label, boeCode);
                return false;
            }
        }
        catch (Exception ex)
        {
            Print("IRB |BoE {0} fetch failed ({1})", label, ex.Message);
            return false;
        }
    }

    private bool FetchTreasuryGov5Y()
    {
        try
        {
            int currentYear = DateTime.UtcNow.Year;
            int startYear = Math.Min(2020, currentYear);
            int successYears = 0;

            for (int year = startYear; year <= currentYear; year++)
            {
                string url = "https://home.treasury.gov/resource-center/data-chart-center/" +
                             $"interest-rates/daily-treasury-rates.csv/{year}/all" +
                             $"?type=daily_treasury_yield_curve&field_tdr_date_value={year}" +
                             "&page&_format=csv";

                using var http = new System.Net.Http.HttpClient();
                http.Timeout = TimeSpan.FromSeconds(20);
                http.DefaultRequestHeaders.Add("User-Agent",
                    "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/54.0.2840.90 Safari/537.36");

                string csv;
                try
                {
                    csv = http.GetStringAsync(url).GetAwaiter().GetResult();
                }
                catch (Exception exYear)
                {
                    Print("IRB |Treasury.gov 5Y: fetch failed for year {0} ({1})", year, exYear.Message);
                    continue;
                }

                if (csv.TrimStart().StartsWith("<"))
                {
                    Print("IRB |Treasury.gov 5Y: server returned HTML for year {0} (not CSV) — " +
                          "skipping this year", year);
                    continue;
                }

                var lines = csv.Split('\n');
                if (lines.Length < 2)
                {
                    Print("IRB |Treasury.gov 5Y: no data rows for year {0}", year);
                    continue;
                }

                var headerCols = lines[0].Split(',');
                int fiveYrCol = -1;
                int twoYrCol = -1;
                for (int c = 0; c < headerCols.Length; c++)
                {
                    string h = headerCols[c].Trim().Trim('"');
                    if (string.Equals(h, "5 Yr", StringComparison.OrdinalIgnoreCase))
                        fiveYrCol = c;

                    if (string.Equals(h, "2 Yr", StringComparison.OrdinalIgnoreCase))
                        twoYrCol = c;
                }
                if (fiveYrCol < 0)
                {
                    Print("IRB |Treasury.gov 5Y: '5 Yr' column not found in year {0}'s own header — " +
                          "Treasury may have changed the CSV format. Header was: {1}",
                          year, lines[0]);
                    continue;
                }
                if (twoYrCol < 0)
                {
                    Print("IRB |Treasury.gov 2Y: '2 Yr' column not found in year {0}'s own header — " +
                          "D111b's own data will be unavailable for this year. Header was: {1}",
                          year, lines[0]);
                }

                int rowsThisYear = 0;
                for (int r = 1; r < lines.Length; r++)
                {
                    string line = lines[r].Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    var cols = line.Split(',');
                    if (cols.Length <= fiveYrCol) continue;

                    string dateRaw = cols[0].Trim().Trim('"');
                    string valRaw = cols[fiveYrCol].Trim().Trim('"');
                    if (string.IsNullOrEmpty(dateRaw) || string.IsNullOrEmpty(valRaw)) continue;
                    if (valRaw.Equals("N/A", StringComparison.OrdinalIgnoreCase)) continue;

                    if (!DateTime.TryParseExact(dateRaw, "MM/dd/yyyy",
                            System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out DateTime dt))
                        continue;
                    if (!double.TryParse(valRaw, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double val))
                        continue;

                    _treasury5YCloseByDate[dt.ToString("yyyy-MM-dd")] = val;

                    if (twoYrCol >= 0 && cols.Length > twoYrCol)
                    {
                        string valRaw2y = cols[twoYrCol].Trim().Trim('"');
                        if (!string.IsNullOrEmpty(valRaw2y) &&
                            !valRaw2y.Equals("N/A", StringComparison.OrdinalIgnoreCase) &&
                            double.TryParse(valRaw2y, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out double val2y))
                        {
                            _treasury2YCloseByDate[dt.ToString("yyyy-MM-dd")] = val2y;
                        }
                    }

                    rowsThisYear++;
                }

                if (rowsThisYear > 0) successYears++;
                Print("IRB |Treasury.gov 5Y: year {0} — {1} rows loaded", year, rowsThisYear);
            }

            _treasury5YFetchedThisSession = successYears > 0;
            Print("IRB |Treasury.gov 5Y: fetch complete — {0} years succeeded, {1} total dates stored, " +
                  "{2} 2Y dates also stored",
                  successYears, _treasury5YCloseByDate.Count, _treasury2YCloseByDate.Count);
            return _treasury5YFetchedThisSession;
        }
        catch (Exception ex)
        {
            Print("IRB |Treasury.gov 5Y fetch failed entirely: {0}", ex.Message);
            _treasury5YFetchedThisSession = false;
            return false;
        }
    }

    private async System.Threading.Tasks.Task FetchECBDE10Y()
    {
        bool ok = await FetchEcbYieldGeneric(EcbDE10YKey, "DE10Y", "DE10Y");
        if (!ok)
        {
            AlertDailySourceExhausted("DE10Y", $"ECB ({EcbDE10YKey}) failed", FredDE10YSeries);
            bool fellBack = FetchFredSeriesInto(FredDE10YSeries, "DE10Y", "DE10Y");
            if (!fellBack)
            {
                SendAlert($"[{SymbolName}] 🔴 DE10Y data fetch FAILED — all sources exhausted",
                    "ECB Data Portal fetch failed AND the FRED monthly OECD proxy fallback " +
                    "also failed.\n\n" +
                    $"ECB key tried: {EcbDE10YKey}\n" +
                    $"FRED fallback series tried: {FredDE10YSeries}\n\n" +
                    "D50/D51 DE10Y rules are now running on STALE or MISSING data. " +
                    "Check network connectivity and verify both series IDs are still valid.");
            }
        }
    }

    private async System.Threading.Tasks.Task FetchECBDE2Y()
    {
        bool ok = await FetchEcbYieldGeneric(EcbDE2YKey, "DE2Y", "DE2Y");
        if (!ok)
        {
            AlertDailySourceExhausted("DE2Y", $"ECB ({EcbDE2YKey}) failed", FredDE2YSeries);
            bool fellBack = FetchFredSeriesInto(FredDE2YSeries, "DE2Y", "DE2Y");
            if (!fellBack)
            {
                SendAlert($"[{SymbolName}] 🔴 DE2Y data fetch FAILED — all sources exhausted",
                    "ECB Data Portal fetch failed AND the FRED monthly OECD proxy fallback " +
                    "also failed.\n\n" +
                    $"ECB key tried: {EcbDE2YKey}\n" +
                    $"FRED fallback series tried: {FredDE2YSeries}\n\n" +
                    "D50/D51 DE2Y rules are now running on STALE or MISSING data. " +
                    "Check network connectivity and verify both series IDs are still valid.");
            }
        }
    }

    private void FetchUSTreasuryXmlFallback(List<string> stillMissing)
    {
        if (UseTreasuryXmlFallback != 1 || stillMissing.Count == 0) return;

        int currentYear = DateTime.Now.Year;
        var allDates  = new Dictionary<string, List<string>>();
        var allValues = new Dictionary<string, List<double>>();
        foreach (var key in stillMissing) { allDates[key] = new List<string>(); allValues[key] = new List<double>(); }

        bool anyFetchSucceeded = false;
        for (int year = currentYear - 5; year <= currentYear; year++)
        {
            try
            {
                string url = "https://home.treasury.gov/resource-center/data-chart-center/" +
                             $"interest-rates/pages/xml?data=daily_treasury_yield_curve" +
                             $"&field_tdr_date_value={year}";
                using var http = new System.Net.Http.HttpClient();
                http.Timeout = TimeSpan.FromSeconds(25);
                http.DefaultRequestHeaders.Add("Accept", "application/xml,text/xml,*/*");
                http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (compatible; US30IRB/1.0)");
                string xml = http.GetStringAsync(url).GetAwaiter().GetResult();

                if (string.IsNullOrEmpty(xml) || !xml.Contains("<d:NEW_DATE")) continue;
                anyFetchSucceeded = true;

                var entries = xml.Split("<d:NEW_DATE", StringSplitOptions.RemoveEmptyEntries);
                foreach (var entry in entries)
                {
                    int dEnd = entry.IndexOf("</d:NEW_DATE>");
                    if (dEnd < 0) continue;
                    int dStart = entry.IndexOf('>') + 1;
                    if (dStart <= 0 || dStart >= dEnd) continue;
                    string dateRaw = entry.Substring(dStart, dEnd - dStart).Trim();

                    if (dateRaw.Length < 10) continue;
                    string dateStr = dateRaw.Substring(0, 10);

                    foreach (var (tag, key) in new[] {
                        ("BC_2YEAR",  "US2Y"),
                        ("BC_10YEAR", "US10Y"),
                        ("BC_30YEAR", "US30Y"),
                    })
                    {
                        if (!stillMissing.Contains(key)) continue;
                        string openTag = $"<d:{tag}";
                        int tIdx = entry.IndexOf(openTag);
                        if (tIdx < 0) continue;
                        int tValStart = entry.IndexOf('>', tIdx) + 1;
                        int tValEnd   = entry.IndexOf($"</d:{tag}>", tValStart);
                        if (tValStart <= 0 || tValEnd < 0) continue;
                        string valStr = entry.Substring(tValStart, tValEnd - tValStart).Trim();
                        if (string.IsNullOrEmpty(valStr)) continue;
                        if (!double.TryParse(valStr,
                                System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture,
                                out double val)) continue;

                        allDates[key].Add(dateStr);
                        allValues[key].Add(val);
                    }
                }
            }
            catch (Exception ex)
            {
                Print("IRB |US Treasury XML fallback ({0}) failed: {1}", year, ex.Message);
            }
        }

        if (!anyFetchSucceeded)
        {
            Print("IRB |US Treasury XML fallback: could not reach home.treasury.gov for any " +
                  "of the last 5 years — fallback unavailable this cycle.");
            return;
        }

        foreach (var key in stillMissing)
        {
            if (allValues[key].Count == 0)
            {
                Print("IRB |US Treasury XML fallback: connected but found no {0} values " +
                      "(unexpected — check BC_2YEAR/BC_10YEAR/BC_30YEAR tag names still match)", key);
                continue;
            }
            _fredHistory[key]      = allValues[key];
            _fredHistoryDates[key] = allDates[key];
            _fredCurrent[key]      = allValues[key][allValues[key].Count - 1];
            Print("IRB |US Treasury XML fallback {0}: {1} daily obs loaded, latest {2} = {3:F3}% " +
                  "(FRED failed — same-quality Treasury source used instead)",
                  key, allValues[key].Count, allDates[key][allDates[key].Count - 1],
                  allValues[key][allValues[key].Count - 1]);
        }
    }

    private void FetchFredData()
    {
        string startDate = DateTime.Now.AddYears(-25).ToString("yyyy-MM-dd");
        var series = new[]
        {
            (FredUS10YSeries, "US10Y"), (FredUS5YSeries, "US5Y"), (FredUS30YSeries, "US30Y"),
            (FredUK10YSeries, "UK10Y"), (FredUK30YSeries, "UK30Y"),
            (FredDE10YSeries, "DE10Y"), (FredDE30YSeries, "DE30Y"),
            (FredUS2YSeries,  "US2Y"),  (FredUK2YSeries,  "UK2Y"),
            (FredDE2YSeries,  "DE2Y"),  (FredCreditSpreadSeries, "CRSPR"),
            (FredSTLFSISeries, "STLFSI"),
            (FredAMERIBORSeries, "AMERBR"), (FredSOFROvernightSeries, "SOFROV"),
            (FredPPISeries, "PPIFID"),
            (FredFedFundsSeries, "FEDFUNDS"), (FredNeutralRateSeries, "NEUTRAL"),
            (FredBOJRateSeries,  "BOJRATE"),
        };
        var failedSeries = new System.Collections.Generic.List<string>();
        foreach (var (sid, key) in series)
        {
            if (string.IsNullOrEmpty(sid)) continue;
            try
            {
                string url = $"https://api.stlouisfed.org/fred/series/observations" +
                             $"?series_id={sid}&api_key={FredApiKey}" +
                             $"&observation_start={startDate}&sort_order=asc&file_type=json";
                using var client = new System.Net.Http.HttpClient();
                client.Timeout = TimeSpan.FromSeconds(20);
                string json = client.GetStringAsync(url).GetAwaiter().GetResult();
                var values = ParseFredObservations(json);

                if (values.Count == 0)
                {
                    Print("IRB |FRED {0} ({1}): fetch succeeded but parsed 0 observations — " +
                          "possible JSON structure change", key, sid);
                    failedSeries.Add($"{key}({sid})-empty-parse");
                    continue;
                }

                _fredHistory[key] = values;
                if (values.Count > 0)
                    _fredCurrent[key] = values[values.Count - 1];

                if (key == "PPIFID" || key == "NEUTRAL")
                    _fredHistoryDates[key] = ParseFredObservationDates(json);

                Print("IRB |FRED {0} ({1}): {2} observations, latest={3:F3}%",
                      key, sid, values.Count, _fredCurrent.GetValueOrDefault(key, double.NaN));
            }
            catch (Exception ex)
            {
                Print("IRB |FRED fetch error {0}: {1}", key, ex.Message);
                failedSeries.Add($"{key}({sid})");
            }
        }

        var usKeysFailed = failedSeries
            .Where(f => f.StartsWith("US10Y(") || f.StartsWith("US30Y(") || f.StartsWith("US2Y("))
            .Select(f => f.Substring(0, f.IndexOf('(')))
            .ToList();
        if (usKeysFailed.Count > 0 && UseTreasuryXmlFallback == 1)
        {
            FetchUSTreasuryXmlFallback(usKeysFailed);

            failedSeries.RemoveAll(f =>
            {
                string key = f.Substring(0, f.IndexOf('('));
                return usKeysFailed.Contains(key) && _fredCurrent.ContainsKey(key);
            });
        }

        if (failedSeries.Count > 0)
        {
            if (!_fredFaultSkipActive)
            {
                _fredFaultSkipActive = true;
                Print("IRB |HAZARD-8 GUARD: FRED fault ({0} series unresolved) — new positions " +
                      "PAUSED until a full fetch cycle completes clean", failedSeries.Count);
                LogEvent("FRED_FAULT_SKIP_ARMED", string.Join(", ", failedSeries));
                if (_isLive) PersistStateToDisk();
            }
        }
        else if (_fredFaultSkipActive)
        {
            _fredFaultSkipActive = false;
            Print("IRB |HAZARD-8 GUARD: FRED fetch cycle completed clean — trading pause CLEARED");
            LogEvent("FRED_FAULT_CLEARED", "All FRED series resolved");
            if (_isLive) PersistStateToDisk();
        }

        if (failedSeries.Count > 0 && _isLive)
        {
            bool anyEmptyParse = failedSeries.Any(f => f.EndsWith("-empty-parse"));
            SendAlert($"[{SymbolName}] URGENT — FRED Data Fault, Trading Paused",
                      $"{failedSeries.Count} FRED series failed to load:\n{string.Join(", ", failedSeries)}\n\n" +
                      "D29 (bond yield extreme), D41 (intraday yield), and D51 (forced close) " +
                      "cannot be trusted while this persists. New positions are PAUSED until a " +
                      "full FRED fetch cycle completes with no unresolved series.\n\n" +
                      (anyEmptyParse
                          ? "At least one series returned ZERO observations with NO error — the " +
                            "HTTP request succeeded but parsing found nothing. This usually means " +
                            "FRED changed their JSON field names or response structure, and " +
                            "ParseFredObservations' own marker string needs updating to match. " +
                            "Check FRED's current API response format against this function.\n\n"
                          : "") +
                      "Check FRED API key and series IDs. This clears automatically the next " +
                      "time a full fetch cycle succeeds — no manual reset needed.");
        }
    }

    private System.Collections.Generic.List<System.Tuple<string,double>> ParseFredObservationsDated(string json)
    {
        var result = new System.Collections.Generic.List<System.Tuple<string,double>>();
        if (string.IsNullOrEmpty(json)) return result;
        const string dm = "\"date\":\"";
        const string vm = "\"value\":\"";
        int idx = 0;
        while ((idx = json.IndexOf(dm, idx)) >= 0)
        {
            idx += dm.Length;
            int dEnd = json.IndexOf('"', idx);
            if (dEnd < 0) break;
            string date = json.Substring(idx, dEnd - idx).Trim();
            int vIdx = json.IndexOf(vm, dEnd);
            if (vIdx < 0) break;
            int nextDate = json.IndexOf(dm, dEnd);
            if (nextDate >= 0 && nextDate < vIdx) { idx = dEnd; continue; }
            vIdx += vm.Length;
            int vEnd = json.IndexOf('"', vIdx);
            if (vEnd < 0) break;
            string val = json.Substring(vIdx, vEnd - vIdx).Trim();
            double v;
            if (date.Length == 10 && double.TryParse(val, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v))
                result.Add(System.Tuple.Create(date, v));
            idx = vEnd;
        }
        return result;
    }

    private System.Collections.Generic.List<string> D2eIrregularEffectiveDates()
    {
        var outList = new System.Collections.Generic.List<string>();
        for (int i = 1; i < _fedFundsDated.Count; i++)
        {
            if (System.Math.Abs(_fedFundsDated[i].Item2 - _fedFundsDated[i - 1].Item2) < 1e-9) continue;
            string e = _fedFundsDated[i].Item1;
            DateTime dt;
            if (!DateTime.TryParseExact(e, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out dt)) continue;
            if (dt.DayOfWeek != DayOfWeek.Thursday) outList.Add(e);
        }
        return outList;
    }

    private bool IsD2eTriggered()
    {
        if (D2eIrregularFedActionMode != 1) return false;
        if (!_isLive) return false;
        try
        {
            string today = dk();
            if (_fedFundsDated == null || _fedFundsDated.Count < 2)
            {
                if (_d2eDataAlertDay != today)
                {
                    _d2eDataAlertDay = today;
                    AlertRuleDataMissing("D2e Irregular Fed Action",
                        "Dated Fed funds target history (FRED series " + FredFedFundsSeries + ") is " +
                        "unavailable — check FredApiKey. D2e cannot detect emergency Fed actions today.");
                }
                return false;
            }
            DateTime now = DateTime.ParseExact(today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            bool skip = false;
            foreach (var e in D2eIrregularEffectiveDates())
            {
                DateTime ed = DateTime.ParseExact(e, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                double age = (now - ed).TotalDays;
                if (age < 0 || age > 14) continue;
                if (!_d2eAlerted.Contains(e))
                {
                    _d2eAlerted.Add(e);
                    string msg = $"IRREGULAR FED ACTION: the Fed funds target changed with effect from {e} " +
                        $"({ed.DayOfWeek}) — not a Thursday, so this was NOT a normal scheduled FOMC meeting. " +
                        "It is most likely an emergency rate move or a rescheduled meeting. D2e will skip the " +
                        $"next {D2eSkipDaysAfter} trading day(s) after {e}. Review manually: consider whether " +
                        "today and the coming days should be traded at all, and enter the meeting date in " +
                        "D105ManualFomcDecisionDate1-20 if it is missing from the economic calendar.";
                    LogEvent("IRREGULAR_FED_ACTION", msg);
                    Print("IRB |" + msg);
                    SendAlert($"[{SymbolName}] Irregular Fed action detected — {e}", msg);
                }
                string c = e;
                for (int k = 0; k < D2eSkipDaysAfter; k++)
                {
                    c = TradingDayOffset(c, +1);
                    if (c == null) break;
                    if (c == today) { skip = true; break; }
                }
            }
            return skip;
        }
        catch (Exception ex)
        {
            string m = $"D2e trigger-detection failed: {ex.Message}. No skip evaluated from this check — " +
                "bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D2E_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D2e Check Failed", m);
            return false;
        }
    }

    private void WriteSkipLog(string day, string rule)
    {
        try
        {
            if (string.IsNullOrEmpty(_skipLogPath))
            {
                string folder = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "US30IntradayRangeBreakoutStrategy", "skiplogs");
                System.IO.Directory.CreateDirectory(folder);
                string name = _isLive
                    ? $"skips_{SymbolName}_{Account.Number}_live.csv"
                    : $"skips_{SymbolName}_backtest_{DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture)}.csv";
                _skipLogPath = System.IO.Path.Combine(folder, name);
                if (!System.IO.File.Exists(_skipLogPath))
                    System.IO.File.WriteAllText(_skipLogPath, "Date,Weekday,Rule" + Environment.NewLine, System.Text.Encoding.UTF8);
                Print("IRB |Skip-reason log: {0}", _skipLogPath);
            }
            string wk = "";
            DateTime d;
            if (DateTime.TryParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out d)) wk = d.DayOfWeek.ToString();
            string safe = (rule ?? "").Replace("\"", "'");
            System.IO.File.AppendAllText(_skipLogPath, $"{day},{wk},\"{safe}\"" + Environment.NewLine,
                System.Text.Encoding.UTF8);
        }
        catch (Exception ex)
        {
            if (!_skipLogFailed)
            {
                _skipLogFailed = true;
                string m = "Skip-reason log could not be written: " + ex.Message +
                    ". Skipping itself is unaffected; only the log file is missing.";
                Print("IRB |" + m);
                if (_isLive) SendAlert($"[{SymbolName}] Skip-reason log write failed", m);
            }
        }
    }

    private List<double> ParseFredObservations(string json)
    {
        var result = new List<double>();
        int idx = 0;
        const string marker = "\"value\":\"";
        while ((idx = json.IndexOf(marker, idx)) >= 0)
        {
            idx += marker.Length;
            int end = json.IndexOf('"', idx);
            if (end < 0) break;
            string val = json.Substring(idx, end - idx).Trim();
            if (double.TryParse(val, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double d))
                result.Add(d);
            idx = end + 1;
        }
        return result;
    }

    private List<double> ParseJsonDoubleArray(string json, string keyMarker)
    {
        var result = new List<double>();
        int keyIdx = json.IndexOf(keyMarker);
        if (keyIdx < 0) return null;

        int colonIdx = json.IndexOf(':', keyIdx + keyMarker.Length);
        if (colonIdx < 0) return null;

        int arrStart = json.IndexOf('[', colonIdx);
        if (arrStart < 0) return null;

        int arrEnd = json.IndexOf(']', arrStart);
        if (arrEnd < 0) return null;

        string inner = json.Substring(arrStart + 1, arrEnd - arrStart - 1);
        if (string.IsNullOrWhiteSpace(inner)) return result;

        foreach (var piece in inner.Split(','))
        {
            string trimmed = piece.Trim();
            if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(0);
                continue;
            }
            if (double.TryParse(trimmed, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double val))
                result.Add(val);
        }
        return result;
    }

    private List<(string date, double o, double h, double l, double c)> ParseTwelveDataValues(string json)
    {
        var result = new List<(string, double, double, double, double)>();
        int valuesIdx = json.IndexOf("\"values\"", StringComparison.Ordinal);
        if (valuesIdx < 0) return result;

        int arrStart = json.IndexOf('[', valuesIdx);
        if (arrStart < 0) return result;

        int depth = 0;
        int arrEnd = -1;
        for (int i = arrStart; i < json.Length; i++)
        {
            if (json[i] == '[') depth++;
            else if (json[i] == ']') { depth--; if (depth == 0) { arrEnd = i; break; } }
        }
        if (arrEnd < 0) return result;

        string inner = json.Substring(arrStart + 1, arrEnd - arrStart - 1);

        int objDepth = 0;
        int objStart = -1;
        for (int j = 0; j < inner.Length; j++)
        {
            if (inner[j] == '{')
            {
                if (objDepth == 0) objStart = j;
                objDepth++;
            }
            else if (inner[j] == '}')
            {
                objDepth--;
                if (objDepth == 0 && objStart >= 0)
                {
                    string obj = inner.Substring(objStart, j - objStart + 1);
                    string dt = ExtractTwelveDataStringField(obj, "\"datetime\"");
                    double? o = ExtractTwelveDataNumericField(obj, "\"open\"");
                    double? h = ExtractTwelveDataNumericField(obj, "\"high\"");
                    double? l = ExtractTwelveDataNumericField(obj, "\"low\"");
                    double? c = ExtractTwelveDataNumericField(obj, "\"close\"");
                    if (dt != null && o != null && h != null && l != null && c != null)
                        result.Add((dt, o.Value, h.Value, l.Value, c.Value));
                    objStart = -1;
                }
            }
        }
        return result;
    }

    private string ParseTwelveDataStatus(string json)
    {
        return ExtractTwelveDataStringField(json, "\"status\"");
    }

    private string ExtractTwelveDataStringField(string json, string keyMarker)
    {
        int keyIdx = json.IndexOf(keyMarker, StringComparison.Ordinal);
        if (keyIdx < 0) return null;
        int colonIdx = json.IndexOf(':', keyIdx + keyMarker.Length);
        if (colonIdx < 0) return null;
        int firstQuote = json.IndexOf('"', colonIdx);
        if (firstQuote < 0) return null;
        int secondQuote = json.IndexOf('"', firstQuote + 1);
        if (secondQuote < 0) return null;
        return json.Substring(firstQuote + 1, secondQuote - firstQuote - 1);
    }

    private double? ExtractTwelveDataNumericField(string json, string keyMarker)
    {
        int keyIdx = json.IndexOf(keyMarker, StringComparison.Ordinal);
        if (keyIdx < 0) return null;
        int colonIdx = json.IndexOf(':', keyIdx + keyMarker.Length);
        if (colonIdx < 0) return null;

        int i = colonIdx + 1;
        while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
        if (i >= json.Length) return null;

        string raw;
        if (json[i] == '"')
        {
            int endQuote = json.IndexOf('"', i + 1);
            if (endQuote < 0) return null;
            raw = json.Substring(i + 1, endQuote - i - 1);
        }
        else
        {
            int end = i;
            while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '.' || json[end] == '-')) end++;
            raw = json.Substring(i, end - i);
        }

        return double.TryParse(raw, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double val) ? val : (double?)null;
    }

    private List<string> ParseFredObservationDates(string json)
    {
        var result = new List<string>();
        int idx = 0;
        const string dateMarker = "\"date\":\"";
        const string valueMarker = "\"value\":\"";
        while ((idx = json.IndexOf(dateMarker, idx)) >= 0)
        {
            int dStart = idx + dateMarker.Length;
            int dEnd = json.IndexOf('"', dStart);
            if (dEnd < 0) break;
            string dateStr = json.Substring(dStart, dEnd - dStart);

            int vIdx = json.IndexOf(valueMarker, dEnd);
            if (vIdx < 0) break;
            int vStart = vIdx + valueMarker.Length;
            int vEnd = json.IndexOf('"', vStart);
            if (vEnd < 0) break;
            string valStr = json.Substring(vStart, vEnd - vStart).Trim();

            if (valStr != ".")
                result.Add(dateStr);

            idx = vEnd + 1;
        }
        return result;
    }

    private bool IsD48UK10YExtreme()
    {
        if (_bondUKBars == null || _bondUKBars.Count < D48UK10YLookbackDays + 2) return false;
        int n = _bondUKBars.Count;
        double todayClose = _bondUKBars[n - 1].Close;
        int start = Math.Max(0, n - 2 - D48UK10YLookbackDays);
        double hi = double.MinValue, lo = double.MaxValue;
        for (int i = start; i < n - 1; i++)
        {
            if (_bondUKBars[i].High > hi) hi = _bondUKBars[i].High;
            if (_bondUKBars[i].Low  < lo) lo = _bondUKBars[i].Low;
        }
        return todayClose >= hi || todayClose <= lo;
    }

    private bool IsD48UK30YExtreme()
    {
        if (!_fredHistory.ContainsKey("UK30Y")) return false;
        var hist = _fredHistory["UK30Y"];
        int n = hist.Count;
        if (n < D48UK30YLookbackPts + 2) return false;
        double current = hist[n - 1];
        int start = Math.Max(0, n - 1 - D48UK30YLookbackPts);
        double hi = hist.Skip(start).Take(n - 1 - start).DefaultIfEmpty(0).Max();
        double lo = hist.Skip(start).Take(n - 1 - start).DefaultIfEmpty(999).Min();
        return current >= hi || current <= lo;
    }

    private bool IsD50MovementExceeded(string fredKey, double thresholdPct)
    {
        if (!_fredHistory.ContainsKey(fredKey))
        {
            AlertRuleDataMissing($"D50 {fredKey}",
                $"the {fredKey} series has not loaded into _fredHistory at all — check FRED " +
                "API key and, for UK/Germany series, the ECB/BoE/Bundesbank fetch logs.");
            return false;
        }
        var hist = _fredHistory[fredKey];
        int n = hist.Count;
        if (n < D50LookbackPts + 1)
        {
            AlertRuleDataMissing($"D50 {fredKey}",
                $"the {fredKey} series only has {n} data point(s) loaded, but D50LookbackPts=" +
                $"{D50LookbackPts} requires at least {D50LookbackPts + 1} — check the fetch " +
                "succeeded and has accumulated enough history.");
            return false;
        }
        double current = hist[n - 1];
        double past    = hist[n - 1 - D50LookbackPts];
        if (past <= 0) return false;
        double change  = Math.Abs(current - past);
        if (change >= thresholdPct)
        {
            Print("IRB |D50 {0} moved {1:+0.00;-0.00}pp in {2} pts (threshold {3:F2}pp)",
                  fredKey, current - past, D50LookbackPts, thresholdPct);
            return true;
        }
        return false;
    }

    private bool CheckD52Intraday(Bars bars2Y, string label)
    {
        if (bars2Y == null || bars2Y.Count < 2) return false;
        int n = bars2Y.Count;
        var todayEET = BarToEET(bars2Y[n - 1].OpenTime).Date;
        double dayStartOpen = 0;
        for (int i = n - 1; i >= 0; i--)
        {
            if (BarToEET(bars2Y[i].OpenTime).Date < todayEET) break;
            dayStartOpen = bars2Y[i].Open;
        }
        if (dayStartOpen <= 0) return false;
        double currentClose = bars2Y[n - 2].Close;
        double drop = (dayStartOpen - currentClose) / dayStartOpen * 100.0;
        if (drop >= D52DropPct)
        {
            Print("IRB |D52 {0} intraday bond price drop {1:F3}% ≥ {2:F2}% at {3:HH:mm} EET — day CANCELLED",
                  label, drop, D52DropPct, Server.Time);
            if (_isLive) SendAlert($"[{SymbolName}] D52 2Y Bond Drop",
                                   $"{label} bond price dropped {drop:F2}% from day open.");
            return true;
        }
        return false;
    }

    private bool IsD51YieldLevelBreached(out string description)
    {
        description = "";
        var checks = new[]
        {
            (D51US10YMode, "US10Y", D51US10YThreshold, D51US10YDirection, "US 10Y"),
            (D51US30YMode, "US30Y", D51US30YThreshold, D51US30YDirection, "US 30Y"),
            (D51US2YMode,  "US2Y",  D51US2YThreshold,  D51US2YDirection,  "US 2Y"),
            (D51UK10YMode, "UK10Y", D51UK10YThreshold, D51UK10YDirection, "UK 10Y"),
            (D51UK30YMode, "UK30Y", D51UK30YThreshold, D51UK30YDirection, "UK 30Y"),
            (D51UK2YMode,  "UK2Y",  D51UK2YThreshold,  D51UK2YDirection,  "UK 2Y"),
            (D51DE10YMode, "DE10Y", D51DE10YThreshold, D51DE10YDirection, "DE 10Y"),
            (D51DE30YMode, "DE30Y", D51DE30YThreshold, D51DE30YDirection, "DE 30Y"),
            (D51DE2YMode,  "DE2Y",  D51DE2YThreshold,  D51DE2YDirection,  "DE 2Y"),
        };
        foreach (var (mode, key, threshold, dir, label) in checks)
        {
            if (mode != 1) continue;
            if (!_fredCurrent.ContainsKey(key))
            {
                AlertRuleDataMissing($"D51 {label}",
                    $"the {key} series has not loaded into _fredCurrent — check FRED API key " +
                    "and, for UK/Germany series, the ECB/BoE/Bundesbank fetch logs.");
                continue;
            }
            double rate = _fredCurrent[key];
            bool breach = dir == 0 ? rate > threshold : rate < threshold;
            if (breach)
            {
                description = $"{label} {rate:F3}% {(dir==0?">":"<")} {threshold:F2}%";
                return true;
            }
        }
        return false;
    }

    private bool IsD53CreditSpreadBreached()
    {
        if (!_fredCurrent.ContainsKey("CRSPR"))
        {
            AlertRuleDataMissing("D53 Credit Spread",
                "the CRSPR series has not loaded into _fredCurrent — check FRED API key and " +
                "the FredCreditSpreadSeries series ID.");
            return false;
        }
        double spread = _fredCurrent["CRSPR"];

        if (!_fredHistory.ContainsKey("CRSPR") || _fredHistory["CRSPR"].Count < 1)
        {
            AlertRuleDataMissing("D53 Credit Spread",
                "the CRSPR series has no history loaded into _fredHistory — check the FRED " +
                "fetch succeeded.");
            return false;
        }
        var hist = _fredHistory["CRSPR"];
        int n = hist.Count;
        for (int i = 0; i <= D53SkipDaysAfter && n - 1 - i >= 0; i++)
            if (hist[n - 1 - i] >= D53Threshold)
            {
                Print("IRB |D53 credit spread {0:F2}% ≥ {1:F2}% ({2} obs back) — skip",
                      hist[n - 1 - i], D53Threshold, i);
                return true;
            }
        return false;
    }

    private void ForceCloseAllBotPositionsAndOrders(string reason)
    {
        int closedPos = 0, cancelledOrd = 0;
        foreach (var pos in Positions.ToArray())
        {
            if (pos.Label != null && pos.Label.StartsWith("BST_"))
                { ClosePosition(pos); closedPos++; }
        }
        foreach (var ord in PendingOrders.ToArray())
        {
            if (ord.Label != null && ord.Label.StartsWith("BST_"))
                { CancelPendingOrder(ord); cancelledOrd++; }
        }
        if (closedPos > 0 || cancelledOrd > 0)
        {
            Print("IRB |D51 Force-closed {0} position(s), cancelled {1} order(s): {2}",
                  closedPos, cancelledOrd, reason);
            if (_isLive)
                SendAlert($"[{SymbolName}] D51 Force-Close",
                          $"Bot positions closed: {reason}");
        }
    }

    private void CheckD47Intraday()
    {
        if (_nasdaqM1Bars == null || _nasdaqM1Bars.Count < 2) return;
        int n = _nasdaqM1Bars.Count;
        var todayEET = BarToEET(_nasdaqM1Bars[n - 1].OpenTime).Date;

        double dayStartOpen = 0;
        double dayHigh = double.MinValue, dayLow = double.MaxValue;

        for (int i = n - 1; i >= 0; i--)
        {
            var t = BarToEET(_nasdaqM1Bars[i].OpenTime);
            if (t.Date < todayEET) break;
            if (_nasdaqM1Bars[i].High > dayHigh) dayHigh = _nasdaqM1Bars[i].High;
            if (_nasdaqM1Bars[i].Low  < dayLow)  dayLow  = _nasdaqM1Bars[i].Low;
            dayStartOpen = _nasdaqM1Bars[i].Open;
        }
        if (dayStartOpen <= 0 || dayHigh == double.MinValue) return;

        double currentClose = _nasdaqM1Bars[n - 2].Close;
        double drop;
        if (D47Measurement == 0)
            drop = (dayStartOpen - currentClose) / dayStartOpen * 100.0;
        else
            drop = (dayHigh - dayLow) / dayHigh * 100.0;

        if (drop >= D47DropPct)
        {
            _d47TrippedToday = true;
            Print("IRB |D47 Nasdaq intraday drop {0:F2}% ≥ {1:F1}% at {2:HH:mm} EET — day CANCELLED",
                  drop, D47DropPct, Server.Time);
            if (_isLive)
                SendAlert($"[{SymbolName}] D47 Nasdaq Drop",
                          $"Nasdaq dropped {drop:F1}% from day open. Zone cancelled.");
        }
    }

    private bool IsNasdaqDailyDropExceeded()
    {
        if (_d47DailyBars == null || _d47DailyBars.Count < 2)
        {
            AlertRuleDataMissing("D47 Nasdaq Drop",
                _d47DailyBars == null
                    ? $"D47Mode is {D47Mode} (active) but the daily bars for {D47Symbol} never " +
                      "loaded (see the earlier TryLoadDailyBars fault warning for the specific " +
                      "cause)."
                    : $"D47Mode is {D47Mode} (active) but only {_d47DailyBars.Count} daily " +
                      $"bar(s) are loaded for {D47Symbol}, fewer than the 2 minimum required.");
            return false;
        }
        int n = _d47DailyBars.Count;
        for (int i = 1; i <= D47SkipDaysAfter + 1 && n - i >= 0; i++)
        {
            var bar = _d47DailyBars[n - i];
            double drop;
            if (D47Measurement == 0)
                drop = bar.Open > 0 ? (bar.Open - bar.Close) / bar.Open * 100.0 : 0;
            else
                drop = bar.High > 0 ? (bar.High - bar.Low) / bar.High * 100.0 : 0;
            if (drop >= D47DropPct)
            {
                Print("IRB |D47 Nasdaq daily drop {0:F2}% ≥ {1:F1}% ({2} bar(s) ago) — skip",
                      drop, D47DropPct, i);
                return true;
            }
        }
        return false;
    }

    private bool IsD46Triggered()
    {
        if (_d46Bars == null || _d46Bars.Count < 2)
        {
            AlertRuleDataMissing("D46",
                _d46Bars == null
                    ? $"D46Mode is On but the daily bars for {D46Symbol} never loaded (see the " +
                      "earlier TryLoadDailyBars fault warning for the specific cause)."
                    : $"D46Mode is On but only {_d46Bars.Count} daily bar(s) are loaded for " +
                      $"{D46Symbol}, fewer than the 2 minimum required to evaluate.");
            return false;
        }
        int n = _d46Bars.Count;

        for (int i = 1; i <= D46SkipDaysAfter + 1 && n - i >= 0; i++)
        {
            double close = _d46Bars[n - i].Close;

            if (D46LevelEnabled == 1)
            {
                bool levelHit = D46LevelDirection == 0 ? close > D46LevelValue
                              : D46LevelDirection == 1 ? close < D46LevelValue
                              : false;
                if (levelHit)
                {
                    Print("IRB |D46-A level breach: {0} {1} {2:F2} ({3} bar(s) back) — skip",
                          D46Symbol, D46LevelDirection == 0 ? ">" : "<", D46LevelValue, i);
                    return true;
                }
            }

            if (D46MoveEnabled == 1)
            {
                int refIdx = n - i - D46MoveLookbackDays;
                if (refIdx >= 0)
                {
                    double refClose = _d46Bars[refIdx].Close;
                    if (refClose > 0)
                    {
                        double pct = (close - refClose) / refClose * 100.0;
                        bool moveHit = D46MoveDirection == 0 ? pct  >= D46MovePct
                                     : D46MoveDirection == 1 ? pct  <= -D46MovePct
                                     : Math.Abs(pct) >= D46MovePct;
                        if (moveHit)
                        {
                            Print("IRB |D46-B rapid move: {0} moved {1:+0.0;-0.0}% in {2}d (threshold {3:F1}%) ({4} bar(s) back) — skip",
                                  D46Symbol, pct, D46MoveLookbackDays, D46MovePct, i);
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    private bool IsDecFOMCDay3()
    {
        int yr = Server.Time.Year;
        string prefix = $"{yr}-12-";
        string decFomc = null;
        foreach (var d in _allFOMCDates)
        {
            if (d.StartsWith(prefix))
            {

                if (decFomc == null || string.Compare(d, decFomc) > 0)
                    decFomc = d;
            }
        }
        if (decFomc == null) return false;
        string day3 = TradingDayOffset(decFomc, +3);
        return !string.IsNullOrEmpty(day3) && dk() == day3;
    }

    private bool IsWithinBTCCrashWindow()
    {
        if (_btcBars == null || _btcBars.Count < D42SkipDaysAfterCrash + 2) return false;
        int total = _btcBars.Count;

        for (int i = 1; i <= D42SkipDaysAfterCrash; i++)
        {
            int idx = total - 1 - i;
            if (idx < 0) break;

            double dropPct;
            if (D42DropCalcMethod == 1)
            {
                if (_btcBars[idx].High <= 0) continue;
                dropPct = (_btcBars[idx].High - _btcBars[idx].Low)
                        / _btcBars[idx].High * 100.0;
            }
            else
            {
                if (_btcBars[idx].Open <= 0) continue;
                dropPct = (_btcBars[idx].Open - _btcBars[idx].Close)
                        / _btcBars[idx].Open * 100.0;
            }

            if (dropPct >= D42DropThresholdPct)
            {
                Print("IRB |D42 BTC {0:F1}% crash {1} day(s) ago (thr={2}% method={3})",
                      dropPct, i, D42DropThresholdPct, D42DropCalcMethod==1?"H-L":"O-C");
                return true;
            }
        }
        return false;
    }

    private int EETHoursOffset()
    {
        var t           = Server.Time;
        var springFwd   = LastSun(t.Year,  3).AddHours(2);
        var fallBack    = LastSun(t.Year, 10).AddHours(3);
        return (t >= springFwd && t < fallBack) ? 3 : 2;
    }

    private static DateTime LastSun(int y, int m)
    {
        var d = new DateTime(y, m, DateTime.DaysInMonth(y, m));
        while (d.DayOfWeek != DayOfWeek.Sunday) d = d.AddDays(-1);
        return d;
    }

    private static readonly Dictionary<string, int[]> _zoneOverrides =
        new Dictionary<string, int[]>
        { };

    private bool CheckZoneCoverage(int winStart, int winEnd)
    {

        if (MinZoneCoveragePct <= 0) return true;

        int expected = winEnd - winStart + 1;

        DateTime todayEET    = Server.Time.Date;
        int      totalBars   = 0;
        bool     hasStart    = false;
        bool     hasEnd      = false;

        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var  t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date < todayEET) break;

            int m = t.Hour * 60 + t.Minute;

            if (m < winStart || m > winEnd) continue;

            totalBars++;

            if (m <= winStart + 4) hasStart = true;
            if (m >= winEnd   - 4) hasEnd   = true;
        }

        double coveragePct = expected > 0 ? (double)totalBars / expected * 100.0 : 0;
        bool   countOk     = coveragePct >= MinZoneCoveragePct;

        if (!countOk)
        {
            Print("IRB | {0} | Zone coverage {1:F1}% < required {2}% ({3}/{4} bars) — skip day",
                  dk(), coveragePct, MinZoneCoveragePct, totalBars, expected);
            return false;
        }

        if (!hasStart)
        {
            Print("IRB | {0} | Zone has no bars in first 5 min of window ({1}:{2:00}–{3}:{4:00} EET) — skip day",
                  dk(), winStart / 60, winStart % 60, (winStart + 4) / 60, (winStart + 4) % 60);
            return false;
        }

        if (!hasEnd)
        {
            Print("IRB | {0} | Zone has no bars in last 5 min of window ({1}:{2:00}–{3}:{4:00} EET) — skip day",
                  dk(), (winEnd - 4) / 60, (winEnd - 4) % 60, winEnd / 60, winEnd % 60);
            return false;
        }

        return true;
    }

    private double GetHistoricalZoneRangePct(DateTime targetDateEET)
    {
        if (_zoneBars == null || _zoneBars.Count == 0) return -1;

        string targetKey = targetDateEET.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        int winStart, winEnd;
        if (targetKey == "2020-01-02")
        {
            winStart = Jan2StartHour * 60 + Jan2StartMin;
            winEnd   = Jan2EndHour   * 60 + Jan2EndMin;
        }
        else
        {
            int[] winArr = _zoneOverrides.ContainsKey(targetKey) ? _zoneOverrides[targetKey] : null;
            winStart = winArr != null ? winArr[0] : _zoneStartTotalMin;
            winEnd   = (winArr != null && winArr[1] >= 0) ? winArr[1] : _zoneEndTotalMin;
        }

        double high = double.MinValue, low = double.MaxValue, open = -1;
        int earliestMin = int.MaxValue;
        bool found = false;

        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date > targetDateEET) continue;
            if (t.Date < targetDateEET) break;
            int m = t.Hour * 60 + t.Minute;
            if (m < winStart || m > winEnd) continue;
            found = true;
            if (_zoneBars[i].High > high) high = _zoneBars[i].High;
            if (_zoneBars[i].Low  < low)  low  = _zoneBars[i].Low;

            if (m <= earliestMin) { earliestMin = m; open = _zoneBars[i].Open; }
        }

        if (!found || open <= 0 || high < low) return -1;
        return (high - low) / open * 100.0;
    }

    private double GetZoneHigh()
    {
        string today    = dk();
        int    winStart, winEnd;
        if (today == "2020-01-02")
        {
            winStart = Jan2StartHour * 60 + Jan2StartMin;
            winEnd   = Jan2EndHour   * 60 + Jan2EndMin;
        }
        else
        {
            int[]  winArr = _zoneOverrides.ContainsKey(today) ? _zoneOverrides[today] : null;
            winStart = winArr != null ? winArr[0] : _zoneStartTotalMin;
            winEnd   = (winArr != null && winArr[1] >= 0) ? winArr[1] : _zoneEndTotalMin;
        }
        DateTime todayEET = Server.Time.Date;
        double high = 0;
        DateTime zoneEarliest = DateTime.MaxValue;
        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date < todayEET) break;
            int m = t.Hour * 60 + t.Minute;
            if (m >= winStart && m <= winEnd)
            {
                if (t < zoneEarliest) zoneEarliest = t;
                if (_zoneBars[i].High > high) high = _zoneBars[i].High;
            }
        }

        if (zoneEarliest != DateTime.MaxValue) LogZoneFirstBar(zoneEarliest);
        return high;
    }

    private double GetZoneLow()
    {
        string today    = dk();
        int    winStart, winEnd;
        if (today == "2020-01-02")
        {
            winStart = Jan2StartHour * 60 + Jan2StartMin;
            winEnd   = Jan2EndHour   * 60 + Jan2EndMin;
        }
        else
        {
            int[]  winArr = _zoneOverrides.ContainsKey(today) ? _zoneOverrides[today] : null;
            winStart = winArr != null ? winArr[0] : _zoneStartTotalMin;
            winEnd   = (winArr != null && winArr[1] >= 0) ? winArr[1] : _zoneEndTotalMin;
        }
        DateTime todayEET = Server.Time.Date;
        double low = 0;
        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date < todayEET) break;
            int m = t.Hour * 60 + t.Minute;
            if (m >= winStart && m <= winEnd)
                if (_zoneBars[i].Low < low || low == 0) low = _zoneBars[i].Low;
        }
        return low;
    }

    private double GetZoneOpen()
    {
        string today    = dk();
        int    winStart, winEnd;
        if (today == "2020-01-02")
        {
            winStart = Jan2StartHour * 60 + Jan2StartMin;
            winEnd   = Jan2EndHour   * 60 + Jan2EndMin;
        }
        else
        {
            int[]  winArr = _zoneOverrides.ContainsKey(today) ? _zoneOverrides[today] : null;
            winStart = winArr != null ? winArr[0] : _zoneStartTotalMin;
            winEnd   = (winArr != null && winArr[1] >= 0) ? winArr[1] : _zoneEndTotalMin;
        }
        DateTime todayEET = Server.Time.Date;
        double open = 0;
        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date < todayEET) break;
            int m = t.Hour * 60 + t.Minute;
            if (m >= winStart && m <= winEnd)
                open = _zoneBars[i].Open;
        }
        return open;
    }

    private bool   _startupGuardBlocked = false;
    private string _startupGuardSummary = "";

    private List<string> StartupGuardProblems()
    {
        var p = new List<string>();
        int zs = ZoneStartHour * 60 + ZoneStartMin, ze = ZoneEndHour * 60 + ZoneEndMin;
        int pl = PlaceHour * 60 + PlaceMinute, cl = CloseHour * 60;
        string Hm(int h, int m) => h.ToString("D2", CultureInfo.InvariantCulture) + ":" + m.ToString("D2", CultureInfo.InvariantCulture);
        string N(double v) => v.ToString(CultureInfo.InvariantCulture);
        if (zs >= ze)
            p.Add($"the zone window must start before it ends (now {Hm(ZoneStartHour, ZoneStartMin)} - {Hm(ZoneEndHour, ZoneEndMin)})");
        if (pl <= ze)
            p.Add($"the order time must come after the zone end (now order time {Hm(PlaceHour, PlaceMinute)}, zone end {Hm(ZoneEndHour, ZoneEndMin)})");
        if (cl <= pl)
            p.Add($"the session close must come after the order time (now close {Hm(CloseHour, 0)}, order time {Hm(PlaceHour, PlaceMinute)})");
        if (RiskMode < 1 || RiskMode > 3)
            p.Add($"Risk Mode must be 1, 2 or 3 (now {RiskMode})");
        else if (RiskMode == 3 && !(MinNormalLots >= 1))
            p.Add($"with Risk Mode 3 the fixed lot size (Min Normal Lots Per Trade) must be at least 1 (now {N(MinNormalLots)})");
        else if (RiskMode != 3 && !(NormRisk > 0))
            p.Add($"Normal Risk $ must be above 0 (now {N(NormRisk)})");
        if (!(NormTPK > 0))
            p.Add($"Normal TP K must be above 0 (now {N(NormTPK)})");
        if (!(RecovTPK > 0))
            p.Add($"Recovery TP K must be above 0 (now {N(RecovTPK)})");
        if (RecovMultiplier < 1)
            p.Add($"the Recovery Multiplier must be at least 1 (now {RecovMultiplier}) - this bot has no recovery off switch");
        if (MaxRecovLots < 0)
            p.Add($"Max Recovery Lots Per Order cannot be negative (now {MaxRecovLots}; 0 = no cap)");
        return p;
    }

    private void RunStartupGuard()
    {
        var problems = StartupGuardProblems();
        _startupGuardBlocked = problems.Count > 0;
        if (!_startupGuardBlocked)
        {
            Print("IRB |START-UP GUARD: core settings OK (zone window, order time, session close, risk, take-profit factors, recovery multiplier)");
            return;
        }
        _startupGuardSummary = string.Join("; ", problems);
        Print("IRB |START-UP GUARD: {0} core setting problem(s) - THE BOT PLACES NO ORDERS until they are fixed and the bot is restarted:", problems.Count);
        foreach (var x in problems) Print("IRB |START-UP GUARD:   - {0}", x);
        SendAlert($"[{SymbolName}] START-UP GUARD - the bot places no orders",
                  "A core setting is blank or impossible, so the bot places no orders until it is fixed and the bot is restarted:\n- " +
                  string.Join("\n- ", problems));
    }

    protected override void OnStop()
    {

        if (KeepOpenTradeOnStop)
        {
            CancelAllPending();
            int left = 0;
            foreach (var p in Positions) if (p.SymbolName == SymbolName) left++;
            Print("IRB |STOP: pending orders cancelled; {0} open position(s) of {1} left at the broker under their own stop-loss and take-profit (Keep Open Trade When the Bot Is Stopped = On)", left, SymbolName);
            if (left > 0)
                SendAlert($"[{SymbolName}] Bot stopped - open trade left at the broker",
                          $"{left} open position(s) of {SymbolName} were left open under their own stop-loss and take-profit " +
                          "(Keep Open Trade When the Bot Is Stopped = On). Nothing manages them while the bot is stopped: no session close, no recovery.");
        }
        else
        {
            CloseAll(); CancelAllPending();
        }
        if (_isLive) PersistStateToDisk();

        if (_isLive) StopAlertSender();
    }

    private double? GetZoneRangePctForDate(string date)
    {
        if (_zoneBars == null || _zoneBars.Count == 0) return null;
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime targetDate)) return null;

        int winStart, winEnd;
        if (date == "2020-01-02")
        {
            winStart = Jan2StartHour * 60 + Jan2StartMin;
            winEnd   = Jan2EndHour   * 60 + Jan2EndMin;
        }
        else
        {
            int[] winArr = _zoneOverrides.ContainsKey(date) ? _zoneOverrides[date] : null;
            winStart = winArr != null ? winArr[0] : _zoneStartTotalMin;
            winEnd   = (winArr != null && winArr[1] >= 0) ? winArr[1] : _zoneEndTotalMin;
        }

        double open = 0, high = 0, low = 0;
        bool found = false;
        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date > targetDate) continue;
            if (t.Date < targetDate) break;
            int m = t.Hour * 60 + t.Minute;
            if (m >= winStart && m <= winEnd)
            {
                found = true;
                open = _zoneBars[i].Open;
                if (_zoneBars[i].High > high) high = _zoneBars[i].High;
                if (_zoneBars[i].Low < low || low == 0) low = _zoneBars[i].Low;
            }
        }
        if (!found || open <= 0) return null;
        return (high - low) / open * 100.0;
    }

    private static readonly HashSet<string> _d61PceDates = new HashSet<string>
    {
        "2020-01-31","2020-02-28","2020-03-27","2020-04-30","2020-05-29",
        "2020-06-26","2020-07-31","2020-08-28","2020-09-25","2020-10-30",
        "2020-11-25","2020-12-23","2021-01-29","2021-02-26","2021-03-26",
        "2021-04-30","2021-05-28","2021-06-25","2021-07-30","2021-08-27",
        "2021-09-30","2021-10-29","2021-11-24","2021-12-23",
        "2022-01-28","2022-02-25","2022-03-31","2022-04-29","2022-05-27",
        "2022-06-30","2022-07-29","2022-08-26","2022-09-30","2022-10-28",
        "2022-11-30","2022-12-23","2023-01-27","2023-02-24","2023-03-31",
        "2023-04-28","2023-05-26","2023-06-30","2023-07-28","2023-08-31",
        "2023-09-29","2023-10-27","2023-11-30","2023-12-22","2024-01-26",
        "2024-02-29","2024-03-29","2024-04-26","2024-05-31","2024-06-28",
        "2024-07-26","2024-08-30","2024-09-27",
    };

    private string D61ResolveUpcomingPCEDate(string today)
    {
        var todayDt = DateTime.ParseExact(today, "yyyy-MM-dd", null);

        var sourceSet = (D61PCEDateSource == 1) ? _livePCEDates : _d61PceDates;

        string best = null;
        foreach (var d in sourceSet)
        {
            var dDt = DateTime.ParseExact(d, "yyyy-MM-dd", null);
            if (dDt >= todayDt && (dDt - todayDt).TotalDays <= 45)
                if (best == null || string.Compare(d, best, StringComparison.Ordinal) < 0)
                    best = d;
        }
        if (best != null) return best;

        var lastDay = new DateTime(todayDt.Year, todayDt.Month,
                          DateTime.DaysInMonth(todayDt.Year, todayDt.Month));
        while (lastDay.DayOfWeek == DayOfWeek.Saturday || lastDay.DayOfWeek == DayOfWeek.Sunday)
            lastDay = lastDay.AddDays(-1);
        return lastDay.ToString("yyyy-MM-dd");
    }

    private (string date, double surprise)? D61MostRecentCPISurprise(string before)
    {

        var liveSource = (D61CPIConvention == 1) ? _liveCPISurpriseYoY : _liveCPISurpriseMoM;
        var hardcodedSource = (D61CPIConvention == 1) ? _hardcodedCPISurpriseYoY : _hardcodedCPISurpriseMoM;
        string bestDate = null; double bestVal = 0;
        foreach (var kv in hardcodedSource)
            if (string.Compare(kv.Key, before, StringComparison.Ordinal) < 0 &&
                (bestDate == null || string.Compare(kv.Key, bestDate, StringComparison.Ordinal) > 0))
            { bestDate = kv.Key; bestVal = kv.Value; }
        foreach (var kv in liveSource)
            if (string.Compare(kv.Key, before, StringComparison.Ordinal) < 0 &&
                (bestDate == null || string.Compare(kv.Key, bestDate, StringComparison.Ordinal) > 0))
            { bestDate = kv.Key; bestVal = kv.Value; }
        return bestDate != null ? (bestDate, bestVal) : ((string, double)?)null;
    }

    private (string date, double mom)? D61MostRecentPPI(string before)
    {
        if (!_fredHistory.ContainsKey("PPIFID") || !_fredHistoryDates.ContainsKey("PPIFID"))
            return null;
        var vals  = _fredHistory["PPIFID"];
        var dates = _fredHistoryDates["PPIFID"];
        if (vals.Count != dates.Count || vals.Count < 2) return null;

        int bestIdx = -1;
        for (int i = 0; i < dates.Count; i++)
            if (string.Compare(dates[i], before, StringComparison.Ordinal) < 0)
                bestIdx = i;
        if (bestIdx < 1) return null;

        double mom = vals[bestIdx - 1] != 0
            ? (vals[bestIdx] - vals[bestIdx - 1]) / vals[bestIdx - 1] * 100.0 : 0;
        return (dates[bestIdx], mom);
    }

    private double? D61NeutralRateAsOf(string before)
    {
        if (!_fredHistory.ContainsKey("NEUTRAL") || !_fredHistoryDates.ContainsKey("NEUTRAL"))
            return null;
        var vals  = _fredHistory["NEUTRAL"];
        var dates = _fredHistoryDates["NEUTRAL"];
        if (vals.Count != dates.Count || vals.Count < 1) return null;

        int bestIdx = -1;
        for (int i = 0; i < dates.Count; i++)
            if (string.Compare(dates[i], before, StringComparison.Ordinal) <= 0)
                bestIdx = i;
        if (bestIdx < 0) bestIdx = 0;
        return vals[bestIdx];
    }

    private double? D61CurrentFedFundsRate()
    {
        if (!_fredHistory.ContainsKey("FEDFUNDS") || _fredHistory["FEDFUNDS"].Count == 0)
            return null;
        return _fredHistory["FEDFUNDS"][_fredHistory["FEDFUNDS"].Count - 1];
    }

    private bool IsD61Triggered()
    {
        if (D61Mode != 1) return false;
        string today = dk();
        string pce   = D61ResolveUpcomingPCEDate(today);
        if (pce == null) return false;

        string t1 = TradingDayOffset(pce, -1);
        string t2 = TradingDayOffset(pce, -2);
        bool isT2 = (today == t2);
        bool isT1 = (today == t1 && D61SkipDays >= 2);
        if (!isT2 && !isT1) return false;

        var cpi = D61MostRecentCPISurprise(t2);
        var ppi = D61MostRecentPPI(t2);
        var fed = D61CurrentFedFundsRate();
        var neutral = D61NeutralRateAsOf(t2);
        if (cpi == null || ppi == null || fed == null || neutral == null)
        {
            var missingParts = new List<string>();
            if (cpi == null)     missingParts.Add("CPI surprise (Finnhub calendar)");
            if (ppi == null)     missingParts.Add("PPI (FRED PPIFID)");
            if (fed == null)     missingParts.Add("Fed Funds Rate (FRED DFEDTARU)");
            if (neutral == null) missingParts.Add("FOMC neutral rate (FRED FEDTARMDLR)");
            string whichDay = isT2 ? "T-2" : "T-1";
            AlertRuleDataMissing("D61 Triple Confirmation",
                $"today ({today}) is {whichDay} before an upcoming PCE release " +
                $"({pce}) — D61 is actively trying to evaluate, but the following required " +
                $"input(s) could not be resolved: {string.Join(", ", missingParts)}.");
            return false;
        }

        bool c1 = cpi.Value.surprise >= D61CPISurpriseThreshold;
        bool c2 = ppi.Value.mom      >= D61PPIThreshold;
        double gap = fed.Value - neutral.Value;
        bool c3 = gap >= D61FedNeutralGapThreshold;

        if (c1 && c2 && c3)
        {
            string pceSrc = (D61PCEDateSource == 1) ? "live-Finnhub" : "hardcoded";
            Print("IRB |D61 TRIPLE CONFIRMATION: PCE={0} [src={1}] CPI({2})={3:+F2}pp PPI({4})={5:+F2}% " +
                  "Fed={6:F2}% Neutral={7:F2}% Gap={8:+F2}pp — skip",
                  pce, pceSrc, cpi.Value.date, cpi.Value.surprise, ppi.Value.date, ppi.Value.mom,
                  fed.Value, neutral.Value, gap);
            return true;
        }
        return false;
    }

    private string DescribeFinnhubFetchFailure(Exception ex)
    {
        string baseMsg = ex.Message;
        if (baseMsg.IndexOf("403", StringComparison.Ordinal) >= 0)
        {
            return baseMsg + " — IMPORTANT: a 403 here specifically means Finnhub has denied " +
                   "access to this endpoint for the current API key, not a transient network " +
                   "issue. Finnhub restricts historical stock candle data — the exact endpoint " +
                   "every Finnhub-based fallback in this bot uses — to paid plans. If this key is " +
                   "on Finnhub's free tier, this fallback will not work no matter how many times " +
                   "it retries; upgrading the Finnhub plan (or removing reliance on this fallback) " +
                   "is the only fix.";
        }
        return baseMsg;
    }

    private async System.Threading.Tasks.Task FetchD60Candles()
    {
        if (D60Mode != 1 || string.IsNullOrEmpty(FinnhubApiKey) ||
            string.IsNullOrEmpty(D60Symbol)) return;
        try
        {
            long from = new DateTimeOffset(DateTime.UtcNow.AddYears(-5))
                            .ToUnixTimeSeconds();
            long to   = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
            string url = $"https://finnhub.io/api/v1/stock/candle" +
                         $"?symbol={D60Symbol}&resolution=D" +
                         $"&from={from}&to={to}&token={FinnhubApiKey}";

            using var http   = new System.Net.Http.HttpClient();
            http.Timeout     = TimeSpan.FromSeconds(15);
            string json      = await http.GetStringAsync(url);

            var closes = ParseJsonDoubleArray(json, "\"c\"");
            var highs  = ParseJsonDoubleArray(json, "\"h\"");
            var lows   = ParseJsonDoubleArray(json, "\"l\"");
            var opens  = ParseJsonDoubleArray(json, "\"o\"");
            var times  = ParseJsonDoubleArray(json, "\"t\"");

            if (closes == null || times == null || closes.Count != times.Count)
            {
                Print("IRB |D60 Finnhub candle parse failed for {0}", D60Symbol);
                if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D60TwelveDataSymbol))
                    AlertRuleDataMissing("D60 Regional Banking Crash",
                        $"D60Mode is On but the Finnhub candle response for {D60Symbol} failed to " +
                        "parse (missing or mismatched close/time arrays) — D60 will not fire until " +
                        "this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d60Candles.Clear();
            for (int i = 0; i < times.Count; i++)
            {
                string ds = DateTimeOffset.FromUnixTimeSeconds((long)times[i])
                                .UtcDateTime.ToString("yyyy-MM-dd");
                double o  = opens  != null && i < opens.Count  ? opens[i]  : 0;
                double h  = highs  != null && i < highs.Count  ? highs[i]  : 0;
                double l  = lows   != null && i < lows.Count   ? lows[i]   : 0;
                double c  = closes[i];
                _d60Candles[ds] = (o, h, l, c);
            }
            _d60DataLoaded = true;
            Print("IRB |D60 loaded {0} daily candles for {1} (latest: {2})",
                  _d60Candles.Count, D60Symbol,
                  _d60Candles.Count > 0 ? _d60Candles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D60 Finnhub candle fetch failed for {0}: {1}", D60Symbol, ex.Message);
            _d60DataLoaded = false;
            if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D60TwelveDataSymbol))
                AlertRuleDataMissing("D60 Regional Banking Crash",
                    $"D60Mode is On but the Finnhub fetch for {D60Symbol} threw an exception: " +
                    $"{DescribeFinnhubFetchFailure(ex)}. D60 will not fire until this resolves at " +
                    "the next OnStart or daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD60TwelveDataCandles()
    {
        if (D60Mode != 1 || string.IsNullOrEmpty(TwelveDataApiKey) ||
            string.IsNullOrEmpty(D60TwelveDataSymbol)) return;
        try
        {
            string startDate = DateTime.UtcNow.AddYears(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string endDate   = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string url = $"https://api.twelvedata.com/time_series" +
                         $"?symbol={D60TwelveDataSymbol}&interval=1day" +
                         $"&start_date={startDate}&end_date={endDate}&apikey={TwelveDataApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout   = TimeSpan.FromSeconds(15);
            string json    = await http.GetStringAsync(url);

            string status = ParseTwelveDataStatus(json);
            var values = ParseTwelveDataValues(json);

            if (status != "ok" || values.Count == 0)
            {
                Print("IRB |D60 Twelve Data candle parse failed for {0} (status: {1})",
                      D60TwelveDataSymbol, status ?? "(unparsed)");
                AlertRuleDataMissing("D60 Regional Banking Crash",
                    $"D60Mode is On but the broker symbol ({D60Symbol}), Finnhub, AND the Twelve " +
                    $"Data fallback ({D60TwelveDataSymbol}, status: {status ?? "unparsed"}) have all " +
                    "failed. D60 will not fire until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d60TwelveDataCandles.Clear();
            foreach (var v in values)
            {
                _d60TwelveDataCandles[v.date] = (v.o, v.h, v.l, v.c);
                _d60Candles[v.date] = (v.o, v.h, v.l, v.c);
            }
            _d60TwelveDataLoaded = true;
            _d60DataLoaded = true;
            Print("IRB |D60 loaded {0} daily candles for {1} via Twelve Data fallback (latest: {2})",
                  _d60TwelveDataCandles.Count, D60TwelveDataSymbol,
                  _d60TwelveDataCandles.Count > 0 ? _d60TwelveDataCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D60 Twelve Data fallback fetch failed for {0}: {1}", D60TwelveDataSymbol, ex.Message);
            _d60TwelveDataLoaded = false;
            AlertRuleDataMissing("D60 Regional Banking Crash",
                $"D60Mode is On but the broker symbol ({D60Symbol}), Finnhub, AND the Twelve Data " +
                $"fallback fetch for {D60TwelveDataSymbol} all failed — Twelve Data threw: " +
                $"{ex.Message}. D60 will not fire until this resolves at the next OnStart or daily rollover.");
        }
    }

    private string DescribeD65ActiveFeatures()
    {
        bool skipOn   = D65LargeMoveSkipMode == 1;
        bool noticeOn = XLVMoveNoticeMode == 1;
        if (skipOn && noticeOn) return "D65's skip rule AND the standalone XLV Move Notice are both On";
        if (skipOn)             return "D65's skip rule is On";
        if (noticeOn)           return "the standalone XLV Move Notice is On";
        return "a D65/XLV data fetch was attempted";
    }

    private async System.Threading.Tasks.Task FetchD65FinnhubCandles()
    {
        if ((D65LargeMoveSkipMode != 1 && XLVMoveNoticeMode != 1) ||
            string.IsNullOrEmpty(FinnhubApiKey) || string.IsNullOrEmpty(D65FinnhubSymbol)) return;
        try
        {
            long from = new DateTimeOffset(DateTime.UtcNow.AddYears(-5))
                            .ToUnixTimeSeconds();
            long to   = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
            string url = $"https://finnhub.io/api/v1/stock/candle" +
                         $"?symbol={D65FinnhubSymbol}&resolution=D" +
                         $"&from={from}&to={to}&token={FinnhubApiKey}";

            using var http   = new System.Net.Http.HttpClient();
            http.Timeout     = TimeSpan.FromSeconds(15);
            string json      = await http.GetStringAsync(url);

            var closes = ParseJsonDoubleArray(json, "\"c\"");
            var highs  = ParseJsonDoubleArray(json, "\"h\"");
            var lows   = ParseJsonDoubleArray(json, "\"l\"");
            var opens  = ParseJsonDoubleArray(json, "\"o\"");
            var times  = ParseJsonDoubleArray(json, "\"t\"");

            if (closes == null || times == null || closes.Count != times.Count)
            {
                Print("IRB |D65 Finnhub candle parse failed for {0}", D65FinnhubSymbol);
                string activeFeatures = DescribeD65ActiveFeatures();
                if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D65TwelveDataSymbol))
                    AlertRuleDataMissing("D65 / XLV Move Notice — Health-Care ETF (XLV)",
                        $"{activeFeatures} but BOTH the broker symbol ({D65Symbol}) AND the Finnhub " +
                        $"candle response for {D65FinnhubSymbol} failed to parse — neither will " +
                        "produce a result until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d65FinnhubCandles.Clear();
            for (int i = 0; i < times.Count; i++)
            {
                string ds = DateTimeOffset.FromUnixTimeSeconds((long)times[i])
                                .UtcDateTime.ToString("yyyy-MM-dd");
                double o  = opens  != null && i < opens.Count  ? opens[i]  : 0;
                double h  = highs  != null && i < highs.Count  ? highs[i]  : 0;
                double l  = lows   != null && i < lows.Count   ? lows[i]   : 0;
                double c  = closes[i];
                _d65FinnhubCandles[ds] = (o, h, l, c);
            }
            _d65FinnhubDataLoaded = true;
            Print("IRB |D65 loaded {0} daily candles for {1} via Finnhub fallback (latest: {2})",
                  _d65FinnhubCandles.Count, D65FinnhubSymbol,
                  _d65FinnhubCandles.Count > 0 ? _d65FinnhubCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D65 Finnhub fallback fetch failed for {0}: {1}", D65FinnhubSymbol, ex.Message);
            _d65FinnhubDataLoaded = false;
            string activeFeatures = DescribeD65ActiveFeatures();
            if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D65TwelveDataSymbol))
                AlertRuleDataMissing("D65 / XLV Move Notice — Health-Care ETF (XLV)",
                    $"{activeFeatures} but the broker symbol ({D65Symbol}) was unavailable AND the " +
                    $"Finnhub fallback fetch threw an exception: {DescribeFinnhubFetchFailure(ex)}. " +
                    "Neither will produce a result until this resolves at the next OnStart or daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD65TwelveDataCandles()
    {
        if ((D65LargeMoveSkipMode != 1 && XLVMoveNoticeMode != 1) ||
            string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D65TwelveDataSymbol)) return;
        try
        {
            string startDate = DateTime.UtcNow.AddYears(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string endDate   = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string url = $"https://api.twelvedata.com/time_series" +
                         $"?symbol={D65TwelveDataSymbol}&interval=1day" +
                         $"&start_date={startDate}&end_date={endDate}&apikey={TwelveDataApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout   = TimeSpan.FromSeconds(15);
            string json    = await http.GetStringAsync(url);

            string status = ParseTwelveDataStatus(json);
            var values = ParseTwelveDataValues(json);
            string activeFeatures = DescribeD65ActiveFeatures();

            if (status != "ok" || values.Count == 0)
            {
                Print("IRB |D65 Twelve Data candle parse failed for {0} (status: {1})",
                      D65TwelveDataSymbol, status ?? "(unparsed)");
                AlertRuleDataMissing("D65 / XLV Move Notice — Health-Care ETF (XLV)",
                    $"{activeFeatures} but the broker symbol ({D65Symbol}), Finnhub, AND the " +
                    $"Twelve Data fallback ({D65TwelveDataSymbol}, status: {status ?? "unparsed"}) " +
                    "have all failed. None will produce a result until this resolves at the next " +
                    "OnStart or daily rollover.");
                return;
            }

            _d65TwelveDataCandles.Clear();
            foreach (var v in values)
                _d65TwelveDataCandles[v.date] = (v.o, v.h, v.l, v.c);
            _d65TwelveDataLoaded = true;
            Print("IRB |D65 loaded {0} daily candles for {1} via Twelve Data fallback (latest: {2})",
                  _d65TwelveDataCandles.Count, D65TwelveDataSymbol,
                  _d65TwelveDataCandles.Count > 0 ? _d65TwelveDataCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D65 Twelve Data fallback fetch failed for {0}: {1}", D65TwelveDataSymbol, ex.Message);
            _d65TwelveDataLoaded = false;
            string activeFeatures = DescribeD65ActiveFeatures();
            AlertRuleDataMissing("D65 / XLV Move Notice — Health-Care ETF (XLV)",
                $"{activeFeatures} but the broker symbol ({D65Symbol}), Finnhub, AND the Twelve " +
                $"Data fallback fetch for {D65TwelveDataSymbol} all failed — Twelve Data threw: " +
                $"{ex.Message}. None will produce a result until this resolves at the next OnStart " +
                "or daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD94FinnhubCandles()
    {
        if (D94UtilitiesStressGuardMode != 1 ||
            string.IsNullOrEmpty(FinnhubApiKey) || string.IsNullOrEmpty(D94FinnhubSymbol)) return;
        try
        {
            long from = new DateTimeOffset(DateTime.UtcNow.AddYears(-5)).ToUnixTimeSeconds();
            long to   = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
            string url = $"https://finnhub.io/api/v1/stock/candle" +
                         $"?symbol={D94FinnhubSymbol}&resolution=D" +
                         $"&from={from}&to={to}&token={FinnhubApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout    = TimeSpan.FromSeconds(15);
            string json     = await http.GetStringAsync(url);

            var closes = ParseJsonDoubleArray(json, "\"c\"");
            var highs  = ParseJsonDoubleArray(json, "\"h\"");
            var lows   = ParseJsonDoubleArray(json, "\"l\"");
            var opens  = ParseJsonDoubleArray(json, "\"o\"");
            var times  = ParseJsonDoubleArray(json, "\"t\"");

            if (closes == null || times == null || closes.Count != times.Count)
            {
                Print("IRB |D94 Finnhub candle parse failed for {0}", D94FinnhubSymbol);
                if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D94TwelveDataSymbol))
                    AlertRuleDataMissing("D94 Utilities Stress Guard",
                        $"D94 is On but BOTH the broker symbol ({D94Symbol}) AND the Finnhub " +
                        $"candle response for {D94FinnhubSymbol} failed to parse — D94 cannot " +
                        "evaluate until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d94FinnhubCandles.Clear();
            for (int i = 0; i < times.Count; i++)
            {
                string ds = DateTimeOffset.FromUnixTimeSeconds((long)times[i])
                                .UtcDateTime.ToString("yyyy-MM-dd");
                double o = opens != null && i < opens.Count ? opens[i] : 0;
                double h = highs != null && i < highs.Count ? highs[i] : 0;
                double l = lows  != null && i < lows.Count  ? lows[i]  : 0;
                double c = closes[i];
                _d94FinnhubCandles[ds] = (o, h, l, c);
            }
            _d94FinnhubDataLoaded = true;
            Print("IRB |D94 loaded {0} daily candles for {1} via Finnhub fallback (latest: {2})",
                  _d94FinnhubCandles.Count, D94FinnhubSymbol,
                  _d94FinnhubCandles.Count > 0 ? _d94FinnhubCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D94 Finnhub fallback fetch failed for {0}: {1}", D94FinnhubSymbol, ex.Message);
            _d94FinnhubDataLoaded = false;
            if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D94TwelveDataSymbol))
                AlertRuleDataMissing("D94 Utilities Stress Guard",
                    $"D94 is On but the broker symbol ({D94Symbol}) was unavailable AND the " +
                    $"Finnhub fallback fetch threw an exception: {DescribeFinnhubFetchFailure(ex)}. " +
                    "D94 cannot evaluate until this resolves at the next OnStart or daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD94TwelveDataCandles()
    {
        if (D94UtilitiesStressGuardMode != 1 ||
            string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D94TwelveDataSymbol)) return;
        try
        {
            string startDate = DateTime.UtcNow.AddYears(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string endDate   = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string url = $"https://api.twelvedata.com/time_series" +
                         $"?symbol={D94TwelveDataSymbol}&interval=1day" +
                         $"&start_date={startDate}&end_date={endDate}&apikey={TwelveDataApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout   = TimeSpan.FromSeconds(15);
            string json    = await http.GetStringAsync(url);

            string status = ParseTwelveDataStatus(json);
            var values = ParseTwelveDataValues(json);

            if (status != "ok" || values.Count == 0)
            {
                Print("IRB |D94 Twelve Data candle parse failed for {0} (status: {1})",
                      D94TwelveDataSymbol, status ?? "(unparsed)");
                AlertRuleDataMissing("D94 Utilities Stress Guard",
                    $"D94 is On but the broker symbol ({D94Symbol}), Finnhub, AND the Twelve Data " +
                    $"fallback ({D94TwelveDataSymbol}, status: {status ?? "unparsed"}) have all " +
                    "failed. D94 cannot evaluate until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d94TwelveDataCandles.Clear();
            foreach (var v in values)
                _d94TwelveDataCandles[v.date] = (v.o, v.h, v.l, v.c);
            _d94TwelveDataLoaded = true;
            Print("IRB |D94 loaded {0} daily candles for {1} via Twelve Data fallback (latest: {2})",
                  _d94TwelveDataCandles.Count, D94TwelveDataSymbol,
                  _d94TwelveDataCandles.Count > 0 ? _d94TwelveDataCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D94 Twelve Data fallback fetch failed for {0}: {1}", D94TwelveDataSymbol, ex.Message);
            _d94TwelveDataLoaded = false;
            AlertRuleDataMissing("D94 Utilities Stress Guard",
                $"D94 is On but the broker symbol ({D94Symbol}), Finnhub, AND the Twelve Data " +
                $"fallback fetch for {D94TwelveDataSymbol} all failed — Twelve Data threw: " +
                $"{ex.Message}. D94 cannot evaluate until this resolves at the next OnStart or " +
                "daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD100FinnhubCandles()
    {
        if (D100FinancialsBreakoutMode != 1 ||
            string.IsNullOrEmpty(FinnhubApiKey) || string.IsNullOrEmpty(D100FinnhubSymbol)) return;
        try
        {
            long from = new DateTimeOffset(DateTime.UtcNow.AddYears(-5)).ToUnixTimeSeconds();
            long to   = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
            string url = $"https://finnhub.io/api/v1/stock/candle" +
                         $"?symbol={D100FinnhubSymbol}&resolution=D" +
                         $"&from={from}&to={to}&token={FinnhubApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout    = TimeSpan.FromSeconds(15);
            string json     = await http.GetStringAsync(url);

            var closes = ParseJsonDoubleArray(json, "\"c\"");
            var highs  = ParseJsonDoubleArray(json, "\"h\"");
            var lows   = ParseJsonDoubleArray(json, "\"l\"");
            var opens  = ParseJsonDoubleArray(json, "\"o\"");
            var times  = ParseJsonDoubleArray(json, "\"t\"");

            if (closes == null || times == null || closes.Count != times.Count)
            {
                Print("IRB |D100 Finnhub candle parse failed for {0}", D100FinnhubSymbol);
                if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D100TwelveDataSymbol))
                    AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                        $"D100 is On but BOTH the broker symbol ({D100Symbol}) AND the Finnhub " +
                        $"candle response for {D100FinnhubSymbol} failed to parse — D100 cannot " +
                        "evaluate until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d100FinnhubCandles.Clear();
            for (int i = 0; i < times.Count; i++)
            {
                string ds = DateTimeOffset.FromUnixTimeSeconds((long)times[i])
                                .UtcDateTime.ToString("yyyy-MM-dd");
                double o = opens != null && i < opens.Count ? opens[i] : 0;
                double h = highs != null && i < highs.Count ? highs[i] : 0;
                double l = lows  != null && i < lows.Count  ? lows[i]  : 0;
                double c = closes[i];
                _d100FinnhubCandles[ds] = (o, h, l, c);
            }
            _d100FinnhubDataLoaded = true;
            Print("IRB |D100 loaded {0} daily candles for {1} via Finnhub fallback (latest: {2})",
                  _d100FinnhubCandles.Count, D100FinnhubSymbol,
                  _d100FinnhubCandles.Count > 0 ? _d100FinnhubCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D100 Finnhub fallback fetch failed for {0}: {1}", D100FinnhubSymbol, ex.Message);
            _d100FinnhubDataLoaded = false;
            if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D100TwelveDataSymbol))
                AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                    $"D100 is On but the broker symbol ({D100Symbol}) was unavailable AND the " +
                    $"Finnhub fallback fetch threw an exception: {DescribeFinnhubFetchFailure(ex)}. " +
                    "D100 cannot evaluate until this resolves at the next OnStart or daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD100TwelveDataCandles()
    {
        if (D100FinancialsBreakoutMode != 1 ||
            string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(D100TwelveDataSymbol)) return;
        try
        {
            string startDate = DateTime.UtcNow.AddYears(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string endDate   = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string url = $"https://api.twelvedata.com/time_series" +
                         $"?symbol={D100TwelveDataSymbol}&interval=1day" +
                         $"&start_date={startDate}&end_date={endDate}&apikey={TwelveDataApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout   = TimeSpan.FromSeconds(15);
            string json    = await http.GetStringAsync(url);

            string status = ParseTwelveDataStatus(json);
            var values = ParseTwelveDataValues(json);

            if (status != "ok" || values.Count == 0)
            {
                Print("IRB |D100 Twelve Data candle parse failed for {0} (status: {1})",
                      D100TwelveDataSymbol, status ?? "(unparsed)");
                AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                    $"D100 is On but the broker symbol ({D100Symbol}), Finnhub, AND the Twelve Data " +
                    $"fallback ({D100TwelveDataSymbol}, status: {status ?? "unparsed"}) have all " +
                    "failed. D100 cannot evaluate until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _d100TwelveDataCandles.Clear();
            foreach (var v in values)
                _d100TwelveDataCandles[v.date] = (v.o, v.h, v.l, v.c);
            _d100TwelveDataLoaded = true;
            Print("IRB |D100 loaded {0} daily candles for {1} via Twelve Data fallback (latest: {2})",
                  _d100TwelveDataCandles.Count, D100TwelveDataSymbol,
                  _d100TwelveDataCandles.Count > 0 ? _d100TwelveDataCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D100 Twelve Data fallback fetch failed for {0}: {1}", D100TwelveDataSymbol, ex.Message);
            _d100TwelveDataLoaded = false;
            AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                $"D100 is On but the broker symbol ({D100Symbol}), Finnhub, AND the Twelve Data " +
                $"fallback fetch for {D100TwelveDataSymbol} all failed — Twelve Data threw: " +
                $"{ex.Message}. D100 cannot evaluate until this resolves at the next OnStart or " +
                "daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD85SectorData()
    {
        if (D85SectorRotationMode != 1 || string.IsNullOrEmpty(TwelveDataApiKey) ||
            string.IsNullOrEmpty(D85SectorSymbols)) return;

        var symbols = D85SectorSymbols.Split(',')
            .Select(s => s.Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
        if (symbols.Count == 0) return;

        string startDate = DateTime.UtcNow.AddYears(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string endDate   = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        const int callsPerBatch = 5;
        const int batchPauseMs  = 60000;
        int callsThisBatch = 0;
        int symbolsLoaded  = 0;

        var localResults = new Dictionary<string, Dictionary<string, double>>();

        foreach (var sym in symbols)
        {
            try
            {
                string url = $"https://api.twelvedata.com/time_series" +
                             $"?symbol={sym}&interval=1day" +
                             $"&start_date={startDate}&end_date={endDate}&apikey={TwelveDataApiKey}";

                using var http = new System.Net.Http.HttpClient();
                http.Timeout   = TimeSpan.FromSeconds(15);
                string json    = await http.GetStringAsync(url);

                string status = ParseTwelveDataStatus(json);
                var values = ParseTwelveDataValues(json);

                if (status == "ok" && values.Count > 0)
                {
                    var closesForSymbol = new Dictionary<string, double>();
                    foreach (var v in values) closesForSymbol[v.date] = v.c;
                    localResults[sym] = closesForSymbol;
                    symbolsLoaded++;
                    Print("IRB |D85: loaded {0} daily closes for {1}", closesForSymbol.Count, sym);
                }
                else
                {
                    Print("IRB |D85: fetch for {0} returned status '{1}', 0 usable rows",
                          sym, status ?? "(unparsed)");
                }
            }
            catch (Exception ex)
            {
                Print("IRB |D85: fetch FAILED for {0} — {1}", sym, ex.Message);
            }

            callsThisBatch++;
            if (callsThisBatch >= callsPerBatch)
            {
                await System.Threading.Tasks.Task.Delay(batchPauseMs);
                callsThisBatch = 0;
            }
        }

        bool loadedOk = symbolsLoaded >= symbols.Count - 1;
        if (loadedOk)
        {

            _d85SectorCloses = localResults;
        }
        _d85DataLoaded = loadedOk;
        if (!_d85DataLoaded)
        {
            AlertRuleDataMissing("D85 Sector Rotation + VIX Guard",
                $"Only {symbolsLoaded} of {symbols.Count} configured sector symbols loaded " +
                "successfully via Twelve Data — D85 needs nearly all 11 to compute a meaningful " +
                "dispersion measure and will not fire until this resolves at the next OnStart or " +
                "daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD23FinnhubCandles()
    {
        if ((NasdaqCorrectionSkipMode <= 0 && NasdaqDropEnabled <= 0) ||
            string.IsNullOrEmpty(FinnhubApiKey) || string.IsNullOrEmpty(NasdaqFinnhubSymbol)) return;
        try
        {
            long from = new DateTimeOffset(DateTime.UtcNow.AddYears(-5))
                            .ToUnixTimeSeconds();
            long to   = new DateTimeOffset(DateTime.UtcNow).ToUnixTimeSeconds();
            string url = $"https://finnhub.io/api/v1/stock/candle" +
                         $"?symbol={NasdaqFinnhubSymbol}&resolution=D" +
                         $"&from={from}&to={to}&token={FinnhubApiKey}";

            using var http   = new System.Net.Http.HttpClient();
            http.Timeout     = TimeSpan.FromSeconds(15);
            string json      = await http.GetStringAsync(url);

            var closes = ParseJsonDoubleArray(json, "\"c\"");
            var highs  = ParseJsonDoubleArray(json, "\"h\"");
            var lows   = ParseJsonDoubleArray(json, "\"l\"");
            var opens  = ParseJsonDoubleArray(json, "\"o\"");
            var times  = ParseJsonDoubleArray(json, "\"t\"");

            if (closes == null || times == null || closes.Count != times.Count)
            {
                Print("IRB |D23/D31 Finnhub candle parse failed for {0}", NasdaqFinnhubSymbol);
                AlertRuleDataMissing("D23/D31 Nasdaq Correction",
                    $"D23/D31 is active but BOTH the broker symbol ({NasdaqSymbol}) AND the " +
                    $"Finnhub candle response for {NasdaqFinnhubSymbol} failed to parse — " +
                    "neither will produce a result until this resolves at the next OnStart or " +
                    "daily rollover.");
                return;
            }

            _nasdaqFinnhubCandles.Clear();
            for (int i = 0; i < times.Count; i++)
            {
                string ds = DateTimeOffset.FromUnixTimeSeconds((long)times[i])
                                .UtcDateTime.ToString("yyyy-MM-dd");
                double o  = opens  != null && i < opens.Count  ? opens[i]  : 0;
                double h  = highs  != null && i < highs.Count  ? highs[i]  : 0;
                double l  = lows   != null && i < lows.Count   ? lows[i]   : 0;
                double c  = closes[i];
                _nasdaqFinnhubCandles[ds] = (o, h, l, c);
            }
            _nasdaqFinnhubDataLoaded = true;
            Print("IRB |D23/D31 loaded {0} daily candles for {1} via Finnhub fallback (latest: {2})",
                  _nasdaqFinnhubCandles.Count, NasdaqFinnhubSymbol,
                  _nasdaqFinnhubCandles.Count > 0 ? _nasdaqFinnhubCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D23/D31 Finnhub fallback fetch failed for {0}: {1}", NasdaqFinnhubSymbol, ex.Message);
            _nasdaqFinnhubDataLoaded = false;

            if (string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(NasdaqTwelveDataSymbol))
                AlertRuleDataMissing("D23/D31 Nasdaq Correction",
                    $"D23/D31 is active but the broker symbol ({NasdaqSymbol}) was unavailable AND " +
                    $"the Finnhub fallback fetch threw an exception: {DescribeFinnhubFetchFailure(ex)}. " +
                    "Neither will produce a result until this resolves at the next OnStart or daily rollover.");
        }
    }

    private async System.Threading.Tasks.Task FetchD23TwelveDataCandles()
    {
        if ((NasdaqCorrectionSkipMode <= 0 && NasdaqDropEnabled <= 0) ||
            string.IsNullOrEmpty(TwelveDataApiKey) || string.IsNullOrEmpty(NasdaqTwelveDataSymbol)) return;
        try
        {
            string startDate = DateTime.UtcNow.AddYears(-5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string endDate   = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string url = $"https://api.twelvedata.com/time_series" +
                         $"?symbol={NasdaqTwelveDataSymbol}&interval=1day" +
                         $"&start_date={startDate}&end_date={endDate}&apikey={TwelveDataApiKey}";

            using var http = new System.Net.Http.HttpClient();
            http.Timeout   = TimeSpan.FromSeconds(15);
            string json    = await http.GetStringAsync(url);

            string status = ParseTwelveDataStatus(json);
            var values = ParseTwelveDataValues(json);

            if (status != "ok" || values.Count == 0)
            {
                Print("IRB |D23/D31 Twelve Data candle parse failed for {0} (status: {1})",
                      NasdaqTwelveDataSymbol, status ?? "(unparsed)");
                AlertRuleDataMissing("D23/D31 Nasdaq Correction",
                    $"D23/D31 is active but the broker symbol ({NasdaqSymbol}), Finnhub " +
                    $"({NasdaqFinnhubSymbol}), AND the Twelve Data fallback ({NasdaqTwelveDataSymbol}, " +
                    $"status: {status ?? "unparsed"}) have all failed. None will produce a result " +
                    "until this resolves at the next OnStart or daily rollover.");
                return;
            }

            _nasdaqTwelveDataCandles.Clear();
            foreach (var v in values)
                _nasdaqTwelveDataCandles[v.date] = (v.o, v.h, v.l, v.c);
            _nasdaqTwelveDataLoaded = true;
            Print("IRB |D23/D31 loaded {0} daily candles for {1} via Twelve Data fallback (latest: {2})",
                  _nasdaqTwelveDataCandles.Count, NasdaqTwelveDataSymbol,
                  _nasdaqTwelveDataCandles.Count > 0 ? _nasdaqTwelveDataCandles.Keys.Max() : "none");
        }
        catch (Exception ex)
        {
            Print("IRB |D23/D31 Twelve Data fallback fetch failed for {0}: {1}", NasdaqTwelveDataSymbol, ex.Message);
            _nasdaqTwelveDataLoaded = false;
            AlertRuleDataMissing("D23/D31 Nasdaq Correction",
                $"D23/D31 is active but the broker symbol ({NasdaqSymbol}), Finnhub, AND the " +
                $"Twelve Data fallback fetch for {NasdaqTwelveDataSymbol} all failed — Twelve " +
                $"Data threw: {ex.Message}. None will produce a result until this resolves at " +
                "the next OnStart or daily rollover.");
        }
    }

    private double? MeasureD65Move(string lastTradingDay, string priorTradingDay,
                                    out double directionSign, bool forceBoxRange = false)
    {
        directionSign = 0;
        double todayOpen = -1, todayClose = -1, todayHigh = double.MinValue, todayLow = double.MaxValue;
        double priorClose = -1;
        bool haveToday = false, havePrior = false;

        if (_d65Bars != null && _d65Bars.Count > 0)
        {
            for (int i = _d65Bars.Count - 1; i >= 0; i--)
            {
                string ds = DailyBarTradeDate(_d65Bars[i].OpenTime).ToString("yyyy-MM-dd",
                                System.Globalization.CultureInfo.InvariantCulture);
                if (ds == lastTradingDay)
                {
                    todayOpen = _d65Bars[i].Open; todayClose = _d65Bars[i].Close;
                    todayHigh = _d65Bars[i].High; todayLow = _d65Bars[i].Low;
                    haveToday = true;
                }
                else if (ds == priorTradingDay)
                {
                    priorClose = _d65Bars[i].Close;
                    havePrior = true;
                }
                if (haveToday && havePrior) break;
            }
        }

        if ((!haveToday || !havePrior) && _d65FinnhubDataLoaded)
        {
            if (_d65FinnhubCandles.TryGetValue(lastTradingDay, out var todayC))
            {
                todayOpen = todayC.o; todayClose = todayC.c;
                todayHigh = todayC.h; todayLow = todayC.l;
                haveToday = true;
            }
            if (_d65FinnhubCandles.TryGetValue(priorTradingDay, out var priorC))
            {
                priorClose = priorC.c;
                havePrior = true;
            }
        }

        if ((!haveToday || !havePrior) && _d65TwelveDataLoaded)
        {
            if (_d65TwelveDataCandles.TryGetValue(lastTradingDay, out var todayTd))
            {
                todayOpen = todayTd.o; todayClose = todayTd.c;
                todayHigh = todayTd.h; todayLow = todayTd.l;
                haveToday = true;
            }
            if (_d65TwelveDataCandles.TryGetValue(priorTradingDay, out var priorTd))
            {
                priorClose = priorTd.c;
                havePrior = true;
            }
        }

        if (!haveToday) return null;
        bool useBoxRange = forceBoxRange || D65MeasurementMethod == 1;
        if (!useBoxRange)
        {

            if (!havePrior || priorClose <= 0) return null;
            directionSign = todayClose - priorClose;
            return Math.Abs(todayClose - priorClose) / priorClose * 100.0;
        }
        else
        {

            if (todayOpen <= 0 || todayHigh == double.MinValue) return null;
            directionSign = todayClose - todayOpen;
            return (todayHigh - todayLow) / todayOpen * 100.0;
        }
    }

    private double GetD66PriorClose(string today)
    {
        string priorDay = TradingDayOffset(today, -1);
        if (priorDay == null || _zoneBars == null || _zoneBars.Count == 0) return -1;
        if (!DateTime.TryParseExact(priorDay, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime priorDate)) return -1;

        for (int i = _zoneBars.Count - 1; i >= 0; i--)
        {
            var t = BarToEET(_zoneBars[i].OpenTime);
            if (t.Date > priorDate) continue;
            if (t.Date < priorDate) break;

            return _zoneBars[i].Close;
        }
        return -1;
    }

    private bool IsD66SkipDay(string today)
    {
        if ((D66CircuitBreakerMode != 1 && D66aMode != 1 && D66bMode != 1) || _d66TriggerDates.Count == 0) return false;
        foreach (var triggerDate in _d66TriggerDates)
        {
            string check = triggerDate;
            for (int i = 0; i < D66SkipDaysAfter; i++)
            {
                check = TradingDayOffset(check, +1);
                if (check == null) break;
                if (check == today) return true;
            }
        }
        return false;
    }

    private void CheckD65DailyMove(string today)
    {
        if (D65LargeMoveSkipMode != 1) return;

        string lastTradingDay  = TradingDayOffset(today, -1);
        string priorTradingDay = lastTradingDay != null ? TradingDayOffset(lastTradingDay, -1) : null;
        if (lastTradingDay == null) return;
        if (lastTradingDay == _d65LastMeasuredDate) return;

        double? movePct = MeasureD65Move(lastTradingDay, priorTradingDay, out double directionSign);
        if (movePct == null)
        {

            if ((_d65Bars == null || _d65Bars.Count == 0) && !_d65FinnhubDataLoaded)
                AlertRuleDataMissing("D65 Health-Care ETF (XLV)",
                    "D65 is On but no XLV data is loaded from either the broker symbol or the " +
                    "Finnhub fallback — check D65Symbol, D65FinnhubSymbol, and FinnhubApiKey.");
            return;
        }
        _d65LastMeasuredDate = lastTradingDay;

        bool directionOk = D65Direction == 0
            || (D65Direction == 1 && directionSign > 0)
            || (D65Direction == 2 && directionSign < 0);

        if (movePct.Value >= D65ThresholdPct && directionOk)
        {
            _d65TriggerDates.Add(lastTradingDay);
            Print("IRB |D65 large XLV move {0:F2}% on {1} ({2}, {3}) ≥ {4:F2}% threshold — " +
                  "skipping next {5} trading day(s) starting tomorrow",
                  movePct.Value, lastTradingDay,
                  D65MeasurementMethod == 0 ? "close-to-close" : "box-range",
                  directionSign >= 0 ? "net rise" : "net fall",
                  D65ThresholdPct, D65SkipDaysAfter);
        }
    }

    private bool IsD65SkipDay(string today)
    {
        if (D65LargeMoveSkipMode != 1 || _d65TriggerDates.Count == 0) return false;
        foreach (var triggerDate in _d65TriggerDates)
        {
            string check = triggerDate;
            for (int i = 0; i < D65SkipDaysAfter; i++)
            {
                check = TradingDayOffset(check, +1);
                if (check == null) break;
                if (check == today) return true;
            }
        }
        return false;
    }

    private string D60NthPrevDate(string from, int offset)
    {
        var sorted = _d60Candles.Keys.Where(k => string.Compare(k, from) < 0)
                                     .OrderByDescending(k => k).ToList();
        return offset <= sorted.Count ? sorted[offset - 1] : null;
    }

    private bool IsD60Triggered()
    {
        if (D60Mode != 1) return false;
        if (!_d60DataLoaded || _d60Candles.Count < 3)
        {
            AlertRuleDataMissing("D60 Regional Banking Crash",
                !_d60DataLoaded
                    ? $"D60Mode is On but neither the Finnhub nor Twelve Data fetch for {D60Symbol} " +
                      "completed successfully this session (see earlier fetch-failure alert for " +
                      "the specific cause)."
                    : $"D60Mode is On but only {_d60Candles.Count} candle(s) are loaded for " +
                      $"{D60Symbol}, fewer than the 3 minimum required to evaluate.");
            return false;
        }

        string today = dk();

        for (int skip = 0; skip < D60SkipDaysAfter + 1; skip++)
        {

            string prevDate = D60NthPrevDate(today, skip + 1);
            string prev2Date = D60NthPrevDate(today, skip + 2);
            if (prevDate == null || !_d60Candles.ContainsKey(prevDate)) continue;

            var (o, h, l, c) = _d60Candles[prevDate];

            double movePct;
            if (D60Measurement == 1)
            {

                movePct = o > 0 ? (h - l) / o * 100.0 : 0;
                if (movePct >= D60DropPct)
                {
                    Print("IRB |D60 {0} box range={1:F1}% ≥ {2:F1}% on {3} — skip",
                          D60Symbol, movePct, D60DropPct, prevDate);
                    return true;
                }
            }
            else
            {

                if (prev2Date == null || !_d60Candles.ContainsKey(prev2Date)) continue;
                double prevClose = _d60Candles[prev2Date].c;
                movePct = prevClose > 0 ? (prevClose - c) / prevClose * 100.0 : 0;
                if (movePct >= D60DropPct)
                {
                    Print("IRB |D60 {0} closed {1:+F1;-F1}% on {2} (drop={3:F1}% ≥ {4:F1}%) — skip",
                          D60Symbol, (c - prevClose) / prevClose * 100, prevDate, movePct, D60DropPct);
                    return true;
                }
            }
        }
        return false;
    }

    private bool IsD87Triggered()
    {
        if (D87BankingCrashVixMode != 1) return false;
        if (!_d60DataLoaded || _d60Candles.Count < 3)
        {
            AlertRuleDataMissing("D87 Banking Crash + VIX Guard",
                !_d60DataLoaded
                    ? $"D87BankingCrashVixMode is On but neither the Finnhub nor Twelve Data " +
                      $"fetch for {D60Symbol} completed successfully this session."
                    : $"D87BankingCrashVixMode is On but only {_d60Candles.Count} candle(s) are " +
                      $"loaded for {D60Symbol}, fewer than the 3 minimum required to evaluate.");
            return false;
        }

        double? vixNow = null;
        if (_vixDailyBars != null && _vixDailyBars.Count >= 2)
            vixNow = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        else if (_fredHistory.TryGetValue("VIXCLS", out var vixCls) && vixCls.Count >= 1)
            vixNow = vixCls[vixCls.Count - 1];
        if (vixNow == null || vixNow.Value < D87VixFloor) return false;

        string today = dk();

        for (int skip = 0; skip < 2; skip++)
        {
            string prevDate = D60NthPrevDate(today, skip + 1);
            string prev2Date = D60NthPrevDate(today, skip + 2);
            if (prevDate == null || !_d60Candles.ContainsKey(prevDate)) continue;
            if (prev2Date == null || !_d60Candles.ContainsKey(prev2Date)) continue;

            double c = _d60Candles[prevDate].c;
            double prevClose = _d60Candles[prev2Date].c;
            if (prevClose > 0)
            {
                double movePct = (prevClose - c) / prevClose * 100.0;
                if (movePct >= D87DropThresholdPct)
                {
                    Print("IRB |D87 {0} closed {1:F1}% on {2} (≥{3:F1}%) with VIX={4:F1} (≥{5:F1}) — skip",
                          D60Symbol, movePct, prevDate, D87DropThresholdPct, vixNow.Value, D87VixFloor);
                    return true;
                }
            }
        }
        return false;
    }

    private bool IsD88Triggered()
    {
        if (D88BankingWeakCloseMode != 1) return false;
        if (!_d60DataLoaded || _d60Candles.Count < 3)
        {
            AlertRuleDataMissing("D88 Banking Crash + Weak Close Guard",
                !_d60DataLoaded
                    ? $"D88BankingWeakCloseMode is On but neither the Finnhub nor Twelve Data " +
                      $"fetch for {D60Symbol} completed successfully this session."
                    : $"D88BankingWeakCloseMode is On but only {_d60Candles.Count} candle(s) are " +
                      $"loaded for {D60Symbol}, fewer than the 3 minimum required to evaluate.");
            return false;
        }

        string today = dk();
        for (int skip = 0; skip < 2; skip++)
        {
            string prevDate = D60NthPrevDate(today, skip + 1);
            string prev2Date = D60NthPrevDate(today, skip + 2);
            if (prevDate == null || !_d60Candles.ContainsKey(prevDate)) continue;
            if (prev2Date == null || !_d60Candles.ContainsKey(prev2Date)) continue;

            var (o, h, l, c) = _d60Candles[prevDate];
            double prevClose = _d60Candles[prev2Date].c;
            if (prevClose <= 0) continue;

            double movePct = (prevClose - c) / prevClose * 100.0;
            if (movePct < D88DropThresholdPct) continue;

            double closePos = (h > l) ? (c - l) / (h - l) : 0.5;
            if (closePos <= D88ClosePositionCeiling)
            {
                Print("IRB |D88 {0} closed {1:F1}% on {2} (≥{3:F1}%) with close-position {4:F3} " +
                      "(≤{5:F2}) — skip", D60Symbol, movePct, prevDate, D88DropThresholdPct,
                      closePos, D88ClosePositionCeiling);
                return true;
            }
        }
        return false;
    }

    private bool IsD8BoxRangeTriggered(string td)
    {
        if (D8BoxRangeSubRuleMode != 1) return false;
        if (OrthodoxEasterSkipMode != 1 && OrthodoxEasterSkipMode != 2) return false;
        if (!IsNearEaster(td, true, -2, 1)) return false;
        string priorTradingDay = TradingDayOffsetHolidayAware(td, -1);
        if (priorTradingDay == null) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count == 0)
        {
            AlertRuleDataMissing("D8 Box-Range Sub-Rule",
                $"Own-symbol daily bars are unavailable — this sub-rule cannot evaluate today, " +
                "though D8's own SkipAll/ListDays check still runs normally.");
            return false;
        }

        double? boxRange = null;
        for (int i = _d81DailyBars.Count - 1; i >= 0; i--)
        {
            string ds = DailyBarTradeDate(_d81DailyBars[i].OpenTime).ToString("yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture);
            if (ds == priorTradingDay)
            {
                double o = _d81DailyBars[i].Open, h = _d81DailyBars[i].High, l = _d81DailyBars[i].Low;
                if (o > 0) boxRange = (h - l) / o * 100.0;
                break;
            }
            if (ds.CompareTo(priorTradingDay) < 0) break;
        }

        if (boxRange == null)
        {
            AlertRuleDataMissing("D8 Box-Range Sub-Rule",
                $"Own-symbol daily bar for {priorTradingDay} (the day before an Orthodox holy day) " +
                "was not found — this sub-rule cannot evaluate today, though D8's own SkipAll/" +
                "ListDays check still runs normally.");
            return false;
        }

        if (boxRange.Value >= D8BoxRangeThresholdPct)
        {
            Print("IRB |D8 box-range sub-rule: prior day {0} own-symbol box-range={1:F3}% (>={2:F2}%) — skip",
                  priorTradingDay, boxRange.Value, D8BoxRangeThresholdPct);
            return true;
        }
        return false;
    }

    private bool IsD89Triggered()
    {
        if (D89SustainedCrisisMode != 1) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < D89VixSustainedDays + 2)
        {
            AlertRuleDataMissing("D89 Sustained Crisis Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D89 cannot evaluate today.");
            return false;
        }
        int vixN = _vixDailyBars.Count;
        for (int k = 0; k < D89VixSustainedDays; k++)
        {
            double vixClose = _vixDailyBars[vixN - 2 - k].Close;
            if (vixClose < D89VixSustainedFloor) return false;
        }

        double d89Open = GetZoneOpen();
        double d89High = GetZoneHigh();
        double d89Low  = GetZoneLow();
        if (d89Open <= 0 || d89High <= 0)
        {
            AlertRuleDataMissing("D89 Sustained Crisis Guard",
                "Zone-formation data is unavailable or incomplete — D89 cannot evaluate today.");
            return false;
        }
        double d89RangePct = (d89High - d89Low) / d89Open * 100.0;
        if (d89RangePct < D89ZoneRangeFloor) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D89TrendLookbackDays + 2)
        {
            AlertRuleDataMissing("D89 Sustained Crisis Guard",
                $"Own-symbol daily bars are unavailable or insufficient — D89 cannot evaluate today.");
            return false;
        }
        int selfN = _d81DailyBars.Count;
        double yesterdayClose = _d81DailyBars[selfN - 2].Close;
        double lookbackClose  = _d81DailyBars[selfN - 2 - D89TrendLookbackDays].Close;
        if (lookbackClose <= 0) return false;
        double trendPct = (yesterdayClose - lookbackClose) / lookbackClose * 100.0;
        if (trendPct > D89TrendCeilingPct) return false;

        Print("IRB |D89: sustained crisis conditions met — VIX>={0:F1} for {1}d, zone-range={2:F2}% " +
              "(>={3:F2}%), trend={4:F1}% (<={5:F1}%) — skip",
              D89VixSustainedFloor, D89VixSustainedDays, d89RangePct, D89ZoneRangeFloor,
              trendPct, D89TrendCeilingPct);
        return true;
    }

    private bool IsD90Triggered()
    {
        if (D90FomcRateHikeDecisionMode != 1) return false;
        string today = dk();

        if (!_allFOMCRateDates.Contains(today)) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D90 FOMC Rate-Change Decision Day Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D90 cannot evaluate today.");
            return false;
        }
        double yesterdayVix = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVix < D90VixFloor) return false;

        Print("IRB |D90: FOMC rate-change decision day {0} with yesterday's VIX={1:F1} " +
              "(>={2:F1}) — skip", today, yesterdayVix, D90VixFloor);
        return true;
    }

    private bool IsD91Triggered()
    {
        if (D91FomcRateHikeDayAfterMode != 1) return false;
        string today = dk();
        string yesterday = TradingDayOffset(today, -1);
        if (yesterday == null) return false;

        if (!_allFOMCRateDates.Contains(yesterday)) return false;
        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D91 FOMC Rate-Change Day-After Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D91 cannot evaluate today.");
            return false;
        }
        double decisionDayVix = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (decisionDayVix < D91VixFloor) return false;
        Print("IRB |D91: day after FOMC rate-change decision {0}, decision-day VIX={1:F1} " +
              "(>={2:F1}) — skip", yesterday, decisionDayVix, D91VixFloor);
        return true;
    }

    private bool IsD92Triggered()
    {
        if (D92RelieFRallyGuardMode != 1) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < D92VixSustainedDays + 2)
        {
            AlertRuleDataMissing("D92 Relief-Rally-In-Crisis Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D92 cannot evaluate today.");
            return false;
        }
        int vixN = _vixDailyBars.Count;
        for (int k = 0; k < D92VixSustainedDays; k++)
        {
            double vixClose = _vixDailyBars[vixN - 2 - k].Close;
            if (vixClose < D92VixSustainedFloor) return false;
        }

        double d92Open = GetZoneOpen();
        double d92High = GetZoneHigh();
        double d92Low  = GetZoneLow();
        if (d92Open <= 0 || d92High <= 0)
        {
            AlertRuleDataMissing("D92 Relief-Rally-In-Crisis Guard",
                "Zone-formation data is unavailable or incomplete — D92 cannot evaluate today.");
            return false;
        }
        double d92RangePct = (d92High - d92Low) / d92Open * 100.0;
        if (d92RangePct < D92ZoneRangeFloor) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D92TrendLookbackDays + 2)
        {
            AlertRuleDataMissing("D92 Relief-Rally-In-Crisis Guard",
                "Own-symbol daily bars are unavailable or insufficient — D92 cannot evaluate today.");
            return false;
        }
        int selfN = _d81DailyBars.Count;
        double yesterdayClose = _d81DailyBars[selfN - 2].Close;
        double lookbackClose  = _d81DailyBars[selfN - 2 - D92TrendLookbackDays].Close;
        if (lookbackClose <= 0) return false;
        double trendPct = (yesterdayClose - lookbackClose) / lookbackClose * 100.0;
        if (trendPct > D92TrendCeilingPct) return false;

        double gapPct = (d92Open - yesterdayClose) / yesterdayClose * 100.0;
        if (gapPct <= 0) return false;

        Print("IRB |D92: relief-rally-in-crisis conditions met — VIX>={0:F1} for {1}d, " +
              "zone-range={2:F2}% (>={3:F2}%), trend={4:F1}% (<={5:F1}%), gap-up={6:F2}% — skip",
              D92VixSustainedFloor, D92VixSustainedDays, d92RangePct, D92ZoneRangeFloor,
              trendPct, D92TrendCeilingPct, gapPct);
        return true;
    }

    private bool IsD93Triggered()
    {
        if (D93MinActivityGuardMode != 1) return false;

        double d93Open = GetZoneOpen();
        double d93High = GetZoneHigh();
        double d93Low  = GetZoneLow();
        if (d93Open <= 0 || d93High <= 0)
        {
            AlertRuleDataMissing("D93 Minimum Activity Guard",
                "Zone-formation data is unavailable or incomplete — D93 cannot evaluate today.");
            return false;
        }
        double d93RangePct = (d93High - d93Low) / d93Open * 100.0;
        if (d93RangePct > D93ZoneRangeCeiling) return false;

        Print("IRB |D93: zone-range={0:F4}% (<={1:F2}%) — unusually quiet day, skip",
              d93RangePct, D93ZoneRangeCeiling);
        return true;
    }

    private double? GetXluBoxRangePctForDate(string date)
    {
        if (_d94Bars != null && _d94Bars.Count > 0)
        {
            for (int i = _d94Bars.Count - 1; i >= 0; i--)
            {
                string ds = DailyBarTradeDate(_d94Bars[i].OpenTime).ToString("yyyy-MM-dd",
                                System.Globalization.CultureInfo.InvariantCulture);
                if (ds == date)
                {
                    double o = _d94Bars[i].Open, h = _d94Bars[i].High, l = _d94Bars[i].Low;
                    if (o > 0) return (h - l) / o * 100.0;
                    return null;
                }
                if (ds.CompareTo(date) < 0) break;
            }
        }
        if (_d94FinnhubDataLoaded && _d94FinnhubCandles.TryGetValue(date, out var fc) && fc.o > 0)
            return (fc.h - fc.l) / fc.o * 100.0;
        if (_d94TwelveDataLoaded && _d94TwelveDataCandles.TryGetValue(date, out var tc) && tc.o > 0)
            return (tc.h - tc.l) / tc.o * 100.0;
        return null;
    }

    private bool IsD94Triggered()
    {
        if (D94UtilitiesStressGuardMode != 1) return false;

        string td = dk();
        string yesterday = TradingDayOffsetHolidayAware(td, -1);
        if (yesterday == null) return false;

        double? xluRange = GetXluBoxRangePctForDate(yesterday);
        if (xluRange == null)
        {
            AlertRuleDataMissing("D94 Utilities Stress Guard",
                $"XLU data for {yesterday} is unavailable across all 3 tiers — D94 cannot " +
                "evaluate today.");
            return false;
        }
        if (xluRange.Value < D94XluBoxRangeThreshold) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D94 Utilities Stress Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D94 cannot evaluate today.");
            return false;
        }
        double yesterdayVix = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVix < D94VixFloor) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D94TrendLookbackDays + 2)
        {
            AlertRuleDataMissing("D94 Utilities Stress Guard",
                "Own-symbol daily bars are unavailable or insufficient — D94 cannot evaluate today.");
            return false;
        }
        int selfN = _d81DailyBars.Count;
        double yesterdayClose  = _d81DailyBars[selfN - 2].Close;
        double lookbackClose   = _d81DailyBars[selfN - 2 - D94TrendLookbackDays].Close;
        if (lookbackClose <= 0) return false;
        double trendPct = (yesterdayClose - lookbackClose) / lookbackClose * 100.0;
        if (trendPct > D94TrendCeilingPct) return false;

        Print("IRB |D94: XLU box-range={0:F3}% (>={1:F2}%), VIX={2:F1} (>={3:F1}), " +
              "trend={4:F1}% (<={5:F1}%) — skip",
              xluRange.Value, D94XluBoxRangeThreshold, yesterdayVix, D94VixFloor,
              trendPct, D94TrendCeilingPct);
        return true;
    }

    private bool IsD96Triggered()
    {
        if (D96JulyFomcMinutesMode != 1) return false;
        string td = dk();
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDate)) return false;
        if (todayDate.Month != 7) return false;

        foreach (var fomcDateStr in _allFOMCDates)
        {
            if (!DateTime.TryParseExact(fomcDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime fomcDate)) continue;
            DateTime minutesDate = fomcDate.AddDays(21);
            if (minutesDate.DayOfWeek == DayOfWeek.Saturday) minutesDate = minutesDate.AddDays(2);
            else if (minutesDate.DayOfWeek == DayOfWeek.Sunday) minutesDate = minutesDate.AddDays(1);
            if (minutesDate.Date == todayDate.Date)
            {
                Print("IRB |D96: today is the FOMC minutes release for the {0} decision, landing " +
                      "in July — skip", fomcDateStr);
                return true;
            }
        }
        return false;
    }

    private bool IsExactQuarterEndDate(DateTime d)
    {
        if (d.Month != 3 && d.Month != 6 && d.Month != 9 && d.Month != 12) return false;
        DateTime lastCalendarDay = new DateTime(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
        while (lastCalendarDay.DayOfWeek == DayOfWeek.Saturday || lastCalendarDay.DayOfWeek == DayOfWeek.Sunday)
            lastCalendarDay = lastCalendarDay.AddDays(-1);
        return d.Date == lastCalendarDay.Date;
    }

    private bool IsD97Triggered()
    {
        if (D97QuarterEndRebalanceMode != 1) return false;
        string td = dk();
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDate)) return false;
        if (!IsExactQuarterEndDate(todayDate)) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < 2)
        {
            AlertRuleDataMissing("D97 Quarter-End Rebalancing Guard",
                "Own-symbol daily bars are unavailable or insufficient — D97 cannot evaluate today.");
            return false;
        }
        int selfN = _d81DailyBars.Count;
        double yesterdayClose = _d81DailyBars[selfN - 2].Close;

        int qStartMonth = ((todayDate.Month - 1) / 3) * 3 + 1;
        DateTime qStartDate = new DateTime(todayDate.Year, qStartMonth, 1);
        double? baselineClose = null;
        for (int i = 0; i < _d81DailyBars.Count; i++)
        {
            if (DailyBarTradeDate(_d81DailyBars[i].OpenTime) >= qStartDate)
            {
                baselineClose = _d81DailyBars[i].Close;
                break;
            }
        }
        if (baselineClose == null || baselineClose.Value <= 0)
        {
            AlertRuleDataMissing("D97 Quarter-End Rebalancing Guard",
                $"Could not find a daily bar on or after the quarter's start date ({qStartDate:yyyy-MM-dd}) " +
                "— D97 cannot evaluate today.");
            return false;
        }

        double qtdReturn = (yesterdayClose - baselineClose.Value) / baselineClose.Value * 100.0;
        if (qtdReturn < D97QtdReturnThreshold) return false;

        Print("IRB |D97: quarter-end with QTD return={0:F2}% (>={1:F2}%) — genuine rebalancing " +
              "risk, skip", qtdReturn, D97QtdReturnThreshold);
        return true;
    }

    private bool IsD98Triggered()
    {
        if (D98ModerateAccelGuardMode != 1) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 7)
        {
            AlertRuleDataMissing("D98 Moderate Acceleration Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D98 cannot evaluate today.");
            return false;
        }
        int vixN = _vixDailyBars.Count;
        double yesterdayVix = _vixDailyBars[vixN - 2].Close;
        double fiveSessionsEarlierVix = _vixDailyBars[vixN - 2 - 5].Close;
        double accel = yesterdayVix - fiveSessionsEarlierVix;
        if (accel < D98VixAccelThreshold) return false;

        double todayOpen = GetZoneOpen();
        double todayHigh = GetZoneHigh();
        double todayLow  = GetZoneLow();
        if (todayOpen <= 0 || todayHigh <= 0)
        {
            AlertRuleDataMissing("D98 Moderate Acceleration Guard",
                "Zone-formation data is unavailable or incomplete — D98 cannot evaluate today.");
            return false;
        }
        double todayRangePct = (todayHigh - todayLow) / todayOpen * 100.0;
        if (todayRangePct < D98ZoneRangeFloor) return false;

        Print("IRB |D98: VIX 5-day accel={0:F1}pt (>={1:F1}), zone-range={2:F3}% (>={3:F2}%) — skip",
              accel, D98VixAccelThreshold, todayRangePct, D98ZoneRangeFloor);
        return true;
    }

    private bool IsD99Triggered()
    {
        if (D99BreakoutConsolidationMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D99ConsolidationLookbackDays + 2)
        {
            AlertRuleDataMissing("D99 Tight Consolidation Breakout Guard",
                "Own-symbol daily bars are unavailable or insufficient — D99 cannot evaluate today.");
            return false;
        }
        int n = _d81DailyBars.Count;

        var yesterdayBar = _d81DailyBars[n - 2];
        DayOfWeek yesterdayDow = DailyBarTradeDate(yesterdayBar.OpenTime).DayOfWeek;
        if (yesterdayDow != DayOfWeek.Tuesday && yesterdayDow != DayOfWeek.Friday) return false;

        double consHigh = double.MinValue, consLow = double.MaxValue;
        for (int k = 2; k <= D99ConsolidationLookbackDays + 1; k++)
        {
            int idx = n - 1 - k;
            if (idx < 0)
            {
                AlertRuleDataMissing("D99 Tight Consolidation Breakout Guard",
                    "Not enough own-symbol history to form the full consolidation window — D99 " +
                    "cannot evaluate today.");
                return false;
            }
            if (_d81DailyBars[idx].High > consHigh) consHigh = _d81DailyBars[idx].High;
            if (_d81DailyBars[idx].Low < consLow) consLow = _d81DailyBars[idx].Low;
        }
        double consMid = (consHigh + consLow) / 2.0;
        if (consMid <= 0) return false;
        double consTightnessPct = (consHigh - consLow) / consMid * 100.0;
        if (consTightnessPct > D99ConsolidationTightness) return false;

        bool breakoutUp   = yesterdayBar.High > consHigh;
        bool breakoutDown = yesterdayBar.Low  < consLow;
        if (!breakoutUp && !breakoutDown) return false;

        Print("IRB |D99: {0}-day consolidation ({1:F2}% tight) broken {2} on {3} — skip",
              D99ConsolidationLookbackDays, consTightnessPct, breakoutUp ? "UP" : "DOWN", yesterdayDow);
        return true;
    }

    private double? GetXlfBoxRangePctForDate(string date)
    {
        if (_d100Bars != null && _d100Bars.Count > 0)
        {
            for (int i = _d100Bars.Count - 1; i >= 0; i--)
            {
                string ds = DailyBarTradeDate(_d100Bars[i].OpenTime).ToString("yyyy-MM-dd",
                                System.Globalization.CultureInfo.InvariantCulture);
                if (ds == date)
                {
                    double o = _d100Bars[i].Open, h = _d100Bars[i].High, l = _d100Bars[i].Low;
                    if (o > 0) return (h - l) / o * 100.0;
                    return null;
                }
                if (ds.CompareTo(date) < 0) break;
            }
        }
        if (_d100FinnhubDataLoaded && _d100FinnhubCandles.TryGetValue(date, out var fc) && fc.o > 0)
            return (fc.h - fc.l) / fc.o * 100.0;
        if (_d100TwelveDataLoaded && _d100TwelveDataCandles.TryGetValue(date, out var tc) && tc.o > 0)
            return (tc.h - tc.l) / tc.o * 100.0;
        return null;
    }

    private bool IsD100Triggered()
    {
        if (D100FinancialsBreakoutMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D100ConsolidationLookbackDays + 2)
        {
            AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                "Own-symbol daily bars are unavailable or insufficient — D100 cannot evaluate today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        var yesterdayBar = _d81DailyBars[n - 2];

        double consHigh = double.MinValue, consLow = double.MaxValue;
        for (int k = 2; k <= D100ConsolidationLookbackDays + 1; k++)
        {
            int idx = n - 1 - k;
            if (idx < 0)
            {
                AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                    "Not enough own-symbol history to form the full consolidation window — D100 " +
                    "cannot evaluate today.");
                return false;
            }
            if (_d81DailyBars[idx].High > consHigh) consHigh = _d81DailyBars[idx].High;
            if (_d81DailyBars[idx].Low < consLow) consLow = _d81DailyBars[idx].Low;
        }
        double consMid = (consHigh + consLow) / 2.0;
        if (consMid <= 0) return false;
        double consTightnessPct = (consHigh - consLow) / consMid * 100.0;
        if (consTightnessPct > D100ConsolidationTightness) return false;

        bool breakoutUp   = yesterdayBar.High > consHigh;
        bool breakoutDown = yesterdayBar.Low  < consLow;
        if (!breakoutUp && !breakoutDown) return false;

        string td = dk();
        string yesterday = TradingDayOffsetHolidayAware(td, -1);
        if (yesterday == null) return false;
        double? xlfRange = GetXlfBoxRangePctForDate(yesterday);
        if (xlfRange == null)
        {
            AlertRuleDataMissing("D100 Financials-Confirmed Breakout Guard",
                $"XLF data for {yesterday} is unavailable across all 3 tiers — D100 cannot " +
                "evaluate today.");
            return false;
        }
        if (xlfRange.Value < D100XlfThreshold) return false;

        Print("IRB |D100: {0}-day consolidation ({1:F2}% tight) broken {2}, XLF={3:F3}% " +
              "(>={4:F2}%) — skip", D100ConsolidationLookbackDays, consTightnessPct,
              breakoutUp ? "UP" : "DOWN", xlfRange.Value, D100XlfThreshold);
        return true;
    }

    private bool IsD101Triggered()
    {
        if (D101DayOfWeekFinancialsMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D101ConsolidationLookbackDays + 2)
        {
            AlertRuleDataMissing("D101 Day-of-Week + Financials Confirmed Breakout Guard",
                "Own-symbol daily bars are unavailable or insufficient — D101 cannot evaluate today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        var yesterdayBar = _d81DailyBars[n - 2];
        DayOfWeek yesterdayDow = DailyBarTradeDate(yesterdayBar.OpenTime).DayOfWeek;
        if (yesterdayDow != DayOfWeek.Tuesday && yesterdayDow != DayOfWeek.Friday) return false;

        double consHigh = double.MinValue, consLow = double.MaxValue;
        for (int k = 2; k <= D101ConsolidationLookbackDays + 1; k++)
        {
            int idx = n - 1 - k;
            if (idx < 0)
            {
                AlertRuleDataMissing("D101 Day-of-Week + Financials Confirmed Breakout Guard",
                    "Not enough own-symbol history to form the full consolidation window — D101 " +
                    "cannot evaluate today.");
                return false;
            }
            if (_d81DailyBars[idx].High > consHigh) consHigh = _d81DailyBars[idx].High;
            if (_d81DailyBars[idx].Low < consLow) consLow = _d81DailyBars[idx].Low;
        }
        double consMid = (consHigh + consLow) / 2.0;
        if (consMid <= 0) return false;
        double consTightnessPct = (consHigh - consLow) / consMid * 100.0;
        if (consTightnessPct > D101ConsolidationTightness) return false;

        bool breakoutUp   = yesterdayBar.High > consHigh;
        bool breakoutDown = yesterdayBar.Low  < consLow;
        if (!breakoutUp && !breakoutDown) return false;

        string td = dk();
        string yesterday = TradingDayOffsetHolidayAware(td, -1);
        if (yesterday == null) return false;
        double? xlfRange = GetXlfBoxRangePctForDate(yesterday);
        if (xlfRange == null)
        {
            AlertRuleDataMissing("D101 Day-of-Week + Financials Confirmed Breakout Guard",
                $"XLF data for {yesterday} is unavailable across all 3 tiers — D101 cannot " +
                "evaluate today.");
            return false;
        }
        if (xlfRange.Value < D101XlfThreshold) return false;

        Print("IRB |D101: {0}-day consolidation ({1:F2}% tight) broken {2} on {3}, XLF={4:F3}% " +
              "(>={5:F2}%) — skip", D101ConsolidationLookbackDays, consTightnessPct,
              breakoutUp ? "UP" : "DOWN", yesterdayDow, xlfRange.Value, D101XlfThreshold);
        return true;
    }

    private string GetCpiReleaseIfTodayIsDayAfter()
    {
        string td = dk();
        foreach (var cpiDateStr in _allCPIDates)
        {
            string dayAfter = TradingDayOffset(cpiDateStr, +1);
            if (dayAfter == td) return cpiDateStr;
        }
        return null;
    }

    private bool IsD102Triggered()
    {
        if (D102MayCpiReactionMode != 1) return false;
        string cpiDate = GetCpiReleaseIfTodayIsDayAfter();
        if (cpiDate == null) return false;
        if (!DateTime.TryParseExact(cpiDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime cpiDt)) return false;
        if (cpiDt.Month != 5) return false;

        Print("IRB |D102: today is the day after the {0} May CPI release — skip", cpiDate);
        return true;
    }

    private bool IsD103Triggered()
    {
        if (D103LowVixDayAfterCpiMode != 1) return false;
        string cpiDate = GetCpiReleaseIfTodayIsDayAfter();
        if (cpiDate == null) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D103 Low-VIX Day-After-CPI Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D103 cannot evaluate today.");
            return false;
        }
        double yesterdayVix = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVix > D103VixCeiling) return false;

        Print("IRB |D103: today is the day after the {0} CPI release, yesterday's VIX={1:F1} " +
              "(<={2:F1}) — skip", cpiDate, yesterdayVix, D103VixCeiling);
        return true;
    }

    private bool IsD104Triggered()
    {
        if (D104MinPointRangeGuardMode != 1) return false;

        double todayHigh = GetZoneHigh();
        double todayLow  = GetZoneLow();
        if (todayHigh <= 0 || todayLow <= 0 || todayHigh < todayLow)
        {
            AlertRuleDataMissing("D104 Minimum Point-Range Guard",
                "Zone-formation data is unavailable or incomplete — D104 cannot evaluate today.");
            return false;
        }
        double pointRange = todayHigh - todayLow;
        if (pointRange > D104PointRangeCeiling) return false;

        Print("IRB |D104: today's zone point-range={0:F1}pts (<={1:F1}pts) — unusually tight, skip",
              pointRange, D104PointRangeCeiling);
        return true;
    }

    private bool IsD105Triggered()
    {
        if (D105DayBeforeRateChangeMode != 1) return false;

        if (_allFOMCRateDates == null || _allFOMCRateDates.Count == 0)
        {
            AlertRuleDataMissing("D105 Day-Before FOMC Rate-Change Guard",
                "_allFOMCRateDates is unexpectedly empty — this should never happen given the " +
                "hardcoded portion alone always populates it. D105 cannot evaluate today until " +
                "this resolves.");
            return false;
        }

        string td = dk();
        foreach (var rateChangeDate in _allFOMCRateDates)
        {
            string dayBefore = TradingDayOffset(rateChangeDate, -1);
            if (dayBefore == td)
            {
                Print("IRB |D105: today is the day before the {0} FOMC rate-change decision — skip",
                      rateChangeDate);
                return true;
            }
        }

        return false;
    }

    private void CheckD105FomcUpcomingAlert()
    {
        if (D105SendFomcAlerts != 1) return;

        bool inWindow = (Server.Time.Hour == 5 && Server.Time.Minute >= 30) || Server.Time.Hour == 6;
        if (!inWindow) return;

        string today = Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (today == _lastD105AlertCheckDate) return;
        _lastD105AlertCheckDate = today;

        if (_allFOMCDates == null || _allFOMCDates.Count == 0) return;

        DateTime todayDt = Server.Time.Date;
        foreach (var fomcDateStr in _allFOMCDates)
        {
            if (!DateTime.TryParseExact(fomcDateStr, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime fomcDt)) continue;

            int calendarDaysAway = (fomcDt.Date - todayDt).Days;
            if (calendarDaysAway == D105AlertDaysAhead)
            {
                SendAlert("D105/D90: Upcoming FOMC meeting",
                    $"An FOMC meeting is scheduled for {fomcDateStr} ({D105AlertDaysAhead} calendar " +
                    "days from today). This alert does not know whether it will be a rate-change " +
                    "meeting — check CME's FedWatch tool yourself. If you decide it's worth " +
                    $"covering, enter {fomcDateStr} itself (the decision day, not the day before) " +
                    "into one of the 20 shared manual FOMC decision-date fields — D105 will " +
                    "automatically derive the day-before date from it, and D90 will check the " +
                    "decision day directly (still subject to D90's own VIX floor).");
            }

            string dayBeforeFomc = TradingDayOffset(fomcDateStr, -1);
            if (dayBeforeFomc == today)
            {
                SendAlert("D105/D90: Tomorrow is an FOMC decision",
                    $"Tomorrow ({fomcDateStr}) is a scheduled FOMC decision day — today is the " +
                    "trading day immediately before it. Check FedWatch now if you haven't already. " +
                    $"If you want this covered, enter {fomcDateStr} itself (the decision day, not " +
                    "today's date) into one of the 20 shared manual FOMC decision-date fields " +
                    "before the decision point.");
            }
        }
    }

    private bool IsD106Triggered()
    {
        if (D106JacksonHoleWeekMode != 1) return false;
        string td = dk();
        foreach (var jhDate in _hardcodedJacksonHole)
        {
            string fiveDaysBefore = TradingDayOffsetHolidayAware(jhDate, -5);
            if (fiveDaysBefore == td)
            {
                Print("IRB |D106: today is 5 trading days before Jackson Hole ({0}) — skip", jhDate);
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(D106ManualStartDate))
        {
            string trimmed = D106ManualStartDate.Trim();
            if (!DateTime.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime parsedDate))
            {
                AlertRuleDataMissing("D106 Pre-Jackson-Hole Week Guard",
                    $"D106ManualStartDate contains '{D106ManualStartDate}', which does not parse " +
                    "as a valid yyyy-MM-dd date — this field is being silently ignored until " +
                    "corrected. Expected format example: 2025-08-21.");
            }
            else
            {
                string normalizedDate = parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string fiveDaysBeforeManual = TradingDayOffsetHolidayAware(normalizedDate, -5);
                if (fiveDaysBeforeManual == td)
                {
                    Print("IRB |D106: today is 5 trading days before the manually-entered Jackson " +
                          "Hole start date ({0}) — skip", normalizedDate);
                    return true;
                }
            }
        }
        return false;
    }

    private bool IsD107Triggered()
    {
        if (D107JulyNfpGuardMode != 1) return false;
        string td = dk();
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDt)) return false;
        if (todayDt.Month != 7) return false;
        if (todayDt.DayOfWeek != DayOfWeek.Friday) return false;
        if (todayDt.Day > 7) return false;

        Print("IRB |D107: today is the first Friday of July (NFP release day) — skip");
        return true;
    }

    private bool IsD110Triggered()
    {
        if (D110AllMonthsNfpGuardMode != 1) return false;
        string td = dk();
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDt)) return false;
        if (todayDt.DayOfWeek != DayOfWeek.Friday) return false;
        if (todayDt.Day > 7) return false;

        Print("IRB |D110: today is the first Friday of the month (NFP release day) — skip");
        return true;
    }

    private bool IsD108aTriggered()
    {
        if (D108aFreshDeclineVixGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D108a Fresh Decline + VIX Stress Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D108a cannot evaluate today.");
                return false;
            }
            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D108a Fresh Decline + VIX Stress Guard",
                    "VIX daily bars are unavailable or insufficient — D108a cannot evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double maxHigh = double.MinValue, minLow = double.MaxValue;
            int minLowIdx = -1;
            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D108a Fresh Decline + VIX Stress Guard",
                        "Not enough own-symbol history to form the full 4-day window — D108a cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].High > maxHigh) maxHigh = _d81DailyBars[idx].High;
                if (_d81DailyBars[idx].Low < minLow) { minLow = _d81DailyBars[idx].Low; minLowIdx = idx; }
            }
            if (maxHigh <= 0)
            {
                AlertRuleDataMissing("D108a Fresh Decline + VIX Stress Guard",
                    "Own-symbol daily bars contain a zero or negative high value within the 4-day " +
                    "window — likely corrupted data. D108a cannot evaluate today.");
                return false;
            }
            double decline = (maxHigh - minLow) / maxHigh * 100.0;
            if (decline < D108DeclineThreshold) return false;

            if (minLowIdx != n - 2) return false;

            var yesterdayBar = _d81DailyBars[n - 2];
            var dayBeforeYesterdayBar = _d81DailyBars[n - 3];
            if (yesterdayBar.Close >= yesterdayBar.Open) return false;
            if (dayBeforeYesterdayBar.Close >= dayBeforeYesterdayBar.Open) return false;

            int vixN = _vixDailyBars.Count;
            if (vixN < 2)
            {
                AlertRuleDataMissing("D108a Fresh Decline + VIX Stress Guard",
                    "Not enough VIX history to read yesterday's own close — D108a cannot evaluate today.");
                return false;
            }
            double yesterdayVix = _vixDailyBars[vixN - 2].Close;
            if (yesterdayVix < D108aVixFloor) return false;

            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (_d81DailyBars[idx].Close >= _d81DailyBars[idx].Open) return false;
            }

            Print("IRB |D108a: 4-day decline={0:F2}% (fresh, all 4 days down, VIX={1:F2}) — skip",
                  decline, yesterdayVix);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg108a = $"D108a trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D108A_CHECK_FAILED", failMsg108a);
            Print("IRB |" + failMsg108a);
            SendAlert($"[{SymbolName}] D108a Check Failed", failMsg108a);
            return false;
        }
    }

    private bool IsD108bTriggered()
    {
        if (D108bFreshDeclineVixGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D108b Fresh Decline + VIX Stress Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D108b cannot evaluate today.");
                return false;
            }
            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D108b Fresh Decline + VIX Stress Guard",
                    "VIX daily bars are unavailable or insufficient — D108b cannot evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double maxHigh = double.MinValue, minLow = double.MaxValue;
            int minLowIdx = -1;
            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D108b Fresh Decline + VIX Stress Guard",
                        "Not enough own-symbol history to form the full 4-day window — D108b cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].High > maxHigh) maxHigh = _d81DailyBars[idx].High;
                if (_d81DailyBars[idx].Low < minLow) { minLow = _d81DailyBars[idx].Low; minLowIdx = idx; }
            }
            if (maxHigh <= 0)
            {
                AlertRuleDataMissing("D108b Fresh Decline + VIX Stress Guard",
                    "Own-symbol daily bars contain a zero or negative high value within the 4-day " +
                    "window — likely corrupted data. D108b cannot evaluate today.");
                return false;
            }
            double decline = (maxHigh - minLow) / maxHigh * 100.0;
            if (decline < D108DeclineThreshold) return false;

            if (minLowIdx != n - 2) return false;

            var yesterdayBar = _d81DailyBars[n - 2];
            var dayBeforeYesterdayBar = _d81DailyBars[n - 3];
            if (yesterdayBar.Close >= yesterdayBar.Open) return false;
            if (dayBeforeYesterdayBar.Close >= dayBeforeYesterdayBar.Open) return false;

            int vixN = _vixDailyBars.Count;
            if (vixN < 2)
            {
                AlertRuleDataMissing("D108b Fresh Decline + VIX Stress Guard",
                    "Not enough VIX history to read yesterday's own close — D108b cannot evaluate today.");
                return false;
            }
            double yesterdayVix = _vixDailyBars[vixN - 2].Close;
            if (yesterdayVix < D108aVixFloor) return false;

            Print("IRB |D108b: 4-day decline={0:F2}% (fresh, 2 consecutive down closes, VIX={1:F2}) — skip",
                  decline, yesterdayVix);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg108b = $"D108b trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D108B_CHECK_FAILED", failMsg108b);
            Print("IRB |" + failMsg108b);
            SendAlert($"[{SymbolName}] D108b Check Failed", failMsg108b);
            return false;
        }
    }

    private bool IsD109Triggered()
    {
        if (D109DeepDeclineGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D109 Deep Decline + VIX Stress Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D109 cannot evaluate today.");
                return false;
            }
            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D109 Deep Decline + VIX Stress Guard",
                    "VIX daily bars are unavailable or insufficient — D109 cannot evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double maxHigh = double.MinValue, minLow = double.MaxValue;
            int minLowIdx = -1;
            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D109 Deep Decline + VIX Stress Guard",
                        "Not enough own-symbol history to form the full 4-day window — D109 cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].High > maxHigh) maxHigh = _d81DailyBars[idx].High;
                if (_d81DailyBars[idx].Low < minLow) { minLow = _d81DailyBars[idx].Low; minLowIdx = idx; }
            }
            if (maxHigh <= 0)
            {
                AlertRuleDataMissing("D109 Deep Decline + VIX Stress Guard",
                    "Own-symbol daily bars contain a zero or negative high value within the 4-day " +
                    "window — likely corrupted data. D109 cannot evaluate today.");
                return false;
            }
            double decline = (maxHigh - minLow) / maxHigh * 100.0;
            if (decline < D109DeclineThreshold) return false;

            if (minLowIdx != n - 2) return false;

            var yesterdayBar = _d81DailyBars[n - 2];
            if (yesterdayBar.Close >= yesterdayBar.Open) return false;

            int vixN = _vixDailyBars.Count;
            if (vixN < 2)
            {
                AlertRuleDataMissing("D109 Deep Decline + VIX Stress Guard",
                    "Not enough VIX history to read yesterday's own close — D109 cannot evaluate today.");
                return false;
            }
            double yesterdayVix = _vixDailyBars[vixN - 2].Close;
            if (yesterdayVix < D109VixFloor) return false;

            Print("IRB |D109: 4-day deep decline={0:F2}% (fresh, down-close, VIX={1:F2}) — skip",
                  decline, yesterdayVix);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg109 = $"D109 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D109_CHECK_FAILED", failMsg109);
            Print("IRB |" + failMsg109);
            SendAlert($"[{SymbolName}] D109 Check Failed", failMsg109);
            return false;
        }
    }

    private bool IsD109aTriggered()
    {
        if (D109aDeepDeclineVixQ1GuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D109a Deep Decline + VIX Stress + Q1 Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D109a cannot evaluate today.");
                return false;
            }
            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D109a Deep Decline + VIX Stress + Q1 Guard",
                    "VIX daily bars are unavailable or insufficient — D109a cannot evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double maxHigh = double.MinValue, minLow = double.MaxValue;
            int minLowIdx = -1;
            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D109a Deep Decline + VIX Stress + Q1 Guard",
                        "Not enough own-symbol history to form the full 4-day window — D109a cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].High > maxHigh) maxHigh = _d81DailyBars[idx].High;
                if (_d81DailyBars[idx].Low < minLow) { minLow = _d81DailyBars[idx].Low; minLowIdx = idx; }
            }
            if (maxHigh <= 0)
            {
                AlertRuleDataMissing("D109a Deep Decline + VIX Stress + Q1 Guard",
                    "Own-symbol daily bars contain a zero or negative high value within the 4-day " +
                    "window — likely corrupted data. D109a cannot evaluate today.");
                return false;
            }
            double decline = (maxHigh - minLow) / maxHigh * 100.0;
            if (decline < D109DeclineThreshold) return false;

            if (minLowIdx != n - 2) return false;

            var yesterdayBar = _d81DailyBars[n - 2];
            if (yesterdayBar.Close >= yesterdayBar.Open) return false;

            int vixN = _vixDailyBars.Count;
            if (vixN < 2)
            {
                AlertRuleDataMissing("D109a Deep Decline + VIX Stress + Q1 Guard",
                    "Not enough VIX history to read yesterday's own close — D109a cannot evaluate today.");
                return false;
            }
            double yesterdayVix = _vixDailyBars[vixN - 2].Close;
            if (yesterdayVix < D109VixFloor) return false;

            int yesterdayMonth = DailyBarTradeDate(yesterdayBar.OpenTime).Month;
            if (yesterdayMonth != 1 && yesterdayMonth != 2 && yesterdayMonth != 3) return false;

            Print("IRB |D109a: 4-day deep decline={0:F2}% (fresh, down-close, VIX={1:F2}, month={2}) — skip",
                  decline, yesterdayVix, yesterdayMonth);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg109a = $"D109a trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D109A_CHECK_FAILED", failMsg109a);
            Print("IRB |" + failMsg109a);
            SendAlert($"[{SymbolName}] D109a Check Failed", failMsg109a);
            return false;
        }
    }

    private bool IsD109bTriggered()
    {
        if (D109bDeepDeclineVixLargestRangeGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D109b Deep Decline + VIX Stress + Largest Range Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D109b cannot evaluate today.");
                return false;
            }
            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D109b Deep Decline + VIX Stress + Largest Range Guard",
                    "VIX daily bars are unavailable or insufficient — D109b cannot evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double maxHigh = double.MinValue, minLow = double.MaxValue;
            int minLowIdx = -1;
            double largestRange = double.MinValue;
            int largestRangeIdx = -1;
            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D109b Deep Decline + VIX Stress + Largest Range Guard",
                        "Not enough own-symbol history to form the full 4-day window — D109b cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].High > maxHigh) maxHigh = _d81DailyBars[idx].High;
                if (_d81DailyBars[idx].Low < minLow) { minLow = _d81DailyBars[idx].Low; minLowIdx = idx; }
                double dayRange = _d81DailyBars[idx].High - _d81DailyBars[idx].Low;
                if (dayRange > largestRange) { largestRange = dayRange; largestRangeIdx = idx; }
            }
            if (maxHigh <= 0)
            {
                AlertRuleDataMissing("D109b Deep Decline + VIX Stress + Largest Range Guard",
                    "Own-symbol daily bars contain a zero or negative high value within the 4-day " +
                    "window — likely corrupted data. D109b cannot evaluate today.");
                return false;
            }
            double decline = (maxHigh - minLow) / maxHigh * 100.0;
            if (decline < D109DeclineThreshold) return false;

            if (minLowIdx != n - 2) return false;

            var yesterdayBar = _d81DailyBars[n - 2];
            if (yesterdayBar.Close >= yesterdayBar.Open) return false;

            int vixN = _vixDailyBars.Count;
            if (vixN < 2)
            {
                AlertRuleDataMissing("D109b Deep Decline + VIX Stress + Largest Range Guard",
                    "Not enough VIX history to read yesterday's own close — D109b cannot evaluate today.");
                return false;
            }
            double yesterdayVix = _vixDailyBars[vixN - 2].Close;
            if (yesterdayVix < D109VixFloor) return false;

            if (largestRangeIdx != n - 2) return false;

            Print("IRB |D109b: 4-day deep decline={0:F2}% (fresh, down-close, VIX={1:F2}, " +
                  "largest range in window) — skip", decline, yesterdayVix);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg109b = $"D109b trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D109B_CHECK_FAILED", failMsg109b);
            Print("IRB |" + failMsg109b);
            SendAlert($"[{SymbolName}] D109b Check Failed", failMsg109b);
            return false;
        }
    }

    private bool IsD109cTriggered()
    {
        if (D109cDeepDeclineVixNewHighGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 25)
            {
                AlertRuleDataMissing("D109c Deep Decline + VIX Stress + Largest Range + VIX New High Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D109c cannot evaluate today.");
                return false;
            }
            if (_vixDailyBars == null || _vixDailyBars.Count < 22)
            {
                AlertRuleDataMissing("D109c Deep Decline + VIX Stress + Largest Range + VIX New High Guard",
                    "VIX daily bars are unavailable or insufficient (need at least 20 prior days " +
                    "plus yesterday) — D109c cannot evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double maxHigh = double.MinValue, minLow = double.MaxValue;
            int minLowIdx = -1;
            double largestRange = double.MinValue;
            int largestRangeIdx = -1;
            for (int idx = n - 5; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D109c Deep Decline + VIX Stress + Largest Range + VIX New High Guard",
                        "Not enough own-symbol history to form the full 4-day window — D109c cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].High > maxHigh) maxHigh = _d81DailyBars[idx].High;
                if (_d81DailyBars[idx].Low < minLow) { minLow = _d81DailyBars[idx].Low; minLowIdx = idx; }
                double dayRange = _d81DailyBars[idx].High - _d81DailyBars[idx].Low;
                if (dayRange > largestRange) { largestRange = dayRange; largestRangeIdx = idx; }
            }
            if (maxHigh <= 0)
            {
                AlertRuleDataMissing("D109c Deep Decline + VIX Stress + Largest Range + VIX New High Guard",
                    "Own-symbol daily bars contain a zero or negative high value within the 4-day " +
                    "window — likely corrupted data. D109c cannot evaluate today.");
                return false;
            }
            double decline = (maxHigh - minLow) / maxHigh * 100.0;
            if (decline < D109DeclineThreshold) return false;

            if (minLowIdx != n - 2) return false;

            var yesterdayBar = _d81DailyBars[n - 2];
            if (yesterdayBar.Close >= yesterdayBar.Open) return false;

            int vixN = _vixDailyBars.Count;
            double yesterdayVix = _vixDailyBars[vixN - 2].Close;
            if (yesterdayVix < D109VixFloor) return false;

            if (largestRangeIdx != n - 2) return false;

            double priorVixHigh = double.MinValue;
            for (int vi = vixN - 22; vi <= vixN - 3; vi++)
            {
                if (vi < 0)
                {
                    AlertRuleDataMissing("D109c Deep Decline + VIX Stress + Largest Range + VIX New High Guard",
                        "Not enough VIX history to form the full 20-day comparison window — D109c " +
                        "cannot evaluate today.");
                    return false;
                }
                if (_vixDailyBars[vi].Close > priorVixHigh) priorVixHigh = _vixDailyBars[vi].Close;
            }
            if (yesterdayVix <= priorVixHigh) return false;

            Print("IRB |D109c: 4-day deep decline={0:F2}% (fresh, down-close, VIX={1:F2}, " +
                  "largest range, VIX new 20-day high) — skip", decline, yesterdayVix);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg109c = $"D109c trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D109C_CHECK_FAILED", failMsg109c);
            Print("IRB |" + failMsg109c);
            SendAlert($"[{SymbolName}] D109c Check Failed", failMsg109c);
            return false;
        }
    }

    private bool IsD111Triggered()
    {
        if (D111FreshYieldSpikeGuardMode != 1) return false;

        try
        {
            int lookback = D111LookbackDays;
            if (_fiveYearYieldDailyBars == null || _fiveYearYieldDailyBars.Count < lookback + 2)
            {
                AlertRuleDataMissing("D111 Fresh Yield Spike + 10Y Confirmation Guard",
                    $"5-year yield daily bars are unavailable or insufficient (symbol " +
                    $"'{FiveYearYieldSymbolName}') — D111 cannot evaluate today.");
                return false;
            }
            int n = _fiveYearYieldDailyBars.Count;
            int yesterdayIdx = n - 2;
            double yesterdayHigh = _fiveYearYieldDailyBars[yesterdayIdx].High;

            if (yesterdayHigh <= 0)
            {
                AlertRuleDataMissing("D111 Fresh Yield Spike + 10Y Confirmation Guard",
                    "Yesterday's 5-year yield bar contains a zero or negative high value — likely " +
                    "corrupted data. D111 cannot evaluate today.");
                return false;
            }
            if (yesterdayHigh < D111YieldThreshold) return false;

            double maxPriorHigh = double.MinValue;
            for (int idx = yesterdayIdx - lookback; idx < yesterdayIdx; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D111 Fresh Yield Spike + 10Y Confirmation Guard",
                        "Not enough 5-year yield history to form the full lookback window — D111 " +
                        "cannot evaluate today.");
                    return false;
                }
                if (_fiveYearYieldDailyBars[idx].High > maxPriorHigh) maxPriorHigh = _fiveYearYieldDailyBars[idx].High;
            }
            if (yesterdayHigh < maxPriorHigh) return false;

            string yesterdayDate    = TradingDayOffset(dk(), -1);
            string threeDaysAgoDate = (yesterdayDate != null) ? TradingDayOffset(yesterdayDate, -3) : null;
            if (yesterdayDate == null || threeDaysAgoDate == null)
            {
                AlertRuleDataMissing("D111 Fresh Yield Spike + 10Y Confirmation Guard",
                    "Could not compute yesterday/3-days-ago dates for the 10-year confirmation — " +
                    "D111 cannot evaluate today.");
                return false;
            }

            double tenYearYesterday, tenYearThreeAgo;
            bool haveYesterday    = _hardcoded10YYield.TryGetValue(yesterdayDate, out tenYearYesterday);
            bool haveThreeDaysAgo = _hardcoded10YYield.TryGetValue(threeDaysAgoDate, out tenYearThreeAgo);

            if (!haveYesterday || !haveThreeDaysAgo)
            {

                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D111 Fresh Yield Spike + 10Y Confirmation Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D111 cannot evaluate today. Check " +
                        "FredUS10YSeries and the FRED API key.");
                    return false;
                }
                var tenYearHist = _fredHistory["US10Y"];
                tenYearYesterday = tenYearHist[tenYearHist.Count - 1];
                tenYearThreeAgo  = tenYearHist[tenYearHist.Count - 4];
            }

            double tenYearRise = tenYearYesterday - tenYearThreeAgo;
            if (tenYearRise < D111TenYearRiseThreshold) return false;

            Print("IRB |D111: yesterday's 5-year yield high={0:F3}% (fresh {1}-day high, >={2:F2}), " +
                  "10-year 3-day rise={3:F3}pp (>={4:F2}) — skip",
                  yesterdayHigh, lookback, D111YieldThreshold, tenYearRise, D111TenYearRiseThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg111 = $"D111 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D111_CHECK_FAILED", failMsg111);
            Print("IRB |" + failMsg111);
            SendAlert($"[{SymbolName}] D111 Check Failed", failMsg111);
            return false;
        }
    }

    private bool IsD111aTriggered()
    {
        if (D111aFreshCloseVixGuardMode != 1) return false;

        try
        {
            string today = dk();
            string yesterdayDate = TradingDayOffsetHolidayAware(today, -1);
            if (yesterdayDate == null)
            {
                AlertRuleDataMissing("D111a Fresh 5Y Close Spike Guard",
                    "Could not compute yesterday's date — D111a cannot evaluate today.");
                return false;
            }

            if (!_treasury5YCloseByDate.TryGetValue(yesterdayDate, out double yesterdayClose))
            {
                AlertRuleDataMissing("D111a Fresh 5Y Close Spike Guard",
                    $"Treasury.gov's own 5-year yield data for yesterday ({yesterdayDate}) is " +
                    $"not available — D111a cannot evaluate today. This rule does not fall back " +
                    $"to FRED by design (see its own code-comment for why). Total dates currently " +
                    $"held: {_treasury5YCloseByDate.Count}, fetched this session: " +
                    $"{_treasury5YFetchedThisSession}.");
                return false;
            }
            if (yesterdayClose <= 0)
            {
                AlertRuleDataMissing("D111a Fresh 5Y Close Spike Guard",
                    $"Treasury.gov's own 5-year yield value for {yesterdayDate} is zero or " +
                    "negative — likely corrupted data. D111a cannot evaluate today.");
                return false;
            }
            if (yesterdayClose < D111YieldThreshold) return false;

            string cursorDate = yesterdayDate;
            double maxPriorClose = double.MinValue;
            int foundDays = 0;
            for (int i = 0; i < D111LookbackDays; i++)
            {
                cursorDate = TradingDayOffsetHolidayAware(cursorDate, -1);
                if (cursorDate == null) break;
                if (_treasury5YCloseByDate.TryGetValue(cursorDate, out double priorClose))
                {
                    if (priorClose > maxPriorClose) maxPriorClose = priorClose;
                    foundDays++;
                }
            }
            if (foundDays < D111LookbackDays)
            {
                AlertRuleDataMissing("D111a Fresh 5Y Close Spike Guard",
                    $"Not enough Treasury.gov 5-year yield history to form the full " +
                    $"{D111LookbackDays}-day lookback window ({foundDays} of {D111LookbackDays} " +
                    "days found) — D111a cannot evaluate today.");
                return false;
            }
            if (yesterdayClose < maxPriorClose) return false;

            string threeDaysAgoDate = TradingDayOffsetHolidayAware(yesterdayDate, -3);
            if (threeDaysAgoDate == null)
            {
                AlertRuleDataMissing("D111a Fresh 5Y Close Spike Guard",
                    "Could not compute the 3-days-ago date for the 10-year confirmation — D111a " +
                    "cannot evaluate today.");
                return false;
            }

            double tenYearYesterday, tenYearThreeAgo;
            bool haveYesterday = _hardcoded10YYield.TryGetValue(yesterdayDate, out tenYearYesterday);
            bool haveThreeDaysAgo = _hardcoded10YYield.TryGetValue(threeDaysAgoDate, out tenYearThreeAgo);

            if (!haveYesterday || !haveThreeDaysAgo)
            {
                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D111a Fresh 5Y Close Spike Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D111a cannot evaluate today. Check " +
                        "FredUS10YSeries and the FRED API key.");
                    return false;
                }
                var tenYearHist = _fredHistory["US10Y"];
                tenYearYesterday = tenYearHist[tenYearHist.Count - 1];
                tenYearThreeAgo = tenYearHist[tenYearHist.Count - 4];
            }

            double tenYearRise = tenYearYesterday - tenYearThreeAgo;
            if (tenYearRise < D111TenYearRiseThreshold) return false;

            Print("IRB |D111a: yesterday's 5-year yield close={0:F3}% (fresh {1}-day close-high, " +
                  ">={2:F2}), 10-year 3-day rise={3:F3}pp (>={4:F2}) — skip",
                  yesterdayClose, D111LookbackDays, D111YieldThreshold, tenYearRise, D111TenYearRiseThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg111a = $"D111a trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D111A_CHECK_FAILED", failMsg111a);
            Print("IRB |" + failMsg111a);
            SendAlert($"[{SymbolName}] D111a Check Failed", failMsg111a);
            return false;
        }
    }

    private bool IsD111bTriggered()
    {
        if (D111bTwoYearRiseGuardMode != 1) return false;

        try
        {
            string today = dk();
            string yesterdayDate = TradingDayOffsetHolidayAware(today, -1);
            if (yesterdayDate == null)
            {
                AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                    "Could not compute yesterday's date — D111b cannot evaluate today.");
                return false;
            }

            if (!_treasury2YCloseByDate.TryGetValue(yesterdayDate, out double yesterdayClose2y))
            {
                AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                    $"Treasury.gov's own 2-year yield data for yesterday ({yesterdayDate}) is " +
                    $"not available — D111b cannot evaluate today. This rule does not fall back " +
                    $"to FRED by design. Total 2Y dates currently held: " +
                    $"{_treasury2YCloseByDate.Count}.");
                return false;
            }
            if (yesterdayClose2y <= 0)
            {
                AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                    $"Treasury.gov's own 2-year yield value for {yesterdayDate} is zero or " +
                    "negative — likely corrupted data. D111b cannot evaluate today.");
                return false;
            }

            string windowStartDate = yesterdayDate;
            for (int i = 0; i < D111bTwoYearRiseWindowDays; i++)
            {
                windowStartDate = TradingDayOffsetHolidayAware(windowStartDate, -1);
                if (windowStartDate == null)
                {
                    AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                        $"Could not step back {D111bTwoYearRiseWindowDays} trading days for the " +
                        "2-year rise window — D111b cannot evaluate today.");
                    return false;
                }
            }
            if (!_treasury2YCloseByDate.TryGetValue(windowStartDate, out double windowStartClose2y))
            {
                AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                    $"Treasury.gov's own 2-year yield data for the window-start date " +
                    $"({windowStartDate}) is not available — D111b cannot evaluate today.");
                return false;
            }
            double twoYearRise = yesterdayClose2y - windowStartClose2y;
            if (twoYearRise < D111bTwoYearRiseThreshold) return false;

            string threeDaysAgoDate = TradingDayOffsetHolidayAware(yesterdayDate, -3);
            if (threeDaysAgoDate == null)
            {
                AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                    "Could not compute the 3-days-ago date for the 10-year confirmation — D111b " +
                    "cannot evaluate today.");
                return false;
            }

            double tenYearYesterday, tenYearThreeAgo;
            bool haveYesterday = _hardcoded10YYield.TryGetValue(yesterdayDate, out tenYearYesterday);
            bool haveThreeDaysAgo = _hardcoded10YYield.TryGetValue(threeDaysAgoDate, out tenYearThreeAgo);

            if (!haveYesterday || !haveThreeDaysAgo)
            {
                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D111b 2Y Rise + 10Y Confirmation Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D111b cannot evaluate today. Check " +
                        "FredUS10YSeries and the FRED API key.");
                    return false;
                }
                var tenYearHist = _fredHistory["US10Y"];
                tenYearYesterday = tenYearHist[tenYearHist.Count - 1];
                tenYearThreeAgo = tenYearHist[tenYearHist.Count - 4];
            }

            double tenYearRise = tenYearYesterday - tenYearThreeAgo;
            if (tenYearRise < D111bTenYearRiseThreshold) return false;

            Print("IRB |D111b: 2-year yield rise={0:F3}pp over {1} days (>={2:F2}), 10-year 3-day " +
                  "rise={3:F3}pp (>={4:F2}) — skip",
                  twoYearRise, D111bTwoYearRiseWindowDays, D111bTwoYearRiseThreshold,
                  tenYearRise, D111bTenYearRiseThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg111b = $"D111b trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D111B_CHECK_FAILED", failMsg111b);
            Print("IRB |" + failMsg111b);
            SendAlert($"[{SymbolName}] D111b Check Failed", failMsg111b);
            return false;
        }
    }

    private bool IsD111cTriggered()
    {
        if (D111cVixRangeProxyGuardMode != 1) return false;

        try
        {
            string today = dk();
            string yesterdayDate = TradingDayOffsetHolidayAware(today, -1);
            if (yesterdayDate == null)
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    "Could not compute yesterday's date — D111c cannot evaluate today.");
                return false;
            }

            if (!_treasury2YCloseByDate.TryGetValue(yesterdayDate, out double yesterdayClose2y))
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    $"Treasury.gov's own 2-year yield data for yesterday ({yesterdayDate}) is " +
                    "not available — D111c cannot evaluate today. This rule does not fall back " +
                    "to FRED by design, the same policy already established for D111a/D111b.");
                return false;
            }
            if (yesterdayClose2y <= 0)
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    $"Treasury.gov's own 2-year yield value for {yesterdayDate} is zero or " +
                    "negative — likely corrupted data. D111c cannot evaluate today.");
                return false;
            }

            string windowStartDate = yesterdayDate;
            for (int i = 0; i < D111bTwoYearRiseWindowDays; i++)
            {
                windowStartDate = TradingDayOffsetHolidayAware(windowStartDate, -1);
                if (windowStartDate == null)
                {
                    AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                        $"Could not step back {D111bTwoYearRiseWindowDays} trading days for the " +
                        "2-year rise window — D111c cannot evaluate today.");
                    return false;
                }
            }
            if (!_treasury2YCloseByDate.TryGetValue(windowStartDate, out double windowStartClose2y))
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    $"Treasury.gov's own 2-year yield data for the window-start date " +
                    $"({windowStartDate}) is not available — D111c cannot evaluate today.");
                return false;
            }
            double twoYearRise = yesterdayClose2y - windowStartClose2y;
            if (twoYearRise < D111bTwoYearRiseThreshold) return false;

            string threeDaysAgoDate = TradingDayOffsetHolidayAware(yesterdayDate, -3);
            if (threeDaysAgoDate == null)
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    "Could not compute the 3-days-ago date for the 10-year confirmation — D111c " +
                    "cannot evaluate today.");
                return false;
            }

            double tenYearYesterday, tenYearThreeAgo;
            bool haveYesterday = _hardcoded10YYield.TryGetValue(yesterdayDate, out tenYearYesterday);
            bool haveThreeDaysAgo = _hardcoded10YYield.TryGetValue(threeDaysAgoDate, out tenYearThreeAgo);

            if (!haveYesterday || !haveThreeDaysAgo)
            {
                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D111c cannot evaluate today.");
                    return false;
                }
                var tenYearHist = _fredHistory["US10Y"];
                tenYearYesterday = tenYearHist[tenYearHist.Count - 1];
                tenYearThreeAgo = tenYearHist[tenYearHist.Count - 4];
            }

            double tenYearRise = tenYearYesterday - tenYearThreeAgo;
            if (tenYearRise < D111bTenYearRiseThreshold) return false;

            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    "VIX daily bars are unavailable or insufficient — D111c cannot evaluate today.");
                return false;
            }
            int vixN = _vixDailyBars.Count;
            var yesterdayVixBar = _vixDailyBars[vixN - 2];
            if (yesterdayVixBar.Open <= 0)
            {
                AlertRuleDataMissing("D111c 2Y+10Y Confirmation + VIX Range Proxy Guard",
                    "Yesterday's own VIX bar contains a zero or negative open — likely corrupted " +
                    "data. D111c cannot evaluate today.");
                return false;
            }
            double vixRangePct = (yesterdayVixBar.High - yesterdayVixBar.Low) / yesterdayVixBar.Open * 100.0;
            if (vixRangePct < D111cVixRangeFloor) return false;

            Print("IRB |D111c: 2-year rise={0:F3}pp (>={1:F2}), 10-year rise={2:F3}pp (>={3:F2}), " +
                  "VIX intraday range={4:F2}% (>={5:F2}) — skip",
                  twoYearRise, D111bTwoYearRiseThreshold, tenYearRise, D111bTenYearRiseThreshold,
                  vixRangePct, D111cVixRangeFloor);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg111c = $"D111c trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D111C_CHECK_FAILED", failMsg111c);
            Print("IRB |" + failMsg111c);
            SendAlert($"[{SymbolName}] D111c Check Failed", failMsg111c);
            return false;
        }
    }

    private bool IsD111dTriggered()
    {
        if (D111dFreshIntradayHighGuardMode != 1) return false;

        try
        {
            int lookback = D111dLookbackDays;
            if (_d111dYieldDailyBars == null || _d111dYieldDailyBars.Count < lookback + 2)
            {
                AlertRuleDataMissing("D111d Fresh Intraday Yield High + 10Y Confirmation Guard",
                    $"Daily bars are unavailable or insufficient (symbol '{D111dSymbolName}') — " +
                    "D111d cannot evaluate today. This rule requires a real, working broker " +
                    "symbol configured in D111dSymbolName, which is empty by default.");
                return false;
            }
            int n = _d111dYieldDailyBars.Count;
            int yesterdayIdx = n - 2;
            double yesterdayHigh = _d111dYieldDailyBars[yesterdayIdx].High;

            if (yesterdayHigh <= 0)
            {
                AlertRuleDataMissing("D111d Fresh Intraday Yield High + 10Y Confirmation Guard",
                    "Yesterday's own bar contains a zero or negative high value — likely " +
                    "corrupted data. D111d cannot evaluate today.");
                return false;
            }

            if (yesterdayHigh < D111YieldThreshold) return false;

            double maxPriorHigh = double.MinValue;
            for (int idx = yesterdayIdx - lookback; idx < yesterdayIdx; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D111d Fresh Intraday Yield High + 10Y Confirmation Guard",
                        "Not enough history to form the full lookback window — D111d cannot " +
                        "evaluate today.");
                    return false;
                }
                if (_d111dYieldDailyBars[idx].High > maxPriorHigh) maxPriorHigh = _d111dYieldDailyBars[idx].High;
            }
            if (yesterdayHigh < maxPriorHigh) return false;

            string yesterdayDate = TradingDayOffsetHolidayAware(dk(), -1);
            string threeDaysAgoDate = (yesterdayDate != null) ? TradingDayOffsetHolidayAware(yesterdayDate, -3) : null;
            if (yesterdayDate == null || threeDaysAgoDate == null)
            {
                AlertRuleDataMissing("D111d Fresh Intraday Yield High + 10Y Confirmation Guard",
                    "Could not compute yesterday/3-days-ago dates for the 10-year confirmation — " +
                    "D111d cannot evaluate today.");
                return false;
            }

            double tenYearYesterday, tenYearThreeAgo;
            bool haveYesterday = _hardcoded10YYield.TryGetValue(yesterdayDate, out tenYearYesterday);
            bool haveThreeDaysAgo = _hardcoded10YYield.TryGetValue(threeDaysAgoDate, out tenYearThreeAgo);

            if (!haveYesterday || !haveThreeDaysAgo)
            {
                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D111d Fresh Intraday Yield High + 10Y Confirmation Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D111d cannot evaluate today.");
                    return false;
                }
                var tenYearHist = _fredHistory["US10Y"];
                tenYearYesterday = tenYearHist[tenYearHist.Count - 1];
                tenYearThreeAgo = tenYearHist[tenYearHist.Count - 4];
            }

            double tenYearRise = tenYearYesterday - tenYearThreeAgo;
            if (tenYearRise < D111bTenYearRiseThreshold) return false;

            Print("IRB |D111d: yesterday's own high={0:F3} (fresh {1}-day high, >={2:F2}), " +
                  "10-year 3-day rise={3:F3}pp (>={4:F2}) — skip",
                  yesterdayHigh, lookback, D111YieldThreshold, tenYearRise, D111bTenYearRiseThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg111d = $"D111d trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D111D_CHECK_FAILED", failMsg111d);
            Print("IRB |" + failMsg111d);
            SendAlert($"[{SymbolName}] D111d Check Failed", failMsg111d);
            return false;
        }
    }

    private bool IsD112Triggered()
    {
        if (D112FreshRallyLowVixGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 9)
            {
                AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D112 cannot evaluate " +
                    "today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double windowLow = double.MaxValue, windowHigh = double.MinValue;
            for (int idx = n - 4; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                        "Not enough own-symbol history to form the full 3-day rally window — D112 " +
                        "cannot evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].Low < windowLow) windowLow = _d81DailyBars[idx].Low;
                if (_d81DailyBars[idx].High > windowHigh) windowHigh = _d81DailyBars[idx].High;
            }
            if (windowLow <= 0)
            {
                AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                    "Own-symbol daily bars contain a zero or negative low value within the 3-day " +
                    "window — likely corrupted data. D112 cannot evaluate today.");
                return false;
            }
            double rise = (windowHigh - windowLow) / windowLow * 100.0;
            if (rise < D112RiseThreshold) return false;

            int priorStartIdx = n - 9;
            int rallyBaselineIdx = n - 5;
            if (priorStartIdx < 0)
            {
                AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                    "Not enough own-symbol history to form the full prior-decline window — D112 " +
                    "cannot evaluate today.");
                return false;
            }
            double priorStartClose = _d81DailyBars[priorStartIdx].Close;
            double rallyBaselineClose = _d81DailyBars[rallyBaselineIdx].Close;
            if (priorStartClose <= 0)
            {
                AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                    "Own-symbol daily bars contain a zero or negative close value in the prior-" +
                    "decline window — likely corrupted data. D112 cannot evaluate today.");
                return false;
            }
            double priorChange = (rallyBaselineClose - priorStartClose) / priorStartClose * 100.0;
            if (priorChange > -D112PriorDeclineThreshold) return false;

            string yesterdayDate = TradingDayOffsetHolidayAware(dk(), -1);
            string threeDaysAgoDate = (yesterdayDate != null) ? TradingDayOffsetHolidayAware(yesterdayDate, -3) : null;
            if (yesterdayDate == null || threeDaysAgoDate == null)
            {
                AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                    "Could not compute yesterday/3-days-ago dates for the 10-year confirmation — " +
                    "D112 cannot evaluate today.");
                return false;
            }

            double tenYearYesterday, tenYearThreeAgo;
            bool haveYesterday = _hardcoded10YYield.TryGetValue(yesterdayDate, out tenYearYesterday);
            bool haveThreeDaysAgo = _hardcoded10YYield.TryGetValue(threeDaysAgoDate, out tenYearThreeAgo);

            if (!haveYesterday || !haveThreeDaysAgo)
            {
                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D112 Rally + 10Y Decline + Prior Pullback Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D112 cannot evaluate today. Check " +
                        "FredUS10YSeries and the FRED API key.");
                    return false;
                }
                var tenYearHist = _fredHistory["US10Y"];
                tenYearYesterday = tenYearHist[tenYearHist.Count - 1];
                tenYearThreeAgo = tenYearHist[tenYearHist.Count - 4];
            }

            double tenYearChange = tenYearYesterday - tenYearThreeAgo;
            if (tenYearChange > -D112TenYearDeclineThreshold) return false;

            Print("IRB |D112: 3-day rise={0:F3}% (>={1:F2}), 10-year 3-day change={2:F3}pp (<=-{3:F2}), " +
                  "prior 5-day change={4:F3}% (<=-{5:F2}) — skip",
                  rise, D112RiseThreshold, tenYearChange, D112TenYearDeclineThreshold,
                  priorChange, D112PriorDeclineThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg112 = $"D112 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D112_CHECK_FAILED", failMsg112);
            Print("IRB |" + failMsg112);
            SendAlert($"[{SymbolName}] D112 Check Failed", failMsg112);
            return false;
        }
    }

    private bool IsD112bTriggered()
    {
        if (D112bSharpRallyAfterPullbackGuardMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < 9)
        {
            AlertRuleDataMissing("D112b Sharp Rally After Genuine Pullback Guard",
                "Own-symbol daily bars are unavailable or insufficient — D112b cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;

        double windowLow = double.MaxValue, windowHigh = double.MinValue;
        for (int idx = n - 4; idx <= n - 2; idx++)
        {
            if (idx < 0)
            {
                AlertRuleDataMissing("D112b Sharp Rally After Genuine Pullback Guard",
                    "Not enough own-symbol history to form the full 3-day rally window — D112b " +
                    "cannot evaluate today.");
                return false;
            }
            if (_d81DailyBars[idx].Low < windowLow) windowLow = _d81DailyBars[idx].Low;
            if (_d81DailyBars[idx].High > windowHigh) windowHigh = _d81DailyBars[idx].High;
        }
        if (windowLow <= 0)
        {
            AlertRuleDataMissing("D112b Sharp Rally After Genuine Pullback Guard",
                "Own-symbol daily bars contain a zero or negative low value within the 3-day " +
                "window — likely corrupted data. D112b cannot evaluate today.");
            return false;
        }
        double rise = (windowHigh - windowLow) / windowLow * 100.0;
        if (rise < D112bRiseThreshold) return false;

        int priorStartIdx = n - 9;
        int rallyStartIdx = n - 5;
        if (priorStartIdx < 0)
        {
            AlertRuleDataMissing("D112b Sharp Rally After Genuine Pullback Guard",
                "Not enough own-symbol history to form the full prior-decline window — D112b " +
                "cannot evaluate today.");
            return false;
        }
        double priorStartClose = _d81DailyBars[priorStartIdx].Close;
        double rallyStartClose = _d81DailyBars[rallyStartIdx].Close;
        if (priorStartClose <= 0)
        {
            AlertRuleDataMissing("D112b Sharp Rally After Genuine Pullback Guard",
                "Own-symbol daily bars contain a zero or negative close value in the prior-" +
                "decline window — likely corrupted data. D112b cannot evaluate today.");
            return false;
        }
        double priorChange = (rallyStartClose - priorStartClose) / priorStartClose * 100.0;
        if (priorChange > -D112bPriorDeclineThreshold) return false;

        Print("IRB |D112b: 3-day rise={0:F3}% (>={1:F2}), prior 5-day change={2:F3}% (<=-{3:F2}) — skip",
              rise, D112bRiseThreshold, priorChange, D112bPriorDeclineThreshold);
        return true;
    }

    private bool IsD113Triggered()
    {
        if (D113CoolingCpiGuardMode != 1) return false;

        try
        {
            string today = dk();
            string yesterday = TradingDayOffsetHolidayAware(today, -1);
            if (yesterday == null) return false;

            var allDates = new System.Collections.Generic.List<string>();
            foreach (var k in _hardcodedCPIYoYActual.Keys) allDates.Add(k);
            foreach (var k in _liveCPIYoYActual.Keys) if (!allDates.Contains(k)) allDates.Add(k);
            allDates.Sort(StringComparer.Ordinal);

            string mostRecent = null, secondMostRecent = null;
            foreach (var d in allDates)
            {
                if (string.Compare(d, today, StringComparison.Ordinal) >= 0) continue;
                if (mostRecent == null || string.Compare(d, mostRecent, StringComparison.Ordinal) > 0)
                {
                    secondMostRecent = mostRecent;
                    mostRecent = d;
                }
                else if (secondMostRecent == null || string.Compare(d, secondMostRecent, StringComparison.Ordinal) > 0)
                {
                    secondMostRecent = d;
                }
            }

            if (mostRecent == null || secondMostRecent == null)
            {
                AlertRuleDataMissing("D113 Day-After Cooling-CPI Guard",
                    "Not enough CPI YoY release history (hardcoded + live combined) to evaluate — " +
                    "D113 cannot evaluate today.");
                return false;
            }

            if (mostRecent != yesterday) return false;

            double mostRecentVal    = _hardcodedCPIYoYActual.ContainsKey(mostRecent)
                ? _hardcodedCPIYoYActual[mostRecent] : _liveCPIYoYActual[mostRecent];
            double secondMostRecentVal = _hardcodedCPIYoYActual.ContainsKey(secondMostRecent)
                ? _hardcodedCPIYoYActual[secondMostRecent] : _liveCPIYoYActual[secondMostRecent];

            double drop = secondMostRecentVal - mostRecentVal;
            if (drop < D113YoYDropThreshold) return false;

            Print("IRB |D113: CPI YoY dropped {0:F1}pp ({1:F1}% -> {2:F1}%) on {3} (yesterday), " +
                  ">={4:F1} — skip", drop, secondMostRecentVal, mostRecentVal, mostRecent,
                  D113YoYDropThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg113 = $"D113 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D113_CHECK_FAILED", failMsg113);
            Print("IRB |" + failMsg113);
            SendAlert($"[{SymbolName}] D113 Check Failed", failMsg113);
            return false;
        }
    }

    private double GetCpiYoYValue(string releaseDate)
    {
        return _hardcodedCPIYoYActual.ContainsKey(releaseDate)
            ? _hardcodedCPIYoYActual[releaseDate] : _liveCPIYoYActual[releaseDate];
    }

    private bool IsD113aTriggered()
    {
        if (D113aStreakGuardMode != 1) return false;

        try
        {
            string today = dk();
            string yesterday = TradingDayOffsetHolidayAware(today, -1);
            if (yesterday == null) return false;

            var allDates = new System.Collections.Generic.List<string>();
            foreach (var k in _hardcodedCPIYoYActual.Keys) allDates.Add(k);
            foreach (var k in _liveCPIYoYActual.Keys) if (!allDates.Contains(k)) allDates.Add(k);
            allDates.Sort(StringComparer.Ordinal);

            var priorReleases = new System.Collections.Generic.List<string>();
            foreach (var d in allDates)
                if (string.Compare(d, today, StringComparison.Ordinal) < 0) priorReleases.Add(d);

            if (priorReleases.Count < D113aStreakThreshold + 1)
            {
                AlertRuleDataMissing("D113a Cooling CPI + Long Decline Streak Guard",
                    "Not enough CPI YoY release history (hardcoded + live combined) to evaluate " +
                    "the full decline streak — D113a cannot evaluate today.");
                return false;
            }

            string mostRecent = priorReleases[priorReleases.Count - 1];
            if (mostRecent != yesterday) return false;

            double mostRecentVal = GetCpiYoYValue(mostRecent);
            double secondMostRecentVal = GetCpiYoYValue(priorReleases[priorReleases.Count - 2]);
            double drop = secondMostRecentVal - mostRecentVal;
            if (drop < D113aYoYDropThreshold) return false;

            int streak = 0;
            int idx = priorReleases.Count - 1;
            while (idx >= 1 && GetCpiYoYValue(priorReleases[idx]) < GetCpiYoYValue(priorReleases[idx - 1]))
            {
                streak++;
                idx--;
            }
            if (streak < D113aStreakThreshold) return false;

            Print("IRB |D113a: CPI YoY dropped {0:F1}pp ({1:F1}% -> {2:F1}%) on {3} (yesterday), " +
                  "consecutive decline streak={4} (>={5}) — skip",
                  drop, secondMostRecentVal, mostRecentVal, mostRecent, streak, D113aStreakThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg113a = $"D113a trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D113A_CHECK_FAILED", failMsg113a);
            Print("IRB |" + failMsg113a);
            SendAlert($"[{SymbolName}] D113a Check Failed", failMsg113a);
            return false;
        }
    }

    private bool IsD113bTriggered()
    {
        if (D113bLevelGuardMode != 1) return false;

        try
        {
            string today = dk();
            string yesterday = TradingDayOffsetHolidayAware(today, -1);
            if (yesterday == null) return false;

            var allDates = new System.Collections.Generic.List<string>();
            foreach (var k in _hardcodedCPIYoYActual.Keys) allDates.Add(k);
            foreach (var k in _liveCPIYoYActual.Keys) if (!allDates.Contains(k)) allDates.Add(k);
            allDates.Sort(StringComparer.Ordinal);

            string mostRecent = null, secondMostRecent = null;
            foreach (var d in allDates)
            {
                if (string.Compare(d, today, StringComparison.Ordinal) >= 0) continue;
                if (mostRecent == null || string.Compare(d, mostRecent, StringComparison.Ordinal) > 0)
                {
                    secondMostRecent = mostRecent;
                    mostRecent = d;
                }
                else if (secondMostRecent == null || string.Compare(d, secondMostRecent, StringComparison.Ordinal) > 0)
                {
                    secondMostRecent = d;
                }
            }

            if (mostRecent == null || secondMostRecent == null)
            {
                AlertRuleDataMissing("D113b Cooling CPI + Low Resulting Level Guard",
                    "Not enough CPI YoY release history (hardcoded + live combined) to evaluate — " +
                    "D113b cannot evaluate today.");
                return false;
            }

            if (mostRecent != yesterday) return false;

            double mostRecentVal    = _hardcodedCPIYoYActual.ContainsKey(mostRecent)
                ? _hardcodedCPIYoYActual[mostRecent] : _liveCPIYoYActual[mostRecent];
            double secondMostRecentVal = _hardcodedCPIYoYActual.ContainsKey(secondMostRecent)
                ? _hardcodedCPIYoYActual[secondMostRecent] : _liveCPIYoYActual[secondMostRecent];

            double drop = secondMostRecentVal - mostRecentVal;
            if (drop < D113YoYDropThreshold) return false;
            if (mostRecentVal > D113bLevelThreshold) return false;

            Print("IRB |D113b: CPI YoY dropped {0:F1}pp ({1:F1}% -> {2:F1}%) on {3} (yesterday), " +
                  "resulting level<={4:F1} — skip", drop, secondMostRecentVal, mostRecentVal,
                  mostRecent, D113bLevelThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg113b = $"D113b trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D113B_CHECK_FAILED", failMsg113b);
            Print("IRB |" + failMsg113b);
            SendAlert($"[{SymbolName}] D113b Check Failed", failMsg113b);
            return false;
        }
    }

    private bool IsD114Triggered()
    {
        if (D114FiveDayRallyQuietZoneGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D114 5-Day Rally + Quiet Zone Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D114 cannot evaluate " +
                    "today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double windowLow = double.MaxValue, windowHigh = double.MinValue;
            for (int idx = n - 6; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D114 5-Day Rally + Quiet Zone Guard",
                        "Not enough own-symbol history to form the full 5-day window — D114 " +
                        "cannot evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].Low < windowLow) windowLow = _d81DailyBars[idx].Low;
                if (_d81DailyBars[idx].High > windowHigh) windowHigh = _d81DailyBars[idx].High;
            }
            if (windowLow <= 0)
            {
                AlertRuleDataMissing("D114 5-Day Rally + Quiet Zone Guard",
                    "Own-symbol daily bars contain a zero or negative low value within the 5-day " +
                    "window — likely corrupted data. D114 cannot evaluate today.");
                return false;
            }
            double rise = (windowHigh - windowLow) / windowLow * 100.0;
            if (rise < D114RiseThreshold) return false;

            double todayOpen = GetZoneOpen();
            double todayHigh = GetZoneHigh();
            double todayLow  = GetZoneLow();
            if (todayOpen <= 0 || todayHigh <= 0 || todayHigh < todayLow)
            {
                AlertRuleDataMissing("D114 5-Day Rally + Quiet Zone Guard",
                    "Zone-formation data is unavailable or incomplete — D114 cannot evaluate " +
                    "today.");
                return false;
            }
            double todayZoneRangePct = (todayHigh - todayLow) / todayOpen * 100.0;
            if (todayZoneRangePct > D114ZoneRangeCeiling) return false;

            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D114 5-Day Rally + Quiet Zone Guard",
                    $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                    "D114 cannot evaluate today.");
                return false;
            }
            double yesterdayVix114 = _vixDailyBars[_vixDailyBars.Count - 2].Close;
            if (yesterdayVix114 > D114VixCeiling) return false;

            Print("IRB |D114: 5-day rise={0:F3}% (>={1:F2}), today's zone-range={2:F3}% (<={3:F2}), " +
                  "yesterday's VIX={4:F1} (<={5:F1}) — skip",
                  rise, D114RiseThreshold, todayZoneRangePct, D114ZoneRangeCeiling,
                  yesterdayVix114, D114VixCeiling);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg114 = $"D114 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D114_CHECK_FAILED", failMsg114);
            Print("IRB |" + failMsg114);
            SendAlert($"[{SymbolName}] D114 Check Failed", failMsg114);
            return false;
        }
    }

    private bool IsD115Triggered()
    {
        if (D115FiveDayRallyQuietZoneSaferGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D115 5-Day Rally + Quiet Zone Guard (Safer Variant)",
                    "Own-symbol daily bars are unavailable or insufficient — D115 cannot evaluate " +
                    "today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double windowLow = double.MaxValue, windowHigh = double.MinValue;
            for (int idx = n - 6; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D115 5-Day Rally + Quiet Zone Guard (Safer Variant)",
                        "Not enough own-symbol history to form the full 5-day window — D115 " +
                        "cannot evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].Low < windowLow) windowLow = _d81DailyBars[idx].Low;
                if (_d81DailyBars[idx].High > windowHigh) windowHigh = _d81DailyBars[idx].High;
            }
            if (windowLow <= 0)
            {
                AlertRuleDataMissing("D115 5-Day Rally + Quiet Zone Guard (Safer Variant)",
                    "Own-symbol daily bars contain a zero or negative low value within the 5-day " +
                    "window — likely corrupted data. D115 cannot evaluate today.");
                return false;
            }
            double rise = (windowHigh - windowLow) / windowLow * 100.0;
            if (rise < D115RiseThreshold) return false;

            double todayOpen115 = GetZoneOpen();
            double todayHigh115 = GetZoneHigh();
            double todayLow115  = GetZoneLow();
            if (todayOpen115 <= 0 || todayHigh115 <= 0 || todayHigh115 < todayLow115)
            {
                AlertRuleDataMissing("D115 5-Day Rally + Quiet Zone Guard (Safer Variant)",
                    "Zone-formation data is unavailable or incomplete — D115 cannot evaluate " +
                    "today.");
                return false;
            }
            double todayZoneRangePct115 = (todayHigh115 - todayLow115) / todayOpen115 * 100.0;
            if (todayZoneRangePct115 > D115ZoneRangeCeiling) return false;

            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D115 5-Day Rally + Quiet Zone Guard (Safer Variant)",
                    $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                    "D115 cannot evaluate today.");
                return false;
            }
            double yesterdayVix115 = _vixDailyBars[_vixDailyBars.Count - 2].Close;
            if (yesterdayVix115 > D115VixCeiling) return false;

            Print("IRB |D115: 5-day rise={0:F3}% (>={1:F2}), today's zone-range={2:F3}% (<={3:F2}), " +
                  "yesterday's VIX={4:F1} (<={5:F1}) — skip",
                  rise, D115RiseThreshold, todayZoneRangePct115, D115ZoneRangeCeiling,
                  yesterdayVix115, D115VixCeiling);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg115 = $"D115 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D115_CHECK_FAILED", failMsg115);
            Print("IRB |" + failMsg115);
            SendAlert($"[{SymbolName}] D115 Check Failed", failMsg115);
            return false;
        }
    }

    private bool IsD115bTriggered()
    {
        if (D115bExclusionBandGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < 6)
            {
                AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D115b cannot " +
                    "evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            double windowLow = double.MaxValue, windowHigh = double.MinValue;
            for (int idx = n - 6; idx <= n - 2; idx++)
            {
                if (idx < 0)
                {
                    AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                        "Not enough own-symbol history to form the full 5-day window — D115b " +
                        "cannot evaluate today.");
                    return false;
                }
                if (_d81DailyBars[idx].Low < windowLow) windowLow = _d81DailyBars[idx].Low;
                if (_d81DailyBars[idx].High > windowHigh) windowHigh = _d81DailyBars[idx].High;
            }
            if (windowLow <= 0)
            {
                AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                    "Own-symbol daily bars contain a zero or negative low value within the 5-day " +
                    "window — likely corrupted data. D115b cannot evaluate today.");
                return false;
            }
            double rise = (windowHigh - windowLow) / windowLow * 100.0;
            if (rise < D115RiseThreshold) return false;

            double todayOpen115b = GetZoneOpen();
            double todayHigh115b = GetZoneHigh();
            double todayLow115b  = GetZoneLow();
            if (todayOpen115b <= 0 || todayHigh115b <= 0 || todayHigh115b < todayLow115b)
            {
                AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                    "Zone-formation data is unavailable or incomplete — D115b cannot evaluate " +
                    "today.");
                return false;
            }
            double todayZoneRangePct115b = (todayHigh115b - todayLow115b) / todayOpen115b * 100.0;
            if (todayZoneRangePct115b > D115ZoneRangeCeiling) return false;

            if (_vixDailyBars == null || _vixDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                    $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                    "D115b cannot evaluate today.");
                return false;
            }
            double yesterdayVix115b = _vixDailyBars[_vixDailyBars.Count - 2].Close;
            if (yesterdayVix115b > D115VixCeiling) return false;

            string yesterdayDate115b = TradingDayOffsetHolidayAware(dk(), -1);
            string threeDaysAgoDate115b = (yesterdayDate115b != null)
                ? TradingDayOffsetHolidayAware(yesterdayDate115b, -3) : null;
            if (yesterdayDate115b == null || threeDaysAgoDate115b == null)
            {
                AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                    "Could not compute yesterday/3-days-ago dates for the 10-year exclusion band " +
                    "— D115b cannot evaluate today.");
                return false;
            }

            double tenYearYesterday115b, tenYearThreeAgo115b;
            bool haveYesterday115b = _hardcoded10YYield.TryGetValue(yesterdayDate115b, out tenYearYesterday115b);
            bool haveThreeDaysAgo115b = _hardcoded10YYield.TryGetValue(threeDaysAgoDate115b, out tenYearThreeAgo115b);

            if (!haveYesterday115b || !haveThreeDaysAgo115b)
            {
                if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < 4)
                {
                    AlertRuleDataMissing("D115b Rally + Quiet Zone + VIX + 10Y Exclusion Band Guard",
                        "10-year yield data is unavailable for this date in both the hardcoded " +
                        "dataset and live FRED history — D115b cannot evaluate today.");
                    return false;
                }
                var tenYearHist115b = _fredHistory["US10Y"];
                tenYearYesterday115b = tenYearHist115b[tenYearHist115b.Count - 1];
                tenYearThreeAgo115b = tenYearHist115b[tenYearHist115b.Count - 4];
            }

            double tenYearChange115b = tenYearYesterday115b - tenYearThreeAgo115b;
            if (tenYearChange115b > D115bExclusionBandLower && tenYearChange115b < D115bExclusionBandUpper)
                return false;

            Print("IRB |D115b: 5-day rise={0:F3}% (>={1:F2}), zone-range={2:F3}% (<={3:F2}), " +
                  "VIX={4:F1} (<={5:F1}), 10Y 3-day change={6:F3}pp (outside band {7:F2}-{8:F2}) " +
                  "— skip", rise, D115RiseThreshold, todayZoneRangePct115b, D115ZoneRangeCeiling,
                  yesterdayVix115b, D115VixCeiling, tenYearChange115b, D115bExclusionBandLower,
                  D115bExclusionBandUpper);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg115b = $"D115b trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D115B_CHECK_FAILED", failMsg115b);
            Print("IRB |" + failMsg115b);
            SendAlert($"[{SymbolName}] D115b Check Failed", failMsg115b);
            return false;
        }
    }

    private double D1SeriesRisePct(Bars bars, int days, string label)
    {
        if (bars == null || bars.Count < days + 2)
        {
            AlertRuleDataMissing(label,
                "Daily bars are unavailable or insufficient — the D1 variant cannot evaluate today.");
            return double.NaN;
        }
        int n = bars.Count;
        double latest = bars[n - 2].Close;
        double older  = bars[n - 2 - days].Close;
        if (latest <= 0 || older <= 0)
        {
            AlertRuleDataMissing(label,
                "Daily bars contain a zero or negative close — likely corrupted data. The D1 " +
                "variant cannot evaluate today.");
            return double.NaN;
        }
        return (latest - older) / older * 100.0;
    }

    private double D1ZoneRangePct(string label)
    {
        double zo = GetZoneOpen(), zh = GetZoneHigh(), zl = GetZoneLow();
        if (zo <= 0 || zh <= 0 || zh < zl)
        {
            AlertRuleDataMissing(label,
                "Zone-formation data is unavailable or incomplete — the D1 variant cannot " +
                "evaluate today.");
            return double.NaN;
        }
        return (zh - zl) / zo * 100.0;
    }

    private double D1PrevVix(string label)
    {
        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing(label,
                "VIX daily bars are unavailable — the D1 variant cannot evaluate today.");
            return double.NaN;
        }
        double v = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (v <= 0)
        {
            AlertRuleDataMissing(label,
                "VIX daily bars contain a zero or negative close — likely corrupted data.");
            return double.NaN;
        }
        return v;
    }

    private bool D1WideZoneHolds(double minPct, string label)
    {
        double z = D1ZoneRangePct(label);
        if (double.IsNaN(z)) return false;
        return z >= minPct;
    }

    private bool D1CalmRallyHolds(bool requireDow, string label)
    {
        double v = D1PrevVix(label);
        if (double.IsNaN(v)) return false;
        if (v >= D1bVixCeiling) return false;

        double q = D1SeriesRisePct(_d122QqqDailyBars, 5, label + " (QQQ)");
        if (double.IsNaN(q)) return false;
        if (q < D1bQqqRiseMin) return false;

        if (requireDow)
        {
            double dd = D1SeriesRisePct(_d81DailyBars, 5, label + " (own-symbol daily)");
            if (double.IsNaN(dd)) return false;
            if (dd < D1bDowRiseMin) return false;
        }
        return true;
    }

    private bool IsD7aTriggered()
    {
        if (D7aEasterQuietZoneMode != 1) return false;
        try
        {
            if (!IsNearEaster(dk(), false, -2, 1)) return false;
            double z = D1ZoneRangePct("D7a Easter + Quiet Zone");
            if (double.IsNaN(z)) return false;
            if (z > D7aZoneRangeMax) return false;
            Print("IRB |D7a: Easter holiday with zone range {0:F3}% (<= {1:F2}%) — thin European session, skip",
                  z, D7aZoneRangeMax);
            return true;
        }
        catch (Exception ex)
        {
            string m = $"D7a trigger-detection failed: {ex.Message}. No skip evaluated from this check — " +
                "bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D7A_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D7a Check Failed", m);
            return false;
        }
    }

    private static readonly string[] _d7EuOneOffAdd    = { "2020-05-08", "2022-06-02", "2022-06-03", "2022-09-19", "2023-05-08" };
    private static readonly string[] _d7EuOneOffRemove = { "2020-05-04", "2022-05-30" };
    private static DateTime D7FirstMonday(int y, int m)
    { var x = new DateTime(y, m, 1); while (x.DayOfWeek != DayOfWeek.Monday) x = x.AddDays(1); return x; }
    private static DateTime D7LastMonday(int y, int m)
    { var x = new DateTime(y, m, 1).AddMonths(1).AddDays(-1); while (x.DayOfWeek != DayOfWeek.Monday) x = x.AddDays(-1); return x; }

    private string[] D7EuExtraHolidayDates() => new[] {
        D7EuExtraHolidayDate1, D7EuExtraHolidayDate2, D7EuExtraHolidayDate3, D7EuExtraHolidayDate4,
        D7EuExtraHolidayDate5, D7EuExtraHolidayDate6, D7EuExtraHolidayDate7, D7EuExtraHolidayDate8,
        D7EuExtraHolidayDate9, D7EuExtraHolidayDate10 };

    private bool IsEuropeanClosureDay(string td)
    {
        DateTime d;
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out d)) return false;
        if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) return false;
        if (ComputeUSMarketHolidays(d.Year).Contains(td)) return false;
        if (IsNearEaster(td, false, -2, 1)) return false;
        foreach (var r in _d7EuOneOffRemove) if (r == td) return false;
        if (NormaliseBlockDate(D7EuRemovedHolidayDate1) == td) return false;
        foreach (var a in _d7EuOneOffAdd) if (a == td) return true;
        foreach (var m in D7EuExtraHolidayDates())
            if (NormaliseBlockDate(m) == td) return true;
        int y = d.Year, mo = d.Month, dy = d.Day;

        if ((mo == 5 && dy == 1) || (mo == 12 && (dy == 24 || dy == 26 || dy == 31))) return true;

        if (_isLive && D7EuGovFeedMode == 1 && _govUkFeedLoaded)
            return _govUkEwDates.Contains(td);
        return IsLondonStatutory(d);
    }

    private static bool IsLondonStatutory(DateTime d)
    {
        if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) return false;
        int y = d.Year, mo = d.Month, dy = d.Day;
        var ny = new DateTime(y, 1, 1);
        var nyObs = ny.DayOfWeek == DayOfWeek.Saturday ? ny.AddDays(2)
                  : ny.DayOfWeek == DayOfWeek.Sunday   ? ny.AddDays(1) : ny;
        if (d == nyObs) return true;
        var easter = ComputeWesternEaster(y);
        if (d == easter.AddDays(-2) || d == easter.AddDays(1)) return true;
        if (d == D7FirstMonday(y, 5) || d == D7LastMonday(y, 5) || d == D7LastMonday(y, 8)) return true;
        var xmas = new DateTime(y, 12, 25);
        if (mo == 12 && (dy == 25 || dy == 26)) return true;
        if (xmas.DayOfWeek == DayOfWeek.Friday   && d == new DateTime(y, 12, 28)) return true;
        if (xmas.DayOfWeek == DayOfWeek.Saturday && (d == new DateTime(y, 12, 27) || d == new DateTime(y, 12, 28))) return true;
        if (xmas.DayOfWeek == DayOfWeek.Sunday   && d == new DateTime(y, 12, 27)) return true;
        return false;
    }

    private const string GovUkBankHolidaysUrl = "https://www.gov.uk/bank-holidays.json";
    private System.Collections.Generic.HashSet<string> _govUkEwDates = new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.Dictionary<string, string> _govUkEwTitles = new System.Collections.Generic.Dictionary<string, string>();
    private bool _govUkFeedLoaded = false;
    private string _govUkFailAlertDay = "";
    private string _govUkLastDiffKey = "";

    private static System.Collections.Generic.Dictionary<string, string> ParseGovUkDivision(string json, string division)
    {
        var result = new System.Collections.Generic.Dictionary<string, string>();
        if (string.IsNullOrEmpty(json)) return result;
        int k = json.IndexOf("\"" + division + "\"");
        if (k < 0) return result;
        int ev = json.IndexOf("\"events\"", k);
        if (ev < 0) return result;
        int open = json.IndexOf('[', ev);
        if (open < 0) return result;
        int close = GovUkMatch(json, open, '[', ']');
        if (close < 0) return result;
        int pos = open + 1;
        while (pos < close)
        {
            int ob = json.IndexOf('{', pos);
            if (ob < 0 || ob > close) break;
            int oe = GovUkMatch(json, ob, '{', '}');
            if (oe < 0 || oe > close) break;
            string obj = json.Substring(ob, oe - ob + 1);
            string date = GovUkStr(obj, "date"), title = GovUkStr(obj, "title");
            DateTime dt;
            if (date != null && DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out dt))
                result[date] = title ?? "";
            pos = oe + 1;
        }
        return result;
    }
    private static int GovUkMatch(string s, int start, char openC, char closeC)
    {
        int depth = 0; bool inStr = false;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (inStr) { if (c == '\\') { i++; continue; } if (c == '"') inStr = false; continue; }
            if (c == '"') { inStr = true; continue; }
            if (c == openC) depth++;
            else if (c == closeC) { depth--; if (depth == 0) return i; }
        }
        return -1;
    }
    private static string GovUkStr(string obj, string key)
    {
        string m = "\"" + key + "\"";
        int i = obj.IndexOf(m); if (i < 0) return null;
        i = obj.IndexOf(':', i + m.Length); if (i < 0) return null;
        i = obj.IndexOf('"', i + 1); if (i < 0) return null;
        var sb = new System.Text.StringBuilder();
        for (int j = i + 1; j < obj.Length; j++)
        {
            char c = obj[j];
            if (c == '\\' && j + 1 < obj.Length) { sb.Append(obj[j + 1]); j++; continue; }
            if (c == '"') return sb.ToString();
            sb.Append(c);
        }
        return null;
    }

    private void FetchGovUkHolidays()
    {
        if (!_isLive || D7EuGovFeedMode != 1) return;
        string today = Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        try
        {
            string json;
            using (var client = new System.Net.Http.HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("US30IntradayRangeBreakoutStrategy/31");
                json = client.GetStringAsync(GovUkBankHolidaysUrl).GetAwaiter().GetResult();
            }
            var ew = ParseGovUkDivision(json, "england-and-wales");
            string yr = today.Substring(0, 4); int inYear = 0;
            foreach (var key in ew.Keys) if (key.StartsWith(yr)) inYear++;
            if (ew.Count < 20 || inYear < 5)
            {
                GovUkFeedFailed(today, $"the download worked but the content does not look right ({ew.Count} " +
                    $"England and Wales dates, {inYear} in {yr}). The government may have changed the page layout.");
                return;
            }
            _govUkEwTitles = ew;
            _govUkEwDates = new System.Collections.Generic.HashSet<string>(ew.Keys);
            _govUkFeedLoaded = true;
            Print("IRB |UK bank-holiday feed loaded: {0} England and Wales dates (official source {1}).",
                  ew.Count, GovUkBankHolidaysUrl);
            GovUkCompareWithCalculated(today);
        }
        catch (Exception ex)
        {
            GovUkFeedFailed(today, ex.Message);
        }
    }

    private void GovUkFeedFailed(string today, string reason)
    {
        string fallback = _govUkFeedLoaded
            ? "Keeping the last good download."
            : "Falling back to the bot's calculated London holidays plus your manual 'London holiday date' slots.";
        string m = $"UK bank-holiday feed could not be used: {reason} {fallback} Until this clears, check " +
                   "https://www.gov.uk/bank-holidays by hand for one-off holidays.";
        LogEvent("GOVUK_FEED_FAILED", m); Print("IRB |" + m);
        if (_govUkFailAlertDay != today) { _govUkFailAlertDay = today; SendAlert($"[{SymbolName}] UK holiday feed failed", m); }
    }

    private void GovUkCompareWithCalculated(string today)
    {
        DateTime t0 = DateTime.ParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        string maxFeed = "";
        foreach (var k in _govUkEwDates) if (string.CompareOrdinal(k, maxFeed) > 0) maxFeed = k;
        var extra = new System.Collections.Generic.List<string>();
        var missing = new System.Collections.Generic.List<string>();
        for (int i = 0; i <= 400; i++)
        {
            DateTime d = t0.AddDays(i);
            string ds = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(ds, maxFeed) > 0) break;
            if (d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday) continue;
            bool gov = _govUkEwDates.Contains(ds), calc = IsLondonStatutory(d);
            if (gov && !calc) extra.Add(ds + " (" + (_govUkEwTitles.TryGetValue(ds, out var t) ? t : "") + ")");
            if (calc && !gov) missing.Add(ds);
        }
        if (extra.Count == 0 && missing.Count == 0) { Print("IRB |UK holidays: government list matches the bot's calculation."); return; }
        string key = string.Join("|", extra) + "#" + string.Join("|", missing);
        string m = "UK bank holidays differ from the bot's calculation - handled AUTOMATICALLY, for your information. ";
        if (extra.Count > 0)   m += "ONE-OFF holidays the government lists (now covered): " + string.Join(", ", extra) + ". ";
        if (missing.Count > 0) m += "Regular dates the government no longer lists (moved or cancelled, now ignored): " + string.Join(", ", missing) + ".";
        Print("IRB |" + m);
        if (key != _govUkLastDiffKey) { _govUkLastDiffKey = key; LogEvent("GOVUK_HOLIDAY_DIFF", m); SendAlert($"[{SymbolName}] UK holiday change detected", m); }
    }

    private bool D7EuZoneRule(int mode, string code, bool allowWide, double thinMax, double wideMin)
    {
        if (mode != 1) return false;
        try
        {
            if (!IsEuropeanClosureDay(dk())) return false;
            double z = D1ZoneRangePct(code + " European closure");
            if (double.IsNaN(z)) return false;
            bool hit = z <= thinMax || (allowWide && z >= wideMin);
            if (hit) Print("IRB |{0}: European closure day, zone {1:F3}% is extreme — skip", code, z);
            return hit;
        }
        catch (Exception ex)
        {
            string m = $"{code} trigger-detection failed: {ex.Message}. No skip evaluated from this check — " +
                "bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent(code.ToUpper() + "_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] {code} Check Failed", m);
            return false;
        }
    }
    private bool IsD7bTriggered() => D7EuZoneRule(D7bEuClosureExtremeZoneMode, "D7b", true,  D7bThinZoneMax, D7bWideZoneMin);
    private bool IsD7cTriggered() => D7EuZoneRule(D7cEuClosureThinZoneMode,   "D7c", false, D7cThinZoneMax, 0);

    private string D2MeetingBeforeToday()
    {
        string today = dk();
        if (_allFOMCDates == null) return null;
        foreach (var m in _allFOMCDates)
            if (TradingDayOffsetHolidayAware(m, +1) == today) return m;
        return null;
    }

    private static bool D2IsWednesday(string d)
    {
        DateTime dt;
        return DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.None, out dt) && dt.DayOfWeek == DayOfWeek.Wednesday;
    }

    private static bool D2IsSepMeeting(string m)
    {
        if (string.IsNullOrEmpty(m) || m.Length != 10) return false;
        int mo;
        if (!int.TryParse(m.Substring(5, 2), out mo)) return false;
        return (mo == 3 || mo == 6 || mo == 9 || mo == 12) && D2IsWednesday(m);
    }

    private double D2fMeetingDayQqqMovePct(string label)
    {
        if (_d122QqqDailyBars == null || _d122QqqDailyBars.Count < 4)
        {
            AlertRuleDataMissing(label, "QQQ daily bars are unavailable or insufficient — D2f cannot evaluate today.");
            return double.NaN;
        }
        int n = _d122QqqDailyBars.Count;
        double mtg = _d122QqqDailyBars[n - 2].Close, before = _d122QqqDailyBars[n - 3].Close;
        if (mtg <= 0 || before <= 0)
        {
            AlertRuleDataMissing(label, "QQQ daily bars contain a zero or negative close — likely corrupted data.");
            return double.NaN;
        }
        return (mtg - before) / before * 100.0;
    }

    private bool D2fConditionHolds(string label)
    {
        string m = D2MeetingBeforeToday();
        if (m == null || !D2IsSepMeeting(m)) return false;
        double mv = D2fMeetingDayQqqMovePct(label);
        if (double.IsNaN(mv)) return false;
        return System.Math.Abs(mv) >= D2fQqqMoveMin;
    }

    private bool IsD2fTriggered() => D2Guarded(D2fSepNasdaqMoveMode, "D2f", "D2f SEP + Nasdaq Move",
        () => D2fConditionHolds("D2f SEP + Nasdaq Move"));

    private bool IsD2gTriggered() => D2Guarded(D2gFullCoverageMode, "D2g", "D2g Full Coverage",
        () => D2DayAfterZoneHolds(true,  D2aZoneRangeMin, "D2g (rate-change zone)")
           || D2DayAfterZoneHolds(false, D2bZoneRangeMin, "D2g (hold zone)")
           || D2fConditionHolds("D2g (SEP + Nasdaq)"));

    private bool IsD2hTriggered() => D2Guarded(D2hIrregularMeetingMode, "D2h", "D2h Irregular Meeting",
        () => { string m = D2MeetingBeforeToday(); return m != null && !D2IsWednesday(m); });

    private bool D2DayAfterZoneHolds(bool isRateChange, double minPct, string label)
    {
        string today = dk();
        var set = isRateChange ? _d2RCAllDates : _d2HDAllDates;
        if (set == null || !set.Contains(today)) return false;
        double z = D1ZoneRangePct(label);
        if (double.IsNaN(z)) return false;
        return z >= minPct;
    }

    private bool D2Guarded(int mode, string code, string label, System.Func<bool> test)
    {
        if (mode != 1) return false;
        try
        {
            if (!test()) return false;
            Print("IRB |{0}: day-after-FOMC with wide zone — skip", code);
            return true;
        }
        catch (Exception ex)
        {
            string m = $"{code} trigger-detection failed: {ex.Message}. No skip evaluated from this " +
                "check — bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent(code.ToUpper() + "_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] {code} Check Failed", m);
            return false;
        }
    }

    private bool IsD2aTriggered() => D2Guarded(D2aRateChangeWideZoneMode, "D2a", "D2a Rate-Change + Zone",
        () => D2DayAfterZoneHolds(true,  D2aZoneRangeMin, "D2a Rate-Change + Zone"));
    private bool IsD2bTriggered() => D2Guarded(D2bHoldZoneMode, "D2b", "D2b Hold + Zone",
        () => D2DayAfterZoneHolds(false, D2bZoneRangeMin, "D2b Hold + Zone"));
    private bool IsD2cTriggered() => D2Guarded(D2cHoldZoneMode, "D2c", "D2c Hold + Zone",
        () => D2DayAfterZoneHolds(false, D2cZoneRangeMin, "D2c Hold + Zone"));
    private bool IsD2dTriggered() => D2Guarded(D2dBothHalvesMode, "D2d", "D2d Both Halves",
        () => D2DayAfterZoneHolds(true,  D2aZoneRangeMin, "D2d Both Halves (rate-change)")
           || D2DayAfterZoneHolds(false, D2cZoneRangeMin, "D2d Both Halves (hold)"));

    private bool IsD1aTriggered()
    {
        if (D1aFomcWideZoneMode != 1) return false;
        try
        {
            if (!_allFOMCDates.Contains(dk())) return false;
            if (!D1WideZoneHolds(D1aZoneRangeMin, "D1a FOMC + Wide Zone")) return false;
            Print("IRB |D1a: FOMC day with zone range >= {0:F2}% — skip", D1aZoneRangeMin);
            return true;
        }
        catch (Exception ex)
        {
            string m = $"D1a trigger-detection failed: {ex.Message}. No skip evaluated from this " +
                "check — bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D1A_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D1a Check Failed", m);
            return false;
        }
    }

    private bool IsD1bTriggered()
    {
        if (D1bFomcCalmRallyMode != 1) return false;
        try
        {
            if (!_allFOMCDates.Contains(dk())) return false;
            if (!D1CalmRallyHolds(true, "D1b FOMC + Calm VIX + Rally")) return false;
            Print("IRB |D1b: FOMC day, VIX < {0:F1}, QQQ 5d >= {1:F2}%, Dow 5d >= {2:F2}% — skip",
                  D1bVixCeiling, D1bQqqRiseMin, D1bDowRiseMin);
            return true;
        }
        catch (Exception ex)
        {
            string m = $"D1b trigger-detection failed: {ex.Message}. No skip evaluated from this " +
                "check — bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D1B_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D1b Check Failed", m);
            return false;
        }
    }

    private bool IsD1cTriggered()
    {
        if (D1cFomcTwoTierMode != 1) return false;
        try
        {
            if (!_allFOMCDates.Contains(dk())) return false;
            bool tier1 = D1WideZoneHolds(D1aZoneRangeMin, "D1c FOMC Two-Tier (zone)");
            bool tier2 = tier1 ? false : D1CalmRallyHolds(true, "D1c FOMC Two-Tier (rally)");
            if (!tier1 && !tier2) return false;
            Print("IRB |D1c: FOMC day, {0} tier satisfied — skip", tier1 ? "wide-zone" : "calm-rally");
            return true;
        }
        catch (Exception ex)
        {
            string m = $"D1c trigger-detection failed: {ex.Message}. No skip evaluated from this " +
                "check — bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D1C_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D1c Check Failed", m);
            return false;
        }
    }

    private bool IsD1dTriggered()
    {
        if (D1dFomcCalmQqqOnlyMode != 1) return false;
        try
        {
            if (!_allFOMCDates.Contains(dk())) return false;
            if (!D1CalmRallyHolds(false, "D1d FOMC + Calm VIX + QQQ")) return false;
            Print("IRB |D1d: FOMC day, VIX < {0:F1}, QQQ 5d >= {1:F2}% — skip",
                  D1bVixCeiling, D1bQqqRiseMin);
            return true;
        }
        catch (Exception ex)
        {
            string m = $"D1d trigger-detection failed: {ex.Message}. No skip evaluated from this " +
                "check — bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D1D_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D1d Check Failed", m);
            return false;
        }
    }

    private bool IsD1eTriggered()
    {
        if (D1eFomcStrictZoneMode != 1) return false;
        try
        {
            if (!_allFOMCDates.Contains(dk())) return false;
            if (!D1WideZoneHolds(D1eZoneRangeMin, "D1e FOMC + Strict Wide Zone")) return false;
            Print("IRB |D1e: FOMC day with zone range >= {0:F2}% — skip", D1eZoneRangeMin);
            return true;
        }
        catch (Exception ex)
        {
            string m = $"D1e trigger-detection failed: {ex.Message}. No skip evaluated from this " +
                "check — bot continues normally, but this evaluation was skipped, not retried.";
            LogEvent("D1E_CHECK_FAILED", m); Print("IRB |" + m);
            SendAlert($"[{SymbolName}] D1e Check Failed", m);
            return false;
        }
    }

    private bool IsD116Triggered()
    {
        if (D116FomcDay1LongStreakGuardMode != 1) return false;

        try
        {
            string today = dk();
            if (!_allFOMCDay1Dates.Contains(today)) return false;

            if (_d81DailyBars == null || _d81DailyBars.Count < D116StreakThreshold + 2)
            {
                AlertRuleDataMissing("D116 FOMC Day1 + Long Streak Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D116 cannot evaluate " +
                    "today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            int streak = 0;
            int j = n - 2;
            while (j >= 1)
            {
                double closeToday = _d81DailyBars[j].Close;
                double closePrev  = _d81DailyBars[j - 1].Close;
                if (closeToday <= 0 || closePrev <= 0)
                {
                    AlertRuleDataMissing("D116 FOMC Day1 + Long Streak Guard",
                        "Own-symbol daily bars contain a zero or negative close value while " +
                        "computing the streak — likely corrupted data. D116 cannot evaluate today.");
                    return false;
                }
                if (closeToday > closePrev) { streak++; j--; }
                else break;
            }

            if (streak < D116StreakThreshold) return false;

            Print("IRB |D116: today is FOMC Day1, consecutive up-day streak={0} (>={1}) — skip",
                  streak, D116StreakThreshold);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg116 = $"D116 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D116_CHECK_FAILED", failMsg116);
            Print("IRB |" + failMsg116);
            SendAlert($"[{SymbolName}] D116 Check Failed", failMsg116);
            return false;
        }
    }

    private bool IsD117Triggered()
    {
        if (D117LongStreakQuietZoneGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < D117StreakThreshold + 2)
            {
                AlertRuleDataMissing("D117 Long Streak + Quiet Zone Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D117 cannot evaluate " +
                    "today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            int streak = 0;
            int j = n - 2;
            while (j >= 1)
            {
                double closeToday = _d81DailyBars[j].Close;
                double closePrev  = _d81DailyBars[j - 1].Close;
                if (closeToday <= 0 || closePrev <= 0)
                {
                    AlertRuleDataMissing("D117 Long Streak + Quiet Zone Guard",
                        "Own-symbol daily bars contain a zero or negative close value while " +
                        "computing the streak — likely corrupted data. D117 cannot evaluate today.");
                    return false;
                }
                if (closeToday > closePrev) { streak++; j--; }
                else break;
            }
            if (streak < D117StreakThreshold) return false;

            double todayOpen117 = GetZoneOpen();
            double todayHigh117 = GetZoneHigh();
            double todayLow117  = GetZoneLow();
            if (todayOpen117 <= 0 || todayHigh117 <= 0 || todayHigh117 < todayLow117)
            {
                AlertRuleDataMissing("D117 Long Streak + Quiet Zone Guard",
                    "Zone-formation data is unavailable or incomplete — D117 cannot evaluate " +
                    "today.");
                return false;
            }
            double todayZoneRangePct117 = (todayHigh117 - todayLow117) / todayOpen117 * 100.0;
            if (todayZoneRangePct117 > D117ZoneRangeCeiling) return false;

            Print("IRB |D117: consecutive up-day streak={0} (>={1}), today's zone-range={2:F3}% " +
                  "(<={3:F2}) — skip", streak, D117StreakThreshold, todayZoneRangePct117,
                  D117ZoneRangeCeiling);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg117 = $"D117 trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D117_CHECK_FAILED", failMsg117);
            Print("IRB |" + failMsg117);
            SendAlert($"[{SymbolName}] D117 Check Failed", failMsg117);
            return false;
        }
    }

    private bool IsD118Triggered()
    {
        if (D118LongStreakGuardMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D118StreakThreshold + 2)
        {
            AlertRuleDataMissing("D118 Long Streak Guard (Standalone)",
                "Own-symbol daily bars are unavailable or insufficient — D118 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;

        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0)
            {
                AlertRuleDataMissing("D118 Long Streak Guard (Standalone)",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D118 cannot evaluate today.");
                return false;
            }
            if (closeToday > closePrev) { streak++; j--; }
            else break;
        }
        if (streak < D118StreakThreshold) return false;

        Print("IRB |D118: consecutive up-day streak={0} (>={1}) — skip",
              streak, D118StreakThreshold);
        return true;
    }

    private int ComputeUpDayStreak()
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 2) return -1;
        int n = _d81DailyBars.Count;
        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0) return -1;
            if (closeToday > closePrev) { streak++; j--; }
            else break;
        }
        return streak;
    }

    private bool IsD118eTriggered()
    {
        if (D118eTechSectorGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < D118eStreakThreshold + 2)
            {
                AlertRuleDataMissing("D118e Long Streak + Tech-Sector Confirmation Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D118e cannot " +
                    "evaluate today.");
                return false;
            }

            int streak118e = ComputeUpDayStreak();
            if (streak118e < 0)
            {
                AlertRuleDataMissing("D118e Long Streak + Tech-Sector Confirmation Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D118e cannot evaluate today.");
                return false;
            }
            if (streak118e < D118eStreakThreshold) return false;

            if (_xlkDailyBars == null || _xlkDailyBars.Count < 2)
            {
                AlertRuleDataMissing("D118e Long Streak + Tech-Sector Confirmation Guard",
                    "XLK daily bars are unavailable or insufficient — D118e cannot evaluate today.");
                return false;
            }
            int xn = _xlkDailyBars.Count;
            double xlkToday = _xlkDailyBars[xn - 1].Close;
            double xlkPrev  = _xlkDailyBars[xn - 2].Close;
            if (xlkPrev <= 0)
            {
                AlertRuleDataMissing("D118e Long Streak + Tech-Sector Confirmation Guard",
                    "XLK daily bars contain a zero or negative close value — likely corrupted " +
                    "data. D118e cannot evaluate today.");
                return false;
            }
            double xlkChangePct = (xlkToday - xlkPrev) / xlkPrev * 100.0;
            if (xlkChangePct < D118eXlkMinChange) return false;

            Print("IRB |D118e: streak={0} (>={1}), XLK same-day change={2:F3}% (>={3:F2}) — skip",
                  streak118e, D118eStreakThreshold, xlkChangePct, D118eXlkMinChange);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg118e = $"D118e trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D118E_CHECK_FAILED", failMsg118e);
            Print("IRB |" + failMsg118e);
            SendAlert($"[{SymbolName}] D118e Check Failed", failMsg118e);
            return false;
        }
    }

    private bool IsD118fTriggered()
    {
        if (D118fRelativeQuietZoneGuardMode != 1) return false;

        try
        {
            if (_d81DailyBars == null || _d81DailyBars.Count < D118fStreakThreshold + 2)
            {
                AlertRuleDataMissing("D118f Long Streak + Relative Quiet Zone Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D118f cannot " +
                    "evaluate today.");
                return false;
            }

            int streak118f = ComputeUpDayStreak();
            if (streak118f < 0)
            {
                AlertRuleDataMissing("D118f Long Streak + Relative Quiet Zone Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D118f cannot evaluate today.");
                return false;
            }
            if (streak118f < D118fStreakThreshold) return false;

            double zOpen118f = GetZoneOpen();
            double zHigh118f = GetZoneHigh();
            double zLow118f  = GetZoneLow();
            if (zOpen118f <= 0 || zHigh118f <= 0 || zHigh118f < zLow118f)
            {
                AlertRuleDataMissing("D118f Long Streak + Relative Quiet Zone Guard",
                    "Zone-formation data is unavailable or incomplete — D118f cannot evaluate " +
                    "today.");
                return false;
            }
            double todayZoneRange118f = (zHigh118f - zLow118f) / zOpen118f * 100.0;

            double zoneSum118f = 0; int zoneCount118f = 0;
            DateTime cursor118f = Server.Time.Date;
            int examined118f = 0;
            while (zoneCount118f < D118fZoneAvgWindow && examined118f < D118fZoneAvgWindow * 3)
            {
                cursor118f = cursor118f.AddDays(-1);
                examined118f++;
                if (cursor118f.DayOfWeek == DayOfWeek.Saturday ||
                    cursor118f.DayOfWeek == DayOfWeek.Sunday) continue;
                double pastRange = GetHistoricalZoneRangePct(cursor118f);
                if (pastRange < 0) continue;
                zoneSum118f += pastRange;
                zoneCount118f++;
            }
            if (zoneCount118f < D118fZoneAvgWindow)
            {
                AlertRuleDataMissing("D118f Long Streak + Relative Quiet Zone Guard",
                    $"Only {zoneCount118f} of the required {D118fZoneAvgWindow} past zone-ranges " +
                    "could be computed from the loaded intraday history — D118f cannot evaluate " +
                    "today.");
                return false;
            }
            double avgZone118f = zoneSum118f / zoneCount118f;
            if (avgZone118f <= 0)
            {
                AlertRuleDataMissing("D118f Long Streak + Relative Quiet Zone Guard",
                    "Trailing average zone-range computed as zero or negative — likely corrupted " +
                    "data. D118f cannot evaluate today.");
                return false;
            }
            double zoneRatio118f = todayZoneRange118f / avgZone118f;
            if (zoneRatio118f > D118fZoneRatioMax) return false;

            Print("IRB |D118f: streak={0} (>={1}), zone-range={2:F4}% vs {3}-day avg {4:F4}% " +
                  "ratio={5:F3} (<={6:F2}) — skip",
                  streak118f, D118fStreakThreshold, todayZoneRange118f, D118fZoneAvgWindow,
                  avgZone118f, zoneRatio118f, D118fZoneRatioMax);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg118f = $"D118f trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D118F_CHECK_FAILED", failMsg118f);
            Print("IRB |" + failMsg118f);
            SendAlert($"[{SymbolName}] D118f Check Failed", failMsg118f);
            return false;
        }
    }

    private bool IsD118gTriggered()
    {
        if (D118gCalmPreStreakGuardMode != 1) return false;

        try
        {
            int minBars118g = D118gStreakThreshold + D118gPreStreakWindow + 3;
            if (_d81DailyBars == null || _d81DailyBars.Count < minBars118g)
            {
                AlertRuleDataMissing("D118g Long Streak + Calm Pre-Streak Period Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D118g cannot " +
                    "evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            int streak118g = ComputeUpDayStreak();
            if (streak118g < 0)
            {
                AlertRuleDataMissing("D118g Long Streak + Calm Pre-Streak Period Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D118g cannot evaluate today.");
                return false;
            }
            if (streak118g < D118gStreakThreshold) return false;

            int streakStartIdx118g = (n - 2) - streak118g;
            int windowStart118g = streakStartIdx118g - D118gPreStreakWindow;
            if (windowStart118g < 1)
            {
                AlertRuleDataMissing("D118g Long Streak + Calm Pre-Streak Period Guard",
                    "Not enough own-symbol history before the streak began to form the full " +
                    "pre-streak window — D118g cannot evaluate today.");
                return false;
            }

            int downDays118g = 0;
            for (int di = windowStart118g; di < streakStartIdx118g; di++)
            {
                double cToday = _d81DailyBars[di].Close;
                double cPrev  = _d81DailyBars[di - 1].Close;
                if (cToday <= 0 || cPrev <= 0)
                {
                    AlertRuleDataMissing("D118g Long Streak + Calm Pre-Streak Period Guard",
                        "Own-symbol daily bars contain a zero or negative close value within the " +
                        "pre-streak window — likely corrupted data. D118g cannot evaluate today.");
                    return false;
                }
                if (cToday < cPrev) downDays118g++;
            }
            if (downDays118g > D118gMaxDownDays) return false;

            Print("IRB |D118g: streak={0} (>={1}), down days in the {2} before the streak={3} " +
                  "(<={4}) — skip", streak118g, D118gStreakThreshold, D118gPreStreakWindow,
                  downDays118g, D118gMaxDownDays);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg118g = $"D118g trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D118G_CHECK_FAILED", failMsg118g);
            Print("IRB |" + failMsg118g);
            SendAlert($"[{SymbolName}] D118g Check Failed", failMsg118g);
            return false;
        }
    }

    private bool IsD118hTriggered()
    {
        if (D118hFadingVolumeGuardMode != 1) return false;

        try
        {
            int minBars118h = D118hStreakThreshold + D118hVolumeAvgWindow + 3;
            if (_d81DailyBars == null || _d81DailyBars.Count < minBars118h)
            {
                AlertRuleDataMissing("D118h Long Streak + Fading Volume Guard",
                    "Own-symbol daily bars are unavailable or insufficient — D118h cannot " +
                    "evaluate today.");
                return false;
            }
            int n = _d81DailyBars.Count;

            int streak118h = ComputeUpDayStreak();
            if (streak118h < 0)
            {
                AlertRuleDataMissing("D118h Long Streak + Fading Volume Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D118h cannot evaluate today.");
                return false;
            }
            if (streak118h < D118hStreakThreshold) return false;

            int yIdx118h = n - 2;
            double volSum118h = 0; int volCount118h = 0;
            for (int vi = yIdx118h - D118hVolumeAvgWindow; vi < yIdx118h; vi++)
            {
                if (vi < 0) continue;
                volSum118h += _d81DailyBars[vi].TickVolume;
                volCount118h++;
            }
            if (volCount118h == 0)
            {
                AlertRuleDataMissing("D118h Long Streak + Fading Volume Guard",
                    "Trailing volume window contained no usable bars — D118h cannot evaluate " +
                    "today.");
                return false;
            }
            double avgVol118h = volSum118h / volCount118h;
            if (avgVol118h <= 0)
            {
                AlertRuleDataMissing("D118h Long Streak + Fading Volume Guard",
                    "Trailing average TickVolume computed as zero — the feed may not be supplying " +
                    "volume data for this symbol. D118h cannot evaluate today.");
                return false;
            }
            double volRatio118h = _d81DailyBars[yIdx118h].TickVolume / avgVol118h;
            if (volRatio118h > D118hVolumeRatioMax) return false;

            Print("IRB |D118h: streak={0} (>={1}), yesterday's TickVolume ratio={2:F3} vs its own " +
                  "{3}-day average (<={4:F2}) — skip", streak118h, D118hStreakThreshold,
                  volRatio118h, D118hVolumeAvgWindow, D118hVolumeRatioMax);
            return true;
        }
        catch (Exception ex)
        {
            string failMsg118h = $"D118h trigger-detection failed: {ex.Message}. No skip " +
                "evaluated from this check — bot continues normally, but this specific " +
                "evaluation was skipped, not silently retried.";
            LogEvent("D118H_CHECK_FAILED", failMsg118h);
            Print("IRB |" + failMsg118h);
            SendAlert($"[{SymbolName}] D118h Check Failed", failMsg118h);
            return false;
        }
    }

    private bool IsD119Triggered()
    {
        if (D119LongStreakQuietZoneExtendedGuardMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D119StreakThreshold + 2)
        {
            AlertRuleDataMissing("D119 Long Streak + Quiet Zone Guard (Extended)",
                "Own-symbol daily bars are unavailable or insufficient — D119 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;

        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0)
            {
                AlertRuleDataMissing("D119 Long Streak + Quiet Zone Guard (Extended)",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D119 cannot evaluate today.");
                return false;
            }
            if (closeToday > closePrev) { streak++; j--; }
            else break;
        }
        if (streak < D119StreakThreshold) return false;

        double todayOpen119 = GetZoneOpen();
        double todayHigh119 = GetZoneHigh();
        double todayLow119  = GetZoneLow();
        if (todayOpen119 <= 0 || todayHigh119 <= 0 || todayHigh119 < todayLow119)
        {
            AlertRuleDataMissing("D119 Long Streak + Quiet Zone Guard (Extended)",
                "Zone-formation data is unavailable or incomplete — D119 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct119 = (todayHigh119 - todayLow119) / todayOpen119 * 100.0;
        if (todayZoneRangePct119 > D119ZoneRangeCeiling) return false;

        Print("IRB |D119: consecutive up-day streak={0} (>={1}), today's zone-range={2:F3}% " +
              "(<={3:F2}) — skip", streak, D119StreakThreshold, todayZoneRangePct119,
              D119ZoneRangeCeiling);
        return true;
    }

    private bool IsD120Triggered()
    {
        if (D120TechEarningsLongStreakGuardMode != 1) return false;
        string today = dk();

        bool isEarningsDay = false;
        foreach (var d in _hardcodedTechEarnings) { if (d == today) { isEarningsDay = true; break; } }

        if (!isEarningsDay && _liveTechEarningsDates.Contains(today)) isEarningsDay = true;
        if (!isEarningsDay)
        {
            string[] manualDates = {
                D120ManualEarningsDate1, D120ManualEarningsDate2, D120ManualEarningsDate3,
                D120ManualEarningsDate4, D120ManualEarningsDate5, D120ManualEarningsDate6,
                D120ManualEarningsDate7, D120ManualEarningsDate8
            };
            foreach (var value in manualDates)
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                string trimmed = value.Trim();
                if (!DateTime.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out DateTime parsedDate))
                {
                    AlertRuleDataMissing("D120 Tech Earnings Day + Long Streak Guard",
                        $"A manual earnings date field contains '{value}', which does not parse " +
                        "as a valid yyyy-MM-dd date — this field is being silently ignored until " +
                        "corrected.");
                    continue;
                }
                if (parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == today)
                {
                    isEarningsDay = true;
                    break;
                }
            }
        }
        if (!isEarningsDay) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D120StreakThreshold + 2)
        {
            AlertRuleDataMissing("D120 Tech Earnings Day + Long Streak Guard",
                "Own-symbol daily bars are unavailable or insufficient — D120 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;

        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0)
            {
                AlertRuleDataMissing("D120 Tech Earnings Day + Long Streak Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D120 cannot evaluate today.");
                return false;
            }
            if (closeToday > closePrev) { streak++; j--; }
            else break;
        }
        if (streak < D120StreakThreshold) return false;

        Print("IRB |D120: today is a tech earnings day, consecutive up-day streak={0} (>={1}) " +
              "— skip", streak, D120StreakThreshold);
        return true;
    }

    private bool IsD121Triggered()
    {
        if (D121ChinaShockGuardMode != 1) return false;
        string today = dk();

        if (_chinaShockDailyBars == null || _chinaShockDailyBars.Count < 1)
        {
            AlertRuleDataMissing("D121 China Shock + VIX/Zone Confirmation Guard",
                $"China-market daily bars are unavailable (symbol '{ChinaShockSymbolName}') — " +
                "D121 cannot evaluate today.");
            return false;
        }
        int nChina = _chinaShockDailyBars.Count;
        var latestChinaBar = _chinaShockDailyBars[nChina - 1];

        string latestChinaBarDate = DailyBarTradeDate(BarToEET(latestChinaBar.OpenTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (latestChinaBarDate != today)
        {
            AlertRuleDataMissing("D121 China Shock + VIX/Zone Confirmation Guard",
                $"The most recent China-market bar is dated {latestChinaBarDate}, not today " +
                $"({today}) — the broker feed may be delayed, or this symbol's daily bars may not " +
                "align with today's own session the way this rule expects. D121 cannot evaluate " +
                "today.");
            return false;
        }
        double todayChinaOpen = latestChinaBar.Open;
        double todayChinaHigh = latestChinaBar.High;
        double todayChinaLow  = latestChinaBar.Low;
        if (todayChinaOpen <= 0 || todayChinaHigh <= 0 || todayChinaHigh < todayChinaLow)
        {
            AlertRuleDataMissing("D121 China Shock + VIX/Zone Confirmation Guard",
                "Today's China-market bar contains a zero, negative, or inconsistent high/low " +
                "value — likely corrupted data. D121 cannot evaluate today.");
            return false;
        }
        double todayChinaBoxRangePct = (todayChinaHigh - todayChinaLow) / todayChinaOpen * 100.0;
        if (todayChinaBoxRangePct < D121FxiBoxRangeThreshold) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D121 China Shock + VIX/Zone Confirmation Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D121 cannot evaluate today.");
            return false;
        }
        double yesterdayVix = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVix > D121VixCeiling) return false;

        if (_previousDayZoneRangePct < 0)
        {
            AlertRuleDataMissing("D121 China Shock + VIX/Zone Confirmation Guard",
                "Yesterday's own zone-range has not yet been captured (e.g., the bot only just " +
                "started, or yesterday's own zone was invalid) — D121 cannot evaluate today.");
            return false;
        }
        if (_previousDayZoneRangePct > D121ZoneRangeCeiling) return false;

        Print("IRB |D121: today's China-market box-range={0:F3}% (>={1:F2}), yesterday's VIX=" +
              "{2:F1} (<={3:F1}), yesterday's zone-range={4:F3}% (<={5:F2}) — skip",
              todayChinaBoxRangePct, D121FxiBoxRangeThreshold, yesterdayVix, D121VixCeiling,
              _previousDayZoneRangePct, D121ZoneRangeCeiling);
        return true;
    }

    private bool IsD122Triggered()
    {
        if (D122MultiStressGuardMode != 1) return false;
        string today = dk();

        if (_d81DailyBars == null || _d81DailyBars.Count < D122StreakThreshold + 2)
        {
            AlertRuleDataMissing("D122 Multi-Day Decline + Broad Stress Guard (SOFR)",
                "Own-symbol daily bars are unavailable or insufficient — D122 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0)
            {
                AlertRuleDataMissing("D122 Multi-Day Decline + Broad Stress Guard (SOFR)",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the down-streak — likely corrupted data. D122 cannot evaluate today.");
                return false;
            }
            if (closeToday < closePrev) { streak++; j--; }
            else break;
        }
        if (streak < D122StreakThreshold) return false;

        if (_d122QqqDailyBars == null || _d122QqqDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D122 Multi-Day Decline + Broad Stress Guard (SOFR)",
                $"QQQ daily bars are unavailable or insufficient (symbol '{D122QqqSymbolName}') — " +
                "D122 cannot evaluate today.");
            return false;
        }
        int nq = _d122QqqDailyBars.Count;
        double qOpen = _d122QqqDailyBars[nq - 2].Open;
        double qHigh = _d122QqqDailyBars[nq - 2].High;
        double qLow  = _d122QqqDailyBars[nq - 2].Low;
        if (qOpen <= 0 || qHigh <= 0 || qHigh < qLow)
        {
            AlertRuleDataMissing("D122 Multi-Day Decline + Broad Stress Guard (SOFR)",
                "Yesterday's QQQ bar contains a zero, negative, or inconsistent high/low value — " +
                "likely corrupted data. D122 cannot evaluate today.");
            return false;
        }
        double yesterdayQqqBoxRangePct = (qHigh - qLow) / qOpen * 100.0;
        if (yesterdayQqqBoxRangePct < D122QqqThreshold) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D122 Multi-Day Decline + Broad Stress Guard (SOFR)",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D122 cannot evaluate today.");
            return false;
        }
        double yesterdayVixD122 = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVixD122 < D122VixThreshold) return false;

        string yesterday = TradingDayOffset(today, -1);
        if (yesterday == null) return false;
        double yesterdaySofr;
        bool haveSofr = _hardcodedSofr.TryGetValue(yesterday, out yesterdaySofr);
        if (!haveSofr)
        {
            if (_fredHistory.ContainsKey("SOFROV") && _fredHistory["SOFROV"].Count >= 1)
            {
                yesterdaySofr = _fredHistory["SOFROV"][_fredHistory["SOFROV"].Count - 1];
                haveSofr = true;
            }
        }
        if (!haveSofr)
        {
            AlertRuleDataMissing("D122 Multi-Day Decline + Broad Stress Guard (SOFR)",
                "Yesterday's SOFR rate is unavailable in both the hardcoded dataset and live FRED " +
                "history — D122 cannot evaluate today. Check FredSOFROvernightSeries and the FRED " +
                "API key.");
            return false;
        }
        if (yesterdaySofr < D122SofrThreshold) return false;

        Print("IRB |D122: down-streak={0} (>={1}), yesterday QQQ={2:F3}% (>={3:F2}), yesterday " +
              "VIX={4:F1} (>={5:F1}), yesterday SOFR={6:F2} (>={7:F2}) — skip",
              streak, D122StreakThreshold, yesterdayQqqBoxRangePct, D122QqqThreshold,
              yesterdayVixD122, D122VixThreshold, yesterdaySofr, D122SofrThreshold);
        return true;
    }

    private bool IsD123Triggered()
    {
        if (D123ChinaRallyYieldQqqGuardMode != 1) return false;
        string today = dk();

        if (_chinaShockDailyBars == null || _chinaShockDailyBars.Count < 1)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                $"China-market daily bars are unavailable (symbol '{ChinaShockSymbolName}') — " +
                "D123 cannot evaluate today.");
            return false;
        }
        int nChina = _chinaShockDailyBars.Count;
        var latestChinaBar = _chinaShockDailyBars[nChina - 1];
        string latestChinaBarDate = DailyBarTradeDate(BarToEET(latestChinaBar.OpenTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (latestChinaBarDate != today)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                $"The most recent China-market bar is dated {latestChinaBarDate}, not today " +
                $"({today}) — D123 cannot evaluate today.");
            return false;
        }
        double chOpen = latestChinaBar.Open, chHigh = latestChinaBar.High, chLow = latestChinaBar.Low;
        if (chOpen <= 0 || chHigh <= 0 || chHigh < chLow)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                "Today's China-market bar contains a zero, negative, or inconsistent high/low " +
                "value — likely corrupted data. D123 cannot evaluate today.");
            return false;
        }
        double todayChinaBoxRangePct = (chHigh - chLow) / chOpen * 100.0;
        if (todayChinaBoxRangePct < D123ChinaThreshold) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D123StreakThreshold + 2)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                "Own-symbol daily bars are unavailable or insufficient — D123 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0)
            {
                AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the up-streak — likely corrupted data. D123 cannot evaluate today.");
                return false;
            }
            if (closeToday > closePrev) { streak++; j--; }
            else break;
        }
        if (streak < D123StreakThreshold) return false;

        string yesterday = TradingDayOffset(today, -1);
        if (yesterday == null) return false;
        double yesterday10Y;
        bool have10Y = _hardcoded10YYield.TryGetValue(yesterday, out yesterday10Y);
        if (!have10Y && _fredHistory.ContainsKey("US10Y") && _fredHistory["US10Y"].Count >= 1)
        {
            yesterday10Y = _fredHistory["US10Y"][_fredHistory["US10Y"].Count - 1];
            have10Y = true;
        }
        if (!have10Y)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                "Yesterday's 10-year yield is unavailable in both the hardcoded dataset and live " +
                "FRED history — D123 cannot evaluate today.");
            return false;
        }
        if (yesterday10Y < D123TenYearThreshold) return false;

        if (_d122QqqDailyBars == null || _d122QqqDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                $"QQQ daily bars are unavailable or insufficient (symbol " +
                $"'{D122QqqSymbolName}') — D123 cannot evaluate today.");
            return false;
        }
        int nq = _d122QqqDailyBars.Count;
        double qOpen = _d122QqqDailyBars[nq - 2].Open;
        double qHigh = _d122QqqDailyBars[nq - 2].High;
        double qLow  = _d122QqqDailyBars[nq - 2].Low;
        if (qOpen <= 0 || qHigh <= 0 || qHigh < qLow)
        {
            AlertRuleDataMissing("D123 China Shock + Rally + Yield + QQQ Guard",
                "Yesterday's QQQ bar contains a zero, negative, or inconsistent high/low value — " +
                "likely corrupted data. D123 cannot evaluate today.");
            return false;
        }
        double yesterdayQqqBoxRangePct123 = (qHigh - qLow) / qOpen * 100.0;
        if (yesterdayQqqBoxRangePct123 < D123QqqThreshold) return false;

        Print("IRB |D123: today China50={0:F3}% (>={1:F2}), up-streak={2} (>={3}), yesterday " +
              "10Y={4:F3}% (>={5:F2}), yesterday QQQ={6:F3}% (>={7:F2}) — skip",
              todayChinaBoxRangePct, D123ChinaThreshold, streak, D123StreakThreshold,
              yesterday10Y, D123TenYearThreshold, yesterdayQqqBoxRangePct123, D123QqqThreshold);
        return true;
    }

    private bool IsD124Triggered()
    {
        if (D124RangeYieldGuardMode != 1) return false;
        string today = dk();

        if (_d81DailyBars == null || _d81DailyBars.Count < 5)
        {
            AlertRuleDataMissing("D124 4-Day Range + Elevated Yield Guard",
                "Own-symbol daily bars are unavailable or insufficient — D124 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        double windowLow = double.MaxValue, windowHigh = double.MinValue;
        for (int idx = n - 5; idx <= n - 2; idx++)
        {
            if (idx < 0)
            {
                AlertRuleDataMissing("D124 4-Day Range + Elevated Yield Guard",
                    "Not enough own-symbol history to form the full 4-day window — D124 cannot " +
                    "evaluate today.");
                return false;
            }
            if (_d81DailyBars[idx].Low < windowLow) windowLow = _d81DailyBars[idx].Low;
            if (_d81DailyBars[idx].High > windowHigh) windowHigh = _d81DailyBars[idx].High;
        }
        if (windowLow <= 0)
        {
            AlertRuleDataMissing("D124 4-Day Range + Elevated Yield Guard",
                "Own-symbol daily bars contain a zero or negative low value within the 4-day " +
                "window — likely corrupted data. D124 cannot evaluate today.");
            return false;
        }
        double fourDayRangePct = (windowHigh - windowLow) / windowLow * 100.0;
        if (fourDayRangePct < D124RangeThreshold) return false;

        string yesterday = TradingDayOffset(today, -1);
        if (yesterday == null) return false;
        double yesterday10Y124;
        bool have10Y124 = _hardcoded10YYield.TryGetValue(yesterday, out yesterday10Y124);
        if (!have10Y124 && _fredHistory.ContainsKey("US10Y") && _fredHistory["US10Y"].Count >= 1)
        {
            yesterday10Y124 = _fredHistory["US10Y"][_fredHistory["US10Y"].Count - 1];
            have10Y124 = true;
        }
        if (!have10Y124)
        {
            AlertRuleDataMissing("D124 4-Day Range + Elevated Yield Guard",
                "Yesterday's 10-year yield is unavailable in both the hardcoded dataset and live " +
                "FRED history — D124 cannot evaluate today.");
            return false;
        }
        if (yesterday10Y124 < D124TenYearThreshold) return false;

        Print("IRB |D124: 4-day range={0:F3}% (>={1:F2}), yesterday 10Y={2:F3}% (>={3:F2}) — skip",
              fourDayRangePct, D124RangeThreshold, yesterday10Y124, D124TenYearThreshold);
        return true;
    }

    private bool IsD125Triggered()
    {
        if (D125CpiQuietZoneGuardMode != 1) return false;
        string today = dk();

        if (!_allCPIDates.Contains(today)) return false;

        double todayOpen125 = GetZoneOpen();
        double todayHigh125 = GetZoneHigh();
        double todayLow125  = GetZoneLow();
        if (todayOpen125 <= 0 || todayHigh125 <= 0 || todayHigh125 < todayLow125)
        {
            AlertRuleDataMissing("D125 CPI Day + Quiet Zone Guard",
                "Zone-formation data is unavailable or incomplete — D125 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct125 = (todayHigh125 - todayLow125) / todayOpen125 * 100.0;
        if (todayZoneRangePct125 > D125ZoneRangeCeiling) return false;

        Print("IRB |D125: today is a CPI day, today's zone-range={0:F3}% (<={1:F2}) — skip",
              todayZoneRangePct125, D125ZoneRangeCeiling);
        return true;
    }

    private bool IsD126Triggered()
    {
        if (D126CpiZoneStreakGuardMode != 1) return false;
        string today = dk();

        if (!_allCPIDates.Contains(today)) return false;

        double todayOpen126 = GetZoneOpen();
        double todayHigh126 = GetZoneHigh();
        double todayLow126  = GetZoneLow();
        if (todayOpen126 <= 0 || todayHigh126 <= 0 || todayHigh126 < todayLow126)
        {
            AlertRuleDataMissing("D126 CPI Day + Quiet Zone + Streak Guard",
                "Zone-formation data is unavailable or incomplete — D126 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct126 = (todayHigh126 - todayLow126) / todayOpen126 * 100.0;
        if (todayZoneRangePct126 > D126ZoneRangeCeiling) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < D126StreakThreshold + 2)
        {
            AlertRuleDataMissing("D126 CPI Day + Quiet Zone + Streak Guard",
                "Own-symbol daily bars are unavailable or insufficient — D126 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        int streak = 0;
        int j = n - 2;
        while (j >= 1)
        {
            double closeToday = _d81DailyBars[j].Close;
            double closePrev  = _d81DailyBars[j - 1].Close;
            if (closeToday <= 0 || closePrev <= 0)
            {
                AlertRuleDataMissing("D126 CPI Day + Quiet Zone + Streak Guard",
                    "Own-symbol daily bars contain a zero or negative close value while computing " +
                    "the streak — likely corrupted data. D126 cannot evaluate today.");
                return false;
            }
            if (closeToday > closePrev) { streak++; j--; }
            else break;
        }
        if (streak < D126StreakThreshold) return false;

        Print("IRB |D126: today is a CPI day, today's zone-range={0:F3}% (<={1:F2}), streak={2} " +
              "(>={3}) — skip", todayZoneRangePct126, D126ZoneRangeCeiling, streak,
              D126StreakThreshold);
        return true;
    }

    private bool IsD127Triggered()
    {
        if (D127QuietZoneGuardMode != 1) return false;

        double todayOpen127 = GetZoneOpen();
        double todayHigh127 = GetZoneHigh();
        double todayLow127  = GetZoneLow();
        if (todayOpen127 <= 0 || todayHigh127 <= 0 || todayHigh127 < todayLow127)
        {
            AlertRuleDataMissing("D127 Standalone Quiet Zone Guard",
                "Zone-formation data is unavailable or incomplete — D127 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct127 = (todayHigh127 - todayLow127) / todayOpen127 * 100.0;
        if (todayZoneRangePct127 > D127ZoneRangeCeiling) return false;

        Print("IRB |D127: today's zone-range={0:F3}% (<={1:F2}) — skip",
              todayZoneRangePct127, D127ZoneRangeCeiling);
        return true;
    }

    private bool IsD128Triggered()
    {
        if (D128MemorialDayGuardMode != 1) return false;
        string today = dk();

        if (!DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDate))
        {
            AlertRuleDataMissing("D128 Memorial Day Guard",
                $"Today's date string ('{today}') could not be parsed — D128 cannot evaluate " +
                "today.");
            return false;
        }

        DateTime memorialDay = LastWeekdayOfMonth(todayDate.Year, 5, DayOfWeek.Monday);
        if (todayDate.Date != memorialDay.Date) return false;

        Print("IRB |D128: today ({0}) is Memorial Day — skip", today);
        return true;
    }

    private bool IsD129Triggered()
    {
        if (D129Fresh2DayDeclineGuardMode != 1) return false;

        if (_d81DailyBars == null || _d81DailyBars.Count < 3)
        {
            AlertRuleDataMissing("D129 Fresh 2-Day Decline Guard",
                "Own-symbol daily bars are unavailable or insufficient — D129 cannot evaluate " +
                "today.");
            return false;
        }
        int n = _d81DailyBars.Count;
        double priorTop;
        if (D129SkipUsHolidayBarsMode == 1)
        {

            priorTop = double.MinValue;
            int counted = 0;
            for (int i = n - 2; i >= 0 && counted < 2; i--)
            {
                if (IsUsMarketHolidayDate(DailyBarTradeDate(_d81DailyBars[i].OpenTime))) continue;
                priorTop = Math.Max(priorTop, _d81DailyBars[i].High);
                counted++;
            }
            if (counted < 2)
            {
                AlertRuleDataMissing("D129 Fresh 2-Day Decline Guard",
                    "Fewer than two own-symbol daily bars on US trading days before today (holiday-bar " +
                    "option on) — D129 cannot evaluate today.");
                return false;
            }
        }
        else
            priorTop = Math.Max(_d81DailyBars[n - 2].High, _d81DailyBars[n - 3].High);
        if (priorTop <= 0)
        {
            AlertRuleDataMissing("D129 Fresh 2-Day Decline Guard",
                "Own-symbol daily bars contain a zero or negative high value within the prior " +
                "2-day window — likely corrupted data. D129 cannot evaluate today.");
            return false;
        }

        double todayZoneLow129 = GetZoneLow();
        if (todayZoneLow129 <= 0)
        {
            AlertRuleDataMissing("D129 Fresh 2-Day Decline Guard",
                "Today's own zone-window low is unavailable or incomplete — D129 cannot evaluate " +
                "today.");
            return false;
        }
        if (todayZoneLow129 > priorTop)
        {

            return false;
        }

        double declinePct = (priorTop - todayZoneLow129) / priorTop * 100.0;
        if (declinePct < D129DeclineThreshold) return false;

        Print("IRB |D129: prior 2-day top={0:F2}, today's zone-low={1:F2}, decline={2:F3}% " +
              "(>={3:F2}) — skip", priorTop, todayZoneLow129, declinePct, D129DeclineThreshold);
        return true;
    }

    private bool? IsDayBeforeJuly4th(out string errorMessage)
    {
        errorMessage = null;
        string today = dk();

        if (!DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDate))
        {
            errorMessage = $"Today's date string ('{today}') could not be parsed.";
            return null;
        }

        DateTime july4Literal = new DateTime(todayDate.Year, 7, 4);
        if (todayDate.Date >= july4Literal.Date) return false;

        string nextTradingDay = TradingDayOffset(today, +1);
        if (nextTradingDay == null)
        {
            errorMessage = "Could not compute the next trading day.";
            return null;
        }
        if (!DateTime.TryParseExact(nextTradingDay, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime nextTradingDayDate))
        {
            errorMessage = $"The computed next trading day ('{nextTradingDay}') could not be parsed.";
            return null;
        }

        return nextTradingDayDate.Date >= july4Literal.Date;
    }

    private bool IsD130Triggered()
    {
        if (D130DayBeforeJuly4thGuardMode != 1) return false;

        bool? result = IsDayBeforeJuly4th(out string err);
        if (result == null)
        {
            AlertRuleDataMissing("D130 Day Before Independence Day Guard",
                $"{err} D130 cannot evaluate today.");
            return false;
        }
        if (!result.Value) return false;

        Print("IRB |D130: today is the last trading day before July 4th — skip");
        return true;
    }

    private bool IsD131Triggered()
    {
        if (D131DayBeforeJuly4thConfirmedGuardMode != 1) return false;

        bool? dateResult = IsDayBeforeJuly4th(out string dateErr);
        if (dateResult == null)
        {
            AlertRuleDataMissing("D131 Day Before Independence Day + Confirmation Guard",
                $"{dateErr} D131 cannot evaluate today.");
            return false;
        }
        if (!dateResult.Value) return false;

        if (_d122QqqDailyBars == null || _d122QqqDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D131 Day Before Independence Day + Confirmation Guard",
                $"QQQ daily bars are unavailable or insufficient (symbol '{D122QqqSymbolName}') — " +
                "D131 cannot evaluate today.");
            return false;
        }
        int nq = _d122QqqDailyBars.Count;
        double qOpen = _d122QqqDailyBars[nq - 2].Open;
        double qHigh = _d122QqqDailyBars[nq - 2].High;
        double qLow  = _d122QqqDailyBars[nq - 2].Low;
        if (qOpen <= 0 || qHigh <= 0 || qHigh < qLow)
        {
            AlertRuleDataMissing("D131 Day Before Independence Day + Confirmation Guard",
                "Yesterday's QQQ bar contains a zero, negative, or inconsistent high/low value — " +
                "likely corrupted data. D131 cannot evaluate today.");
            return false;
        }
        double yesterdayQqqBoxRangePct131 = (qHigh - qLow) / qOpen * 100.0;
        if (yesterdayQqqBoxRangePct131 < D131QqqThreshold) return false;

        Print("IRB |D131: today is the last trading day before July 4th, yesterday QQQ={0:F3}% " +
              "(>={1:F2}) — skip", yesterdayQqqBoxRangePct131, D131QqqThreshold);
        return true;
    }

    private bool IsD132Triggered()
    {
        if (D132TechEarningsQuietZoneYieldGuardMode != 1) return false;
        string today = dk();

        bool isEarningsDay132 = false;
        foreach (var d in _hardcodedTechEarnings) { if (d == today) { isEarningsDay132 = true; break; } }
        if (!isEarningsDay132 && _liveTechEarningsDates.Contains(today)) isEarningsDay132 = true;
        if (!isEarningsDay132) return false;

        double todayOpen132 = GetZoneOpen();
        double todayHigh132 = GetZoneHigh();
        double todayLow132  = GetZoneLow();
        if (todayOpen132 <= 0 || todayHigh132 <= 0 || todayHigh132 < todayLow132)
        {
            AlertRuleDataMissing("D132 Tech Earnings + Quiet Zone + Moderate Yield Guard",
                "Zone-formation data is unavailable or incomplete — D132 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct132 = (todayHigh132 - todayLow132) / todayOpen132 * 100.0;
        if (todayZoneRangePct132 > D132ZoneRangeCeiling) return false;

        string yesterday132 = TradingDayOffset(today, -1);
        if (yesterday132 == null) return false;
        double yesterday10Y132;
        bool have10Y132 = _hardcoded10YYield.TryGetValue(yesterday132, out yesterday10Y132);
        if (!have10Y132 && _fredHistory.ContainsKey("US10Y") && _fredHistory["US10Y"].Count >= 1)
        {
            yesterday10Y132 = _fredHistory["US10Y"][_fredHistory["US10Y"].Count - 1];
            have10Y132 = true;
        }
        if (!have10Y132)
        {
            AlertRuleDataMissing("D132 Tech Earnings + Quiet Zone + Moderate Yield Guard",
                "Yesterday's 10-year yield is unavailable in both the hardcoded dataset and live " +
                "FRED history — D132 cannot evaluate today.");
            return false;
        }
        if (yesterday10Y132 > D132TenYearCeiling) return false;

        Print("IRB |D132: today is a tech earnings day, zone-range={0:F3}% (<={1:F2}), " +
              "yesterday 10Y={2:F3}% (<={3:F2}) — skip", todayZoneRangePct132, D132ZoneRangeCeiling,
              yesterday10Y132, D132TenYearCeiling);
        return true;
    }

    private bool IsD133Triggered()
    {
        if (D133TechEarningsVixGuardMode != 1) return false;
        string today = dk();

        bool isEarningsDay133 = false;
        foreach (var d in _hardcodedTechEarnings) { if (d == today) { isEarningsDay133 = true; break; } }
        if (!isEarningsDay133 && _liveTechEarningsDates.Contains(today)) isEarningsDay133 = true;
        if (!isEarningsDay133) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D133 Tech Earnings + VIX Guard (Simpler Variant)",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D133 cannot evaluate today.");
            return false;
        }
        double yesterdayVix133 = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVix133 > D133VixCeiling) return false;

        Print("IRB |D133: today is a tech earnings day, yesterday VIX={0:F1} (<={1:F1}) — skip",
              yesterdayVix133, D133VixCeiling);
        return true;
    }

    private bool IsD134Triggered()
    {
        if (D134OilShockGuardMode != 1) return false;
        string today = dk();

        if (_oilDailyBars == null || _oilDailyBars.Count < 1)
        {
            AlertRuleDataMissing("D134 Oil Shock + Volatile Zone Guard",
                $"Oil daily bars are unavailable (symbol '{OilSymbolName}') — D134 cannot " +
                "evaluate today.");
            return false;
        }
        int nOil = _oilDailyBars.Count;
        var latestOilBar = _oilDailyBars[nOil - 1];
        string latestOilBarDate = DailyBarTradeDate(BarToEET(latestOilBar.OpenTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (latestOilBarDate != today)
        {
            AlertRuleDataMissing("D134 Oil Shock + Volatile Zone Guard",
                $"The most recent oil bar is dated {latestOilBarDate}, not today ({today}) — the " +
                "broker feed may be delayed, or this symbol's daily bars may not align with " +
                "today's own session the way this rule expects. D134 cannot evaluate today.");
            return false;
        }
        double oilOpen = latestOilBar.Open, oilHigh = latestOilBar.High, oilLow = latestOilBar.Low;
        if (oilOpen <= 0 || oilHigh <= 0 || oilHigh < oilLow)
        {
            AlertRuleDataMissing("D134 Oil Shock + Volatile Zone Guard",
                "Today's oil bar contains a zero, negative, or inconsistent high/low value — " +
                "likely corrupted data. D134 cannot evaluate today.");
            return false;
        }
        double todayOilBoxRangePct = (oilHigh - oilLow) / oilOpen * 100.0;
        if (todayOilBoxRangePct < D134OilBoxRangeThreshold) return false;

        double todayOpen134 = GetZoneOpen();
        double todayHigh134 = GetZoneHigh();
        double todayLow134  = GetZoneLow();
        if (todayOpen134 <= 0 || todayHigh134 <= 0 || todayHigh134 < todayLow134)
        {
            AlertRuleDataMissing("D134 Oil Shock + Volatile Zone Guard",
                "Zone-formation data is unavailable or incomplete — D134 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct134 = (todayHigh134 - todayLow134) / todayOpen134 * 100.0;
        if (todayZoneRangePct134 < D134ZoneRangeFloor) return false;

        Print("IRB |D134: today's oil box-range={0:F3}% (>={1:F2}), today's zone-range={2:F3}% " +
              "(>={3:F2}) — skip", todayOilBoxRangePct, D134OilBoxRangeThreshold,
              todayZoneRangePct134, D134ZoneRangeFloor);
        return true;
    }

    private bool IsD135Triggered()
    {
        if (D135GoldShockGuardMode != 1) return false;
        string today = dk();

        if (_goldDailyBars == null || _goldDailyBars.Count < 1)
        {
            AlertRuleDataMissing("D135 Gold Shock + Volatile Zone + Calm-Baseline Guard",
                $"Gold daily bars are unavailable (symbol '{D135GoldSymbolName}') — D135 cannot " +
                "evaluate today.");
            return false;
        }
        int nGold = _goldDailyBars.Count;
        var latestGoldBar = _goldDailyBars[nGold - 1];
        string latestGoldBarDate = DailyBarTradeDate(BarToEET(latestGoldBar.OpenTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (latestGoldBarDate != today)
        {
            AlertRuleDataMissing("D135 Gold Shock + Volatile Zone + Calm-Baseline Guard",
                $"The most recent gold bar is dated {latestGoldBarDate}, not today ({today}) — " +
                "the broker feed may be delayed, or this symbol's daily bars may not align with " +
                "today's own session the way this rule expects. D135 cannot evaluate today.");
            return false;
        }
        double goldOpen = latestGoldBar.Open, goldHigh = latestGoldBar.High, goldLow = latestGoldBar.Low;
        if (goldOpen <= 0 || goldHigh <= 0 || goldHigh < goldLow)
        {
            AlertRuleDataMissing("D135 Gold Shock + Volatile Zone + Calm-Baseline Guard",
                "Today's gold bar contains a zero, negative, or inconsistent high/low value — " +
                "likely corrupted data. D135 cannot evaluate today.");
            return false;
        }
        double todayGoldBoxRangePct = (goldHigh - goldLow) / goldOpen * 100.0;
        if (todayGoldBoxRangePct < D135GoldBoxRangeThreshold) return false;

        double todayOpen135 = GetZoneOpen();
        double todayHigh135 = GetZoneHigh();
        double todayLow135  = GetZoneLow();
        if (todayOpen135 <= 0 || todayHigh135 <= 0 || todayHigh135 < todayLow135)
        {
            AlertRuleDataMissing("D135 Gold Shock + Volatile Zone + Calm-Baseline Guard",
                "Zone-formation data is unavailable or incomplete — D135 cannot evaluate today.");
            return false;
        }
        double todayZoneRangePct135 = (todayHigh135 - todayLow135) / todayOpen135 * 100.0;
        if (todayZoneRangePct135 < D135ZoneRangeFloor) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 6)
        {
            AlertRuleDataMissing("D135 Gold Shock + Volatile Zone + Calm-Baseline Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D135 cannot evaluate today.");
            return false;
        }
        int nVix = _vixDailyBars.Count;
        double vixSum = 0;
        for (int idx = nVix - 6; idx <= nVix - 2; idx++)
        {
            if (_vixDailyBars[idx].Close <= 0)
            {
                AlertRuleDataMissing("D135 Gold Shock + Volatile Zone + Calm-Baseline Guard",
                    "VIX daily bars contain a zero or negative close value within the prior " +
                    "5-day window — likely corrupted data. D135 cannot evaluate today.");
                return false;
            }
            vixSum += _vixDailyBars[idx].Close;
        }
        double prior5DayAvgVix = vixSum / 5.0;
        if (prior5DayAvgVix > D135PriorVixCeiling) return false;

        Print("IRB |D135: today's gold box-range={0:F3}% (>={1:F2}), today's zone-range={2:F3}% " +
              "(>={3:F2}), prior 5-day avg VIX={4:F2} (<={5:F2}) — skip", todayGoldBoxRangePct,
              D135GoldBoxRangeThreshold, todayZoneRangePct135, D135ZoneRangeFloor, prior5DayAvgVix,
              D135PriorVixCeiling);
        return true;
    }

    private bool? IsLastTradingDayOfYear(out string errorMessage)
    {
        errorMessage = null;
        string today = dk();

        if (!DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDate))
        {
            errorMessage = $"Today's date string ('{today}') could not be parsed.";
            return null;
        }

        string nextTradingDay = TradingDayOffset(today, +1);
        if (nextTradingDay == null)
        {
            errorMessage = "Could not compute the next trading day.";
            return null;
        }
        if (!DateTime.TryParseExact(nextTradingDay, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime nextTradingDayDate))
        {
            errorMessage = $"The computed next trading day ('{nextTradingDay}') could not be parsed.";
            return null;
        }

        return nextTradingDayDate.Year != todayDate.Year;
    }

    private bool IsD136Triggered()
    {
        if (D136LastTradingDayLowRateGuardMode != 1) return false;
        string today = dk();

        bool? lastDayResult = IsLastTradingDayOfYear(out string lastDayErr);
        if (lastDayResult == null)
        {
            AlertRuleDataMissing("D136 Last Trading Day of Year + Low-Rate Regime Guard",
                $"{lastDayErr} D136 cannot evaluate today.");
            return false;
        }
        if (!lastDayResult.Value) return false;

        string yesterday136 = TradingDayOffset(today, -1);
        if (yesterday136 == null) return false;
        double yesterday10Y136;
        bool have10Y136 = _hardcoded10YYield.TryGetValue(yesterday136, out yesterday10Y136);
        if (!have10Y136 && _fredHistory.ContainsKey("US10Y") && _fredHistory["US10Y"].Count >= 1)
        {
            yesterday10Y136 = _fredHistory["US10Y"][_fredHistory["US10Y"].Count - 1];
            have10Y136 = true;
        }
        if (!have10Y136)
        {
            AlertRuleDataMissing("D136 Last Trading Day of Year + Low-Rate Regime Guard",
                "Yesterday's 10-year yield is unavailable in both the hardcoded dataset and live " +
                "FRED history — D136 cannot evaluate today.");
            return false;
        }
        if (yesterday10Y136 > D136TenYearCeiling) return false;

        Print("IRB |D136: today is the last trading day of the year, yesterday 10Y={0:F3}% " +
              "(<={1:F2}) — skip", yesterday10Y136, D136TenYearCeiling);
        return true;
    }

    private bool IsD137Triggered()
    {
        if (D137StrongYearResidualVolGuardMode != 1) return false;
        string today = dk();

        bool? lastDayResult137 = IsLastTradingDayOfYear(out string lastDayErr137);
        if (lastDayResult137 == null)
        {
            AlertRuleDataMissing("D137 Last Trading Day of Year + Strong Year + Residual Vol Guard",
                $"{lastDayErr137} D137 cannot evaluate today.");
            return false;
        }
        if (!lastDayResult137.Value) return false;

        if (!DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDate137))
        {
            AlertRuleDataMissing("D137 Last Trading Day of Year + Strong Year + Residual Vol Guard",
                $"Today's date string ('{today}') could not be parsed — D137 cannot evaluate " +
                "today.");
            return false;
        }
        int currentYear137 = todayDate137.Year;

        if (_d81DailyBars == null || _d81DailyBars.Count < 2)
        {
            AlertRuleDataMissing("D137 Last Trading Day of Year + Strong Year + Residual Vol Guard",
                "Own-symbol daily bars are unavailable or insufficient — D137 cannot evaluate " +
                "today.");
            return false;
        }
        int n137 = _d81DailyBars.Count;
        double yesterdayClose137 = _d81DailyBars[n137 - 2].Close;
        if (yesterdayClose137 <= 0)
        {
            AlertRuleDataMissing("D137 Last Trading Day of Year + Strong Year + Residual Vol Guard",
                "Yesterday's own-symbol close is zero or negative — likely corrupted data. D137 " +
                "cannot evaluate today.");
            return false;
        }
        double yearFirstOpen137 = -1;
        bool foundYearStart137 = false;
        for (int idx = n137 - 2; idx >= 0; idx--)
        {
            string barDate = DailyBarTradeDate(BarToEET(_d81DailyBars[idx].OpenTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!DateTime.TryParseExact(barDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime barDt)) continue;
            if (barDt.Year != currentYear137) break;
            if (_d81DailyBars[idx].Open > 0)
            {
                yearFirstOpen137 = _d81DailyBars[idx].Open;
                foundYearStart137 = true;
            }
        }
        if (!foundYearStart137 || yearFirstOpen137 <= 0)
        {
            AlertRuleDataMissing("D137 Last Trading Day of Year + Strong Year + Residual Vol Guard",
                "Could not locate the current year's own first trading day within the available " +
                "own-symbol bar history — D137 cannot evaluate today.");
            return false;
        }
        double dowYtdReturn137 = (yesterdayClose137 - yearFirstOpen137) / yearFirstOpen137 * 100.0;
        if (dowYtdReturn137 <= 0) return false;

        if (_vixDailyBars == null || _vixDailyBars.Count < 2)
        {
            AlertRuleDataMissing("D137 Last Trading Day of Year + Strong Year + Residual Vol Guard",
                $"VIX daily bars are unavailable or insufficient (symbol '{VixSymbolName}') — " +
                "D137 cannot evaluate today.");
            return false;
        }
        double yesterdayVix137 = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        if (yesterdayVix137 < D137VixFloor) return false;

        Print("IRB |D137: today is the last trading day of the year, Dow YTD return={0:F2}% " +
              "(>0), yesterday VIX={1:F2} (>={2:F2}) — skip", dowYtdReturn137, yesterdayVix137,
              D137VixFloor);
        return true;
    }

    private void CheckD106JacksonHoleStaleness()
    {
        if (D106JacksonHoleWeekMode != 1) return;
        string today = dk();
        if (today == _lastD106StalenessCheckDate) return;
        _lastD106StalenessCheckDate = today;

        if (!DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDt)) return;
        if (todayDt.Month != 7 || todayDt.Day != 1) return;

        string thisYear = todayDt.Year.ToString();
        bool found = false;
        foreach (var jhDate in _hardcodedJacksonHole)
        {
            if (jhDate.StartsWith(thisYear)) { found = true; break; }
        }

        if (!found && !string.IsNullOrWhiteSpace(D106ManualStartDate) &&
            D106ManualStartDate.Trim().StartsWith(thisYear))
        {
            found = true;
        }
        if (!found)
        {
            AlertRuleDataMissing("D106 Pre-Jackson-Hole Week Guard",
                $"No Jackson Hole date found for {thisYear} — neither in _hardcodedJacksonHole nor " +
                "in D106ManualStartDate. D106 will not fire at all this year until one of these is " +
                "updated. Check the Kansas City Fed's announcement and enter the start date into " +
                "D106ManualStartDate (and optionally the end date into D106ManualEndDate).");
        }
    }

    private void CheckD61CPIStaleness()
    {
        if (D61Mode != 1) return;
        string today = dk();
        if (today == _lastD61StalenessCheckDate) return;
        _lastD61StalenessCheckDate = today;

        if (!DateTime.TryParseExact(today, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime todayDt)) return;

        string mostRecent = null;
        foreach (var d in _hardcodedCPISurpriseMoM.Keys)
            if (mostRecent == null || string.Compare(d, mostRecent, StringComparison.Ordinal) > 0) mostRecent = d;
        foreach (var d in _liveCPISurpriseMoM.Keys)
            if (mostRecent == null || string.Compare(d, mostRecent, StringComparison.Ordinal) > 0) mostRecent = d;

        if (mostRecent == null) return;
        if (!DateTime.TryParseExact(mostRecent, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime mostRecentDt)) return;

        int daysSince = (todayDt.Date - mostRecentDt.Date).Days;
        if (daysSince > 45)
        {
            AlertRuleDataMissing("D61 CPI Surprise Guard",
                $"The most recent known CPI surprise date ({mostRecent}) is {daysSince} days old — " +
                "well past CPI's normal monthly release cadence. This suggests the live Economic " +
                "Calendar API fetch has silently stopped delivering fresh data (expired key, rate " +
                "limit, or service change) without triggering an outright HTTP error. D61 is likely " +
                "operating on stale data. Check EconCalendarApiKey and the RapidAPI subscription " +
                "status directly.");
        }
    }

    private bool IsD59Triggered()
    {
        if (D59Mode != 1) return false;
        if (!_fredHistory.ContainsKey("US10Y") || _fredHistory["US10Y"].Count < D59LookbackDays + 2)
        {
            AlertRuleDataMissing("D59 10Y Yield Regime Re-Entry",
                $"the US10Y series is missing or has fewer than {D59LookbackDays + 2} data " +
                "points in _fredHistory — check FRED API key and that DGS10 has accumulated " +
                "enough history.");
            return false;
        }

        var hist   = _fredHistory["US10Y"];
        int n      = hist.Count;
        string today = dk();

        if (_d59LastFireDate != null)
        {
            var lastFire = DateTime.ParseExact(_d59LastFireDate, "yyyy-MM-dd", null);
            var now      = DateTime.ParseExact(today,            "yyyy-MM-dd", null);
            int calDays  = (int)(now - lastFire).TotalDays;

            if (calDays < D59SkipDays)    return true;
            if (calDays < D59CooldownDays) return false;
        }

        double current = hist[n - 1];
        if (current <= D59Level) return false;

        double retreatFloor = D59Level - D59RetreatBuffer;
        double minInWindow  = double.MaxValue;
        for (int i = 1; i <= D59LookbackDays && n - 1 - i >= 0; i++)
            minInWindow = Math.Min(minInWindow, hist[n - 1 - i]);

        if (minInWindow >= retreatFloor) return false;

        Print("IRB |D59 REGIME RE-ENTRY: 10Y={0:F3}% > {1:F2}% | " +
              "lookback-min={2:F3}% < {3:F2}% (retreat={4:F2}pp) — skip",
              current, D59Level, minInWindow, retreatFloor, D59RetreatBuffer);
        _d59LastFireDate = today;
        return true;
    }
    private bool IsD57Triggered()
    {
        if (!_fredHistory.ContainsKey("STLFSI") || _fredHistory["STLFSI"].Count < 1)
        {
            AlertRuleDataMissing("D57 St. Louis Financial Stress Index",
                "the STLFSI series has not loaded into _fredHistory — check FRED API key and " +
                "the FredSTLFSISeries series ID (FRED's id: STLFSI4).");
            return false;
        }
        var hist = _fredHistory["STLFSI"];
        int n = hist.Count;
        int lookback = Math.Min(D57SkipWeeks, n);
        for (int i = 0; i < lookback; i++)
        {
            if (hist[n - 1 - i] >= D57Threshold)
            {
                Print("IRB |D57 STLFSI4={0:F2} ≥ {1:F2} ({2} obs back) — skip",
                      hist[n - 1 - i], D57Threshold, i);
                return true;
            }
        }
        return false;
    }

    private bool IsD58Triggered()
    {
        if (D58Mode != 1) return false;

        bool haveA = _fredHistory.ContainsKey("AMERBR") && _fredHistory["AMERBR"].Count > 0;
        bool haveS = _fredHistory.ContainsKey("SOFROV") && _fredHistory["SOFROV"].Count > 0;
        if (!haveA || !haveS)
        {
            string missing = !haveA && !haveS ? "AMERIBOR (AMERBR) AND SOFR (SOFROV)"
                            : !haveA ? "AMERIBOR (AMERBR)" : "SOFR (SOFROV)";
            AlertRuleDataMissing("D58 AMERIBOR-SOFR Interbank Stress",
                $"the {missing} series has not loaded into _fredHistory — check FRED API key " +
                "and the FredAMERIBORSeries/FredSOFROvernightSeries series IDs.");
            return false;
        }

        var amerbr = _fredHistory["AMERBR"];
        var sofrov = _fredHistory["SOFROV"];
        int na = amerbr.Count, ns = sofrov.Count;

        for (int i = 0; i <= D58SkipDaysAfter + 1; i++)
        {
            if (na - 1 - i < 0 || ns - 1 - i < 0) break;
            double spread = amerbr[na - 1 - i] - sofrov[ns - 1 - i];
            if (spread < D58Threshold) continue;

            if (D58DirectionLookbackDays > 0)
            {
                int past = i + D58DirectionLookbackDays;
                if (na - 1 - past < 0 || ns - 1 - past < 0) continue;
                double spreadPast = amerbr[na - 1 - past] - sofrov[ns - 1 - past];
                double change = spread - spreadPast;
                if (change <= 0)
                {
                    Print("IRB |D58 spread={0:F3}% ≥{1:F2}% but {2}d-change={3:+F3}% (declining) — no skip",
                          spread, D58Threshold, D58DirectionLookbackDays, change);
                    continue;
                }
            }

            Print("IRB |D58 AMERIBOR-SOFR={0:F3}% ≥{1:F2}% ({2}d lookback={3:+F3}%) — skip",
                  spread, D58Threshold, D58DirectionLookbackDays,
                  D58DirectionLookbackDays > 0 && na - 1 - (i + D58DirectionLookbackDays) >= 0
                      ? spread - (amerbr[na - 1 - i - D58DirectionLookbackDays] - sofrov[ns - 1 - i - D58DirectionLookbackDays])
                      : 0);
            return true;
        }
        return false;
    }

    private static string FirstFriday(int year, int month)
    {
        var d = new DateTime(year, month, 1);
        while (d.DayOfWeek != DayOfWeek.Friday) d = d.AddDays(1);
        return d.ToString("yyyy-MM-dd");
    }

    private bool IsPreNFPDay(out string nfpDate)
    {
        nfpDate = "";
        string today = dk();
        var now = Server.Time;
        for (int offset = 0; offset <= 1; offset++)
        {
            var refDate = new DateTime(now.Year, now.Month, 1).AddMonths(offset);
            string nfp = FirstFriday(refDate.Year, refDate.Month);
            string t1  = TradingDayOffset(nfp, -1);
            string t2  = TradingDayOffset(nfp, -2);
            if (D56Mode == 1 && today == t2) { nfpDate = nfp; return true; }
            if (D56Mode == 2 && (today == t2 || today == t1)) { nfpDate = nfp; return true; }
        }
        return false;
    }

    private double GetYesterdayVIXClose()
    {
        if (_vixBars == null || _vixBars.Count < 2) return 0;
        string today = dk();
        for (int i = _vixBars.Count - 1; i >= 0; i--)
        {
            if (BarToEET(_vixBars[i].OpenTime).Date.ToString("yyyy-MM-dd")
                .CompareTo(today) < 0)
                return _vixBars[i].Close;
        }
        return 0;
    }

    private double GetNasdaqCorrectionPct()
    {
        if (_nasdaqBars == null || _nasdaqBars.Count < 2) return 0;
        int n = _nasdaqBars.Count;
        double current = _nasdaqBars[n - 1].Close;
        int lookback = Math.Min(252, n - 1);
        double hi = current;
        for (int i = n - 1 - 1; i >= n - 1 - lookback && i >= 0; i--)
            if (_nasdaqBars[i].High > hi) hi = _nasdaqBars[i].High;
        return hi > 0 ? (hi - current) / hi * 100.0 : 0;
    }

    private bool IsD56Triggered()
    {

        if (!_fredHistory.ContainsKey("US2Y") || _fredHistory["US2Y"].Count < 21)
        {
            AlertRuleDataMissing("D56 NFP Stress Convergence",
                "the US2Y series is missing or has fewer than 21 data points in _fredHistory " +
                "— check FRED API key and that DGS2 has accumulated enough history. This check " +
                "only runs on pre-NFP days, so this alert means today specifically was a " +
                "pre-NFP day where D56 could not evaluate.");
            return false;
        }
        var h = _fredHistory["US2Y"];
        int n = h.Count;
        double cur = h[n - 1];
        double rise20 = cur - h[n - 1 - 20];
        if (rise20 < D56Yield20dThreshold) return false;

        double corr = GetNasdaqCorrectionPct();
        if (corr < D56NasdaqCorrThreshold) return false;

        double vix = GetYesterdayVIXClose();
        if (vix > 0 && vix <= D56VIXThreshold) return false;

        if (D56Require5dRising == 1 && n >= 6)
        {
            double rise5 = cur - h[n - 1 - 5];
            if (rise5 <= 0) return false;
        }

        Print("IRB |D56 ALL CONDITIONS MET: 2Y-20d={0:+0.00}pp  NDX-corr={1:F1}%  VIX={2:F1}  2Y-5d={3:+0.00}pp",
              rise20, corr, vix, n >= 6 ? cur - h[n - 1 - 5] : 0);
        return true;
    }

    private bool IsDecemberTWInWindow()
    {
        int yr = Server.Time.Year;
        string twDate = ThirdFriday(yr, 12);
        string today  = dk();

        if (string.Compare(today, twDate) < 0) return false;
        for (int d = 0; d < D55SkipDays; d++)
        {
            if (TradingDayOffset(twDate, d) == today) return true;
        }
        return false;
    }

    private static string ThirdFriday(int year, int month)
    {
        var d = new DateTime(year, month, 1);
        while (d.DayOfWeek != DayOfWeek.Friday) d = d.AddDays(1);
        return d.AddDays(14).ToString("yyyy-MM-dd");
    }

    private static bool IsTripleWitchingMonth(int month)
        => month == 3 || month == 6 || month == 9 || month == 12;

    private void CheckOptionsExpiry()
    {
        if (!_isLive || (TWAlertsEnabled == 0 && MEAlertsEnabled == 0)) return;
        string today = dk();
        var now = Server.Time;

        for (int offset = 0; offset <= 1; offset++)
        {
            var refDate = new DateTime(now.Year, now.Month, 1).AddMonths(offset);
            string expiry  = ThirdFriday(refDate.Year, refDate.Month);
            bool   isTW    = IsTripleWitchingMonth(refDate.Month);
            bool   enabled = isTW ? TWAlertsEnabled == 1 : MEAlertsEnabled == 1;
            if (!enabled) continue;

            string kind      = isTW ? "Triple Witching" : "Monthly Expiry";
            string monthName = refDate.ToString("MMMM yyyy");
            string detail    = isTW
                ? "Stock options, stock index futures, and index options all expire today — highest-volume expiry of the year."
                : "Standard monthly options expiry. Watch for unusual afternoon price action in US session.";

            if (expiry == today)
                SendAlert($"[{SymbolName}] ⏰ {kind} — TODAY",
                          $"TODAY: {kind} — {monthName}\n\n{detail}\n\n" +
                          $"Reminder: this alert does not skip the day by itself.\n" +
                          $"Only skip if a concurrent macro stress event warrants it.");
            else if (TradingDayOffset(expiry, -1) == today)
                SendAlert($"[{SymbolName}] ⏰ {kind} — TOMORROW",
                          $"TOMORROW: {kind} — {monthName} ({expiry})\n\n" +
                          $"Third Friday of {refDate:MMMM} is options expiry day.\n" +
                          $"{(isTW ? "This is Triple Witching — all three expiry types coincide." : "Standard monthly expiry.")}");
        }
    }

    private void CheckUKFiscalCalendar()
    {
        if (!_isLive || UKFiscalNotifyEnabled == 0) return;
        string today = dk();

        var events = new (string raw, string note)[]
        {
            (UKFiscalDate1, UKFiscalNote1), (UKFiscalDate2, UKFiscalNote2),
            (UKFiscalDate3, UKFiscalNote3), (UKFiscalDate4, UKFiscalNote4),
            (UKFiscalDate5, UKFiscalNote5),
        };

        foreach (var (raw, note) in events)
        {
            string date = NormaliseBlockDate(raw);
            if (string.IsNullOrEmpty(date)) continue;

            if (string.Compare(date, today) < 0 && date != TradingDayOffset(today, -1)) continue;

            string label = string.IsNullOrEmpty(note) ? "UK Fiscal Event" : note;

            if (date == today)
            {
                SendAlert($"[{SymbolName}] ⚠ UK Fiscal Event — TODAY",
                          $"TODAY: {label}\n" +
                          $"Date: {date}\n\n" +
                          $"The UK fiscal announcement is happening today. Consider whether\n" +
                          $"you want to trade. Add {date} to a Personal Block Date to skip trading.");
            }
            else if (TradingDayOffset(date, -1) == today)
            {
                SendAlert($"[{SymbolName}] ⚠ UK Fiscal Event — TOMORROW",
                          $"TOMORROW: {label}\n" +
                          $"Date: {date}\n\n" +
                          $"The UK fiscal announcement is tomorrow. Review your trading plan.\n" +
                          $"To skip trading tomorrow, add {date} to a Personal Block Date now.");
            }
        }
    }

    private bool IsPersonallyBlocked(string todayStr)
    {
        var blockDates = new[]
        {
            BlockDate1, BlockDate2, BlockDate3, BlockDate4, BlockDate5,
            BlockDate6, BlockDate7, BlockDate8, BlockDate9, BlockDate10,
        };

        foreach (var raw in blockDates)
        {
            string norm = NormaliseBlockDate(raw);
            if (string.IsNullOrEmpty(norm)) continue;

            if (norm == todayStr) return true;

            if (PersonalBlockSkipDaysAfter > 0)
            {
                for (int d = 1; d <= PersonalBlockSkipDaysAfter; d++)
                {
                    if (TradingDayOffset(norm, d) == todayStr) return true;
                }
            }
        }
        return false;
    }

    private string NormaliseBlockDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var digits = new System.Text.StringBuilder();
        foreach (char c in raw)
            if (char.IsDigit(c)) digits.Append(c);
        string d = digits.ToString();
        if (d.Length != 8) return raw.Trim();

        if (int.Parse(d.Substring(0, 4)) >= 2000)
            return d.Substring(0,4) + "-" + d.Substring(4,2) + "-" + d.Substring(6,2);

        return d.Substring(4,4) + "-" + d.Substring(2,2) + "-" + d.Substring(0,2);
    }

    private bool TryParseFlexibleDate(string raw, out string normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();

        bool isStrictIso = System.Text.RegularExpressions.Regex.IsMatch(
            s, @"^\d{4}-\d{2}-\d{2}$");
        bool hasLetter = false;
        foreach (char c in s) { if (char.IsLetter(c)) { hasLetter = true; break; } }
        bool hasSlashOrDash = s.Contains('/') || (s.Count(c => c == '-') >= 2);
        if (!isStrictIso && !hasLetter && hasSlashOrDash)
        {
            return false;
        }

        string[] formats = {
            "yyyy-MM-dd",
            "MMMM d, yyyy", "MMMM d yyyy", "MMM d, yyyy", "MMM d yyyy",
            "d MMMM yyyy", "d MMM yyyy",
            "MMMM dd, yyyy", "MMMM dd yyyy", "MMM dd, yyyy", "MMM dd yyyy",
            "dd MMMM yyyy", "dd MMM yyyy",
        };
        if (DateTime.TryParseExact(s, formats,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out DateTime dt))
        {
            normalized = dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        return false;
    }

    private string TradingDayOffset(string d, int offset)
    {
        if (string.IsNullOrEmpty(d)||d.Length!=10) return null;
        try { var dt=System.DateTime.ParseExact(d,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture); int step=offset>0?1:-1; int rem=Math.Abs(offset); while(rem>0){dt=dt.AddDays(step);if(dt.DayOfWeek!=System.DayOfWeek.Saturday&&dt.DayOfWeek!=System.DayOfWeek.Sunday)rem--;} return dt.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture); }
        catch{return null;}
    }

    private string TradingDayOffsetHolidayAware(string d, int offset)
    {
        if (string.IsNullOrEmpty(d)||d.Length!=10) return null;
        try
        {
            var dt = System.DateTime.ParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            int step = offset > 0 ? 1 : -1;
            int rem = Math.Abs(offset);

            var holidayCache = new System.Collections.Generic.Dictionary<int, System.Collections.Generic.HashSet<string>>();
            System.Collections.Generic.HashSet<string> HolidaysFor(int year)
            {
                if (!holidayCache.TryGetValue(year, out var set))
                {
                    set = new System.Collections.Generic.HashSet<string>(ComputeUSMarketHolidays(year));
                    holidayCache[year] = set;
                }
                return set;
            }
            while (rem > 0)
            {
                dt = dt.AddDays(step);
                bool isWeekend = dt.DayOfWeek == System.DayOfWeek.Saturday || dt.DayOfWeek == System.DayOfWeek.Sunday;
                bool isHoliday = HolidaysFor(dt.Year).Contains(dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                if (!isWeekend && !isHoliday) rem--;
            }
            return dt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch { return null; }
    }

    private bool IsWeekend(string d) { try{var dt=System.DateTime.ParseExact(d,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture); return dt.DayOfWeek==System.DayOfWeek.Saturday||dt.DayOfWeek==System.DayOfWeek.Sunday;}catch{return true;} }

    private Bars TryLoadDailyBars(string sym, string tag)
    {
        if (string.IsNullOrEmpty(sym)) return null;
        try { var b=MarketData.GetBars(TimeFrame.Daily,sym); if(b!=null&&b.Count>0){Print("IRB |{0} '{1}' loaded ({2} bars)",tag,sym,b.Count);return b;} Print("IRB |{0} '{1}' returned NO daily bars - rules reading this series cannot use it this session",tag,sym); RaiseFaultWarning(tag,$"'{sym}' returned empty","TryLoadDailyBars",$"D-rule using {tag} is disabled for this session. All other rules continue normally."); }
        catch(Exception ex){Print("IRB |{0} '{1}' failed to load: {2}",tag,sym,ex.Message);RaiseFaultWarning(tag,ex.Message,"TryLoadDailyBars",$"D-rule using {tag} is disabled for this session. All other rules continue normally.");}
        return null;
    }

    private const string VixMinuteEffect =
        "The VIX minute bars are unavailable this session: D27 (VIX level during the zone), D45 option B " +
        "and D56's VIX condition cannot use intraday VIX (each only matters if that rule is on). If VIX " +
        "spikes during zone formation the bot will not detect it.";
    private void TryLoadVixSymbol()
    {
        if (string.IsNullOrEmpty(VixSymbolName)) return;
        try
        {
            _vixBars = MarketData.GetBars(TimeFrame.Minute, VixSymbolName);
            if (_vixBars != null && _vixBars.Count > 0)
            {
                _vixAvailable = true;
                Print("IRB |VIX minute bars '{0}' loaded ({1} bars)", VixSymbolName, _vixBars.Count);
            }
            else
            {
                Print("IRB |VIX minute bars '{0}' returned empty", VixSymbolName);
                RaiseFaultWarning("VIX-M1", $"Symbol '{VixSymbolName}' returned empty minute bars",
                    "TryLoadVixSymbol", VixMinuteEffect);
            }
        }
        catch (Exception ex)
        {
            Print("IRB |VIX minute bars '{0}' failed to load: {1}", VixSymbolName, ex.Message);
            RaiseFaultWarning("VIX-M1", ex.Message, "TryLoadVixSymbol", VixMinuteEffect);
        }
    }

    private string _vixPreZoneRetryDate = "";
    private void RetryVixMinuteBarsBeforeZone()
    {
        if (string.IsNullOrEmpty(VixSymbolName) || (_vixBars != null && _vixBars.Count > 0)) return;
        var now = Server.Time;
        int nowMin = now.Hour * 60 + now.Minute;
        if (nowMin < _zoneStartTotalMin - 15 || nowMin >= _zoneStartTotalMin) return;
        string today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (_vixPreZoneRetryDate == today) return;
        _vixPreZoneRetryDate = today;
        try
        {
            var b = MarketData.GetBars(TimeFrame.Minute, VixSymbolName);
            if (b != null && b.Count > 0)
            {
                _vixBars = b;
                _vixAvailable = true;
                Print("IRB |VIX minute bars '{0}' loaded on the pre-zone retry ({1} bars)", VixSymbolName, b.Count);
                ResolveFault("VIX-M1", "pre-zone retry");
            }
            else
                Print("IRB |VIX minute bars '{0}' still empty on the pre-zone retry - D27 cannot watch today's zone", VixSymbolName);
        }
        catch (Exception ex)
        {
            Print("IRB |VIX minute bars '{0}' pre-zone retry failed: {1} - D27 cannot watch today's zone", VixSymbolName, ex.Message);
        }
    }

    private const string VixDailyTag = "VIX-Daily (all daily-VIX rules)";

    private void TryVixClsFallback()
    {
        if (!_isLive || string.IsNullOrEmpty(FredApiKey)) return;
        if (_vixDailyBars != null && _vixDailyBars.Count > 0) return;
        bool ok = FetchFredSeriesInto("VIXCLS", "VIXCLS", "VIX daily fallback (FRED VIXCLS)");
        if (ok) return;
        Print("IRB |VIX daily data unavailable: broker symbol '{0}' and the FRED VIXCLS fallback both failed", VixSymbolName);
        string today = Server.Time.ToString("yyyy-MM-dd");
        if (_lastDailySourceAlertDate.TryGetValue("VIXCLS_FALLBACK", out string lastDate) && lastDate == today) return;
        _lastDailySourceAlertDate["VIXCLS_FALLBACK"] = today;
        SendAlert($"[{SymbolName}] 🔴 VIX daily data unavailable (broker and FRED VIXCLS)",
            $"The broker VIX symbol ('{VixSymbolName}') gave no daily bars AND the FRED VIXCLS fallback also " +
            "failed to load.\n\nRules that use FRED VIXCLS when the broker has no VIX (D74, D75, D80, D85, D86, " +
            "D87) cannot evaluate until one of these recovers at the next start-up or daily rollover. The ON VIX " +
            "rules read only the broker's daily VIX bars and send their own data-missing alerts.");
    }

    private FinnhubFetchResult FetchFinnhubCalendar()
    {
        return FetchFinnhubCalendarWithLookback(0);
    }

    private FinnhubFetchResult FetchFinnhubCalendarWithLookback(int lookbackDays)
    {
        if (string.IsNullOrEmpty(FinnhubApiKey)) return FinnhubFetchResult.NoApiKey;
        try
        {
            string fromDate = Server.Time.AddDays(-lookbackDays)
                                .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            string toDate   = Server.Time.AddDays(CalendarDaysAhead)
                                .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            string today    = Server.Time.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            string url = $"https://finnhub.io/api/v1/calendar/economic?from={fromDate}&to={toDate}&token={FinnhubApiKey}";

            using (var hc = new System.Net.Http.HttpClient())
            {
                var response = hc.GetAsync(url).GetAwaiter().GetResult();

                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                    response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    RaiseFaultCritical("FinnhubCalendarAuth",
                        $"HTTP {(int)response.StatusCode} {response.StatusCode} — Finnhub API key " +
                        "rejected (expired, invalid, or revoked)",
                        "FetchFinnhubCalendarWithLookback",
                        "D30 (FOMC), D32 (CPI) and D34 (Testimony) have LOST live detection " +
                        "entirely. This will NOT recover on its own — the API key must be " +
                        "replaced. New positions are paused starting tomorrow (or today, if none " +
                        "has been placed yet) until a calendar fetch succeeds again.");
                    return FinnhubFetchResult.AuthError;
                }

                if ((int)response.StatusCode == 429)
                {
                    RaiseFaultCritical("FinnhubCalendarRateLimit",
                        "HTTP 429 Too Many Requests — Finnhub rate limit hit",
                        "FetchFinnhubCalendarWithLookback",
                        "D30 (FOMC), D32 (CPI) and D34 (Testimony) are temporarily running on " +
                        "hardcoded dates only. This normally clears on its own once the rate-" +
                        "limit window resets — the bot retries automatically every " +
                        $"{CalendarRetryIntervalMinutes} minutes. New positions are paused " +
                        "starting tomorrow (or today, if none has been placed yet) until a " +
                        "calendar fetch succeeds again.");
                    return FinnhubFetchResult.RateLimited;
                }

                if (!response.IsSuccessStatusCode)
                {
                    RaiseFaultWarning("FinnhubCalendar",
                        $"HTTP {(int)response.StatusCode} {response.StatusCode}",
                        "FetchFinnhubCalendarWithLookback",
                        "D30 (FOMC), D32 (CPI) and D34 (Testimony) are running on hardcoded " +
                        "dates only. Events beyond 2024-09-30 may be missed until the feed " +
                        "recovers.");
                    return FinnhubFetchResult.OtherError;
                }

                string json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                ParseFinnhubCalendar(json);
                _lastCalendarFetch = today;
                ResolveFault("FinnhubCalendar",          "FetchFinnhubCalendarWithLookback");
                ResolveFault("FinnhubCalendarAuth",      "FetchFinnhubCalendarWithLookback");
                ResolveFault("FinnhubCalendarRateLimit", "FetchFinnhubCalendarWithLookback");
                Print("IRB |Finnhub calendar fetched (lookback={0}d) — FOMC:{1} CPI:{2} BOJ-surprises:{3}",
                      lookbackDays, _liveFOMCDates.Count, _liveCPIDates.Count, _liveBOJSurpriseDates.Count);
                return FinnhubFetchResult.Success;
            }
        }
        catch (Exception ex)
        {

            RaiseFaultWarning("FinnhubCalendar", $"Fetch failed: {ex.Message}",
                "FetchFinnhubCalendar",
                "D30 (FOMC), D32 (CPI) and D34 (Testimony) are running on hardcoded dates only. " +
                "Events beyond 2024-09-30 may be missed until the feed recovers.");
            return FinnhubFetchResult.OtherError;
        }
    }

    private void FetchTraderCalendar()
    {
        if (string.IsNullOrEmpty(RapidApiKey)) return;
        try
        {
            string url = "https://trader-calendar.p.rapidapi.com/api/calendar";
            using (var hc = new System.Net.Http.HttpClient())
            {
                var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, url);
                request.Headers.Add("x-rapidapi-host", "trader-calendar.p.rapidapi.com");
                request.Headers.Add("x-rapidapi-key", RapidApiKey);
                request.Content = new System.Net.Http.StringContent(
                    "{\"country\":\"USA\"}", System.Text.Encoding.UTF8, "application/json");

                var response = hc.SendAsync(request).GetAwaiter().GetResult();

                if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                    response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                {
                    RaiseFaultWarning("TraderCalendarAuth",
                        $"HTTP {(int)response.StatusCode} {response.StatusCode} — RapidAPI key " +
                        "rejected (expired, invalid, or revoked)",
                        "FetchTraderCalendar",
                        "This feed supplies the live FOMC meeting dates and CPI release dates (plus ADP and Microsoft/Alphabet earnings dates). The bot keeps the dates it already loaded in this session - none after a restart - so rules that need new FOMC dates (the FOMC rules you have switched on) may miss upcoming meetings. A later successful daily refresh reaches the rules without a restart. Replace the key and start the bot " +
                        "again - the calendar is merged into the rules' dates at start-up and at every daily refresh.");
                    return;
                }
                if ((int)response.StatusCode == 429)
                {
                    RaiseFaultWarning("TraderCalendarRateLimit",
                        "HTTP 429 Too Many Requests — RapidAPI rate limit hit",
                        "FetchTraderCalendar",
                        "This feed supplies the live FOMC meeting dates and CPI release dates (plus ADP and Microsoft/Alphabet earnings dates). The bot keeps the dates it already loaded in this session - none after a restart - so rules that need new FOMC dates (the FOMC rules you have switched on) may miss upcoming meetings. A later successful daily refresh reaches the rules without a restart. This normally clears on its own once the rate-limit " +
                        "window resets.");
                    return;
                }
                if (!response.IsSuccessStatusCode)
                {
                    RaiseFaultWarning("TraderCalendar",
                        $"HTTP {(int)response.StatusCode} {response.StatusCode}",
                        "FetchTraderCalendar",
                        "This feed supplies the live FOMC meeting dates and CPI release dates (plus ADP and Microsoft/Alphabet earnings dates). The bot keeps the dates it already loaded in this session - none after a restart - so rules that need new FOMC dates (the FOMC rules you have switched on) may miss upcoming meetings. A later successful daily refresh reaches the rules without a restart. Unavailable until the feed recovers.");
                    return;
                }

                string json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                ParseTraderCalendar(json);
                ResolveFault("TraderCalendar",          "FetchTraderCalendar");
                ResolveFault("TraderCalendarAuth",      "FetchTraderCalendar");
                ResolveFault("TraderCalendarRateLimit", "FetchTraderCalendar");
                Print("IRB |Trader Calendar fetched — FOMC dates: {0}, CPI dates: {1}, ADP dates: {2}",
                      _liveFOMCDates.Count, _liveCPIDates.Count, _liveADPDates.Count);
            }
        }
        catch (Exception ex)
        {
            RaiseFaultWarning("TraderCalendar", $"Fetch failed: {ex.Message}",
                "FetchTraderCalendar",
                "This feed supplies the live FOMC meeting dates and CPI release dates (plus ADP and Microsoft/Alphabet earnings dates). The bot keeps the dates it already loaded in this session - none after a restart - so rules that need new FOMC dates (the FOMC rules you have switched on) may miss upcoming meetings. A later successful daily refresh reaches the rules without a restart. Unavailable until the feed recovers.");
        }
    }

    private void FetchYahooFinanceEarnings()
    {
        if (string.IsNullOrEmpty(RapidApiKey)) return;

        _liveTechEarningsDates.Clear();
        foreach (var ticker in new[] { "MSFT", "GOOGL" })
        {
            try
            {
                string url = $"https://yahoo-finance15.p.rapidapi.com/api/v1/markets/stock/modules?ticker={ticker}&module=calendar-events";
                using (var hc = new System.Net.Http.HttpClient())
                {
                    var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);

                    request.Headers.Add("x-rapidapi-host", "yahoo-finance15.p.rapidapi.com");
                    request.Headers.Add("x-rapidapi-key", RapidApiKey);

                    var response = hc.SendAsync(request).GetAwaiter().GetResult();

                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        RaiseFaultWarning($"YahooFinanceEarningsAuth_{ticker}",
                            $"HTTP {(int)response.StatusCode} {response.StatusCode} — RapidAPI key " +
                            "rejected (expired, invalid, revoked, or not subscribed to this " +
                            "specific API)",
                            "FetchYahooFinanceEarnings",
                            $"Live {ticker} earnings-date detection is unavailable until this is " +
                            "fixed. D120 will fall back to the hardcoded dataset and manual fields.");
                        continue;
                    }
                    if ((int)response.StatusCode == 429)
                    {
                        RaiseFaultWarning($"YahooFinanceEarningsRateLimit_{ticker}",
                            "HTTP 429 Too Many Requests — RapidAPI rate limit hit",
                            "FetchYahooFinanceEarnings",
                            $"Live {ticker} earnings-date detection is temporarily unavailable.");
                        continue;
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        RaiseFaultWarning($"YahooFinanceEarnings_{ticker}",
                            $"HTTP {(int)response.StatusCode} {response.StatusCode}",
                            "FetchYahooFinanceEarnings",
                            $"Live {ticker} earnings-date detection is unavailable until the feed " +
                            "recovers.");
                        continue;
                    }

                    string json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    ParseYahooFinanceEarnings(json);
                    ResolveFault($"YahooFinanceEarnings_{ticker}",           "FetchYahooFinanceEarnings");
                    ResolveFault($"YahooFinanceEarningsAuth_{ticker}",       "FetchYahooFinanceEarnings");
                    ResolveFault($"YahooFinanceEarningsRateLimit_{ticker}",  "FetchYahooFinanceEarnings");
                }
            }
            catch (Exception ex)
            {
                RaiseFaultWarning($"YahooFinanceEarnings_{ticker}", $"Fetch failed: {ex.Message}",
                    "FetchYahooFinanceEarnings",
                    $"Live {ticker} earnings-date detection is unavailable until the feed recovers.");
            }
        }
        Print("IRB |Yahoo Finance earnings fetched — confirmed tech earnings dates: {0}",
              _liveTechEarningsDates.Count);
    }

    private void ParseYahooFinanceEarnings(string json)
    {

        int earningsDateIdx = json.IndexOf("\"earningsDate\"", StringComparison.Ordinal);
        if (earningsDateIdx < 0) return;

        int estimateIdx = json.IndexOf("\"isEarningsDateEstimate\"", StringComparison.Ordinal);
        if (estimateIdx < 0) return;
        int colonIdx = json.IndexOf(':', estimateIdx);
        if (colonIdx < 0) return;
        string afterColon = json.Substring(colonIdx + 1, Math.Min(10, json.Length - colonIdx - 1));
        bool isEstimate = afterColon.TrimStart().StartsWith("true", StringComparison.OrdinalIgnoreCase);
        if (isEstimate) return;

        int fmtIdx = json.IndexOf("\"fmt\":\"", earningsDateIdx, StringComparison.Ordinal);
        if (fmtIdx < 0) return;
        int dateStart = fmtIdx + 7;
        int dateEnd = json.IndexOf('"', dateStart);
        if (dateEnd < 0 || dateEnd - dateStart != 10) return;
        string date = json.Substring(dateStart, 10);
        _liveTechEarningsDates.Add(date);
    }

    private bool FetchEconCalendarCPI()
    {
        if (string.IsNullOrEmpty(EconCalendarApiKey)) return false;
        try
        {
            string today = dk();
            _liveCPISurpriseMoM.Clear();
            _liveCPISurpriseYoY.Clear();
            _livePCEDates.Clear();
            _liveCPIYoYActual.Clear();

            _liveTestimonyDates.Clear();
            _livePowellDates.Clear();
            using (var hc = new System.Net.Http.HttpClient())
            {
                foreach (var monthOffset in new[] { 0, -1 })
                {
                    DateTime refDt = DateTime.ParseExact(today, "yyyy-MM-dd",
                        CultureInfo.InvariantCulture).AddMonths(monthOffset);
                    string refStr = refDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    string url = "https://economic-calendar-api1.p.rapidapi.com/v1/events/range" +
                        $"?mode=month&ref={refStr}&currency=USD&tz=GMT%2B2&limit=100" +
                        "&sort_by=utc_iso&order=asc";

                    var request = new System.Net.Http.HttpRequestMessage(
                        System.Net.Http.HttpMethod.Get, url);
                    request.Headers.Add("x-rapidapi-host", "economic-calendar-api1.p.rapidapi.com");
                    request.Headers.Add("x-rapidapi-key", EconCalendarApiKey);

                    var response = hc.SendAsync(request).GetAwaiter().GetResult();

                    if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        response.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        RaiseFaultWarning("EconCalendarAuth",
                            $"HTTP {(int)response.StatusCode} {response.StatusCode} — RapidAPI key " +
                            "rejected (expired, invalid, or revoked)",
                            "FetchEconCalendarCPI",
                            "Live CPI surprise detection is unavailable until the key is replaced. " +
                            "D61 falls back to whatever hardcoded/prior data it already has.");
                        return false;
                    }
                    if ((int)response.StatusCode == 429)
                    {
                        RaiseFaultWarning("EconCalendarRateLimit",
                            "HTTP 429 Too Many Requests — RapidAPI rate limit hit",
                            "FetchEconCalendarCPI",
                            "Live CPI surprise detection is temporarily unavailable. This normally " +
                            "clears on its own once the rate-limit window resets.");
                        return false;
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        RaiseFaultWarning("EconCalendar",
                            $"HTTP {(int)response.StatusCode} {response.StatusCode}",
                            "FetchEconCalendarCPI",
                            "Live CPI surprise detection is unavailable until the feed recovers.");
                        return false;
                    }

                    string json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    ParseEconCalendarCPI(json);
                }
                ResolveFault("EconCalendar",          "FetchEconCalendarCPI");
                ResolveFault("EconCalendarAuth",      "FetchEconCalendarCPI");
                ResolveFault("EconCalendarRateLimit", "FetchEconCalendarCPI");
                Print("IRB |Economic Calendar API fetched — CPI MoM entries: {0}, YoY entries: {1}",
                      _liveCPISurpriseMoM.Count, _liveCPISurpriseYoY.Count);
                return true;
            }
        }
        catch (Exception ex)
        {
            RaiseFaultWarning("EconCalendar", $"Fetch failed: {ex.Message}",
                "FetchEconCalendarCPI",
                "Live CPI surprise detection is unavailable until the feed recovers.");
            return false;
        }
    }

    private string ExtractJsonNum(string block, string key)
    {
        int idx = block.IndexOf("\"" + key + "\""); if (idx < 0) return "";
        int colon = block.IndexOf(':', idx); if (colon < 0) return "";
        int end = colon + 1;
        while (end < block.Length && block[end] != ',' && block[end] != '}' && block[end] != '\n') end++;
        string val = block.Substring(colon + 1, end - colon - 1).Trim();
        return (val == "null" || val == "") ? "" : val;
    }

    private void ParseEconCalendarCPI(string json)
    {
        foreach (var raw in json.Split('{'))
        {
            string ev = ExtractJsonStr(raw, "event").ToLower();
            if (string.IsNullOrEmpty(ev)) continue;

            string dateStr = ExtractJsonStr(raw, "date");
            if (string.IsNullOrEmpty(dateStr) || dateStr.Length < 10) continue;
            string d = dateStr.Substring(0, 10);

            if (ev.Contains("testifies") || ev.Contains("testimony"))
            {
                _liveTestimonyDates.Add(d);
                _livePowellDates.Add(d);
                continue;
            }

            if (ev.Contains("pce"))
            {
                _livePCEDates.Add(d);
                continue;
            }

            if (!ev.Contains("cpi") || ev.Contains("core")) continue;

            string actualNumStr   = ExtractJsonNum(raw, "actual_num");
            string forecastNumStr = ExtractJsonNum(raw, "forecast_num");
            if (!double.TryParse(actualNumStr, System.Globalization.NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double actualVal)) continue;
            if (!double.TryParse(forecastNumStr, System.Globalization.NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double forecastVal)) continue;

            double surprise = actualVal - forecastVal;
            bool isMoM = ev.Contains("m/m");
            bool isYoY = ev.Contains("y/y");
            if (isMoM) _liveCPISurpriseMoM[d] = surprise;
            else if (isYoY)
            {
                _liveCPISurpriseYoY[d] = surprise;

                _liveCPIYoYActual[d] = actualVal;
            }
        }
    }

    private void HandleCalendarFetchResult(FinnhubFetchResult result)
    {
        if (result == FinnhubFetchResult.Success)
        {
            if (_calendarFaultSkipActive)
            {
                _calendarFaultSkipActive = false;
                Print("IRB |HAZARD-3 GUARD: calendar fetch succeeded — trading pause CLEARED, " +
                      "new positions may open normally again");
                LogEvent("CALENDAR_FAULT_CLEARED", "Finnhub calendar fetch succeeded");
                if (_isLive) PersistStateToDisk();
            }
            return;
        }

        if (result == FinnhubFetchResult.AuthError || result == FinnhubFetchResult.RateLimited)
        {
            if (!_calendarFaultSkipActive)
            {
                _calendarFaultSkipActive = true;
                Print("IRB |HAZARD-3 GUARD: calendar fetch fault ({0}) — new positions PAUSED " +
                      "(today, if none is open yet — otherwise starting tomorrow) until a " +
                      "calendar fetch succeeds again", result);
                LogEvent("CALENDAR_FAULT_SKIP_ARMED", result.ToString());
                if (_isLive) PersistStateToDisk();
            }
        }

    }

    private void ParseFinnhubCalendar(string json)
    {
        _liveFOMCDates.Clear(); _liveFOMCRateDates.Clear(); _liveFOMCDay1Dates.Clear(); _liveFOMCMissingDecision.Clear();
        _liveCPIDates.Clear(); _liveTestimonyDates.Clear(); _livePowellDates.Clear(); _liveFedSpeakerDates.Clear();
        _liveCPISurpriseMoM.Clear(); _liveCPISurpriseYoY.Clear(); _livePCEDates.Clear();

        var lines = json.Split(',');
        string curDate="", curEvent="", curActual="", curPrev="", curEstimate="";
        foreach(var raw in json.Split('{'))
        {
            curDate=ExtractJsonStr(raw,"time"); curEvent=ExtractJsonStr(raw,"event");
            curActual=ExtractJsonStr(raw,"actual"); curPrev=ExtractJsonStr(raw,"prev");
            curEstimate=ExtractJsonStr(raw,"estimate");
            if(string.IsNullOrEmpty(curDate)||curDate.Length<10) continue;
            string d=curDate.Substring(0,10);
            string ev=curEvent.ToLower();
            if(ev.Contains("fomc")||ev.Contains("federal open market committee rate"))
            { _liveFOMCDates.Add(d); if(string.IsNullOrEmpty(curActual)||string.IsNullOrEmpty(curPrev))_liveFOMCMissingDecision.Add(d); bool rc=!string.IsNullOrEmpty(curActual)&&!string.IsNullOrEmpty(curPrev)&&curActual!=curPrev; if(rc)_liveFOMCRateDates.Add(d); string d1=TradingDayOffset(d,-1); if(d1!=null)_liveFOMCDay1Dates.Add(d1); }
            else if(ev.Contains("consumer price index")||ev.Contains(" cpi "))
            {
                _liveCPIDates.Add(d);

                if (double.TryParse(curActual, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double actualVal) &&
                    double.TryParse(curEstimate, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double estimateVal))
                {
                    double surprise = actualVal - estimateVal;
                    bool isMoM = ev.Contains("m/m") || ev.Contains("mom") || ev.Contains("month");
                    bool isYoY = ev.Contains("y/y") || ev.Contains("yoy") || ev.Contains("year");
                    if (isMoM) _liveCPISurpriseMoM[d] = surprise;
                    else if (isYoY) _liveCPISurpriseYoY[d] = surprise;

                }
            }
            else if(ev.Contains("personal consumption expenditures")||ev.Contains("pce price index")||
                    ev.Contains("core pce")||ev.Contains("personal income and outlays"))
            {

                _livePCEDates.Add(d);
            }
            else if(ev.Contains("testimony") || ev.Contains("fed chair") ||
                    ev.Contains("federal reserve chair") || ev.Contains("fed vice chair") ||

                    ev.Contains("powell") || ev.Contains("warsh"))
            { _liveTestimonyDates.Add(d); _livePowellDates.Add(d); }

            else if (FedSpeakerKeywords.IsMatch(ev))
            { _liveFedSpeakerDates.Add(d); }
            else if (ev.Contains("bank of japan") || ev.Contains("boj rate") || ev.Contains("boj interest"))
            {

                bool rateChanged = !string.IsNullOrEmpty(curActual) &&
                                   !string.IsNullOrEmpty(curPrev)   &&
                                   curActual.Trim() != curPrev.Trim();
                if (rateChanged)
                {
                    _liveBOJSurpriseDates.Add(d);
                    Print("IRB |D35 BOJ rate change detected on {0}: prev={1} actual={2}", d, curPrev, curActual);
                }
            }
        }
    }

    private double ComputeTrailing5DayBoxAvg(string td)
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 6) return -1.0;
        int n = _d81DailyBars.Count;
        double sum = 0; int counted = 0;
        for (int idx = n - 6; idx <= n - 2; idx++)
        {
            if (idx < 0) continue;
            double o = _d81DailyBars[idx].Open, h = _d81DailyBars[idx].High, l = _d81DailyBars[idx].Low;
            if (o <= 0 || h <= 0 || h < l) continue;
            sum += (h - l) / o * 100.0;
            counted++;
        }
        return counted > 0 ? sum / counted : -1.0;
    }

    private double ComputeCloseToCloseMove(string td)
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 3) return 0.0;
        int n = _d81DailyBars.Count;
        double yesterdayClose = _d81DailyBars[n - 2].Close;
        double dayBeforeClose = _d81DailyBars[n - 3].Close;
        if (dayBeforeClose <= 0) return 0.0;
        return (yesterdayClose - dayBeforeClose) / dayBeforeClose * 100.0;
    }

    private double ComputeGapVsPriorClose(string td)
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 2) return 0.0;
        double todayZoneOpen = GetZoneOpen();
        double yesterdayClose = _d81DailyBars[_d81DailyBars.Count - 2].Close;
        if (todayZoneOpen <= 0 || yesterdayClose <= 0) return 0.0;
        return (todayZoneOpen - yesterdayClose) / yesterdayClose * 100.0;
    }

    private string ExtractJsonStr(string block, string key)
    {
        int idx=block.IndexOf("\""+key+"\""); if(idx<0)return "";
        int colon=block.IndexOf(':',idx); if(colon<0)return "";
        int q1=block.IndexOf('"',colon); if(q1<0)return "";
        int q2=block.IndexOf('"',q1+1); if(q2<0)return "";
        return block.Substring(q1+1,q2-q1-1);
    }

    private void ParseTraderCalendar(string json)
    {
        var newFomc = new System.Collections.Generic.HashSet<string>();
        var newCpi  = new System.Collections.Generic.HashSet<string>();
        _liveADPDates.Clear();
        _liveTechEarningsDates.Clear();

        foreach (var raw in json.Split('{'))
        {
            string title = ExtractJsonStr(raw, "title");
            string start = ExtractJsonStr(raw, "start");
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(start) || start.Length < 10) continue;
            string t = title.ToLower();
            string d = start.Substring(0, 10);

            if (t.Contains("adp"))
            {
                _liveADPDates.Add(d);
            }
            else if (t.Contains("fed interest rate decision"))
            {
                newFomc.Add(d);
                string d1 = TradingDayOffset(d, -1);
                if (d1 != null) _liveFOMCDay1Dates.Add(d1);

            }
            else if (t.Contains("consumer price index") || t.Contains(" cpi "))
            {
                newCpi.Add(d);
            }
            else if (t.Contains("msft") || t.Contains("goog"))
            {
                _liveTechEarningsDates.Add(d);
            }
        }
        if (newFomc.Count > 0) { _liveFOMCDates.Clear(); foreach (var d in newFomc) _liveFOMCDates.Add(d); }
        if (newCpi.Count > 0)  { _liveCPIDates.Clear();  foreach (var d in newCpi)  _liveCPIDates.Add(d); }
        if (newFomc.Count == 0 || newCpi.Count == 0)
        {
            string kept = (newFomc.Count == 0 ? $"FOMC: kept the {_liveFOMCDates.Count} date(s) already loaded. " : "") +
                          (newCpi.Count == 0 ? $"CPI: kept the {_liveCPIDates.Count} date(s) already loaded. " : "");
            Print("IRB |Trader Calendar answer held {0} FOMC and {1} CPI dates - {2}", newFomc.Count, newCpi.Count, kept);
            RaiseFaultWarning("TraderCalendarEmpty",
                $"Trader Calendar answered, but the answer held {newFomc.Count} FOMC and {newCpi.Count} CPI dates",
                "ParseTraderCalendar",
                "The answer looks broken (this feed normally lists several years of FOMC meetings and CPI " +
                "releases). " + kept + "If this repeats every day the feed may have changed its format: rules " +
                "that need new FOMC dates (the FOMC rules you have switched on) may miss " +
                "upcoming meetings.");
        }
        else
        {
            ResolveFault("TraderCalendarEmpty", "ParseTraderCalendar");
        }
    }

    private const int FomcCoverageWindowDays = 70;
    private string _fomcCoverageCheckDay = "";
    private bool _fomcCoverageBacktestNoted = false;
    private void CheckFomcCalendarCoverage()
    {
        try
        {
            string today = Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (today == _fomcCoverageCheckDay) return;
            _fomcCoverageCheckDay = today;
            DateTime t0 = Server.Time.Date;
            string next = null;
            if (_allFOMCDates != null)
            {
                foreach (var f in _allFOMCDates)
                {
                    DateTime fd;
                    if (!DateTime.TryParseExact(f, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out fd)) continue;
                    int daysAway = (fd.Date - t0).Days;
                    if (daysAway >= 0 && daysAway <= FomcCoverageWindowDays &&
                        (next == null || string.CompareOrdinal(f, next) < 0)) next = f;
                }
            }
            if (next != null) return;
            string m = $"NO UPCOMING FED (FOMC) MEETING IS KNOWN: the bot's FOMC calendar has no decision date in " +
                $"the next {FomcCoverageWindowDays} days, although the Fed meets at least every 8 weeks. The built-in " +
                "list ends on 2024-09-18; later meetings come only from the live calendar (RapidApiKey - Trader " +
                "Calendar - or FinnhubApiKey). Until this is fixed, the FOMC rules cannot fire on a new meeting - " +
                "the ones you have " +
                "switched on. Check the calendar key and the calendar alerts in the Log. A working feed reaches " +
                "the rules at the next daily refresh; after changing a key, start the bot again (the calendar " +
                "loads at start-up). The manual fields " +
                "D105ManualFomcDecisionDate1-20 only cover the rate-change parts (D2a, D2d, D2g's rate-change half, " +
                "D90, D91, D105), not D1, D2h or D116.";
            if (_isLive)
            {
                LogEvent("FOMC_CALENDAR_NO_UPCOMING_MEETING", m);
                Print("IRB |" + m);
                SendAlert($"[{SymbolName}] No upcoming Fed meeting known - FOMC rules cannot fire", m);
            }
            else if (!_fomcCoverageBacktestNoted)
            {
                _fomcCoverageBacktestNoted = true;
                Print("IRB |" + m + " (BACKTEST: the built-in list ends 2024-09-18, so this only matters for " +
                      "backtest days after that. Shown once per run.)");
            }
        }
        catch (Exception ex)
        {
            string fm = $"FOMC calendar coverage check failed: {ex.Message}. Upcoming FOMC dates were not checked " +
                "today - bot continues normally.";
            LogEvent("FOMC_COVERAGE_CHECK_FAILED", fm); Print("IRB |" + fm);
            if (_isLive) SendAlert($"[{SymbolName}] FOMC calendar check failed", fm);
        }
    }

    private void MergeCalendarSets()
    {

        _allFOMCDates.Clear(); foreach(var d in _hardcodedFOMC)_allFOMCDates.Add(d); foreach(var d in _liveFOMCDates)_allFOMCDates.Add(d);
        _allFOMCRateDates.Clear(); foreach(var d in _hardcodedFOMCRC)_allFOMCRateDates.Add(d); foreach(var d in _liveFOMCRateDates)_allFOMCRateDates.Add(d);

        {
            (string value, int fieldNum)[] manualFomcRateDates = {
                (D105ManualFomcDecisionDate1, 1), (D105ManualFomcDecisionDate2, 2), (D105ManualFomcDecisionDate3, 3),
                (D105ManualFomcDecisionDate4, 4), (D105ManualFomcDecisionDate5, 5), (D105ManualFomcDecisionDate6, 6),
                (D105ManualFomcDecisionDate7, 7), (D105ManualFomcDecisionDate8, 8), (D105ManualFomcDecisionDate9, 9),
                (D105ManualFomcDecisionDate10, 10), (D105ManualFomcDecisionDate11, 11), (D105ManualFomcDecisionDate12, 12),
                (D105ManualFomcDecisionDate13, 13), (D105ManualFomcDecisionDate14, 14), (D105ManualFomcDecisionDate15, 15),
                (D105ManualFomcDecisionDate16, 16), (D105ManualFomcDecisionDate17, 17), (D105ManualFomcDecisionDate18, 18),
                (D105ManualFomcDecisionDate19, 19), (D105ManualFomcDecisionDate20, 20)
            };
            foreach (var (value, fieldNum) in manualFomcRateDates)
            {
                if (string.IsNullOrWhiteSpace(value)) continue;
                string trimmed = value.Trim();
                if (!DateTime.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out DateTime parsedDate))
                {

                    if (D90FomcRateHikeDecisionMode == 1 || D91FomcRateHikeDayAfterMode == 1 ||
                        D105DayBeforeRateChangeMode == 1)
                    {
                        AlertRuleDataMissing("FOMC Manual Rate-Change Dates",
                            $"D105ManualFomcDecisionDate{fieldNum} contains '{value}', which does " +
                            "not parse as a valid yyyy-MM-dd date — this field is being silently " +
                            "ignored until corrected. Expected format example: 2025-01-29 (the " +
                            "decision day itself, not the day before). Affects D90, D91, and D105, " +
                            "all of which rely on this shared field.");
                    }
                    continue;
                }
                _allFOMCRateDates.Add(parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }

        _allFOMCDay1Dates.Clear();
        foreach (var d in _allFOMCDates)
        {
            string d1 = TradingDayOffset(d, -1);
            if (d1 != null) _allFOMCDay1Dates.Add(d1);
        }

        _allCPIDates.Clear(); foreach(var d in _hardcodedCPI)_allCPIDates.Add(d); foreach(var d in _liveCPIDates)_allCPIDates.Add(d);

        _cpiPrevDays.Clear(); _cpiNextDays.Clear();
        foreach(var c in _allCPIDates)
        {
            var bef=TradingDayOffset(c,-1); if(bef!=null)_cpiPrevDays.Add(bef);
            for(int i=1;i<=CPIDayAfterCount;i++)
            { var aft=TradingDayOffset(c,+i); if(aft!=null)_cpiNextDays.Add(aft); }
        }

        _d2RCAllDates.Clear(); foreach(var d in _allFOMCRateDates){var n=TradingDayOffset(d,+1);if(n!=null)_d2RCAllDates.Add(n);}
        _d2HDAllDates.Clear(); foreach(var d in _allFOMCDates){if(!_allFOMCRateDates.Contains(d)){var n=TradingDayOffset(d,+1);if(n!=null)_d2HDAllDates.Add(n);}}

        _allPowellDates.Clear(); foreach(var d in _hardcodedPowell)_allPowellDates.Add(d); foreach(var d in _livePowellDates)_allPowellDates.Add(d);

        if (_fedCalendar != null)
        {
            _fedCalendar.ClearLiveDates();
            foreach (var d in _liveFedSpeakerDates) _fedCalendar.AddLiveDate(d);
        }
        _allTestimonyDates.Clear(); foreach(var d in _hardcodedTestimony)_allTestimonyDates.Add(d); foreach(var d in _liveTestimonyDates)_allTestimonyDates.Add(d);
        if(!string.IsNullOrEmpty(TestimonyExtraDates)) foreach(var d in TestimonyExtraDates.Split(','))if(d.Trim().Length==10)_allTestimonyDates.Add(d.Trim());

        _allDebateDates.Clear();
        _rawDebateDatesOnly.Clear();
        _debateDateParseFailures.Clear();
        _debateExtraDatesParsedCount = 0;
        foreach (var d in _hardcodedDebates)
        {
            _allDebateDates.Add(d);
            _rawDebateDatesOnly.Add(d);
            var n = TradingDayOffset(d, +1); if (n != null) _allDebateDates.Add(n);
        }
        if (!string.IsNullOrEmpty(DebateExtraDates))
        {
            foreach (var entry in DebateExtraDates.Split(','))
            {
                string raw = entry.Trim();
                if (string.IsNullOrEmpty(raw)) continue;
                if (TryParseFlexibleDate(raw, out string dd))
                {
                    _allDebateDates.Add(dd);
                    _rawDebateDatesOnly.Add(dd);
                    _debateExtraDatesParsedCount++;
                    var n = TradingDayOffset(dd, +1); if (n != null) _allDebateDates.Add(n);
                }
                else
                {
                    _debateDateParseFailures.Add(raw);
                }
            }
        }

        _allBOJSurpriseDates.Clear();

        foreach(var d in _hardcodedBOJSurprise) _allBOJSurpriseDates.Add(d);
        foreach(var d in _liveBOJSurpriseDates) _allBOJSurpriseDates.Add(d);

        if (!string.IsNullOrEmpty(FredBOJRateSeries) &&
            _fredHistory.ContainsKey("BOJRATE") && _fredHistory["BOJRATE"].Count >= 2)
        {
            var bojHist   = _fredHistory["BOJRATE"];
            double latest = bojHist[bojHist.Count - 1];
            double prior  = bojHist[bojHist.Count - 2];
            if (Math.Abs(latest - prior) > 0.001)
            {

                string todayForBOJ = Server.Time.ToString("yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (!_allBOJSurpriseDates.Contains(todayForBOJ))
                {
                    _allBOJSurpriseDates.Add(todayForBOJ);
                    Print("IRB |D35 FRED cross-check: BOJ rate changed " +
                          "({0:F3}% -> {1:F3}%). Adding {2} to skip set. " +
                          "Verify on boj.or.jp — add to BOJSurpriseManualDates to persist.",
                          prior, latest, todayForBOJ);
                }
            }
        }
        if(!string.IsNullOrEmpty(BOJManualSurpriseDates))
            foreach(var d in BOJManualSurpriseDates.Split(','))
                if(d.Trim().Length==10) _allBOJSurpriseDates.Add(d.Trim());
        if(_allBOJSurpriseDates.Count>0)
            Print("IRB |D35 BOJ surprise dates active: {0}",string.Join(", ",_allBOJSurpriseDates));

        _fomcDay1PriorSet.Clear(); foreach(var d in _allFOMCDay1Dates){var p=TradingDayOffset(d,-1);if(p!=null)_fomcDay1PriorSet.Add(p);}
    }

    private void InitElectionAndInaugSets()
    {
        _electionSkipDates.Clear(); _inaugEveSet.Clear();
        for(int yr=2020;yr<=2060;yr+=4)
        {

            var nov1=new System.DateTime(yr,11,1);
            int daysToMon=((int)System.DayOfWeek.Monday-(int)nov1.DayOfWeek+7)%7;
            var elec=nov1.AddDays(daysToMon+1);
            string eStr=elec.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            _electionSkipDates.Add(eStr);
            for(int i=0;i<ElectionPostSkipDays;i++){eStr=TradingDayOffset(eStr,+1)??eStr;_electionSkipDates.Add(eStr);}

            var inaug=new System.DateTime(yr+1,1,20);
            if(inaug.DayOfWeek==System.DayOfWeek.Sunday)inaug=inaug.AddDays(1);
            var eve=inaug.AddDays(-1);
            if(eve.DayOfWeek==System.DayOfWeek.Saturday)eve=eve.AddDays(-1);
            if(eve.DayOfWeek==System.DayOfWeek.Sunday)eve=eve.AddDays(-2);
            if(InaugurationEveSkip > 0)_inaugEveSet.Add(eve.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
        }

        _d62PresidentsDaySet.Clear();
        for(int yr=2020;yr<=2060;yr++)
        {
            var feb1=new System.DateTime(yr,2,1);
            int daysToFirstMon=((int)System.DayOfWeek.Monday-(int)feb1.DayOfWeek+7)%7;
            var firstMon=feb1.AddDays(daysToFirstMon);
            var presidentsDay=firstMon.AddDays(14);
            string pStr=presidentsDay.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            _d62PresidentsDaySet.Add(pStr);
            string nextDay1=TradingDayOffset(pStr,+1);
            if(nextDay1!=null)_d62PresidentsDaySet.Add(nextDay1);
            string nextDay2=TradingDayOffset(pStr,+2);
            if(nextDay2!=null)_d62PresidentsDaySet.Add(nextDay2);
        }

        _d79PrePresidentsDaySet.Clear();
        for(int yr=2020;yr<=2060;yr++)
        {
            var feb1=new System.DateTime(yr,2,1);
            int daysToFirstMon=((int)System.DayOfWeek.Monday-(int)feb1.DayOfWeek+7)%7;
            var firstMon=feb1.AddDays(daysToFirstMon);
            var presidentsDay=firstMon.AddDays(14);
            string pStr79=presidentsDay.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            string priorDay1=TradingDayOffset(pStr79,-1);
            if(priorDay1!=null)_d79PrePresidentsDaySet.Add(priorDay1);
            string priorDay2=TradingDayOffset(pStr79,-2);
            if(priorDay2!=null)_d79PrePresidentsDaySet.Add(priorDay2);
        }

        _d70UKRecessionSet.Clear();
        if (!string.IsNullOrEmpty(UKRecessionDates))
        {
            foreach (var rawDate in UKRecessionDates.Split(','))
            {
                var announcementDate = rawDate.Trim();
                if (string.IsNullOrEmpty(announcementDate)) continue;

                _d70UKRecessionSet.Add(announcementDate);

                string cursor = announcementDate;
                for (int i = 0; i < UKRecessionSkipDays; i++)
                {
                    cursor = TradingDayOffset(cursor, +1);
                    if (cursor != null) _d70UKRecessionSet.Add(cursor);
                    else break;
                }
            }
            if (_d70UKRecessionSet.Count > 0)
                Print("IRB |D70 UK recession dates active: {0}", string.Join(", ", _d70UKRecessionSet));
        }

        _d67DayAfterTWSet.Clear();
        _d68TripleWitchingSet.Clear();
        for(int yr=2020;yr<=2060;yr++)
        {
            foreach(int twMonth in new[]{3,6,9,12})
            {
                var first=new System.DateTime(yr,twMonth,1);
                int daysToFirstFri=((int)System.DayOfWeek.Friday-(int)first.DayOfWeek+7)%7;
                var firstFri=first.AddDays(daysToFirstFri);
                var thirdFri=firstFri.AddDays(14);
                string twStr=thirdFri.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
                _d68TripleWitchingSet.Add(twStr);
                string nextTradingDay=TradingDayOffset(twStr,+1);
                if(nextTradingDay!=null)_d67DayAfterTWSet.Add(nextTradingDay);
            }
        }

        _d67ListDays.Clear();
        foreach(var d in _d67ConfirmedSkippedDates) _d67ListDays.Add(d);
        _d68ListDays.Clear();
        foreach(var d in _d68ConfirmedTradedDates) _d68ListDays.Add(d);
    }

    private bool CheckBOJSurpriseSkip(string today)
    {
        foreach (var sd in _allBOJSurpriseDates)
        {

            if (today == sd) return true;

            string cur = sd;
            for (int i = 0; i < BOJSurpriseSkipDays - 1; i++)
            {
                cur = TradingDayOffset(cur, +1) ?? cur;
                if (cur == today)
                {
                    Print("IRB |D35 BOJ skip: {0} is day {1} after surprise on {2}", today, i+2, sd);
                    return true;
                }
            }
        }
        return false;
    }
    private bool CheckFOMCPostSkip(string today)
    {
        foreach(var fd in _allFOMCDates)
        {
            bool rc=_allFOMCRateDates.Contains(fd);
            int skip=rc?FOMCPostSkipRateChange:FOMCPostSkipNoChange;
            if(skip<=0)continue;
            string cur=fd;
            for(int i=0;i<skip;i++){cur=TradingDayOffset(cur,+1)??cur;if(cur==today)return true;}
        }
        return false;
    }

    private void CheckBondYieldAndSetSkip(string today)
    {
        bool tripped=CheckBondExtreme(_bondUSBars,"UST10Y")||CheckBondExtreme(_bondUKBars,"UKGB")||CheckBondExtreme(_bondEUBars,"EURBUND");
        if(tripped)
        {
            string until=today; for(int i=0;i<BondYieldSkipDaysAfter;i++)until=TradingDayOffset(until,+1)??until;
            _bondSkipUntil=until;
        }
    }

    private bool CheckBondExtreme(Bars bars,string label)
    {
        if(bars==null||bars.Count<BondYearBars+2)return false;
        int n=bars.Count;
        double last=bars[n-2].Close; double hi=double.MinValue,lo=double.MaxValue;
        for(int i=2;i<=BondYearBars+1&&i<n;i++){hi=Math.Max(hi,bars[n-1-i].High);lo=Math.Min(lo,bars[n-1-i].Low);}
        bool atH=last>=hi,atL=last<=lo;
        if(atH||atL){string ext=atH?"1yr HIGH (yield LOW)":"1yr LOW (yield HIGH)";Print("IRB |D29 {0} price={1:F4} at {2}",label,last,ext);if(_isLive){LogEvent("D29",label+" "+ext);SendAlert($"[{SymbolName}] D29 Bond Extreme",$"{label} at {ext}. Price={last:F4}. No trade today.");} return true;}
        return false;
    }

    private double? GetVixChangeOverWindow(int lookbackDays)
    {

        if (_vixDailyBars != null && _vixDailyBars.Count >= lookbackDays + 2)
        {
            int n = _vixDailyBars.Count;
            double current   = _vixDailyBars[n - 2].Close;
            double reference = _vixDailyBars[n - 2 - lookbackDays].Close;
            return current - reference;
        }

        if (_fredHistory.TryGetValue("VIXCLS", out var vixCls) && vixCls.Count >= lookbackDays + 1)
        {
            int n = vixCls.Count;
            double current   = vixCls[n - 1];
            double reference = vixCls[n - 1 - lookbackDays];
            return current - reference;
        }

        return null;
    }

    private double? GetVixDeclineOverWindow(int lookbackDays)
    {
        if (_vixDailyBars != null && _vixDailyBars.Count >= lookbackDays + 2)
        {
            int n = _vixDailyBars.Count;
            double current   = _vixDailyBars[n - 2].Close;
            double reference = _vixDailyBars[n - 2 - lookbackDays].Close;
            return reference - current;
        }
        if (_fredHistory.TryGetValue("VIXCLS", out var vixCls) && vixCls.Count >= lookbackDays + 1)
        {
            int n = vixCls.Count;
            double current   = vixCls[n - 1];
            double reference = vixCls[n - 1 - lookbackDays];
            return reference - current;
        }
        return null;
    }

    private bool? CheckD81PostRally()
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 4) return null;
        int n = _d81DailyBars.Count;
        double c0 = _d81DailyBars[n - 4].Close;
        double c1 = _d81DailyBars[n - 3].Close;
        double c2 = _d81DailyBars[n - 2].Close;
        double day1Chg  = (c1 - c0) / c0 * 100.0;
        double day2Chg  = (c2 - c1) / c1 * 100.0;
        double combined = (c2 - c0) / c0 * 100.0;
        return day1Chg > 0 && day2Chg > 0 && combined >= D81PostRallyThresholdPct;
    }

    private bool? CheckD82PostRallyCompound()
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 10) return null;
        int n = _d81DailyBars.Count;
        double cM1 = _d81DailyBars[n - 5].Close;
        double c0  = _d81DailyBars[n - 4].Close;
        double c1  = _d81DailyBars[n - 3].Close;
        double c2  = _d81DailyBars[n - 2].Close;
        double d1Chg = (c0 - cM1) / cM1 * 100.0;
        double d2Chg = (c1 - c0) / c0 * 100.0;
        double d3Chg = (c2 - c1) / c1 * 100.0;
        double combined = (c2 - cM1) / cM1 * 100.0;
        if (!(d1Chg > 0 && d2Chg > 0 && d3Chg > 0 && combined >= D82RallyThresholdPct))
            return false;
        double priorRef = _d81DailyBars[n - 10].Close;
        double prior5 = (cM1 - priorRef) / priorRef * 100.0;
        return prior5 <= -D82PriorDeclineFloorPct;
    }

    private bool? CheckD83VReversal()
    {
        if (_d81DailyBars == null || _d81DailyBars.Count < 2) return null;
        int n = _d81DailyBars.Count;
        double o = _d81DailyBars[n - 2].Open;
        double h = _d81DailyBars[n - 2].High;
        double l = _d81DailyBars[n - 2].Low;
        double c = _d81DailyBars[n - 2].Close;
        double dropFromOpen = (o - l) / o * 100.0;
        double closeVsOpen  = (c - o) / o * 100.0;
        return dropFromOpen >= D83DropThresholdPct && closeVsOpen >= D83RecoveryFloorPct;
    }

    private bool? CheckD85SectorRotation()
    {
        if (!_d85DataLoaded || _d85SectorCloses.Count == 0) return null;

        var allDates = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var kvp in _d85SectorCloses)
            foreach (var d in kvp.Value.Keys) allDates.Add(d);
        if (allDates.Count < 2) return null;

        var datesList = new List<string>(allDates);
        string current  = datesList[datesList.Count - 1];
        string previous = datesList[datesList.Count - 2];

        var changes = new List<double>();
        foreach (var kvp in _d85SectorCloses)
        {
            if (kvp.Value.TryGetValue(current, out double c) &&
                kvp.Value.TryGetValue(previous, out double p) && p > 0)
                changes.Add((c - p) / p * 100.0);
        }
        if (changes.Count < 8) return null;

        double dispersion = changes.Max() - changes.Min();

        double? vixClose = null;
        if (_vixDailyBars != null && _vixDailyBars.Count >= 2)
            vixClose = _vixDailyBars[_vixDailyBars.Count - 2].Close;
        else if (_fredHistory.TryGetValue("VIXCLS", out var vixCls) && vixCls.Count >= 1)
            vixClose = vixCls[vixCls.Count - 1];
        if (vixClose == null) return null;

        return dispersion >= D85DispersionThresholdPct && vixClose.Value >= D85VixFloor;
    }

    private bool? CheckD86SentimentGuard(string today)
    {
        if (!_fredHistory.TryGetValue("UMCSENT", out var values) ||
            values.Count < D86LookbackYears * 12 + 1)
            return null;

        double latestValue = values[values.Count - 1];
        bool isNewReading = double.IsNaN(_d86LastSeenValue) ||
                             Math.Abs(latestValue - _d86LastSeenValue) > 0.0001;
        _d86LastSeenValue = latestValue;

        bool armedToday = false;

        if (isNewReading)
        {
            int lookbackMonths = D86LookbackYears * 12;
            int startIdx = Math.Max(0, values.Count - 1 - lookbackMonths);
            var priorValues = values.GetRange(startIdx, values.Count - 1 - startIdx);
            bool isNewLow = priorValues.Count > 0 && latestValue < priorValues.Min();

            if (isNewLow)
            {
                double? vixNow = null;
                if (_vixDailyBars != null && _vixDailyBars.Count >= 2)
                    vixNow = _vixDailyBars[_vixDailyBars.Count - 2].Close;
                else if (_fredHistory.TryGetValue("VIXCLS", out var vixCls) && vixCls.Count >= 1)
                    vixNow = vixCls[vixCls.Count - 1];

                if (vixNow != null && vixNow.Value >= D86VixFloor)
                {
                    string until = today;
                    for (int i = 0; i < 3; i++) until = TradingDayOffset(until, +1) ?? until;
                    _d86SkipUntil = until;
                    armedToday = true;
                    Print("IRB |D86: new {0}-year sentiment low detected ({1:F1}) with VIX={2:F1} " +
                          "— skipping the 2 trading days after today, until {3}",
                          D86LookbackYears, latestValue, vixNow.Value, until);
                }
            }
        }

        if (armedToday) return false;

        if (!string.IsNullOrEmpty(_d86SkipUntil) && today.CompareTo(_d86SkipUntil) >= 0)
        {
            _d86SkipUntil = "";
            return false;
        }
        if (!string.IsNullOrEmpty(_d86SkipUntil) && today.CompareTo(_d86SkipUntil) < 0)
            return true;

        return false;
    }

    private void CheckOilNegative(string today)
    {
        double? lastClose = null;

        if (_oilDailyBars != null && _oilDailyBars.Count >= 2)
        {
            int n = _oilDailyBars.Count;
            lastClose = _oilDailyBars[n - 2].Close;
        }
        else if (_fredHistory.TryGetValue("DCOILWTICO", out var oilCls) && oilCls.Count >= 1)
        {
            lastClose = oilCls[oilCls.Count - 1];
        }

        if (lastClose == null)
        {
            if (D77OilNegativeMode == 1)
                AlertRuleDataMissing("D77 Negative Oil Price Guard",
                    "no oil price data is loaded from either the broker symbol or the FRED " +
                    "DCOILWTICO fallback — D77 cannot evaluate today.");
        }
        else if (lastClose.Value <= 0)
        {
            string until = today;
            for (int i = 0; i < D77SkipDaysAfter; i++) until = TradingDayOffset(until, +1) ?? until;
            _oilSkipUntil = until;
            Print("IRB |D77 NEGATIVE OIL PRICE detected: last close={0:F2} — skipping until {1}",
                  lastClose.Value, until);
            if (_isLive)
            {
                LogEvent("D77_OIL_NEGATIVE", $"close={lastClose.Value:F2} skipUntil={until}");
                SendAlert($"[{SymbolName}] URGENT — D77 Negative Oil Price Detected",
                    $"Oil's last confirmed close was {lastClose.Value:F2} — at or below zero. " +
                    $"This is the exact condition D77 exists to catch (see its parameter " +
                    $"description for the April 20, 2020 precedent). New positions are paused " +
                    $"through {until} ({D77SkipDaysAfter} trading days).");
            }
        }

        if (!string.IsNullOrEmpty(_oilSkipUntil) && today.CompareTo(_oilSkipUntil) >= 0)
            _oilSkipUntil = "";
    }

    private void CheckNasdaqDrop(string today)
    {
        bool haveBroker  = _nasdaqBars != null && _nasdaqBars.Count >= NasdaqDropLookbackDays + 2;
        bool haveFinnhub = !haveBroker && _nasdaqFinnhubDataLoaded &&
                           _nasdaqFinnhubCandles.Count >= NasdaqDropLookbackDays + 2;
        bool haveTwelveData = !haveBroker && !haveFinnhub && _nasdaqTwelveDataLoaded &&
                              _nasdaqTwelveDataCandles.Count >= NasdaqDropLookbackDays + 2;

        if (haveBroker)
        {
            CheckNasdaqDropFromBrokerBars(today);
            return;
        }
        if (haveFinnhub)
        {
            CheckNasdaqDropFromFinnhub(today);
            return;
        }
        if (haveTwelveData)
        {
            CheckNasdaqDropFromTwelveData(today);
            return;
        }

        if ((NasdaqCorrectionSkipMode > 0 || NasdaqDropEnabled > 0) &&
            (_nasdaqBars == null || _nasdaqBars.Count == 0) &&
            !_nasdaqFinnhubDataLoaded && !_nasdaqTwelveDataLoaded)
        {
            AlertRuleDataMissing("D23/D31 Nasdaq Correction",
                $"no Nasdaq proxy data is loaded from the broker symbol ({NasdaqSymbol}), the " +
                $"Finnhub fallback ({NasdaqFinnhubSymbol}), or the Twelve Data fallback " +
                $"({NasdaqTwelveDataSymbol}) — check NasdaqSymbol, NasdaqFinnhubSymbol, " +
                "NasdaqTwelveDataSymbol, FinnhubApiKey, and TwelveDataApiKey.");
        }

        if (!string.IsNullOrEmpty(_nasdaqSkipUntil) && today.CompareTo(_nasdaqSkipUntil) >= 0)
            _nasdaqSkipUntil = "";
    }

    private bool IsInNasdaqListPeriod(string today)
    {
        var historicalCorrectionPeriods = new (string start, string end)[]
        { };

        foreach (var period in historicalCorrectionPeriods)
        {
            if (today.CompareTo(period.start) >= 0 && today.CompareTo(period.end) <= 0)
                return true;
        }

        const string endOfAnalyzedWindow = "2024-09-24";
        return today.CompareTo(endOfAnalyzedWindow) > 0;
    }

    private void CheckNasdaqDropFromBrokerBars(string today)
    {
        if(_nasdaqBars==null||_nasdaqBars.Count<NasdaqDropLookbackDays+2) return;
        int n=_nasdaqBars.Count;

        if(NasdaqCorrectionSkipMode>0)
        {
            double curClose=_nasdaqBars[n-2].Close; double hiClose=double.MinValue;
            for(int i=2;i<=NasdaqDropLookbackDays+1&&i<n;i++)hiClose=Math.Max(hiClose,_nasdaqBars[n-1-i].Close);
            double dropPct=(curClose-hiClose)/hiClose*100.0;
            bool inListPeriod=NasdaqCorrectionSkipMode==1||IsInNasdaqListPeriod(today);
            if(dropPct<=-NasdaqDropThresholdPct&&inListPeriod)
            {
                string until=today; for(int i=0;i<2;i++)until=TradingDayOffset(until,+1)??until;
                _nasdaqSkipUntil=until;
                if(_isLive)SendAlert($"[{SymbolName}] D23 Nasdaq Correction",$"Nasdaq {dropPct:F1}% from recent high. Skip until {until}.");
            }
        }

        if(NasdaqDropEnabled > 0 && n>=3)
        {
            double c1=_nasdaqBars[n-2].Close,c2=_nasdaqBars[n-3].Close;
            if(c2>0){double dp=(c1-c2)/c2*100.0; if(dp<=-NasdaqDrop2DayPct){string until=today;for(int i=0;i<NasdaqDropSkipDays;i++)until=TradingDayOffset(until,+1)??until;_nasdaqSkipUntil=until;if(_isLive)SendAlert($"[{SymbolName}] D31 Nasdaq 2-day Drop",$"Nasdaq {dp:F1}% in 2 days. Skip until {until}.");}}
        }

        if(!string.IsNullOrEmpty(_nasdaqSkipUntil)&&today.CompareTo(_nasdaqSkipUntil)>=0)_nasdaqSkipUntil="";
    }

    private void CheckNasdaqDropFromFinnhub(string today)
    {
        var sortedDates = new System.Collections.Generic.List<string>(_nasdaqFinnhubCandles.Keys);
        sortedDates.Sort();
        sortedDates.Reverse();

        if (sortedDates.Count < NasdaqDropLookbackDays + 2) return;

        double curClose = _nasdaqFinnhubCandles[sortedDates[0]].c;

        if (NasdaqCorrectionSkipMode > 0)
        {
            double hiClose = double.MinValue;
            for (int i = 1; i <= NasdaqDropLookbackDays && i < sortedDates.Count; i++)
                hiClose = Math.Max(hiClose, _nasdaqFinnhubCandles[sortedDates[i]].c);
            if (hiClose > 0)
            {
                double dropPct = (curClose - hiClose) / hiClose * 100.0;
                bool inListPeriod = NasdaqCorrectionSkipMode == 1 || IsInNasdaqListPeriod(today);
                if (dropPct <= -NasdaqDropThresholdPct && inListPeriod)
                {
                    string until = today; for (int i = 0; i < 2; i++) until = TradingDayOffset(until, +1) ?? until;
                    _nasdaqSkipUntil = until;
                    if (_isLive) SendAlert($"[{SymbolName}] D23 Nasdaq Correction (Finnhub fallback)",
                        $"Nasdaq {dropPct:F1}% from recent high — measured via Finnhub fallback " +
                        $"({NasdaqFinnhubSymbol}) since the broker symbol ({NasdaqSymbol}) is " +
                        $"currently unavailable. Skip until {until}.");
                }
            }
        }

        if (NasdaqDropEnabled > 0 && sortedDates.Count >= 2)
        {
            double c2 = _nasdaqFinnhubCandles[sortedDates[1]].c;
            if (c2 > 0)
            {
                double dp = (curClose - c2) / c2 * 100.0;
                if (dp <= -NasdaqDrop2DayPct)
                {
                    string until = today;
                    for (int i = 0; i < NasdaqDropSkipDays; i++) until = TradingDayOffset(until, +1) ?? until;
                    _nasdaqSkipUntil = until;
                    if (_isLive) SendAlert($"[{SymbolName}] D31 Nasdaq 2-day Drop (Finnhub fallback)",
                        $"Nasdaq {dp:F1}% in 2 days — measured via Finnhub fallback " +
                        $"({NasdaqFinnhubSymbol}) since the broker symbol ({NasdaqSymbol}) is " +
                        $"currently unavailable. Skip until {until}.");
                }
            }
        }

        if (!string.IsNullOrEmpty(_nasdaqSkipUntil) && today.CompareTo(_nasdaqSkipUntil) >= 0)
            _nasdaqSkipUntil = "";
    }

    private void CheckNasdaqDropFromTwelveData(string today)
    {
        var sortedDates = new System.Collections.Generic.List<string>(_nasdaqTwelveDataCandles.Keys);
        sortedDates.Sort();
        sortedDates.Reverse();

        if (sortedDates.Count < NasdaqDropLookbackDays + 2) return;

        double curClose = _nasdaqTwelveDataCandles[sortedDates[0]].c;

        if (NasdaqCorrectionSkipMode > 0)
        {
            double hiClose = double.MinValue;
            for (int i = 1; i <= NasdaqDropLookbackDays && i < sortedDates.Count; i++)
                hiClose = Math.Max(hiClose, _nasdaqTwelveDataCandles[sortedDates[i]].c);
            if (hiClose > 0)
            {
                double dropPct = (curClose - hiClose) / hiClose * 100.0;
                bool inListPeriod = NasdaqCorrectionSkipMode == 1 || IsInNasdaqListPeriod(today);
                if (dropPct <= -NasdaqDropThresholdPct && inListPeriod)
                {
                    string until = today; for (int i = 0; i < 2; i++) until = TradingDayOffset(until, +1) ?? until;
                    _nasdaqSkipUntil = until;
                    if (_isLive) SendAlert($"[{SymbolName}] D23 Nasdaq Correction (Twelve Data fallback)",
                        $"Nasdaq {dropPct:F1}% from recent high — measured via Twelve Data fallback " +
                        $"({NasdaqTwelveDataSymbol}) since both the broker symbol ({NasdaqSymbol}) " +
                        $"and Finnhub are currently unavailable. Skip until {until}.");
                }
            }
        }

        if (NasdaqDropEnabled > 0 && sortedDates.Count >= 2)
        {
            double c2 = _nasdaqTwelveDataCandles[sortedDates[1]].c;
            if (c2 > 0)
            {
                double dp = (curClose - c2) / c2 * 100.0;
                if (dp <= -NasdaqDrop2DayPct)
                {
                    string until = today;
                    for (int i = 0; i < NasdaqDropSkipDays; i++) until = TradingDayOffset(until, +1) ?? until;
                    _nasdaqSkipUntil = until;
                    if (_isLive) SendAlert($"[{SymbolName}] D31 Nasdaq 2-day Drop (Twelve Data fallback)",
                        $"Nasdaq {dp:F1}% in 2 days — measured via Twelve Data fallback " +
                        $"({NasdaqTwelveDataSymbol}) since both the broker symbol ({NasdaqSymbol}) " +
                        $"and Finnhub are currently unavailable. Skip until {until}.");
                }
            }
        }

        if (!string.IsNullOrEmpty(_nasdaqSkipUntil) && today.CompareTo(_nasdaqSkipUntil) >= 0)
            _nasdaqSkipUntil = "";
    }

    private string BuildAlertMessage(string level, string location, string issue, string effect, bool isRepeat, System.DateTime firstSeen)
    {
        string ts   = Server.Time.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " EET";
        string sep  = "─────────────────────────────────────────";
        string foot = isRepeat
            ? $"[Still active since {firstSeen:HH:mm} — next reminder in 2 hours if not resolved]"
            : "[First occurrence — next reminder in 2 hours if still active]";
        return $"US30 Intraday Range Breakout Strategy | {level} | {ts}\n{sep}\nLocation : {location}\nIssue    : {issue}\nEffect   : {effect}\n{sep}\n{foot}";
    }

    private string BuildResolvedMessage(string location, System.DateTime firstSeen)
    {
        string ts       = Server.Time.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " EET";
        string sep      = "─────────────────────────────────────────";
        var    duration = Server.Time - firstSeen;
        string dur      = duration.TotalMinutes < 60
            ? $"{(int)duration.TotalMinutes} minutes"
            : $"{(int)duration.TotalHours}h {duration.Minutes}m";
        return $"US30 Intraday Range Breakout Strategy | ✓ RESOLVED | {ts}\n{sep}\nLocation : {location}\nResolved : Feed recovered and operating normally.\n           Fault was active for {dur}.\n{sep}";
    }

    private void RaiseFaultWarning(string faultKey, string detail,
        string location = "unknown",
        string effect   = "Bot continues trading with this rule temporarily disabled.")
    {
        if (!_isLive) return;
        var  now   = Server.Time;
        bool isNew = !_faultFirstSeen.ContainsKey(faultKey);
        if  (isNew) _faultFirstSeen[faultKey] = now;

        bool shouldAlert = isNew ||
            !_faultLastAlerted.ContainsKey(faultKey) ||
            now - _faultLastAlerted[faultKey] >= System.TimeSpan.FromHours(2);

        if (shouldAlert)
        {
            _faultLastAlerted[faultKey] = now;
            string body = BuildAlertMessage("⚠ WARNING", location, detail, effect, !isNew, _faultFirstSeen[faultKey]);
            LogEvent("FAULT_WARN", $"{faultKey} | {location} | {detail}");
            SendAlert($"US30 Intraday Range Breakout Strategy — ⚠ WARNING: {faultKey}", body);
        }
    }

    private void RaiseFaultCritical(string faultKey, string detail,
        string location = "unknown",
        string effect   = "Orders may NOT be placed. Immediate investigation required.")
    {
        if (!_isLive) return;
        var  now   = Server.Time;
        bool isNew = !_faultFirstSeen.ContainsKey(faultKey);
        if  (isNew) _faultFirstSeen[faultKey] = now;

        bool shouldAlert = isNew ||
            !_faultLastAlerted.ContainsKey(faultKey) ||
            now - _faultLastAlerted[faultKey] >= System.TimeSpan.FromHours(2);

        if (shouldAlert)
        {
            _faultLastAlerted[faultKey] = now;
            string body = BuildAlertMessage("🚨 CRITICAL", location, detail, effect, !isNew, _faultFirstSeen[faultKey]);
            LogEvent("FAULT_CRIT", $"{faultKey} | {location} | {detail}");
            SendAlert($"US30 Intraday Range Breakout Strategy — 🚨 CRITICAL: {faultKey}", body);
        }
    }

    private void ResolveFault(string faultKey, string location = "unknown")
    {
        if (!_faultFirstSeen.ContainsKey(faultKey)) return;
        if (_isLive)
        {
            string body = BuildResolvedMessage(location, _faultFirstSeen[faultKey]);
            LogEvent("FAULT_RESOLVED", $"{faultKey} | {location}");
            SendAlert($"US30 Intraday Range Breakout Strategy — ✓ RESOLVED: {faultKey}", body);
        }
        _faultFirstSeen.Remove(faultKey);
        _faultLastAlerted.Remove(faultKey);
    }

    private string GetXLVMoveNotice()
    {
        if (XLVMoveNoticeMode != 1) return "";

        string today = dk();
        string lastTradingDay  = TradingDayOffset(today, -1);
        string priorTradingDay = lastTradingDay != null ? TradingDayOffset(lastTradingDay, -1) : null;
        if (lastTradingDay == null) return "";

        double? movePct = MeasureD65Move(lastTradingDay, priorTradingDay, out double directionSign,
                                          forceBoxRange: true);
        if (movePct == null)
        {

            if ((_d65Bars == null || _d65Bars.Count == 0) && !_d65FinnhubDataLoaded)
                AlertRuleDataMissing("XLV Move Notice",
                    "XLVMoveNoticeMode is On but no XLV data is loaded from either the broker " +
                    "symbol or the Finnhub fallback — check D65Symbol, D65FinnhubSymbol, and " +
                    "FinnhubApiKey. The notice cannot evaluate today's move without this.");
            return "";
        }
        if (movePct.Value < XLVMoveNoticeThresholdPct) return "";

        string direction = directionSign >= 0 ? "risen" : "dropped";
        return $"XLV (Health Care Select Sector ETF) box-range move on {lastTradingDay}: " +
               $"{movePct.Value:F2}% (net {direction}) — at or above your {XLVMoveNoticeThresholdPct:F2}% " +
               "notice threshold. This is an informational notice only — it does not affect " +
               "trading and is separate from D65's own skip behavior, if enabled.";
    }

    private string GetTripleWitchingNotice()
    {
        if (TripleWitchingNoticeMode != 1) return "";

        string today = Server.Time.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        if (_d68TripleWitchingSet.Contains(today))
        {
            return $"Today ({today}) IS triple witching — the quarterly expiry of stock " +
                   "index futures, index options, and equity options all at once. Volume and " +
                   "intraday volatility are typically elevated. This is an informational notice " +
                   "only; it does not affect trading and is separate from D68's own skip behavior, " +
                   "if enabled.";
        }

        string oneAhead = TradingDayOffset(today, +1);
        if (oneAhead != null && _d68TripleWitchingSet.Contains(oneAhead))
        {
            return $"Triple witching is TOMORROW ({oneAhead}). This is an informational notice " +
                   "only; it does not affect trading and is separate from D67/D68's own skip " +
                   "behavior, if enabled.";
        }

        string twoAhead = TradingDayOffset(today, +2);
        if (twoAhead != null && _d68TripleWitchingSet.Contains(twoAhead))
        {
            return $"Triple witching is in 2 trading days ({twoAhead}). This is an informational " +
                   "notice only; it does not affect trading and is separate from D67/D68's own " +
                   "skip behavior, if enabled.";
        }

        return "";
    }

    private string GetDebateSeasonWarning()
    {
        if (D63WarnDaysAhead <= 0 || _rawDebateDatesOnly.Count == 0) return "";

        string today = Server.Time.ToString("yyyy-MM-dd");
        var todayDt = DateTime.ParseExact(today, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var upcoming = new System.Collections.Generic.List<DateTime>();
        foreach (var d in _rawDebateDatesOnly)
        {
            if (!DateTime.TryParseExact(d, "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out DateTime dt)) continue;
            double daysAway = (dt - todayDt).TotalDays;
            if (daysAway >= -1 && daysAway <= 120) upcoming.Add(dt);
        }
        if (upcoming.Count == 0) return "";

        upcoming.Sort();
        DateTime earliest = upcoming[0];
        DateTime latest   = upcoming[upcoming.Count - 1];
        DateTime warnFrom = earliest.AddDays(-D63WarnDaysAhead);

        if (todayDt < warnFrom || todayDt > latest) return "";

        string dateList = string.Join(", ", upcoming.ConvertAll(d => d.ToString("MMM d, yyyy")));
        string lastDate = latest.ToString("MMM d, yyyy");
        return $"Debates normally happening on these days: {dateList} and you may want " +
               $"to skip these dates, especially the last debate day ({lastDate}). While not " +
               "certainly bringing bad opportunities, the heightened possibility for them does " +
               "not prosper good for the bot's performance.";
    }

    private void SendDailyHealthReport()
    {
        if(!_isLive)return;
        var sb=new System.Text.StringBuilder();
        sb.AppendLine($"US30 Intraday Range Breakout Strategy — Daily Health Report  {Server.Time:yyyy-MM-dd HH:mm} EET");
        sb.AppendLine("────────────────────────────────────");
        sb.AppendLine($"Symbol: {SymbolName}  Account: {Account.Number}");
        sb.AppendLine($"State:  {_state}  NormDir: {(_normDir==""?"—":_normDir)}");
        sb.AppendLine("─── Data Feeds ───");
        sb.AppendLine($"  VIX bars:       {(_vixAvailable?VixSymbolName+" M1 bars OK":"UNAVAILABLE — D27 disabled")}");
        sb.AppendLine($"  Bond US:        {(_bondUSBars!=null?BondUSSymbol+" OK":"UNAVAILABLE")}");
        sb.AppendLine($"  Bond UK:        {(_bondUKBars!=null?BondUKSymbol+" OK":"UNAVAILABLE")}");
        sb.AppendLine($"  Bond EU:        {(_bondEUBars!=null?BondEUSymbol+" OK":"UNAVAILABLE")}");
        sb.AppendLine($"  Nasdaq:         {(_nasdaqBars!=null?NasdaqSymbol+" OK":"UNAVAILABLE")}");
        sb.AppendLine($"  Finnhub cal:    {(string.IsNullOrEmpty(_lastCalendarFetch)?"NOT FETCHED (no API key?)":"Last fetched "+_lastCalendarFetch)}");
        sb.AppendLine("─── Active Skip Modes ───");
        sb.AppendLine($"  D1={FOMCAnnouncementMode} D2rc={FOMCDayAfterRateChangeMode} D2hd={FOMCDayAfterNoChangeMode}");
        sb.AppendLine($"  D3={NFPSkipMode} D4={CPISkipMode} D6={PreHolidaySkipMode} D62={PresidentsDaySkipMode} D63={DebateNightSkipMode} D67={D67DayAfterTWSkipMode} D68={D68TripleWitchingMode} D69={D69ZoneRangePctMode}");
        sb.AppendLine($"  D11={SummerBreakMode} D12={DSTSpringSkipMode} D13={DSTAutumnSkipMode}");
        sb.AppendLine($"  D17={YearEndSkipMode} D18={PowellSpeechSkipMode} D27={VIXZoneSkipMode}");
        sb.AppendLine($"  D28={SeptemberSkipMode} D30b={FOMCPreSkipMode}");
        sb.AppendLine($"  D35 BOJ={BOJSurpriseSkipMode}  Active surprise dates: {(_allBOJSurpriseDates.Count>0?string.Join(", ",_allBOJSurpriseDates):"none")}");
        sb.AppendLine($"  D70 UK Recession={UKRecessionSkipMode}  Dates active: {(_d70UKRecessionSet.Count>0?string.Join(", ",_d70UKRecessionSet):"none")}");
        sb.AppendLine($"  D36 RangeContract={D36RangeContractMode}  Ratio threshold={D36RangeRatioThreshold:F2}  (prev day range check)");
        sb.AppendLine($"  D71a FAJO Shock+Vol={D71aFajoVolumeShockMode}  Box>={D71aBoxThreshold:F4}%  Trailing<={D71aTrailingAvgMax:F1}%  VolRatio>={D71aVolumeRatioMin:F2}x  ActiveSkipDates: {(_d71aSkipSet.Count>0?string.Join(", ",_d71aSkipSet):"none")}");
        sb.AppendLine($"  D71b FAJO Shock+Vol (no-COVID)={D71bFajoVolumeShockCovidExcludedMode}  ActiveSkipDates: {(_d71bSkipSet.Count>0?string.Join(", ",_d71bSkipSet):"none")}");
        sb.AppendLine($"  D37 GapOpen={D37GapOpenMode}  Gap threshold={D37GapThresholdPts}pts");
        sb.AppendLine($"  D72 FAJO Rule A (rebuilt)={D72FAJOGapSkipMode}  Box>={D72BoxThreshold:F4}%  C2CFloor<={D72C2CFloor:F2}%  Trailing<={D72TrailingAvgMax:F1}%  Day1BounceMax<={D72Day1BounceBackMax:F2}%  ArmedDates: {(_d72FAJOSkipSet.Count>0?string.Join(", ",_d72FAJOSkipSet):"none")}");
        sb.AppendLine($"  D38 FirstFebDay={D38FirstFebDayMode}");
        sb.AppendLine($"  D39 ZoneBoundary={D39ZoneBoundaryMode}  Threshold={D39BoundaryThresholdPts}pts");
        sb.AppendLine($"  D40 EarlyVol={D40EarlyVolMode}  Threshold={D40EarlyRangeThresholdPts}pts  Window={D40EarlyWindowMinutes}min");
        if(_faultFirstSeen.Count>0){sb.AppendLine("─── Active Faults ───");foreach(var kv in _faultFirstSeen)sb.AppendLine($"  {kv.Key} since {kv.Value:HH:mm}");}
        else sb.AppendLine("─── No active faults ✓ ───");
        string debateWarning = GetDebateSeasonWarning();
        if (!string.IsNullOrEmpty(debateWarning))
        {
            sb.AppendLine("─── D63 Debate Season Notice ───");
            sb.AppendLine(debateWarning);
        }
        string xlvNotice = GetXLVMoveNotice();
        if (!string.IsNullOrEmpty(xlvNotice))
        {
            sb.AppendLine("─── XLV Move Notice ───");
            sb.AppendLine(xlvNotice);
        }
        string twNotice = GetTripleWitchingNotice();
        if (!string.IsNullOrEmpty(twNotice))
        {
            sb.AppendLine("─── Triple Witching Notice ───");
            sb.AppendLine(twNotice);
        }
        SendAlert($"[{SymbolName}] Health Report {Server.Time:yyyy-MM-dd}",sb.ToString());
        LogEvent("HEALTH_REPORT","Daily report sent");
    }

    private System.Collections.Generic.HashSet<string> _d1ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d2RCListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d2HDListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d2RCAllDates=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d2HDAllDates=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d3ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d4ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d6ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d62ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d67ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d68ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d63ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d7ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d8ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d12ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d13ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d17ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d18ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d19wedListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d19bfListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d20ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d21ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d22ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d30bListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d32aListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d32bListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _d34ListDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _listSepSatOut=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _summerListDays=new System.Collections.Generic.HashSet<string>();

    private System.Collections.Generic.HashSet<string> _thanksgivingWedAll=new System.Collections.Generic.HashSet<string>();

    private Dictionary<int, List<string>> _d6LiveValidatedHolidays = new Dictionary<int, List<string>>();
    private System.Collections.Generic.HashSet<string> _blackFridayAll=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _preMLKAll=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _cpiPrevDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _cpiNextDays=new System.Collections.Generic.HashSet<string>();
    private System.Collections.Generic.HashSet<string> _fomcDay1PriorSet=new System.Collections.Generic.HashSet<string>();

    private static readonly string[] _hardcodedFOMC={"2020-01-29","2020-03-03","2020-03-15","2020-04-29","2020-06-10","2020-07-29","2020-09-16","2020-11-05","2020-12-16","2021-01-27","2021-03-17","2021-04-28","2021-06-16","2021-07-28","2021-09-22","2021-11-03","2021-12-15","2022-01-26","2022-03-16","2022-05-04","2022-06-15","2022-07-27","2022-09-21","2022-11-02","2022-12-14","2023-02-01","2023-03-22","2023-05-03","2023-06-14","2023-07-26","2023-09-20","2023-11-01","2023-12-13","2024-01-31","2024-03-20","2024-05-01","2024-06-12","2024-07-31","2024-09-18"};
    private static readonly string[] _hardcodedFOMCRC={"2020-03-03","2020-03-15","2022-03-16","2022-05-04","2022-06-15","2022-07-27","2022-09-21","2022-11-02","2022-12-14","2023-02-01","2023-03-22","2023-05-03","2023-07-26","2024-09-18"};

    private static readonly string[] _hardcodedBOJSurprise={ };

    private static readonly string[] _hardcodedTechEarnings={"2020-01-29","2020-02-03","2020-04-28","2020-04-29","2020-07-22","2020-07-30","2020-10-27","2020-10-29","2021-01-26","2021-02-02","2021-04-27","2021-07-27","2021-10-26","2022-01-25","2022-02-01","2022-04-26","2022-07-26","2022-10-25","2023-01-24","2023-02-02","2023-04-25","2023-07-25","2023-10-24","2024-01-30","2024-04-25","2024-07-23","2024-07-30","2024-10-29","2024-10-30"};

    private static readonly System.Collections.Generic.Dictionary<string, double> _hardcodedSofr =
        new System.Collections.Generic.Dictionary<string, double> { };

    private static readonly System.Collections.Generic.Dictionary<string, double> _hardcoded10YYield =
        new System.Collections.Generic.Dictionary<string, double> { };

    private static readonly System.Collections.Generic.Dictionary<string, double> _hardcodedCPISurpriseMoM =
        new System.Collections.Generic.Dictionary<string, double> { };
    private static readonly System.Collections.Generic.Dictionary<string, double> _hardcodedCPISurpriseYoY =
        new System.Collections.Generic.Dictionary<string, double> { };

    private static readonly System.Collections.Generic.Dictionary<string, double> _hardcodedCPIYoYActual =
        new System.Collections.Generic.Dictionary<string, double> { };

    private static readonly string[] _hardcodedJacksonHole={"2020-08-27","2021-08-26","2022-08-25","2023-08-24","2024-08-22"};

    private static readonly string[] _hardcodedCPI={"2020-01-14","2020-02-13","2020-03-11","2020-04-10","2020-05-12","2020-06-10","2020-07-14","2020-08-12","2020-09-11","2020-10-13","2020-11-12","2020-12-10","2021-01-13","2021-02-10","2021-03-10","2021-04-13","2021-05-12","2021-06-10","2021-07-13","2021-08-11","2021-09-14","2021-10-13","2021-11-10","2021-12-10","2022-01-12","2022-02-10","2022-03-10","2022-04-12","2022-05-11","2022-06-10","2022-07-13","2022-08-10","2022-09-13","2022-10-13","2022-11-10","2022-12-13","2023-01-12","2023-02-14","2023-03-14","2023-04-12","2023-05-10","2023-06-13","2023-07-12","2023-08-10","2023-09-13","2023-10-12","2023-11-14","2023-12-12","2024-01-11","2024-02-13","2024-03-12","2024-04-10","2024-05-15","2024-06-12","2024-07-11","2024-08-14","2024-09-11"};

    private static readonly string[] _hardcodedPowell={ };
    private static readonly string[] _hardcodedTestimony={"2020-02-11","2020-02-12","2021-02-23","2021-02-24","2022-03-02","2022-03-03","2022-06-22","2022-06-23","2023-03-07","2023-03-08","2023-06-21","2023-06-22","2024-03-06","2024-03-07","2024-07-09","2024-07-10"};

    private static readonly string[] _hardcodedDebates={"2016-09-26","2016-10-04","2016-10-09","2016-10-19","2020-09-29","2020-10-07","2020-10-22","2024-06-27","2024-09-10","2024-10-01"};

    private static DateTime ComputeWesternEaster(int year)
    {
        int a = year % 19;
        int b = year / 100;
        int c = year % 100;
        int d = b / 4;
        int e = b % 4;
        int f = (b + 8) / 25;
        int g = (b - f + 1) / 3;
        int h = (19*a + b - d - g + 15) % 30;
        int i = c / 4;
        int k = c % 4;
        int l = (32 + 2*e + 2*i - h - k) % 7;
        int m = (a + 11*h + 22*l) / 451;
        int month = (h + l - 7*m + 114) / 31;
        int day = ((h + l - 7*m + 114) % 31) + 1;
        return new DateTime(year, month, day);
    }

    private static DateTime ComputeOrthodoxEaster(int year)
    {
        int a = year % 4;
        int b = year % 7;
        int c = year % 19;
        int d = (19*c + 15) % 30;
        int e = (2*a + 4*b - d + 34) % 7;
        int month = (d + e + 114) / 31;
        int day = ((d + e + 114) % 31) + 1;
        var julianDate = new DateTime(year, month, day);
        int julianToGregorianOffset = year/100 - year/400 - 2;
        return julianDate.AddDays(julianToGregorianOffset);
    }

    private static bool IsNearEaster(string td, bool orthodox, params int[] daysFromEaster)
    {
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var tdDate))
            return false;
        for (int yr = tdDate.Year - 1; yr <= tdDate.Year + 1; yr++)
        {
            var easter = orthodox ? ComputeOrthodoxEaster(yr) : ComputeWesternEaster(yr);
            foreach (var offset in daysFromEaster)
            {
                if (easter.AddDays(offset).Date == tdDate.Date) return true;
            }
        }
        return false;
    }

    private bool IsPreHoliday(string td)
    {
        if (!DateTime.TryParseExact(td, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var tdDate))
            return false;
        string nextTradingDay = TradingDayOffset(td, +1);
        if (nextTradingDay == null) return false;
        for (int yr = tdDate.Year - 1; yr <= tdDate.Year + 1; yr++)
        {

            var holidays = _d6LiveValidatedHolidays.TryGetValue(yr, out var liveList)
                ? liveList : ComputeUSMarketHolidays(yr);
            foreach (var h in holidays)
                if (h == nextTradingDay) return true;
        }
        return false;
    }

    private bool IsUsMarketHolidayDate(DateTime date)
    {
        string ds = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var holidays = _d6LiveValidatedHolidays.TryGetValue(date.Year, out var liveList)
            ? liveList : ComputeUSMarketHolidays(date.Year);
        return holidays.Contains(ds);
    }

    private static DateTime ObservedWeekday(DateTime d)
    {
        if (d.DayOfWeek == DayOfWeek.Saturday) return d.AddDays(-1);
        if (d.DayOfWeek == DayOfWeek.Sunday) return d.AddDays(1);
        return d;
    }

    private static DateTime NthWeekdayOfMonth(int year, int month, DayOfWeek dow, int n)
    {
        var d = new DateTime(year, month, 1);
        int add = ((int)dow - (int)d.DayOfWeek + 7) % 7;
        d = d.AddDays(add + 7 * (n - 1));
        return d;
    }

    private static DateTime LastWeekdayOfMonth(int year, int month, DayOfWeek dow)
    {
        var d = new DateTime(year, month, DateTime.DaysInMonth(year, month));
        int sub = ((int)d.DayOfWeek - (int)dow + 7) % 7;
        return d.AddDays(-sub);
    }

    private static List<string> ComputeUSMarketHolidays(int year)
    {
        var holidays = new List<DateTime>
        {
            NthWeekdayOfMonth(year, 1, DayOfWeek.Monday, 3),
            NthWeekdayOfMonth(year, 2, DayOfWeek.Monday, 3),
            ComputeWesternEaster(year).AddDays(-2),
            LastWeekdayOfMonth(year, 5, DayOfWeek.Monday),
            ObservedWeekday(new DateTime(year, 7, 4)),
            NthWeekdayOfMonth(year, 9, DayOfWeek.Monday, 1),
            NthWeekdayOfMonth(year, 11, DayOfWeek.Thursday, 4),
            ObservedWeekday(new DateTime(year, 12, 25)),
        };

        if (year >= 2022) holidays.Add(ObservedWeekday(new DateTime(year, 6, 19)));

        if (new DateTime(year, 1, 1).DayOfWeek != DayOfWeek.Saturday) holidays.Add(ObservedWeekday(new DateTime(year, 1, 1)));
        return holidays.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
    }

    private static readonly string[] _d67ConfirmedSkippedDates={ };

    private static readonly string[] _d68ConfirmedTradedDates={ };

    private void BuildStaticDateSets()
    {
        void Fill(System.Collections.Generic.HashSet<string> set,string[] arr){foreach(var d in arr)set.Add(d);}

        Fill(_d1ListDays, new string[0]);
        Fill(_d2RCListDays, new string[0]);
        Fill(_d2HDListDays, new string[0]);
        Fill(_d3ListDays, new string[0]);
        Fill(_d4ListDays, new string[0]);
        Fill(_d6ListDays, new string[0]);
        Fill(_d7ListDays, new string[0]);
        Fill(_d8ListDays, new string[0]);
        Fill(_d12ListDays, new string[0]);
        Fill(_d13ListDays, new string[0]);
        Fill(_d17ListDays, new string[0]);
        Fill(_d18ListDays, new string[0]);
        Fill(_d19bfListDays, new string[0]);
        Fill(_d20ListDays, new string[0]);
        Fill(_d21ListDays, new string[0]);
        Fill(_d22ListDays, new string[0]);
        Fill(_d30bListDays, new string[0]);
        Fill(_d32aListDays, new string[0]);
        Fill(_d32bListDays, new string[0]);
        Fill(_d34ListDays, new string[0]);
        Fill(_listSepSatOut, new string[0]);

        Fill(_summerListDays, new string[0]);

        for(int yr=2020;yr<=2030;yr++)
        {
            var nov1=new System.DateTime(yr,11,1); int thuCnt=0;
            for(int i=0;i<30;i++){var d=nov1.AddDays(i);if(d.DayOfWeek==System.DayOfWeek.Thursday){thuCnt++;if(thuCnt==4){_thanksgivingWedAll.Add((d.AddDays(-1)).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));_blackFridayAll.Add((d.AddDays(1)).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));break;}}}
        }

        for(int yr=2020;yr<=2035;yr++)
        {
            var jan1=new System.DateTime(yr,1,1).Date; int monCnt=0;
            for(int i=0;i<31;i++){var d=jan1.AddDays(i);if(d.Month!=1)break;if(d.DayOfWeek==System.DayOfWeek.Monday){monCnt++;if(monCnt==3){_preMLKAll.Add(d.AddDays(-3).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));break;}}}
        }
        Print("IRB |BuildStaticDateSets complete");
    }

    private void SetupSafetyInfrastructure()
    {
        try
        {

            _safetyFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "US30IntradayRangeBreakoutStrategy");

            string logsFolder = Path.Combine(_safetyFolder, "logs");
            Directory.CreateDirectory(_safetyFolder);
            Directory.CreateDirectory(logsFolder);

            _stateFilePath = Path.Combine(_safetyFolder,
                $"state_{SymbolName}_{Account.Number}.json");

            string fallbackFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "US30IntradayRangeBreakoutStrategy");
            Directory.CreateDirectory(fallbackFolder);
            _fallbackStateFilePath = Path.Combine(fallbackFolder,
                $"state_fallback_{SymbolName}_{Account.Number}.json");

            string today = Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _logFilePath = Path.Combine(logsFolder,
                $"log_{SymbolName}_{Account.Number}_{today}.txt");

            LogEvent("BOT_START", $"US30IntradayRangeBreakoutStrategy v28 started | " +
                $"Account={Account.Number} Symbol={SymbolName} | " +
                $"StateFile={_stateFilePath}");
            Print("IRB | Safety folder: {0}", _safetyFolder);
            Print("IRB | State file:    {0}", _stateFilePath);
            Print("IRB | Log file:      {0}", _logFilePath);
        }
        catch (Exception ex)
        {
            Print("IRB | SetupSafetyInfrastructure FAILED: {0}", ex.Message);
        }
    }

    private void LogEvent(string action, string detail)
    {
        if (!_isLive || string.IsNullOrEmpty(_logFilePath)) return;
        try
        {
            string line = string.Format("{0} | {1,-22} | {2}",
                Server.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                action, detail);
            System.IO.File.AppendAllText(_logFilePath, line + Environment.NewLine, Encoding.UTF8);
            Print("IRB | LOG: {0} — {1}", action, detail);
        }
        catch {  }
    }

    private bool TestStateFileWritable()
    {
        if (string.IsNullOrEmpty(_stateFilePath)) return false;
        try
        {
            string testPath = _stateFilePath + ".writetest";
            string marker   = $"writetest_{Guid.NewGuid():N}";
            System.IO.File.WriteAllText(testPath, marker, Encoding.UTF8);
            string readBack = System.IO.File.ReadAllText(testPath, Encoding.UTF8);
            System.IO.File.Delete(testPath);
            return readBack == marker;
        }
        catch { return false; }
    }

    private void HandleDiskWriteResult(bool success)
    {
        if (success)
        {
            if (_diskFaultActive)
            {
                _diskFaultActive = false;
                Print("IRB |HAZARD-4 GUARD: state file write succeeded — trading pause CLEARED");
                LogEvent("DISK_FAULT_CLEARED", "State file write succeeded");
                SendAlert($"[{SymbolName}] Disk Persistence Restored",
                    "The bot's state file write succeeded again after a prior failure. " +
                    "Trading resumes normally.");
            }
            return;
        }

        _diskFaultActive = true;
        bool shouldAlert = _lastDiskFaultAlert == DateTime.MinValue ||
            (Server.Time - _lastDiskFaultAlert).TotalMinutes >= DiskFaultAlertIntervalMinutes;
        if (shouldAlert)
        {
            _lastDiskFaultAlert = Server.Time;
            Print("IRB |HAZARD-4 GUARD: state file write FAILED — new positions PAUSED until fixed");
            LogEvent("DISK_FAULT_ACTIVE", $"path={_stateFilePath}");
            SendAlert($"[{SymbolName}] URGENT — State File Write Failed, Trading Paused",
                $"The bot could not write its state file at:\n{_stateFilePath}\n\n" +
                "This usually means a drive letter changed, a folder permission changed, or " +
                "the disk is full. Cross-day skip state cannot be reliably saved while this " +
                "persists, so new positions are PAUSED until it is fixed.\n\n" +
                "HOW TO FIX THIS NOW:\n" +
                "  1. Confirm the folder in the path above still exists and is reachable " +
                "(check for a changed drive letter after a Windows update, or a full disk).\n" +
                "  2. Confirm the bot's Windows account has write permission to that folder.\n" +
                "  3. If the drive letter or folder location has genuinely changed, update the " +
                "StateFilePath/safety folder configuration to match, then restart the bot.\n\n" +
                "HOW TO STOP THESE MESSAGES:\n" +
                "  Once a write succeeds again (checked automatically), this clears on its own " +
                "and a separate 'Disk Persistence Restored' message confirms it. Until then, " +
                "this message repeats every 2 hours by design — an unnoticed persistence " +
                "failure is exactly what this check exists to prevent.\n\n" +
                "Note: a SECOND copy of the bot's state is also being written to a fallback " +
                "location (outside this same drive/path) as a safety net, but this alert still " +
                "requires attention — the fallback is insurance, not a substitute for fixing " +
                "the primary path.");
        }
    }

    private void PersistStateToDisk()
    {
        if (!SaveStateToDisk || string.IsNullOrEmpty(_stateFilePath)) return;
        try
        {
            string now = Server.Time.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"version\":          \"v28\",");
            sb.AppendLine($"  \"savedAt\":          \"{now}\",");
            sb.AppendLine($"  \"date\":             \"{dk()}\",");
            sb.AppendLine($"  \"state\":            \"{_state}\",");
            sb.AppendLine($"  \"normDir\":          \"{_normDir}\",");
            sb.AppendLine($"  \"normPositionId\":   {_normPositionId},");
            sb.AppendLine($"  \"placed\":           {_placed.ToString().ToLower()},");
            sb.AppendLine($"  \"had22\":            {_had22.ToString().ToLower()},");
            sb.AppendLine($"  \"carryOver\":        {_carryOver.ToString().ToLower()},");
            sb.AppendLine($"  \"normBuySL\":        {_normBuySL.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"normBuyTP\":        {_normBuyTP.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"normSellSL\":       {_normSellSL.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"normSellTP\":       {_normSellTP.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"rBuyEntry\":        {_rBuyEntry.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"rBuySL\":           {_rBuySL.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"rBuyTP\":           {_rBuyTP.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"rSellEntry\":       {_rSellEntry.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"rSellSL\":          {_rSellSL.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"rSellTP\":          {_rSellTP.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"normLots\":         {_normLots},");
            sb.AppendLine($"  \"recovLots\":        {_recovLots},");
            sb.AppendLine($"  \"partialFillToday\": {_partialFillToday},");

            sb.AppendLine($"  \"d73SessionOpenPrice\": {_d73SessionOpenPrice.ToString("F2", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"d73CancelledToday\":   {_d73CancelledToday.ToString().ToLower()},");
            sb.AppendLine($"  \"symbol\":           \"{SymbolName}\",");
            sb.AppendLine($"  \"account\":          \"{Account.Number}\",");

            string d71aSkipSetJoined = string.Join(",", _d71aSkipSet);
            sb.AppendLine($"  \"d71aSkipSet\":      \"{d71aSkipSetJoined}\",");
            sb.AppendLine($"  \"d71aLastBuild\":    \"{_d71aLastBuildDate}\",");
            string d71bSkipSetJoined = string.Join(",", _d71bSkipSet);
            sb.AppendLine($"  \"d71bSkipSet\":      \"{d71bSkipSetJoined}\",");
            sb.AppendLine($"  \"d71bLastBuild\":    \"{_d71bLastBuildDate}\",");
            string d72SkipSetJoined = string.Join(",", _d72FAJOSkipSet);
            sb.AppendLine($"  \"d72SkipSet\":       \"{d72SkipSetJoined}\",");
            sb.AppendLine($"  \"d72LastBuild\":     \"{_d72LastBuildDate}\",");

            sb.AppendLine($"  \"bondSkipUntil\":    \"{_bondSkipUntil ?? string.Empty}\",");
            sb.AppendLine($"  \"nasdaqSkipUntil\":  \"{_nasdaqSkipUntil ?? string.Empty}\",");
            sb.AppendLine($"  \"oilSkipUntil\":  \"{_oilSkipUntil ?? string.Empty}\",");
            sb.AppendLine($"  \"d84SkipUntil\":  \"{_d84SkipUntil ?? string.Empty}\",");
            sb.AppendLine($"  \"d84ConsecutiveLargeDays\": {_d84ConsecutiveLargeDays},");
            sb.AppendLine($"  \"d86SkipUntil\":  \"{_d86SkipUntil ?? string.Empty}\",");

            sb.AppendLine($"  \"d86LastSeenValue\": {(double.IsNaN(_d86LastSeenValue) ? -999999.0 : _d86LastSeenValue).ToString(CultureInfo.InvariantCulture)},");

            sb.AppendLine($"  \"calendarFaultSkipActive\": {_calendarFaultSkipActive.ToString().ToLower()},");

            sb.AppendLine($"  \"fredFaultSkipActive\": {_fredFaultSkipActive.ToString().ToLower()},");
            sb.AppendLine($"  \"d59LastFireDate\":  \"{_d59LastFireDate ?? string.Empty}\",");
            sb.AppendLine($"  \"d64LastMeasuredDate\":  \"{_d64LastMeasuredDate ?? string.Empty}\",");
            sb.AppendLine($"  \"d66YesterdayClose\": {_d66YesterdayClose.ToString("F2", CultureInfo.InvariantCulture)},");

            sb.AppendLine($"  \"d66TriggerDates\":  \"{string.Join(",", _d66TriggerDates)}\",");
            sb.AppendLine($"  \"d64TriggerDates\":  \"{string.Join(",", _d64TriggerDates)}\",");
            sb.AppendLine($"  \"d65TriggerDates\":  \"{string.Join(",", _d65TriggerDates)}\",");
            sb.AppendLine($"  \"vixSustainedCount\": {_vixSustainedCount},");

            string carryOverPositionIdsJoined = string.Join(",", _carryOverPositionIds);
            sb.AppendLine($"  \"carryOverPositionIds\": \"{carryOverPositionIdsJoined}\",");
            string carryOverStopIdsJoined = string.Join(",", _carryOverStopIds);
            sb.AppendLine($"  \"carryOverStopIds\":     \"{carryOverStopIdsJoined}\"");
            sb.AppendLine("}");
            string payload = sb.ToString();

            bool primaryOk = false;
            try
            {
                System.IO.File.WriteAllText(_stateFilePath, payload, Encoding.UTF8);
                primaryOk = true;
            }
            catch (Exception ex)
            {
                Print("IRB | SaveStateToDisk FAILED: {0}", ex.Message);
            }

            if (!string.IsNullOrEmpty(_fallbackStateFilePath))
            {
                try { System.IO.File.WriteAllText(_fallbackStateFilePath, payload, Encoding.UTF8); }
                catch (Exception ex2)
                {
                    Print("IRB | Fallback state write FAILED: {0}", ex2.Message);
                    LogEvent("DISK_FALLBACK_FAILED", ex2.Message);
                }
            }

            HandleDiskWriteResult(primaryOk);
        }
        catch (Exception ex)
        {
            Print("IRB | SaveStateToDisk FAILED: {0}", ex.Message);
            HandleDiskWriteResult(false);
        }
    }

    private string JsonReadString(string json, string key)
    {
        var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }
    private bool JsonReadBool(string json, string key, bool def = false)
    {
        var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*(true|false)");
        if (!m.Success) return def;
        return m.Groups[1].Value == "true";
    }
    private double JsonReadDouble(string json, string key, double def = 0)
    {
        var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*([0-9.eE+-]+)");
        if (!m.Success) return def;
        return double.TryParse(m.Groups[1].Value, NumberStyles.Any,
               CultureInfo.InvariantCulture, out double v) ? v : def;
    }
    private long JsonReadLong(string json, string key, long def = 0)
    {
        var m = Regex.Match(json, $"\"{Regex.Escape(key)}\"\\s*:\\s*([0-9]+)");
        if (!m.Success) return def;
        return long.TryParse(m.Groups[1].Value, out long v) ? v : def;
    }

    private void RestoreTriggerDateSet(string json, string key, System.Collections.Generic.HashSet<string> set,
                                       int skipDaysAfter, string todayStr, string ruleName)
    {
        var raw = JsonReadString(json, key) ?? "";
        foreach (var part in raw.Split(new[]{","}, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = part.Trim();
            if (TradingDayOffset(t, 0) == null)
            {
                Print("IRB |Restart: {0} - unreadable trigger date '{1}' in the state file ignored", ruleName, t);
                continue;
            }
            string windowEnd = t;
            for (int i = 0; i < skipDaysAfter && windowEnd != null; i++)
                windowEnd = TradingDayOffset(windowEnd, +1);
            if (t == todayStr || (windowEnd != null && windowEnd.CompareTo(todayStr) >= 0))
                set.Add(t);
        }
        if (set.Count > 0)
            Print("IRB |Restart: {0} trigger dates restored=[{1}]", ruleName, string.Join(",", set));
    }

    private void ReconstructFromBrokerState()
    {

        string json = "";
        string jsonDate = "";
        if (System.IO.File.Exists(_stateFilePath))
        {
            try { json = System.IO.File.ReadAllText(_stateFilePath, Encoding.UTF8); }
            catch (Exception ex) { Print("IRB |Primary state file exists but could not be read: {0}", ex.Message); }
        }

        if (string.IsNullOrEmpty(json) && !string.IsNullOrEmpty(_fallbackStateFilePath) &&
            System.IO.File.Exists(_fallbackStateFilePath))
        {
            try
            {
                json = System.IO.File.ReadAllText(_fallbackStateFilePath, Encoding.UTF8);
                if (!string.IsNullOrEmpty(json))
                    Print("IRB |HAZARD-4 GUARD: primary state file unavailable — restored from " +
                          "fallback copy at {0}", _fallbackStateFilePath);
            }
            catch (Exception ex)
            {
                Print("IRB |Fallback state file also could not be read: {0}", ex.Message);
            }
        }

        jsonDate = JsonReadString(json, "date") ?? "";

        string today = Server.Time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool jsonIsToday = (jsonDate == today);

        if (jsonIsToday)
        {

            _normDir        = JsonReadString(json, "normDir")      ?? "";
            _normPositionId = JsonReadLong  (json, "normPositionId");
            _placed         = JsonReadBool  (json, "placed");
            _had22          = JsonReadBool  (json, "had22");
            _normBuySL      = JsonReadDouble(json, "normBuySL");
            _normBuyTP      = JsonReadDouble(json, "normBuyTP");
            _normSellSL     = JsonReadDouble(json, "normSellSL");
            _normSellTP     = JsonReadDouble(json, "normSellTP");
            _rBuyEntry      = JsonReadDouble(json, "rBuyEntry");
            _rBuySL         = JsonReadDouble(json, "rBuySL");
            _rBuyTP         = JsonReadDouble(json, "rBuyTP");
            _rSellEntry     = JsonReadDouble(json, "rSellEntry");
            _rSellSL        = JsonReadDouble(json, "rSellSL");
            _rSellTP        = JsonReadDouble(json, "rSellTP");
            _normLots       = (int)JsonReadDouble(json, "normLots");
            _recovLots      = (int)JsonReadDouble(json, "recovLots");
            _partialFillToday = (int)JsonReadDouble(json, "partialFillToday");

            _d73SessionOpenPrice = JsonReadDouble(json, "d73SessionOpenPrice");
            _d73CancelledToday   = JsonReadBool  (json, "d73CancelledToday");
            LogEvent("RECONSTRUCT_JSON", $"Today's JSON loaded — normDir={_normDir} placed={_placed}");
        }
        else
        {
            LogEvent("RECONSTRUCT_JSON", jsonIsToday
                ? "No JSON for today — will reconstruct from broker only"
                : $"JSON is from {jsonDate} (yesterday or older) — ignoring");
        }

        bool hasNormOpen    = HasOpen(LBL_BUY) || HasOpen(LBL_SELL);
        bool hasRecovOpen   = HasOpen(LBL_RBUY) || HasOpen(LBL_RSELL) ||
                              HasOpen(LBL_RBUY2) || HasOpen(LBL_RSELL2);
        bool hasNormPending = HasPending(LBL_BUY) || HasPending(LBL_SELL);
        bool hasRecovPending= HasPending(LBL_RBUY) || HasPending(LBL_RSELL) ||
                              HasPending(LBL_RBUY2) || HasPending(LBL_RSELL2);

        if (!hasNormOpen && !hasRecovOpen && !hasNormPending && !hasRecovPending)
        {

            if (jsonIsToday && _placed)
            {
                string jsState = JsonReadString(json, "state") ?? "Done";
                LogEvent("RECONSTRUCT_RESULT",
                    $"No live orders found. JSON state was {jsState}. " +
                    "Assuming session complete → state=Done");
                _state = State.Done;
            }
            else
            {
                LogEvent("RECONSTRUCT_RESULT", "No live orders, no today JSON → state=Idle");
                _state = State.Idle;
            }
        }
        else if (hasNormPending && !hasNormOpen)
        {

            _state  = State.WaitingFill;
            _placed = true;
            LogEvent("RECONSTRUCT_RESULT", "Normal pending stop found → state=WaitingFill");
        }
        else if (hasNormOpen)
        {

            _state  = State.NormOpen;
            _placed = true;

            if (string.IsNullOrEmpty(_normDir))
            {
                foreach (var p in Positions)
                    if (p.SymbolName == SymbolName && (p.Label == LBL_BUY || p.Label == LBL_SELL))
                    {
                        _normDir = p.Label == LBL_BUY ? "BUY" : "SELL";
                        break;
                    }
            }
            LogEvent("RECONSTRUCT_RESULT",
                $"Normal position open → state=NormOpen, normDir={_normDir}");
        }
        else if (hasRecovOpen || hasRecovPending)
        {

            _state  = State.RecovOpen;
            _placed = true;
            LogEvent("RECONSTRUCT_RESULT", "Recovery position/pending found → state=RecovOpen");
        }

        VerifyAndReapplyMissingStops();

        var d71aSetRaw = JsonReadString(json, "d71aSkipSet") ?? "";
        var d71bSetRaw = JsonReadString(json, "d71bSkipSet") ?? "";
        var d72SetRaw = JsonReadString(json, "d72SkipSet") ?? "";
        _d71aLastBuildDate = JsonReadString(json, "d71aLastBuild") ?? "";
        _d71bLastBuildDate = JsonReadString(json, "d71bLastBuild") ?? "";
        _d72LastBuildDate = JsonReadString(json, "d72LastBuild") ?? "";
        _d71aSkipSet.Clear();
        _d71bSkipSet.Clear();
        _d72FAJOSkipSet.Clear();
        string todayStr = Server.Time.ToString("yyyy-MM-dd",
            CultureInfo.InvariantCulture);
        foreach (var dt in d71aSetRaw.Split(new[]{","}, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = dt.Trim();
            if (!string.IsNullOrEmpty(t) && t.CompareTo(todayStr) >= 0)
                _d71aSkipSet.Add(t);
        }
        foreach (var dt in d71bSetRaw.Split(new[]{","}, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = dt.Trim();
            if (!string.IsNullOrEmpty(t) && t.CompareTo(todayStr) >= 0)
                _d71bSkipSet.Add(t);
        }
        foreach (var dt in d72SetRaw.Split(new[]{","}, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = dt.Trim();
            if (!string.IsNullOrEmpty(t) && t.CompareTo(todayStr) >= 0)
                _d72FAJOSkipSet.Add(t);
        }
        if (_d71aSkipSet.Count > 0 || _d71bSkipSet.Count > 0 || _d72FAJOSkipSet.Count > 0)
            Print("IRB |Restart: D71a restored=[{0}]  D71b restored=[{1}]  D72 restored=[{2}]",
                  string.Join(",", _d71aSkipSet),
                  string.Join(",", _d71bSkipSet),
                  string.Join(",", _d72FAJOSkipSet));

        var bondUntil = JsonReadString(json, "bondSkipUntil") ?? "";
        if (!string.IsNullOrEmpty(bondUntil) && bondUntil.CompareTo(todayStr) > 0)
        {
            _bondSkipUntil = bondUntil;
            Print("IRB |Restart: _bondSkipUntil restored to {0}", bondUntil);
        }

        var nasdaqUntil = JsonReadString(json, "nasdaqSkipUntil") ?? "";
        if (!string.IsNullOrEmpty(nasdaqUntil) && nasdaqUntil.CompareTo(todayStr) > 0)
        {
            _nasdaqSkipUntil = nasdaqUntil;
            Print("IRB |Restart: _nasdaqSkipUntil restored to {0}", nasdaqUntil);
        }

        var oilUntil = JsonReadString(json, "oilSkipUntil") ?? "";
        if (!string.IsNullOrEmpty(oilUntil) && oilUntil.CompareTo(todayStr) > 0)
        {
            _oilSkipUntil = oilUntil;
            Print("IRB |Restart: _oilSkipUntil restored to {0}", oilUntil);
        }

        var d84Until = JsonReadString(json, "d84SkipUntil") ?? "";
        if (!string.IsNullOrEmpty(d84Until) && d84Until.CompareTo(todayStr) > 0)
        {
            _d84SkipUntil = d84Until;
            Print("IRB |Restart: _d84SkipUntil restored to {0}", d84Until);
        }
        _d84ConsecutiveLargeDays = (int)JsonReadDouble(json, "d84ConsecutiveLargeDays", 0);
        if (_d84ConsecutiveLargeDays > 0)
            Print("IRB |Restart: _d84ConsecutiveLargeDays restored to {0}", _d84ConsecutiveLargeDays);

        var d86Until = JsonReadString(json, "d86SkipUntil") ?? "";
        if (!string.IsNullOrEmpty(d86Until) && d86Until.CompareTo(todayStr) > 0)
        {
            _d86SkipUntil = d86Until;
            Print("IRB |Restart: _d86SkipUntil restored to {0}", d86Until);
        }
        double d86Restored = JsonReadDouble(json, "d86LastSeenValue", -999999.0);
        _d86LastSeenValue = (d86Restored <= -999999.0) ? double.NaN : d86Restored;
        if (!double.IsNaN(_d86LastSeenValue))
            Print("IRB |Restart: _d86LastSeenValue restored to {0:F1}", _d86LastSeenValue);

        _calendarFaultSkipActive = JsonReadBool(json, "calendarFaultSkipActive", false);
        if (_calendarFaultSkipActive)
            Print("IRB |Restart: _calendarFaultSkipActive restored to TRUE — new positions remain paused");

        _fredFaultSkipActive = JsonReadBool(json, "fredFaultSkipActive", false);
        if (_fredFaultSkipActive)
            Print("IRB |Restart: _fredFaultSkipActive restored to TRUE — new positions remain paused");

        var d59Date = JsonReadString(json, "d59LastFireDate") ?? "";
        if (!string.IsNullOrEmpty(d59Date))
            _d59LastFireDate = d59Date;

        var d64Date = JsonReadString(json, "d64LastMeasuredDate") ?? "";
        if (!string.IsNullOrEmpty(d64Date))
            _d64LastMeasuredDate = d64Date;

        var d66Close = JsonReadDouble(json, "d66YesterdayClose", -1);
        if (d66Close > 0)
            _d66YesterdayClose = d66Close;

        RestoreTriggerDateSet(json, "d66TriggerDates", _d66TriggerDates, D66SkipDaysAfter, todayStr, "D66");
        RestoreTriggerDateSet(json, "d64TriggerDates", _d64TriggerDates, D64SkipDaysAfter, todayStr, "D64");
        RestoreTriggerDateSet(json, "d65TriggerDates", _d65TriggerDates, D65SkipDaysAfter, todayStr, "D65");

        var vixCount = (int)JsonReadLong(json, "vixSustainedCount", 0);
        if (vixCount > 0)
        {
            _vixSustainedCount = vixCount;
            Print("IRB |Restart: _vixSustainedCount restored to {0}", vixCount);
        }

        var coPositions = JsonReadString(json, "carryOverPositionIds") ?? "";
        var coStops     = JsonReadString(json, "carryOverStopIds")     ?? "";
        _carryOverPositionIds.Clear();
        _carryOverStopIds.Clear();
        foreach (var id in coPositions.Split(new[]{","}, StringSplitOptions.RemoveEmptyEntries))
            if (long.TryParse(id.Trim(), out long pid)) _carryOverPositionIds.Add(pid);
        foreach (var id in coStops.Split(new[]{","}, StringSplitOptions.RemoveEmptyEntries))
            if (long.TryParse(id.Trim(), out long sid)) _carryOverStopIds.Add(sid);
        if (_carryOverPositionIds.Count > 0 || _carryOverStopIds.Count > 0)
            Print("IRB |Restart: carryOver positions=[{0}] stops=[{1}]",
                  string.Join(",", _carryOverPositionIds),
                  string.Join(",", _carryOverStopIds));

        if (_isLive && !string.IsNullOrEmpty(FredApiKey))
        {
            Print("IRB |Restart: triggering immediate FRED data fetch to restore D29/D41/D51 context");
            try { FetchFredData(); }
            catch (Exception ex)
            { Print("IRB |Restart: FRED fetch failed ({0}) — will retry at next rollover", ex.Message); }
        }

        if (_isLive && !string.IsNullOrEmpty(FinnhubApiKey))
        {
            Print("IRB |Restart: fetching Finnhub calendar with 10-day lookback to recover recent events");
            try { HandleCalendarFetchResult(FetchFinnhubCalendarWithLookback(10)); }
            catch (Exception ex)
            { Print("IRB |Restart: Finnhub lookback fetch failed ({0})", ex.Message); }
        }

        _stateRestored = true;
        LogEvent("RECONSTRUCT_DONE",
            $"Reconstruction complete → _state={_state} normDir={_normDir} " +
            $"placed={_placed} had22={_had22}");

        if (jsonIsToday)
        {
            string jsState = JsonReadString(json, "state") ?? "";
            if (!string.IsNullOrEmpty(jsState) && jsState != _state.ToString())
                SendAlert($"[{SymbolName}] State Mismatch on Restart",
                    $"JSON state={jsState}, reconstructed from broker={_state}.\n" +
                    $"normDir={_normDir}  hasNormOpen={hasNormOpen}  hasRecovOpen={hasRecovOpen}\n" +
                    $"Check the log file for details: {_logFilePath}");
        }
    }

    private void CheckSymbolHalt()
    {
        if (Symbol.Bid > 0 && Symbol.Ask > 0) return;
        if (_haltNotified) return;

        _haltNotified = true;
        string msg = $"Symbol {SymbolName} is SUSPENDED/HALTED at {Server.Time:yyyy-MM-dd HH:mm:ss} EET.";
        LogEvent("SYMBOL_HALTED", msg);
        Print("IRB | " + msg);
        SendAlert($"[{SymbolName}] Symbol HALTED", msg +
            "\nInvestigate and restart the bot when the market resumes.");
    }

    private void SendAlert(string subject, string body)
    {
        if (!_isLive) return;
        LogEvent("ALERT_QUEUED", subject);

        var a = new QueuedAlert
        {
            Subject  = subject,
            Body     = body,
            Email    = EmailAlerts && !string.IsNullOrEmpty(EmailTo),
            Discord  = DiscordAlerts && !string.IsNullOrEmpty(DiscordWebhookUrl),
            Telegram = TelegramAlerts && !string.IsNullOrEmpty(TelegramBotToken) && !string.IsNullOrEmpty(TelegramChatId),
            Ntfy     = NtfyAlerts && !string.IsNullOrEmpty(NtfyTopic),
            EmailTo  = EmailTo, EmailFrom = EmailFrom, DiscordUrl = DiscordWebhookUrl,
            TelegramToken = TelegramBotToken, TelegramChat = TelegramChatId, NtfyTopic = NtfyTopic
        };
        if (!a.Email && !a.Discord && !a.Telegram && !a.Ntfy) return;

        _alertQueue.Enqueue(a);
        QueuedAlert dropped;
        while (_alertQueue.Count > AlertQueueMax && _alertQueue.TryDequeue(out dropped))
        {
            _alertDropped++;
            if (_alertDropped == 1 || _alertDropped % 100 == 0)
                LogEvent("ALERT_QUEUE_FULL", _alertDropped + " oldest message(s) dropped so far - the queue keeps at most " + AlertQueueMax);
        }
        try { _alertWake.Release(); } catch { }
    }

    private sealed class QueuedAlert
    {
        public string Subject, Body;
        public bool   Email, Discord, Telegram, Ntfy;
        public string EmailTo, EmailFrom, DiscordUrl, TelegramToken, TelegramChat, NtfyTopic;
    }
    private readonly System.Collections.Concurrent.ConcurrentQueue<QueuedAlert> _alertQueue =
        new System.Collections.Concurrent.ConcurrentQueue<QueuedAlert>();
    private readonly System.Collections.Concurrent.ConcurrentQueue<QueuedAlert> _alertEmailAtStop =
        new System.Collections.Concurrent.ConcurrentQueue<QueuedAlert>();
    private readonly System.Threading.SemaphoreSlim _alertWake = new System.Threading.SemaphoreSlim(0, 1);
    private long _alertHoldUntilUtcTicks = 0;
    private volatile bool _alertSenderStopping = false;
    private int  _alertSendingNow = 0;
    private System.Threading.Tasks.Task _alertSender = null;
    private System.Net.Http.HttpClient _alertHttp = null;
    private static int AlertSendLimitMs = 10000;
    private const int AlertQueueMax = 500;
    private int _alertDropped = 0;

    private void UpdateAlertHold(int eetMin)
    {
        if (!_isLive) return;
        bool hold = !_placed && eetMin >= _placeTotalMin - 1 && eetMin <= _placeTotalMin + 4;
        if (hold)
            System.Threading.Interlocked.Exchange(ref _alertHoldUntilUtcTicks, DateTime.UtcNow.AddMinutes(6).Ticks);
        else if (System.Threading.Interlocked.Read(ref _alertHoldUntilUtcTicks) != 0)
        {
            System.Threading.Interlocked.Exchange(ref _alertHoldUntilUtcTicks, 0);
            try { _alertWake.Release(); } catch { }
        }
    }

    private bool AlertHoldActive()
    {
        return DateTime.UtcNow.Ticks < System.Threading.Interlocked.Read(ref _alertHoldUntilUtcTicks);
    }

    private void StartAlertSender()
    {
        if (!_isLive || _alertSender != null) return;
        _alertHttp = new System.Net.Http.HttpClient();
        _alertHttp.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        _alertSender = System.Threading.Tasks.Task.Run(() => AlertSenderLoop());
    }

    private async System.Threading.Tasks.Task AlertSenderLoop()
    {
        while (true)
        {
            try { await _alertWake.WaitAsync(1000).ConfigureAwait(false); } catch { }
            while (true)
            {
                if (!_alertSenderStopping && AlertHoldActive()) break;
                System.Threading.Interlocked.Exchange(ref _alertSendingNow, 1);
                QueuedAlert a;
                if (!_alertQueue.TryDequeue(out a)) { System.Threading.Interlocked.Exchange(ref _alertSendingNow, 0); break; }
                try { await SendQueuedAlert(a).ConfigureAwait(false); }
                catch (Exception ex) { PostAlertLog("ALERT_SENDER_ERROR", ex.Message); }
                finally { System.Threading.Interlocked.Exchange(ref _alertSendingNow, 0); }
            }
            if (_alertSenderStopping && _alertQueue.IsEmpty) return;
        }
    }

    private async System.Threading.Tasks.Task SendQueuedAlert(QueuedAlert a)
    {
        var jobs = new List<System.Threading.Tasks.Task>();
        if (a.Discord)  jobs.Add(SendDiscordQueued(a));
        if (a.Telegram) jobs.Add(SendTelegramQueued(a));
        if (a.Ntfy)     jobs.Add(SendNtfyQueued(a));
        if (a.Email)
        {
            if (_alertSenderStopping) _alertEmailAtStop.Enqueue(a);
            else
            {
                try { BeginInvokeOnMainThread(() => SendEmailOnBotThread(a)); } catch { }
            }
        }
        if (jobs.Count > 0) await System.Threading.Tasks.Task.WhenAll(jobs).ConfigureAwait(false);
    }

    private void SendEmailOnBotThread(QueuedAlert a)
    {
        if (AlertHoldActive() && !_alertSenderStopping)
        {
            _alertQueue.Enqueue(new QueuedAlert { Subject = a.Subject, Body = a.Body, Email = true, EmailTo = a.EmailTo, EmailFrom = a.EmailFrom });
            return;
        }
        try
        {

            Notifications.SendEmail(a.EmailTo, a.EmailFrom, a.Subject, a.Body);
            LogEvent("ALERT_EMAIL_OK", a.Subject);
        }
        catch (Exception ex) { LogEvent("ALERT_EMAIL_FAIL", ex.Message); }
    }

    private async System.Threading.Tasks.Task SendDiscordQueued(QueuedAlert a)
    {
        string message = $"**{a.Subject}**\n{a.Body}";
        try
        {
            if (message.Length > 1990) message = message.Substring(0, 1990) + "…";
            string payload = "{\"username\":\"US30IntradayRangeBreakoutStrategy\",\"content\":" +
                             JsonEscape(message) + "}";
            using (var cts = new System.Threading.CancellationTokenSource(AlertSendLimitMs))
            using (var content = new System.Net.Http.StringContent(payload, Encoding.UTF8, "application/json"))
            using (var resp = await _alertHttp.PostAsync(a.DiscordUrl, content, cts.Token).ConfigureAwait(false)) { }
            PostAlertLog("ALERT_DISCORD_OK", message.Substring(0, Math.Min(60, message.Length)));
        }
        catch (Exception ex) { PostAlertLog("ALERT_DISCORD_FAIL", AlertFailText(ex)); }
    }

    private async System.Threading.Tasks.Task SendTelegramQueued(QueuedAlert a)
    {
        try
        {

            string text = $"<b>{EscapeHtml(a.Subject)}</b>\n\n{EscapeHtml(a.Body)}";
            if (text.Length > 4000) text = text.Substring(0, 4000) + "…";
            string url = $"https://api.telegram.org/bot{a.TelegramToken}/sendMessage" +
                         $"?chat_id={Uri.EscapeDataString(a.TelegramChat)}" +
                         $"&text={Uri.EscapeDataString(text)}" +
                         "&parse_mode=HTML";
            using (var cts = new System.Threading.CancellationTokenSource(AlertSendLimitMs))
            using (var resp = await _alertHttp.GetAsync(url, cts.Token).ConfigureAwait(false))
                resp.EnsureSuccessStatusCode();
            PostAlertLog("ALERT_TELEGRAM_OK", a.Subject);
        }
        catch (Exception ex) { PostAlertLog("ALERT_TELEGRAM_FAIL", AlertFailText(ex)); }
    }

    private async System.Threading.Tasks.Task SendNtfyQueued(QueuedAlert a)
    {
        try
        {
            string url = $"https://ntfy.sh/{Uri.EscapeDataString(a.NtfyTopic)}";
            byte[] payload = Encoding.UTF8.GetBytes(a.Body);
            using (var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, url))
            {
                req.Headers.Add("Title",    a.Subject);
                req.Headers.Add("Priority", a.Subject.Contains("CRITICAL") ? "urgent" : "default");
                req.Headers.Add("Tags",     a.Subject.Contains("CRITICAL") ? "rotating_light" :
                                            a.Subject.Contains("WARNING")  ? "warning" : "white_check_mark");
                var content = new System.Net.Http.ByteArrayContent(payload);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/plain");
                req.Content = content;
                using (var cts = new System.Threading.CancellationTokenSource(AlertSendLimitMs))
                using (var resp = await _alertHttp.SendAsync(req, cts.Token).ConfigureAwait(false)) { }
            }
            PostAlertLog("ALERT_NTFY_OK", a.Subject);
        }
        catch (Exception ex) { PostAlertLog("ALERT_NTFY_FAIL", AlertFailText(ex)); }
    }

    private void PostAlertLog(string action, string detail)
    {
        try { BeginInvokeOnMainThread(() => LogEvent(action, detail)); } catch { }
    }

    private static string AlertFailText(Exception ex)
    {
        if (ex is OperationCanceledException)
            return "no answer within " + (AlertSendLimitMs / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " s";
        return ex.Message;
    }

    private void StopAlertSender()
    {
        if (_alertSender == null) return;
        _alertSenderStopping = true;
        try { _alertWake.Release(); } catch { }
        DateTime until = DateTime.UtcNow.AddSeconds(3);
        QueuedAlert e;
        while (DateTime.UtcNow < until &&
               (!_alertQueue.IsEmpty || !_alertEmailAtStop.IsEmpty ||
                System.Threading.Interlocked.CompareExchange(ref _alertSendingNow, 0, 0) != 0))
        {
            while (_alertEmailAtStop.TryDequeue(out e)) SendEmailOnBotThread(e);
            System.Threading.Thread.Sleep(20);
        }
        while (_alertEmailAtStop.TryDequeue(out e)) SendEmailOnBotThread(e);
    }

    private static string EscapeHtml(string s)
    {
        if (s == null) return "";
        return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }

    private static string JsonEscape(string s)
    {
        if (s == null) return "null";
        return "\"" + s.Replace("\\", "\\\\")
                        .Replace("\"", "\\\"")
                        .Replace("\n", "\\n")
                        .Replace("\r", "\\r")
                        .Replace("\t", "\\t") + "\"";
    }
}

public static class FedSpeakerHardcoded
{

    public static readonly HashSet<string> BoardGovernors = new HashSet<string>(StringComparer.Ordinal)
    { };

    public static readonly HashSet<string> RegionalPresidents = new HashSet<string>(StringComparer.Ordinal)
    { };

    public static HashSet<string> All()
    {
        var combined = new HashSet<string>(BoardGovernors, StringComparer.Ordinal);
        combined.UnionWith(RegionalPresidents);
        return combined;
    }
}

public static class FedSpeakerCsvReader
{

    public static HashSet<string> Load(string csvPath)
    {
        var dates = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(csvPath) || !System.IO.File.Exists(csvPath))
            return dates;
        try
        {
            foreach (var line in System.IO.File.ReadAllLines(csvPath))
            {
                var t = line.Trim();

                if (t.Length >= 10 && t[4] == '-' && t[7] == '-'
                    && !t.StartsWith("#")
                    && !t.StartsWith("date", StringComparison.OrdinalIgnoreCase))
                {
                    dates.Add(t.Substring(0, 10));
                }
            }
        }
        catch
        {

        }
        return dates;
    }
}

public static class FedSpeakerKeywords
{

    private static readonly string[] _roleKeywords = new[]
    {
        "fed chair",
        "federal reserve chair",
        "fed governor",
        "federal reserve governor",
        "fomc member",
        "fomc member speaks",
        "fed member",
        "federal reserve member",
        "fed president",
        "federal reserve president",
        "fed vice chair",
        "federal reserve vice chair",
    };

    private static readonly List<string> _personalNames = new List<string>
    {

        "warsh",
        "waller", "bowman", "barr", "cook", "jefferson", "kugler",
        "miran",

        "brainard", "quarles", "clarida",

        "williams",
        "bostic",
        "collins",
        "barkin",
        "mester", "hammack",
        "goolsbee", "evans",
        "kashkari",
        "harker",
        "daly",
        "schmid", "george",
        "logan", "kaplan",
        "bullard", "musalem",
        "rosengren",
    };

    public static bool IsMatch(string eventNameLower)
    {
        foreach (var kw in _roleKeywords)
            if (eventNameLower.Contains(kw))
                return true;
        foreach (var name in _personalNames)
            if (eventNameLower.Contains(name))
                return true;
        return false;
    }

    public static void AddName(string name)
    {
        if (!string.IsNullOrEmpty(name) && !_personalNames.Contains(name.ToLower()))
            _personalNames.Add(name.ToLower());
    }

    public static void RemoveName(string name)
        => _personalNames.Remove(name?.ToLower() ?? "");
}

public class FedSpeakerCalendar
{
    private readonly HashSet<string> _hardcoded;
    private HashSet<string> _fromCsv      = new HashSet<string>(StringComparer.Ordinal);
    private HashSet<string> _fromChairCsv = new HashSet<string>(StringComparer.Ordinal);
    private HashSet<string> _fromLive     = new HashSet<string>(StringComparer.Ordinal);
    private readonly string _csvPath;
    private readonly string _chairCsvPath;
    private string _lastCsvLoadDate = "";

    public FedSpeakerCalendar(string csvPath = "", string chairCsvPath = "")
    {
        _csvPath      = csvPath      ?? "";
        _chairCsvPath = chairCsvPath ?? "";
        _hardcoded    = FedSpeakerHardcoded.All();
    }

    public void RefreshCsv(string todayStr)
    {
        if (todayStr == _lastCsvLoadDate) return;
        _fromCsv      = FedSpeakerCsvReader.Load(_csvPath);
        _fromChairCsv = FedSpeakerCsvReader.Load(_chairCsvPath);
        _lastCsvLoadDate = todayStr;
    }

    public void AddLiveDate(string dateStr)
    {
        if (!string.IsNullOrEmpty(dateStr))
            _fromLive.Add(dateStr);
    }

    public void ClearLiveDates() => _fromLive.Clear();

    public bool IsFedSpeakerDay(string dateStr)
        => _hardcoded.Contains(dateStr)
        || _fromCsv.Contains(dateStr)
        || _fromLive.Contains(dateStr);

    public bool IsFedChairDay(string dateStr)
        => _fromChairCsv.Contains(dateStr)
        || _fromLive.Contains(dateStr);

    public bool IsBoardGovernorDay(string dateStr)
        => FedSpeakerHardcoded.BoardGovernors.Contains(dateStr)
        || _fromLive.Contains(dateStr);

    public bool IsRegionalPresidentDay(string dateStr)
        => FedSpeakerHardcoded.RegionalPresidents.Contains(dateStr)
        || _fromCsv.Contains(dateStr);

    public bool CsvConfiguredButEmpty      => !string.IsNullOrEmpty(_csvPath)      && _fromCsv.Count      == 0;
    public bool ChairCsvConfiguredButEmpty => !string.IsNullOrEmpty(_chairCsvPath) && _fromChairCsv.Count == 0;

    public string SourcesFor(string dateStr)
    {
        var sources = new System.Collections.Generic.List<string>();
        if (_hardcoded.Contains(dateStr)) sources.Add("hardcoded");
        if (_fromCsv.Contains(dateStr))   sources.Add("CSV");
        if (_fromLive.Contains(dateStr))  sources.Add("Finnhub-live");
        return sources.Count > 0 ? string.Join("+", sources) : "none";
    }

    public string DiagnosticSummary()
    {
        var csvStatus = string.IsNullOrEmpty(_csvPath)
            ? "disabled (no path set)"
            : _fromCsv.Count > 0
                ? $"{_fromCsv.Count} dates from {_csvPath}"
                : $"0 dates — check path or run fed_calendar_updater.py ({_csvPath})";
        return $"FedSpeakerCalendar | " +
               $"hardcoded={_hardcoded.Count} | " +
               $"CSV={csvStatus} | " +
               $"Finnhub-live={_fromLive.Count}";
    }
}
