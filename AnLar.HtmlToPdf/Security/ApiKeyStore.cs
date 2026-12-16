using System.Security.Cryptography;
using System.Text;

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>
    /// The calling systems allowed to use the secure endpoints, read once at startup from
    /// <c>ApiClients:{client}:KeyHashes:{n}</c>. Only SHA-256 hashes are configured here;
    /// the keys themselves are held by the callers. A client may have several hashes so a
    /// key can be rotated without downtime.
    /// </summary>
    /// <remarks>
    /// Bad configuration is logged and skipped, never thrown: the anonymous endpoints run in
    /// the same process, and a mistyped hash must not stop it from starting.
    /// A fast hash is appropriate because keys are 256 random bits, not passwords.
    /// </remarks>
    public sealed class ApiKeyStore
    {
        public const string ConfigurationSection = "ApiClients";

        private readonly List<(string Client, byte[] Hash)> _keys = [];

        public ApiKeyStore(IConfiguration configuration, ILogger<ApiKeyStore> logger)
        {
            foreach (var client in configuration.GetSection(ConfigurationSection).GetChildren())
            {
                int added = 0;
                foreach (var entry in client.GetSection("KeyHashes").GetChildren())
                {
                    // Log the setting's path, never its value: someone may have pasted the key itself.
                    if (!TryParseHash(entry.Value, out var hash))
                        logger.LogError("Ignoring {Setting}: it is not a SHA-256 hash (64 hex characters).", entry.Path);
                    else if (_keys.Any(k => k.Client != client.Key && k.Hash.AsSpan().SequenceEqual(hash)))
                        logger.LogError("Ignoring {Setting}: another client already uses this key.", entry.Path);
                    else
                    {
                        _keys.Add((client.Key, hash));
                        added++;
                    }
                }

                if (added == 0)
                    logger.LogError("API client {Client} has no usable key hashes and cannot authenticate.", client.Key);
                else
                    logger.LogInformation("API client {Client} loaded with {Count} key(s).", client.Key, added);
            }

            if (_keys.Count == 0)
                logger.LogWarning("No API clients are configured. The secure endpoints will reject every request.");
        }

        /// <summary>Returns the client that owns <paramref name="apiKey"/>, or null if none does.</summary>
        public string? FindClient(string apiKey)
        {
            var presented = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));

            // Check every entry so timing does not reveal which one matched.
            string? match = null;
            foreach (var (client, hash) in _keys)
            {
                if (CryptographicOperations.FixedTimeEquals(presented, hash))
                    match = client;
            }
            return match;
        }

        private static bool TryParseHash(string? value, out byte[] hash)
        {
            hash = [];
            value = value?.Trim();
            if (value is not { Length: SHA256.HashSizeInBytes * 2 } || !value.All(char.IsAsciiHexDigit))
                return false;
            hash = Convert.FromHexString(value);
            return true;
        }
    }
}
