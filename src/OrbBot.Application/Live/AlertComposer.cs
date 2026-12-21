using System.Globalization;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;
using OrbBot.Core.Time;

namespace OrbBot.Application.Live;

/// <summary>
/// Composes the plain-text messages of spec section 7.1. Pure: the same inputs give the same text. Provider names come
/// from the caller, which gets them from the configured adapters, never from code.
/// </summary>
public static class AlertComposer
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Formats a day as <c>Tue 22 Dec</c>.</summary>
    /// <param name="date">The date.</param>
    /// <returns>The short form.</returns>
    public static string Day(DateOnly date) => date.ToString("ddd d MMM", Inv);

    /// <summary>Formats a result in R as <c>+1.0R</c>, <c>−1.0R</c> (a true minus sign) or <c>0.0R</c>.</summary>
    /// <param name="r">The result in R.</param>
    /// <returns>The text.</returns>
    public static string R(decimal r)
    {
        decimal rounded = Math.Round(r, 1, MidpointRounding.AwayFromZero);
        string number = Math.Abs(rounded).ToString("0.0", Inv) + "R";
        return rounded > 0 ? "+" + number : rounded < 0 ? "−" + number : number;
    }

    /// <summary>The startup message.</summary>
    /// <param name="date">Today.</param>
    /// <param name="dataProvider">The data adapter's name.</param>
    /// <param name="orders">The orders label, such as <c>off</c>.</param>
    /// <param name="watched">The underlying codes being watched.</param>
    /// <returns>The text.</returns>
    public static string Startup(DateOnly date, string dataProvider, string orders, IEnumerable<string> watched) =>
        $"ORB bot started · {Day(date)} · data: {dataProvider} · orders: {orders}\nWatching {string.Join(", ", watched)}";

    /// <summary>The login-needed message.</summary>
    /// <param name="provider">The broker's name.</param>
    /// <param name="loginUrl">Where to log in.</param>
    /// <returns>The text.</returns>
    public static string LoginNeeded(string provider, Uri loginUrl) => $"{provider} login needed for today: {loginUrl}";

    /// <summary>The range message sent when the range candle closes.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="range">The range.</param>
    /// <param name="settings">Settings, for the range times and skip limit.</param>
    /// <returns>The text.</returns>
    public static string Range(Underlying underlying, OpeningRange range, OrbSettings settings)
    {
        // The limit depends on the entry level, which is not known yet; the range high is a close stand-in for "about".
        decimal approximateLimit = range.High * settings.SkipRiskPercent / 100m;
        return $"{underlying.Code} range {settings.RangeStart:HH:mm}–{settings.RangeEnd:HH:mm}: H {IndianNumber.Level(range.High)} · L {IndianNumber.Level(range.Low)} · M {IndianNumber.Level(range.Mid)} ({IndianNumber.Level(range.Width)} pts)\n"
             + $"Skip limit: R above {settings.SkipRiskPercent.ToString(Inv)}% of entry (about {IndianNumber.Format(approximateLimit)} pts)";
    }

    /// <summary>The signal message.</summary>
    /// <param name="signal">The signal.</param>
    /// <param name="settings">Settings.</param>
    /// <param name="option">The option plan; may say the option is unavailable.</param>
    /// <returns>The text.</returns>
    public static string Signal(Signal signal, OrbSettings settings, OptionPlan option)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(option);

        bool up = signal.Direction == Direction.Upside;
        string right = up ? "CE" : "PE";
        string edge = up ? "H" : "L";
        string side = up ? "above" : "below";

        var lines = new List<string>
        {
            $"{signal.Underlying.Code} · BUY {right} · {(up ? "upside" : "downside")} break",
            $"Confirmed {Ist.TimeOf(signal.CompletedAt):HH:mm} ({Confirmation(signal, settings, edge, side)})",
            $"Entry {IndianNumber.Level(signal.EntryLevel)} · R {IndianNumber.Level(signal.R)}",
            $"SL {IndianNumber.Level(signal.Levels.Stop)} · T1 {IndianNumber.Level(signal.Levels.T1)} · T2 {IndianNumber.Level(signal.Levels.T2)} · T3 {IndianNumber.Level(signal.Levels.T3)}",
        };

        if (option.Option is { } contract && option.Estimates is { } estimates)
        {
            lines.Add($"Option: {signal.Underlying.Code} {Strike(contract)} {right} · exp {contract.Expiry!.Value.ToString("d MMM", Inv)} · LTP {IndianNumber.Format(estimates.OptionLtp, 2)}");
            lines.Add($"Premium est. (Δ {estimates.Delta.ToString("0.00", Inv)}{(estimates.DeltaIsDefault ? " default" : string.Empty)}): SL ~{IndianNumber.Format(estimates.AtStop, 2)} · T1 ~{IndianNumber.Format(estimates.AtTargets[0], 2)}");
        }
        else if (option.Option is { } selected)
        {
            lines.Add($"Option: {signal.Underlying.Code} {Strike(selected)} {right} · exp {selected.Expiry!.Value.ToString("d MMM", Inv)} · price unavailable ({option.Unavailable}); trade the index levels above");
        }
        else
        {
            lines.Add($"Option: could not be selected ({option.Unavailable}); trade the index levels above");
        }

        lines.Add(settings.ExitMode == ExitMode.BookAtT1 ? "Book at T1." : "Book half at T1 and move the stop to entry; hold the rest to T3.");
        return string.Join('\n', lines);
    }

    /// <summary>The message for one exit or part-exit.</summary>
    /// <param name="signal">The signal that was traded.</param>
    /// <param name="fill">The exit.</param>
    /// <param name="closed">True when this exit closed the whole trade.</param>
    /// <param name="optionLtp">The option's price at that moment, when known.</param>
    /// <returns>The text.</returns>
    public static string Exit(Signal signal, ExitFill fill, bool closed, decimal? optionLtp)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(fill);

        string code = signal.Underlying.Code;
        string level = IndianNumber.Level(fill.Level);
        string time = Ist.TimeOf(fill.Time).ToString("HH:mm", Inv);
        string result = R(fill.ResultInR);
        string ltp = optionLtp is { } v ? $" · option LTP {IndianNumber.Format(v, 2)}" : string.Empty;

        return fill.Reason switch
        {
            ExitReason.Stop => $"{code} stop hit at {level} ({time}) · {result}{(closed ? " · done for today" : string.Empty)}",
            ExitReason.T1 when closed => $"{code} T1 hit at {level} ({time}) · {result}{ltp} · book now",
            ExitReason.T1 => $"{code} T1 hit at {level} ({time}) · {result} on half{ltp} · book half, stop moved to entry",
            ExitReason.T2 => $"{code} T2 hit at {level} ({time}) · {result}{ltp}",
            ExitReason.T3 => $"{code} T3 hit at {level} ({time}) · {result}{ltp} · book the rest",
            ExitReason.Time => $"{code} time exit {time} at {level} · {result}",
            ExitReason.KillSwitch => $"{code} exit by kill switch at {level} ({time}) · {result}",
            _ => $"{code} manual exit at {level} ({time}) · {result}",
        };
    }

    /// <summary>The message when T2 moves the stop (Runners mode).</summary>
    /// <param name="signal">The signal that was traded.</param>
    /// <param name="reachedLevel">The index level at which T2 was reached.</param>
    /// <param name="time">When T2 was reached.</param>
    /// <param name="newStop">The new stop level, which is T1.</param>
    /// <returns>The text.</returns>
    public static string StopMoved(Signal signal, decimal reachedLevel, DateTimeOffset time, decimal newStop)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return $"{signal.Underlying.Code} T2 reached at {IndianNumber.Level(reachedLevel)} ({Ist.TimeOf(time):HH:mm}) · stop moved to T1 ({IndianNumber.Level(newStop)})";
    }

    /// <summary>The no-trade message.</summary>
    /// <param name="cutoff">The entry cutoff.</param>
    /// <param name="halted">True when the kill switch was on at the cutoff.</param>
    /// <returns>The text.</returns>
    public static string NoTrade(TimeOnly cutoff, bool halted) =>
        halted ? $"{cutoff:HH:mm} · kill switch was on, no entries today" : $"{cutoff:HH:mm} · no signal today";

    /// <summary>The end-of-day summary.</summary>
    /// <param name="date">Today.</param>
    /// <param name="trade">Today's closed trade, if any.</param>
    /// <param name="missedSignal">True when a signal was missed because the bot was not ready.</param>
    /// <param name="month">The month's results so far, including today.</param>
    /// <returns>The text.</returns>
    public static string Summary(DateOnly date, ClosedTrade? trade, bool missedSignal, MonthSummary month)
    {
        ArgumentNullException.ThrowIfNull(month);
        string today = trade is { } t
            ? $"{Day(date)} · 1 trade · {t.Underlying} {(t.Direction == Direction.Upside ? "CE" : "PE")} · {R(t.ResultInR)} ({t.FinalReason})"
            : missedSignal ? $"{Day(date)} · no trade (a signal was missed: the bot was not ready)" : $"{Day(date)} · no trade";
        return $"{today}\nMonth so far: {month.Trades} {(month.Trades == 1 ? "trade" : "trades")} · {month.Wins} W / {month.Losses} L · {R(month.TotalR)}";
    }

    /// <summary>The late-candle warning.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="closeTime">The close time of the candle that did not arrive.</param>
    /// <returns>The text.</returns>
    public static string CandleLate(Underlying underlying, DateTimeOffset closeTime) =>
        $"{underlying.Code} {Ist.TimeOf(closeTime):HH:mm} candle late, check skipped";

    /// <summary>The stale price warning.</summary>
    /// <param name="after">How long without a price.</param>
    /// <returns>The text.</returns>
    public static string StaleFeed(TimeSpan after) =>
        $"Price feed stale for {(int)after.TotalSeconds} s during an open trade · watch it manually";

    /// <summary>The missed-signal message (spec section 3.7: alert, no entry, day over).</summary>
    /// <param name="signal">The signal that completed too early for the bot.</param>
    /// <returns>The text.</returns>
    public static string Missed(Signal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return $"{signal.Underlying.Code} {(signal.Direction == Direction.Upside ? "upside" : "downside")} signal completed at {Ist.TimeOf(signal.CompletedAt):HH:mm} before the bot was ready · missed, no entry today";
    }

    /// <summary>Strikes are written plainly, as the exchange lists them (25850), without digit grouping.</summary>
    private static string Strike(InstrumentRef option) => option.Strike!.Value.ToString("0.##", Inv);

    private static string Confirmation(Signal signal, OrbSettings settings, string edge, string side)
    {
        var parts = new List<string>();
        if (signal.Reasons.Contains(TriggerReason.FiveMinuteConfirmation))
        {
            parts.Add($"{settings.ConfirmFiveMinCloses} × 5-min closes {side} {edge}");
        }

        if (signal.Reasons.Contains(TriggerReason.FifteenMinuteClose))
        {
            parts.Add($"15-min close {side} {edge}");
        }

        return string.Join(" and ", parts);
    }
}
