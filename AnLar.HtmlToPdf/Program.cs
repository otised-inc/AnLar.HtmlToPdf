using AnLar.HtmlToPdf.Security;
using AnLar.HtmlToPdf.Services;
using Microsoft.AspNetCore.Authentication;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
// Callers ship large HTML payloads (hundreds of KB of text) — accept
// Content-Encoding: gzip/br/deflate request bodies on all endpoints.
// Plain requests are untouched; the decompressed size is still enforced
// against MaxRequestBodySize, so this does not open a zip-bomb hole.
builder.Services.AddRequestDecompression();
// Singleton: AccessiblePdfGenerator holds no per-request state and the cached
// FontProvider should outlive a single request.
builder.Services.AddSingleton<AccessiblePdfGenerator>();

// API key authentication for the /v2 endpoints. Deliberately no fallback policy: the
// original endpoints must keep accepting anonymous requests until they are retired.
builder.Services.AddSingleton<ApiKeyStore>();
builder.Services.AddSingleton<RestrictedResourceRetrieverFactory>();
builder.Services
    .AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization();

var app = builder.Build();

// Pre-warm iText (CSS parser, font scan) on a background thread so the first
// real request doesn't pay the ~20s cold-start cost.
var generator = app.Services.GetRequiredService<AccessiblePdfGenerator>();
_ = Task.Run(generator.Warmup);

// Load the API clients now so configuration mistakes show up in the startup log.
app.Services.GetRequiredService<ApiKeyStore>();

app.UseMiddleware<RequestLoggingMiddleware>();
app.UseHttpsRedirection();
// Before decompression, so unauthenticated /v2 requests are rejected without reading the body.
app.UseAuthentication();
app.UseAuthorization();
app.UseRequestDecompression();
app.MapControllers();

app.Run();

// Exposes the implicit Program class to WebApplicationFactory-based integration tests.
public partial class Program { }
