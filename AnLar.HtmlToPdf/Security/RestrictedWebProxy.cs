using System.Net;

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>
    /// Applies a secure request's host rules to connections iText opens itself. iText loads CSS
    /// <c>@import</c> with its own downloader and ignores the configured retriever, but that
    /// downloader asks the default proxy about every request, redirects included. While no
    /// restriction is active (the anonymous endpoints) this only passes through to the
    /// original proxy.
    /// </summary>
    public sealed class RestrictedWebProxy : IWebProxy
    {
        // .NET refuses a proxy with an unknown scheme, so the request fails without connecting.
        private static readonly Uri Blocked = new("blocked://blocked");

        private static readonly AsyncLocal<RestrictedResourceRetriever?> Current = new();
        private static readonly Lock InstallLock = new();

        private readonly IWebProxy? _inner;

        private RestrictedWebProxy(IWebProxy? inner) => _inner = inner;

        public ICredentials? Credentials
        {
            get => _inner?.Credentials;
            set { if (_inner != null) _inner.Credentials = value; }
        }

        /// <summary>Puts the guard in front of the process-wide default proxy. Safe to call repeatedly.</summary>
        public static void Install()
        {
            lock (InstallLock)
            {
                if (WebRequest.DefaultWebProxy is not RestrictedWebProxy)
                    WebRequest.DefaultWebProxy = new RestrictedWebProxy(WebRequest.DefaultWebProxy);
            }
        }

        /// <summary>Applies <paramref name="retriever"/>'s rules to the current execution flow until disposed.</summary>
        public static IDisposable Restrict(RestrictedResourceRetriever retriever)
        {
            var previous = Current.Value;
            Current.Value = retriever;
            return new Restriction(previous);
        }

        public Uri? GetProxy(Uri destination) =>
            Current.Value is { } retriever && !retriever.CheckAllowed(destination)
                ? Blocked
                : _inner?.GetProxy(destination);

        public bool IsBypassed(Uri host) =>
            Current.Value == null && (_inner == null || _inner.IsBypassed(host));

        private sealed class Restriction(RestrictedResourceRetriever? previous) : IDisposable
        {
            public void Dispose() => Current.Value = previous;
        }
    }
}
