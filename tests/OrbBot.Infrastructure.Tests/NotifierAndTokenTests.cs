using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using OrbBot.Core.Ports;
using OrbBot.Infrastructure.Notifications;
using OrbBot.Infrastructure.Security;

namespace OrbBot.Infrastructure.Tests;

/// <summary>Console and composite notifiers, and the encrypted token store.</summary>
public sealed class NotifierAndTokenTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private sealed class Failing : INotifier
    {
        public Task SendAsync(Notification message, CancellationToken ct) => throw new NotificationException("down");
    }

    private sealed class Recording : INotifier
    {
        public List<string> Texts { get; } = [];

        public Task SendAsync(Notification message, CancellationToken ct)
        {
            Texts.Add(message.Text);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_console_notifier_prints_time_kind_and_indented_lines()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 4, 10, 3, TimeSpan.Zero));   // 09:40:03 IST
        var writer = new StringWriter();

        await new ConsoleNotifier(writer, clock).SendAsync(new Notification(NotificationKind.Signal, "line one\nline two"), CancellationToken.None);

        Assert.Equal("[09:40:03] Signal      line one\n         line two\n", writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_composite_delivers_to_every_channel()
    {
        var a = new Recording();
        var b = new Recording();

        await new CompositeNotifier([a, b]).SendAsync(new Notification(NotificationKind.Info, "hi"), CancellationToken.None);

        Assert.Equal(["hi"], a.Texts);
        Assert.Equal(["hi"], b.Texts);
    }

    [Fact]
    public async Task The_composite_succeeds_if_any_channel_delivered()
    {
        var console = new Recording();

        await new CompositeNotifier([new Failing(), console]).SendAsync(new Notification(NotificationKind.Info, "hi"), CancellationToken.None);

        Assert.Equal(["hi"], console.Texts);
    }

    [Fact]
    public async Task The_composite_fails_only_when_every_channel_failed()
    {
        await Assert.ThrowsAsync<NotificationException>(() =>
            new CompositeNotifier([new Failing(), new Failing()]).SendAsync(new Notification(NotificationKind.Info, "hi"), CancellationToken.None));
    }

    [Fact]
    public void A_composite_needs_a_channel()
    {
        Assert.Throws<ArgumentException>(() => new CompositeNotifier([]));
    }

    private DataProtectionTokenStore Store() =>
        new(_folder.File("keys"), _folder.File("tokens"), NullLogger<DataProtectionTokenStore>.Instance);

    [Fact]
    public async Task A_token_round_trips_and_is_never_on_disk_in_plain_text()
    {
        const string secret = "tok-VERY-SECRET-0123456789";
        await Store().SaveAsync("Fyers", new StoredToken(secret, new DateOnly(2026, 12, 22)), CancellationToken.None);

        StoredToken? back = await Store().GetAsync("Fyers", CancellationToken.None);

        Assert.Equal(secret, back!.AccessToken);
        Assert.Equal(new DateOnly(2026, 12, 22), back.IssuedOn);
        foreach (string file in Directory.GetFiles(_folder.Path, "*.token", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(secret, await File.ReadAllTextAsync(file), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task No_stored_token_reads_as_none()
    {
        Assert.Null(await Store().GetAsync("Fyers", CancellationToken.None));
    }

    [Fact]
    public async Task A_token_file_that_cannot_be_decrypted_reads_as_none_instead_of_failing()
    {
        await Store().SaveAsync("Fyers", new StoredToken("abc", new DateOnly(2026, 12, 22)), CancellationToken.None);
        await File.WriteAllTextAsync(_folder.File("tokens/fyers.token"), "garbage");

        Assert.Null(await Store().GetAsync("Fyers", CancellationToken.None));
    }

    [Fact]
    public async Task A_token_made_with_other_keys_reads_as_none()
    {
        await Store().SaveAsync("Fyers", new StoredToken("abc", new DateOnly(2026, 12, 22)), CancellationToken.None);
        Directory.Delete(_folder.File("keys"), recursive: true);

        Assert.Null(await Store().GetAsync("Fyers", CancellationToken.None));
    }

    [Fact]
    public async Task Providers_are_kept_apart_and_names_cannot_escape_the_folder()
    {
        DataProtectionTokenStore store = Store();
        await store.SaveAsync("Fyers", new StoredToken("one", new DateOnly(2026, 12, 22)), CancellationToken.None);
        await store.SaveAsync("../../evil", new StoredToken("two", new DateOnly(2026, 12, 22)), CancellationToken.None);

        Assert.Equal("one", (await store.GetAsync("Fyers", CancellationToken.None))!.AccessToken);
        Assert.Equal("two", (await store.GetAsync("../../evil", CancellationToken.None))!.AccessToken);
        Assert.Equal(2, Directory.GetFiles(_folder.File("tokens")).Length);
    }

    [Fact]
    public void A_stored_token_never_prints_its_secret()
    {
        Assert.DoesNotContain("abc123", new StoredToken("abc123", new DateOnly(2026, 12, 22)).ToString(), StringComparison.Ordinal);
    }
}
