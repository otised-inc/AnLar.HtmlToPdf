using iText.StyledXmlParser.Resolver.Resource;

// iText marks this interface obsolete, but it is the only one pdfHTML 6.3 accepts.
#pragma warning disable CS0618

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>Creates the per-request resource retriever used by the secure endpoints.</summary>
    public sealed class RestrictedResourceRetrieverFactory : IDisposable
    {
        public const string AllowedHostsSetting = "ResourceFetching:AllowedHosts";

        private const int MaxResourceBytes = 10 * 1024 * 1024;

        private readonly HashSet<string> _allowedHosts;
        private readonly ILogger<RestrictedResourceRetriever> _logger;

        // Redirects are off so an allowed host cannot forward the request to an internal address.
        private readonly HttpClient _httpClient = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = MaxResourceBytes,
        };

        public RestrictedResourceRetrieverFactory(
            IConfiguration configuration, ILogger<RestrictedResourceRetriever> logger)
        {
            RestrictedWebProxy.Install();

            _logger = logger;
            _allowedHosts = configuration.GetSection(AllowedHostsSetting).GetChildren()
                .Select(h => h.Value?.Trim())
                .Where(h => !string.IsNullOrEmpty(h))
                .ToHashSet(StringComparer.OrdinalIgnoreCase)!;
        }

        public RestrictedResourceRetriever Create(string client, CancellationToken cancellationToken) =>
            new RestrictedResourceRetriever(_httpClient, _allowedHosts, client, _logger, cancellationToken);

        public void Dispose() => _httpClient.Dispose();
    }

    /// <summary>
    /// Limits what request HTML can make the server load to HTTPS URLs on configured hosts.
    /// Embedded <c>data:</c> images never reach a retriever, so they always work. A blocked resource is left out of the document, as a missing one is.
    /// </summary>
    public sealed class RestrictedResourceRetriever : IResourceRetriever
    {
        private readonly HttpClient _httpClient;
        private readonly IReadOnlySet<string> _allowedHosts;
        private readonly string _client;
        private readonly ILogger _logger;
        private readonly CancellationToken _cancellationToken;
        private readonly HashSet<string> _reported = [];

        internal RestrictedResourceRetriever(
            HttpClient httpClient, IReadOnlySet<string> allowedHosts, string client,
            ILogger logger, CancellationToken cancellationToken)
        {
            _httpClient = httpClient;
            _allowedHosts = allowedHosts;
            _client = client;
            _logger = logger;
            _cancellationToken = cancellationToken;
        }

        public Stream? GetInputStreamByUrl(Uri url)
        {
            var bytes = GetByteArrayByUrl(url);
            return bytes == null ? null : new MemoryStream(bytes, writable: false);
        }

        public byte[]? GetByteArrayByUrl(Uri url)
        {
            if (!CheckAllowed(url))
                return null;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = _httpClient.Send(request, _cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    Report(url, $"the host returned {(int)response.StatusCode}");
                    return null;
                }

                using var content = response.Content.ReadAsStream(_cancellationToken);
                using var buffer = new MemoryStream();
                content.CopyTo(buffer);
                return buffer.ToArray();
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                || (ex is OperationCanceledException && !_cancellationToken.IsCancellationRequested))
            {
                Report(url, $"the download failed ({ex.GetType().Name})");
                return null;
            }
        }

        /// <summary>Whether <paramref name="url"/> may be loaded. Logs it when it may not.</summary>
        internal bool CheckAllowed(Uri url)
        {
            if (url.IsAbsoluteUri
                && url.Scheme == Uri.UriSchemeHttps
                && url.IsDefaultPort
                && _allowedHosts.Contains(url.IdnHost))
                return true;

            Report(url, "it is not an HTTPS URL on an allowed host");
            return false;
        }

        // Scheme and host only: paths and query strings can carry access tokens or personal data.
        private void Report(Uri url, string reason)
        {
            var source = url.IsAbsoluteUri ? $"{url.Scheme}://{url.IdnHost}" : "(relative URL)";
            if (_reported.Add(source + reason))
                _logger.LogWarning("Resource from {Source} left out of a document for {Client}: {Reason}.", source, _client, reason);
        }
    }
}
