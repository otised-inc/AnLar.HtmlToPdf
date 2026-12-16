using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using AnLar.HtmlToPdf.Security;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace AnLar.HtmlToPdf.Tests
{
    /// <summary>
    /// The /v2 endpoints require an API key; the original endpoints must keep working without
    /// one until every calling system has moved.
    /// </summary>
    public class SecureEndpointTests : IClassFixture<WebApplicationFactory<Program>>
    {
        private const string Key = "pdfk_test-primary";
        private const string RotationKey = "pdfk_test-rotation";

        private static readonly string[] LegacyRoutes = ["/pdf", "/pdf/images", "/pdf/images/stream"];

        public static TheoryData<string> Legacy => [.. LegacyRoutes];
        public static TheoryData<string> Secure => [.. LegacyRoutes.Select(r => "/v2" + r)];

        private readonly WebApplicationFactory<Program> _unconfigured;

        public SecureEndpointTests(WebApplicationFactory<Program> factory) => _unconfigured = factory;

        private static string Hash(string key) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

        private WebApplicationFactory<Program> Configure(params (string Name, string Value)[] settings) =>
            _unconfigured.WithWebHostBuilder(b =>
            {
                foreach (var (name, value) in settings)
                    b.UseSetting(name, value);
            });

        private WebApplicationFactory<Program> WithKeys(params (string Name, string Value)[] more) =>
            Configure([
                ("ApiClients:example_app:KeyHashes:0", Hash(Key)),
                ("ApiClients:example_app:KeyHashes:1", Hash(RotationKey).ToLowerInvariant()),
                .. more]);

        private static async Task<HttpResponseMessage> PostAsync(
            WebApplicationFactory<Program> app, string route, object body, params string[] keys)
        {
            using var client = app.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, route)
            {
                Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json"),
            };
            if (keys.Length > 0)
                request.Headers.Add("X-Api-Key", keys);
            return await client.SendAsync(request);
        }

        private static object SimpleBody => new { htmlContent = "<h1>Hi</h1>", documentTitle = "T", dpi = 72 };

        // ---- Authentication ----

        [Theory, MemberData(nameof(Secure))]
        public async Task Secure_WithoutKey_Returns401(string route)
        {
            using var resp = await PostAsync(WithKeys(), route, SimpleBody);

            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            Assert.Contains("X-Api-Key", await resp.Content.ReadAsStringAsync());
        }

        [Theory, MemberData(nameof(Secure))]
        public async Task Secure_WithWrongKey_Returns401(string route)
        {
            using var resp = await PostAsync(WithKeys(), route, SimpleBody, "pdfk_wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        [Theory, MemberData(nameof(Secure))]
        public async Task Secure_WithEitherActiveKey_Succeeds(string route)
        {
            foreach (var key in new[] { Key, RotationKey })
            {
                using var resp = await PostAsync(WithKeys(), route, SimpleBody, key);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                Assert.NotEmpty(await resp.Content.ReadAsByteArrayAsync());
            }
        }

        [Fact]
        public async Task Secure_RejectsHashEmptyAndRepeatedKeys()
        {
            var app = WithKeys();
            foreach (var keys in new[] { new[] { Hash(Key) }, new[] { "" }, new[] { Key, Key } })
            {
                using var resp = await PostAsync(app, "/v2/pdf", SimpleBody, keys);
                Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
            }
        }

        [Fact]
        public async Task Secure_RejectsBeforeReadingTheBody()
        {
            // An unreadable body would give 400 if it were parsed.
            using var client = WithKeys().CreateClient();
            using var resp = await client.PostAsync("/v2/pdf", new StringContent("{not json", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        [Fact]
        public async Task BadKeyConfiguration_FailsClosedAndLeavesLegacyRunning()
        {
            var app = Configure(
                ("ApiClients:plain", "oops"),
                ("ApiClients:pasted_key:KeyHashes:0", Key),
                ("ApiClients:empty:KeyHashes:0", ""),
                ("ApiClients:good:KeyHashes:0", Hash(RotationKey)));

            using var pasted = await PostAsync(app, "/v2/pdf", SimpleBody, Key);
            using var good = await PostAsync(app, "/v2/pdf", SimpleBody, RotationKey);
            using var legacy = await PostAsync(app, "/pdf", SimpleBody);

            Assert.Equal(HttpStatusCode.Unauthorized, pasted.StatusCode);
            Assert.Equal(HttpStatusCode.OK, good.StatusCode);
            Assert.Equal(HttpStatusCode.OK, legacy.StatusCode);
        }

        [Fact]
        public void EveryRoute_IsEitherLegacyOrRequiresAuthorization()
        {
            var routes = _unconfigured.Services.GetRequiredService<EndpointDataSource>()
                .Endpoints.OfType<RouteEndpoint>().ToList();

            var open = routes.Where(e => e.Metadata.GetMetadata<IAuthorizeData>() == null
                                      || e.Metadata.GetMetadata<IAllowAnonymous>() != null)
                             .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'));

            Assert.Equal(LegacyRoutes.Order(), open.Order());
            Assert.Equal(6, routes.Count);
        }

        // ---- Legacy endpoints ----

        [Theory, MemberData(nameof(Legacy))]
        public async Task Legacy_WorksWithNoKeysConfigured_AndWhateverKeyIsSent(string route)
        {
            using var unconfigured = await PostAsync(_unconfigured, route, SimpleBody);
            using var noKey = await PostAsync(WithKeys(), route, SimpleBody);
            using var wrongKey = await PostAsync(WithKeys(), route, SimpleBody, "pdfk_wrong");

            Assert.Equal(HttpStatusCode.OK, unconfigured.StatusCode);
            Assert.Equal(HttpStatusCode.OK, noKey.StatusCode);
            Assert.Equal(HttpStatusCode.OK, wrongKey.StatusCode);
        }

        [Theory, MemberData(nameof(Legacy))]
        public async Task Legacy_WhenRetired_Returns410_AndSecureStillWorks(string route)
        {
            var app = WithKeys(("LegacyEndpoints:Enabled", "false"));

            using var legacy = await PostAsync(app, route, SimpleBody);
            using var secure = await PostAsync(app, "/v2" + route, SimpleBody, Key);

            Assert.Equal(HttpStatusCode.Gone, legacy.StatusCode);
            Assert.Contains("/v2" + route, await legacy.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, secure.StatusCode);
        }

        [Fact]
        public async Task Legacy_StaysOnWhenTheSwitchIsMistyped()
        {
            using var resp = await PostAsync(Configure(("LegacyEndpoints:Enabled", "flase")), "/pdf", SimpleBody);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // ---- Same output as legacy ----

        [Theory, InlineData(true), InlineData(false)]
        public async Task Secure_ProducesTheSameDocumentAsLegacy(bool accessible)
        {
            var app = WithKeys();
            var body = new
            {
                htmlContent = "<style>h1{color:navy}</style><h1>Report</h1><p>Hello <a href='https://example.com'>link</a></p>"
                    + "<p style='page-break-before:always'>Second</p>",
                documentTitle = "Same",
                showPageNumbers = true,
                watermark = "DRAFT",
                footerContent = "<p>Footer {pageNumber}</p>",
                accessible,
            };

            using var legacy = await PostAsync(app, "/pdf", body);
            using var secure = await PostAsync(app, "/v2/pdf", body, Key);

            Assert.Equal(legacy.Content.Headers.ContentType, secure.Content.Headers.ContentType);
            Assert.Equal(
                Describe(await legacy.Content.ReadAsByteArrayAsync()),
                Describe(await secure.Content.ReadAsByteArrayAsync()));
        }

        [Fact]
        public async Task Secure_ImagesMatchLegacy()
        {
            var app = WithKeys();
            using var legacy = await PostAsync(app, "/pdf/images", SimpleBody);
            using var secure = await PostAsync(app, "/v2/pdf/images", SimpleBody, Key);
            Assert.Equal(await legacy.Content.ReadAsStringAsync(), await secure.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task Secure_StreamReturnsOneLinePerPage()
        {
            var body = new { htmlContent = "<p>1</p><p style='page-break-before:always'>2</p>", dpi = 72 };
            using var resp = await PostAsync(WithKeys(), "/v2/pdf/images/stream", body, Key);

            Assert.Equal("application/x-ndjson", resp.Content.Headers.ContentType!.MediaType);
            var lines = (await resp.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal([0, 1], lines.Select(l => (int)JObject.Parse(l)["page"]!).Order());
        }

        [Fact]
        public async Task Secure_AcceptsGzipBodies()
        {
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(SimpleBody)));

            using var client = WithKeys().CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", Key);
            using var content = new ByteArrayContent(buffer.ToArray());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            content.Headers.ContentEncoding.Add("gzip");
            using var resp = await client.PostAsync("/v2/pdf", content);

            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // ---- Validation ----

        [Theory]
        [InlineData(35, false), InlineData(36, true), InlineData(0, false), InlineData(-5, false), InlineData(601, false)]
        public async Task Secure_LimitsDpi(int dpi, bool accepted)
        {
            foreach (var route in new[] { "/v2/pdf/images", "/v2/pdf/images/stream" })
            {
                using var resp = await PostAsync(WithKeys(), route, new { htmlContent = "<p>x</p>", dpi }, Key);
                Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest, resp.StatusCode);
            }
        }

        // ---- Logging ----

        [Fact]
        public async Task RequestLog_NamesTheClient_AndLeavesOutContentAndKeys()
        {
            var log = new CapturingLoggerProvider();
            var app = WithKeys().WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(log)));
            var body = new { htmlContent = "<p>SECRET-CONTENT</p><img src='https://blocked.example/a.png?sig=SECRET-TOKEN'>", documentTitle = "SECRET-TITLE" };

            using var secure = await PostAsync(app, "/v2/pdf", body, Key);
            using var legacy = await PostAsync(app, "/pdf", SimpleBody);
            using var denied = await PostAsync(app, "/v2/pdf", body, "pdfk_wrong");

            var text = string.Join("\n", log.Messages);
            Assert.Contains("v2/pdf client=example_app status=200", text);
            Assert.Contains("pdf client=anonymous status=200", text);
            Assert.Contains("v2/pdf client=anonymous status=401", text);
            Assert.Contains("https://blocked.example left out", text);
            Assert.DoesNotContain("SECRET", text);
            Assert.DoesNotContain("pdfk_", text);
        }

        private static string Describe(byte[] pdf)
        {
            using var doc = new PdfDocument(new PdfReader(new MemoryStream(pdf)));
            var pages = Enumerable.Range(1, doc.GetNumberOfPages())
                .Select(i => PdfTextExtractor.GetTextFromPage(doc.GetPage(i)));
            return $"tagged={doc.IsTagged()} title={doc.GetDocumentInfo().GetTitle()} "
                + $"annotations={doc.GetPage(1).GetAnnotations().Count} pages={doc.GetNumberOfPages()}\n"
                + string.Join("\n---\n", pages);
        }

        internal sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
        {
            public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
            public ILogger CreateLogger(string categoryName) => this;
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                Messages.Enqueue(formatter(state, exception));
            public void Dispose() { }
        }
    }
}
