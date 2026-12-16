using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>Authenticates a calling system by the key in its <c>X-Api-Key</c> header.</summary>
    public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "ApiKey";
        public const string HeaderName = "X-Api-Key";

        private readonly ApiKeyStore _keys;

        public ApiKeyAuthenticationHandler(
            IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder,
            ApiKeyStore keys)
            : base(options, logger, encoder)
        {
            _keys = keys;
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(HeaderName, out var values))
                return Task.FromResult(AuthenticateResult.NoResult());

            var client = values.Count == 1 && !string.IsNullOrEmpty(values[0])
                ? _keys.FindClient(values[0]!)
                : null;
            if (client == null)
                return Task.FromResult(AuthenticateResult.Fail("The API key is not valid."));

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, client)], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }

        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            // Same answer for a missing and a wrong key.
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = SchemeName;
            await Response.WriteAsJsonAsync(
                new { error = $"A valid API key is required in the {HeaderName} header." }, Context.RequestAborted);
        }
    }
}
