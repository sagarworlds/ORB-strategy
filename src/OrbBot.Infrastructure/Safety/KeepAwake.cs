using System.Runtime.InteropServices;
using OrbBot.Core.Ports;

namespace OrbBot.Infrastructure.Safety;

/// <summary>Does nothing: used where the platform needs no help staying awake.</summary>
public sealed class NoKeepAwake : IKeepAwake
{
    /// <inheritdoc />
    public IDisposable Begin() => new Scope();

    private sealed class Scope : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Keeps Windows from sleeping while the bot runs, through <c>SetThreadExecutionState</c> (spec section 5.3). The setting
/// belongs to the thread that made the call and ends when that thread ends, so a dedicated thread holds it for the
/// whole scope instead of whichever async thread happens to be running.
/// </summary>
public sealed partial class WindowsKeepAwake : IKeepAwake
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private readonly Func<uint, uint> _setThreadExecutionState;

    /// <summary>Creates the keep-awake with the real Windows call.</summary>
    public WindowsKeepAwake()
        : this(SetThreadExecutionState)
    {
    }

    /// <summary>Creates the keep-awake with a replacement for the Windows call, so tests can check what is requested.</summary>
    /// <param name="setThreadExecutionState">Called with the execution-state flags; returns the previous flags.</param>
    public WindowsKeepAwake(Func<uint, uint> setThreadExecutionState)
    {
        ArgumentNullException.ThrowIfNull(setThreadExecutionState);
        _setThreadExecutionState = setThreadExecutionState;
    }

    /// <summary>Picks the right implementation for the machine the bot is running on.</summary>
    /// <returns>Windows keep-awake on Windows; otherwise one that does nothing.</returns>
    public static IKeepAwake ForCurrentPlatform() => OperatingSystem.IsWindows() ? new WindowsKeepAwake() : new NoKeepAwake();

    /// <inheritdoc />
    public IDisposable Begin() => new Scope(_setThreadExecutionState);

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);

    private sealed class Scope : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private readonly Thread _holder;

        public Scope(Func<uint, uint> setState)
        {
            using var started = new ManualResetEventSlim(false);
            _holder = new Thread(() =>
            {
                setState(EsContinuous | EsSystemRequired);
                started.Set();
                _release.Wait();
                setState(EsContinuous);
            })
            {
                IsBackground = true,
                Name = "orbbot-keep-awake",
            };
            _holder.Start();
            started.Wait();
        }

        public void Dispose()
        {
            _release.Set();
            _holder.Join();
            _release.Dispose();
        }
    }
}
