using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using OrbBot.Core.Ports;

namespace OrbBot.Infrastructure.Security;

/// <summary>
/// Keeps the day's broker access token encrypted with the .NET Data Protection API, never in plain text (spec section 4.5).
/// The key ring lives in its own folder (git-ignored); on Windows the keys are themselves encrypted for the signed-in user.
/// A token that cannot be decrypted is treated as missing, so the bot asks for a fresh login instead of guessing.
/// </summary>
public sealed class DataProtectionTokenStore : IAccessTokenStore
{
    private const string Purpose = "OrbBot.AccessToken.v1";

    private readonly IDataProtector _protector;
    private readonly string _directory;
    private readonly ILogger<DataProtectionTokenStore> _logger;

    /// <summary>Creates the store.</summary>
    /// <param name="keyDirectory">Where the Data Protection key ring is kept.</param>
    /// <param name="tokenDirectory">Where the encrypted token files are kept.</param>
    /// <param name="logger">Logger.</param>
    public DataProtectionTokenStore(string keyDirectory, string tokenDirectory, ILogger<DataProtectionTokenStore> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenDirectory);
        ArgumentNullException.ThrowIfNull(logger);

        IDataProtectionProvider provider = DataProtectionProvider.Create(
            new DirectoryInfo(keyDirectory),
            builder =>
            {
                builder.SetApplicationName("OrbBot");
                if (OperatingSystem.IsWindows())
                {
                    builder.ProtectKeysWithDpapi();
                }
            });
        _protector = provider.CreateProtector(Purpose);
        _directory = tokenDirectory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<StoredToken?> GetAsync(string provider, CancellationToken ct)
    {
        string path = PathFor(provider);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string protectedText = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            string json = _protector.Unprotect(protectedText);
            Stored? stored = JsonSerializer.Deserialize<Stored>(json);
            return stored is null || string.IsNullOrWhiteSpace(stored.Token)
                ? null
                : new StoredToken(stored.Token, DateOnly.ParseExact(stored.IssuedOn, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or IOException)
        {
            // Not an error to stop on: a token we cannot read is a token we do not have, so the owner logs in again.
            _logger.LogWarning(ex, "The stored {Provider} token could not be read and will be ignored", provider);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(string provider, StoredToken token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(token);
        string path = PathFor(provider);
        string json = JsonSerializer.Serialize(new Stored(token.AccessToken, token.IssuedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        try
        {
            Directory.CreateDirectory(_directory);
            await File.WriteAllTextAsync(path, _protector.Protect(json), Encoding.ASCII, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Cannot store the {provider} token in '{_directory}': {ex.Message}", ex);
        }
    }

    private string PathFor(string provider)
    {
        // The provider name becomes part of a file name, so only plain letters and digits are kept.
        string safe = new(provider.Where(char.IsAsciiLetterOrDigit).ToArray());
        if (safe.Length == 0)
        {
            throw new ArgumentException("The provider name has no usable characters.", nameof(provider));
        }

        return Path.Combine(_directory, safe.ToLowerInvariant() + ".token");
    }

    private sealed record Stored(string Token, string IssuedOn);
}
