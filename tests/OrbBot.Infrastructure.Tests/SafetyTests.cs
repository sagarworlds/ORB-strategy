using OrbBot.Infrastructure.Safety;

namespace OrbBot.Infrastructure.Tests;

/// <summary>The kill switch and keep-awake (spec section 5.3).</summary>
public sealed class SafetyTests : IDisposable
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public void The_kill_switch_is_off_until_triggered()
    {
        var kill = new StopFileKillSwitch(_folder.File("STOP"));

        Assert.False(kill.IsTriggered);
        kill.Trigger("test");
        Assert.True(kill.IsTriggered);
    }

    [Fact]
    public void A_command_trigger_can_be_reset()
    {
        var kill = new StopFileKillSwitch(_folder.File("STOP"));
        kill.Trigger("test");

        Assert.True(kill.Reset());
        Assert.False(kill.IsTriggered);
    }

    [Fact]
    public void A_STOP_file_triggers_it_and_only_the_owner_removing_the_file_resets_it()
    {
        string stop = _folder.File("STOP");
        var kill = new StopFileKillSwitch(stop);

        File.WriteAllText(stop, string.Empty);
        Assert.True(kill.IsTriggered);
        Assert.False(kill.Reset());       // the command cannot remove the owner's file
        Assert.True(kill.IsTriggered);

        File.Delete(stop);
        Assert.False(kill.IsTriggered);
        Assert.True(kill.Reset());
    }

    [Fact]
    public void Keep_awake_asks_Windows_to_stay_awake_and_lets_go_when_disposed_on_one_thread()
    {
        var calls = new List<(uint Flags, int Thread)>();
        var awake = new WindowsKeepAwake(flags =>
        {
            lock (calls)
            {
                calls.Add((flags, Environment.CurrentManagedThreadId));
            }

            return 0;
        });

        using (awake.Begin())
        {
            Assert.Equal([(Continuous | SystemRequired)], calls.Select(c => c.Flags));
        }

        Assert.Equal([Continuous | SystemRequired, Continuous], calls.Select(c => c.Flags));
        Assert.Single(calls.Select(c => c.Thread).Distinct());   // the setting belongs to the thread that made it
        Assert.NotEqual(Environment.CurrentManagedThreadId, calls[0].Thread);
    }

    [Fact]
    public void Where_nothing_is_needed_keep_awake_does_nothing_and_does_not_fail()
    {
        using (new NoKeepAwake().Begin())
        {
        }

        Assert.NotNull(WindowsKeepAwake.ForCurrentPlatform());
    }
}
