using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OrbBot.Core.Domain;
using OrbBot.Core.Engines;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Backtesting;

/// <summary>
/// Renders a <see cref="BacktestResult"/> as a text report and CSV files (spec section 6). The output depends only on
/// the result: no clock, no machine culture, fixed ordering, so two runs on the same data and settings are identical.
/// </summary>
public static class BacktestReportBuilder
{
    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Builds the report.</summary>
    /// <param name="result">The backtest result.</param>
    /// <param name="rupee">Optional rupee estimate inputs; null leaves the estimate out.</param>
    /// <returns>The run id and the files.</returns>
    public static BacktestReportFiles Build(BacktestResult result, RupeeModel? rupee = null)
    {
        ArgumentNullException.ThrowIfNull(result);

        string settingsJson = JsonSerializer.Serialize(result.Settings, SettingsJson) + "\n";
        string runId = RunId(result, settingsJson);
        BacktestStatistics stats = BacktestStatistics.From(result.Trades);

        return new BacktestReportFiles(runId, new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["report.txt"] = Text(result, stats, runId, rupee),
            ["trades.csv"] = TradesCsv(result.Trades),
            ["signals.csv"] = SignalsCsv(result.Signals),
            ["settings.json"] = settingsJson,
        });
    }

    private static string RunId(BacktestResult result, string settingsJson)
    {
        string basis = string.Join('|', settingsJson, result.Request.Lots.ToString(Inv), string.Join(',', result.Underlyings.Select(u => u.Code)));
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(basis)))[..8].ToLowerInvariant();
        return string.Create(Inv, $"{result.Request.From:yyyyMMdd}_{result.Request.To:yyyyMMdd}_{string.Join('-', result.Underlyings.Select(u => u.Code))}_{hash}");
    }

    private static string Text(BacktestResult r, BacktestStatistics s, string runId, RupeeModel? rupee)
    {
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append('\n');

        int oneMinute = r.Trades.Count(t => t.Granularity == ExitGranularity.OneMinute);
        int fiveMinute = r.Trades.Count - oneMinute;
        OrbSettings cfg = r.Settings;

        Line("ORB backtest report");
        Line($"Run: {runId}");
        Line($"Data range: {r.Request.From:yyyy-MM-dd} to {r.Request.To:yyyy-MM-dd}");
        Line($"Underlyings: {string.Join(", ", r.Underlyings.Select(u => u.Code))}");
        Line($"Exits simulated on: 1-minute candles for {oneMinute} trade(s), 5-minute candles for {fiveMinute} trade(s)");
        if (fiveMinute > 0)
        {
            Line("  With 5-minute candles a stop and a target inside one candle count as a stop, so results are on the cautious side.");
        }

        Line();
        Line("Settings used");
        Line($"  Range candle: {cfg.RangeStart:HH:mm}-{cfg.RangeEnd:HH:mm}");
        Line($"  Confirmation: {cfg.ConfirmFiveMinCloses} consecutive 5-minute closes; 15-minute close {(cfg.AllowFifteenMinClose ? "also counts" : "does not count")}");
        Line($"  Entry cutoff: {cfg.EntryCutoff:HH:mm}; time exit: {cfg.TimeExit:HH:mm}");
        Line($"  Skip limit: R above {cfg.SkipRiskPercent.ToString(Inv)}% of entry; after a skip: {cfg.AfterSkip}");
        Line($"  Targets: {string.Join(", ", cfg.TargetMultiples.Select(m => m.ToString(Inv) + "R"))}; exit mode: {cfg.ExitMode}; lots: {r.Request.Lots}");
        Line($"  Tie-break: {cfg.TieBreak}; trades per day: {cfg.MaxTradesPerDay}");
        Line();

        int weekend = r.ExcludedDays.Count(d => d.Reason == ExcludedReason.Weekend);
        int holiday = r.ExcludedDays.Count(d => d.Reason == ExcludedReason.Holiday);
        List<ExcludedDay> noData = r.ExcludedDays.Where(d => d.Reason == ExcludedReason.NoData).ToList();
        Line("Days");
        Line($"  Evaluated: {r.DaysEvaluated}");
        Line($"  Excluded: {r.ExcludedDays.Count} (weekends {weekend}, holidays {holiday}, data gaps {noData.Count})");
        if (noData.Count > 0)
        {
            Line($"  Data-gap days: {string.Join(", ", noData.Select(d => d.Date.ToString("yyyy-MM-dd", Inv)))}");
        }

        foreach (string note in r.DataNotes)
        {
            Line($"  Note: {note}");
        }

        Line();
        int taken = r.Signals.Count(x => x.Outcome == SignalOutcome.Taken);
        int skipped = r.Signals.Count(x => x.Outcome == SignalOutcome.Skipped);
        int superseded = r.Signals.Count(x => x.Outcome == SignalOutcome.Superseded);
        Line("Signals");
        Line($"  Completed: {r.Signals.Count} (taken {taken}, skipped {skipped}, superseded {superseded})");
        foreach (IGrouping<SkipReason?, SignalRecord> group in r.Signals.Where(x => x.Outcome == SignalOutcome.Skipped).GroupBy(x => x.SkipReason).OrderBy(g => g.Key))
        {
            Line($"  Skipped for {group.Key}: {group.Count()}");
        }

        int rejected = r.Rejections.Sum(x => x.Value);
        Line($"  Candles rejected by the engine: {rejected}{(rejected > 0 ? " (" + string.Join(", ", r.Rejections.Select(x => $"{x.Key} {x.Value}")) + ")" : string.Empty)}");
        Line();

        Line("Trades");
        Line($"  Resolved: {s.Trades}; unresolved (candles ended before the time exit, left out of the statistics): {r.UnresolvedTrades.Count}");
        Line($"  T1 wins: {s.T1Exits}; stops: {s.Stops}; time exits: {s.TimeExits}; other exits: {s.OtherExits}");
        Line($"  Win rate: {BacktestStatistics.Percent(s.WinRate)} ({s.Wins} wins, {s.Losses} losses; a win ends above 0R)");
        Line($"  Average R: {R(s.AverageR)}; total R: {R(s.TotalR)}");
        Line($"  Maximum drawdown: {R(s.MaxDrawdownR)}R; longest losing streak: {s.LongestLosingStreak}");
        Line();

        Table(sb, "By month", s.ByMonth);
        Table(sb, "By weekday", s.ByWeekday);

        if (rupee is not null)
        {
            decimal total = r.Trades.Sum(t => Rupees(t, cfg.DefaultDelta, rupee));
            Line("Rupee estimate (ROUGH ESTIMATE, not a result)");
            Line($"  Assumes delta {cfg.DefaultDelta.ToString(Inv)}, lot size {rupee.LotSize}, cost {rupee.CostPerTrade.ToString(Inv)} per trade; ignores gamma, time decay, spreads and slippage.");
            Line($"  Estimated total: {Money(total)}; per trade: {Money(r.Trades.Count == 0 ? 0m : total / r.Trades.Count)}");
        }

        return sb.ToString();
    }

    private static void Table(StringBuilder sb, string title, IReadOnlyList<PeriodStats> rows)
    {
        sb.Append(title).Append('\n');
        if (rows.Count == 0)
        {
            sb.Append("  no trades\n\n");
            return;
        }

        foreach (PeriodStats row in rows)
        {
            sb.Append(Inv, $"  {row.Label,-8} trades {row.Trades,3}  wins {row.Wins,3}  total {R(row.TotalR),7}R\n");
        }

        sb.Append('\n');
    }

    private static decimal Rupees(BacktestTrade trade, decimal delta, RupeeModel model) =>
        (trade.ResultInR * trade.Signal.R * delta * model.LotSize * trade.Lots) - model.CostPerTrade;

    /// <summary>Formats a value rounded to two places, avoiding a negative zero.</summary>
    private static string R(decimal value) => Round(value, 2).ToString("0.00", Inv);

    private static string Money(decimal value) => "Rs " + Round(value, 0).ToString("0", Inv);

    private static decimal Round(decimal value, int places)
    {
        decimal rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
        return rounded == 0 ? 0m : rounded;
    }

    private static string TradesCsv(IReadOnlyList<BacktestTrade> trades)
    {
        var sb = new StringBuilder("date,underlying,direction,entry_time,entry,r_points,stop,t1,exit_reason,exit_time,exit_level,result_r,lots,exit_candles,triggers\n");
        foreach (BacktestTrade t in trades)
        {
            sb.Append(string.Join(
                ',',
                t.Date.ToString("yyyy-MM-dd", Inv),
                t.Signal.Underlying.Code,
                t.Signal.Direction,
                Time(t.Signal.CompletedAt),
                t.Signal.EntryLevel.ToString(Inv),
                t.Signal.R.ToString(Inv),
                t.Signal.Levels.Stop.ToString(Inv),
                t.Signal.Levels.T1.ToString(Inv),
                t.ExitReason,
                Time(t.ExitTime),
                t.ExitLevel.ToString(Inv),
                Round(t.ResultInR, 4).ToString("0.0000", Inv),
                t.Lots.ToString(Inv),
                t.Granularity == ExitGranularity.OneMinute ? "1m" : "5m",
                string.Join('|', t.Signal.Reasons))).Append('\n');
        }

        return sb.ToString();
    }

    private static string SignalsCsv(IReadOnlyList<SignalRecord> signals)
    {
        var sb = new StringBuilder("date,underlying,direction,completed_at,entry,r_points,stop,outcome,skip_reason,detail\n");
        foreach (SignalRecord s in signals)
        {
            sb.Append(string.Join(
                ',',
                s.Date.ToString("yyyy-MM-dd", Inv),
                s.Underlying.Code,
                s.Direction,
                Time(s.CompletedAt),
                s.Entry.ToString(Inv),
                s.R.ToString(Inv),
                s.Stop.ToString(Inv),
                s.Outcome,
                s.SkipReason?.ToString() ?? string.Empty,
                s.Detail.Replace(',', ';'))).Append('\n');
        }

        return sb.ToString();
    }

    private static string Time(DateTimeOffset time) => Ist.ToIst(time).ToString("yyyy-MM-dd'T'HH:mm:sszzz", Inv);
}
