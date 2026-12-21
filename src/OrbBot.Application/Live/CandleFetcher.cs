using Microsoft.Extensions.Logging;
using OrbBot.Core.Domain;
using OrbBot.Core.Ports;
using OrbBot.Core.Time;

namespace OrbBot.Application.Live;

/// <summary>How a request for one candle ended.</summary>
public enum FetchOutcome
{
    /// <summary>The closed candle was received.</summary>
    Found,

    /// <summary>It did not arrive within the retry window, so this check is skipped (spec section 5.2).</summary>
    Late,

    /// <summary>The broker session needs a login before data can be read.</summary>
    LoginRequired,
}

/// <summary>The result of fetching one candle.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="Candle">The candle, when found.</param>
public sealed record CandleFetch(FetchOutcome Outcome, Candle? Candle);

/// <summary>
/// Fetches closed candles with the timing rules of spec section 5.2: ask a few seconds after the close, retry every two
/// seconds for up to thirty, then give up on that check. A candle that has not closed yet is never used.
/// </summary>
public sealed class CandleFetcher
{
    private readonly ICandleSource _source;
    private readonly TimeProvider _clock;
    private readonly LiveOptions _options;
    private readonly FailureTracker _failures;
    private readonly ILogger<CandleFetcher> _logger;

    /// <summary>Creates the fetcher.</summary>
    /// <param name="source">The candle source.</param>
    /// <param name="clock">The clock.</param>
    /// <param name="options">Timing settings.</param>
    /// <param name="failures">Counts failures in a row.</param>
    /// <param name="logger">Logger.</param>
    public CandleFetcher(ICandleSource source, TimeProvider clock, LiveOptions options, FailureTracker failures, ILogger<CandleFetcher> logger)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(logger);
        _source = source;
        _clock = clock;
        _options = options;
        _failures = failures;
        _logger = logger;
    }

    /// <summary>Fetches one candle that should have closed, retrying until it appears or the window ends.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="interval">The candle length.</param>
    /// <param name="start">The candle's start time.</param>
    /// <param name="day">The trading date, for alerts.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Found, late or login required.</returns>
    public async Task<CandleFetch> FetchAsync(Underlying underlying, CandleInterval interval, DateTimeOffset start, DateOnly day, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(underlying);
        DateTimeOffset deadline = _clock.GetUtcNow() + _options.CandleRetryWindow;
        DateTimeOffset closeTime = start + interval.Length();

        while (true)
        {
            try
            {
                IReadOnlyList<Candle> candles = await _source.GetCandlesAsync(InstrumentRef.Spot(underlying), interval, start, closeTime, ct).ConfigureAwait(false);
                _failures.RecordSuccess();

                // Only a candle whose close time has passed may be used; a forming candle never is.
                Candle? found = candles.FirstOrDefault(c => c.Start == start && c.CloseTime <= _clock.GetUtcNow());
                if (found is not null)
                {
                    return new CandleFetch(FetchOutcome.Found, found);
                }
            }
            catch (MarketDataException ex) when (ex.Failure == MarketDataFailure.LoginRequired)
            {
                return new CandleFetch(FetchOutcome.LoginRequired, null);
            }
            catch (MarketDataException ex)
            {
                string code = underlying.Code;
                _logger.LogWarning(ex, "Candle request for {Underlying} {Interval} starting {Start} failed ({Failure})", code, interval, Ist.ToIst(start), ex.Failure);
                await _failures.RecordFailureAsync(day, "Candle data", ex.Message, ct).ConfigureAwait(false);
            }

            DateTimeOffset now = _clock.GetUtcNow();
            if (now >= deadline)
            {
                return new CandleFetch(FetchOutcome.Late, null);
            }

            TimeSpan wait = deadline - now < _options.CandleRetryInterval ? deadline - now : _options.CandleRetryInterval;
            await _clock.DelayAsync(wait, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Fetches every closed 5- and 15-minute candle of a day up to a moment, for catching up after a start or restart.</summary>
    /// <param name="underlying">The underlying.</param>
    /// <param name="day">The trading date.</param>
    /// <param name="closedUpTo">Only candles that closed at or before this are returned.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The candles.</returns>
    /// <exception cref="MarketDataException">The source failed; the caller decides whether to retry.</exception>
    public async Task<IReadOnlyList<Candle>> FetchSinceOpenAsync(Underlying underlying, DateOnly day, DateTimeOffset closedUpTo, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(underlying);
        DateTimeOffset dayStart = Ist.At(day, TimeOnly.MinValue);
        var all = new List<Candle>();
        foreach (CandleInterval interval in new[] { CandleInterval.FifteenMinutes, CandleInterval.FiveMinutes })
        {
            IReadOnlyList<Candle> candles = await _source.GetCandlesAsync(InstrumentRef.Spot(underlying), interval, dayStart, closedUpTo, ct).ConfigureAwait(false);
            all.AddRange(candles.Where(c => c.CloseTime <= closedUpTo));
        }

        _failures.RecordSuccess();
        return all;
    }
}
