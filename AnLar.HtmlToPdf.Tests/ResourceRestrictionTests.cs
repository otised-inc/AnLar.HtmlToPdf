using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using AnLar.HtmlToPdf.Security;
using iText.Kernel.Pdf;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using SkiaSharp;
using Xunit;

namespace AnLar.HtmlToPdf.Tests
{
    /// <summary>
    /// HTML sent to /v2 can only load resources from allowed hosts. Each test also checks that
    /// the block was logged, which proves the HTML really tried to load something.
    /// </summary>
    public sealed class ResourceRestrictionTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
    {
        private const string Key = "pdfk_test-resources";

        private readonly WebApplicationFactory<Program> _app;
        private readonly SecureEndpointTests.CapturingLoggerProvider _log = new();
        private readonly HttpListener _listener = new();
        private readonly ConcurrentQueue<string> _requests = new();
        private readonly string _baseUrl;

        public ResourceRestrictionTests(WebApplicationFactory<Program> factory)
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key)));
            // Allowing 127.0.0.1 as a host must not be enough: plain HTTP and other ports stay blocked.
            _app = factory.WithWebHostBuilder(b => b
                .UseSetting("ApiClients:test:KeyHashes:0", hash)
                .UseSetting("ResourceFetching:AllowedHosts:0", "127.0.0.1")
                .ConfigureServices(s => s.AddSingleton<ILoggerProvider>(_log)));

            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _baseUrl = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            probe.Stop();

            _listener.Prefixes.Add(_baseUrl);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext context;
                    try { context = await _listener.GetContextAsync(); }
                    catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { return; }
                    _requests.Enqueue(context.Request.RawUrl!);
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                }
            });
        }

        public void Dispose() => _listener.Close();

        private async Task<HttpResponseMessage> PostAsync(string route, object body)
        {
            using var client = _app.CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", Key);
            return await client.PostAsync(route,
                new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json"));
        }

        private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

        private const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='90' height='90'>";

        // {0} is the listener's URL.
        public static TheoryData<string, string> NetworkRoutes => new()
        {
            { "image", "<img src='{0}a'>" },
            { "style sheet", "<link rel='stylesheet' href='{0}a'>" },
            { "background", "<div style='background-image:url({0}a)'>x</div>" },
            { "font", "<style>@font-face{font-family:Zed;src:url({0}a)}p{font-family:Zed}</style><p>x</p>" },
            { "object", "<object type='image/svg+xml' data='{0}a'></object>" },
            { "svg image", Svg + "<image xlink:href='{0}a' width='50' height='50'/></svg>" },
            { "import", "<style>@import url('{0}a');</style><p>x</p>" },
            { "import string", "<style>@import \"{0}a\";</style><p>x</p>" },
            { "import in svg", Svg + "<style>@import url('{0}a');</style><rect width='9' height='9'/></svg>" },
            { "import in embedded css", "base64:text/css" },
            { "import in embedded svg", "base64:image/svg+xml" },
        };

        private string BuildHtml(string html) => html switch
        {
            "base64:text/css" => $"<link rel='stylesheet' href='data:text/css;base64,{Base64($"@import url('{_baseUrl}a');")}'><p>x</p>",
            "base64:image/svg+xml" => $"<img src='data:image/svg+xml;base64,{Base64(Svg + $"<style>@import url('{_baseUrl}a');</style><rect width='9' height='9'/></svg>")}'>",
            _ => html.Replace("{0}", _baseUrl),
        };

        [Theory, MemberData(nameof(NetworkRoutes))]
        public async Task NetworkResource_OnAnUnlistedAddress_IsBlocked(string name, string template)
        {
            var html = BuildHtml(template);
            foreach (var body in new object[] { new { htmlContent = html }, new { htmlContent = "<p>x</p>", footerContent = html } })
            {
                _log.Messages.Clear();
                using var resp = await PostAsync("/v2/pdf", body);
                Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
                Assert.True(_requests.IsEmpty, $"{name}: a request was made");
                Assert.True(_log.Messages.Any(m => m.Contains("http://127.0.0.1 left out")), $"{name}: nothing was blocked, so this test proves nothing");
            }
        }

        [Fact]
        public async Task Restriction_AppliesOnlyToItsOwnExecutionFlow()
        {
            RestrictedWebProxy.Install();
            var proxy = WebRequest.DefaultWebProxy!;
            var url = new Uri("https://unlisted.example/");
            using var http = new HttpClient();
            var retriever = new RestrictedResourceRetriever(http, new HashSet<string>(), "test", NullLogger.Instance, default);
            bool IsBlocked() => proxy.GetProxy(url)?.Scheme == "blocked";

            var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(async () =>
            {
                using var restriction = i % 2 == 0 ? RestrictedWebProxy.Restrict(retriever) : null;
                await Task.Delay(20);
                return IsBlocked() == (i % 2 == 0);
            })));

            Assert.All(results, Assert.True);
            Assert.False(IsBlocked());
        }

        [Fact]
        public async Task LocalFile_IsBlocked()
        {
            var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
            await File.WriteAllBytesAsync(path, Png());
            try
            {
                var body = new { htmlContent = $"<img src='{new Uri(path).AbsoluteUri}'>" };
                using var resp = await PostAsync("/v2/pdf", body);
                Assert.Equal(0, CountImages(await resp.Content.ReadAsByteArrayAsync()));
                Assert.Contains(_log.Messages, m => m.Contains("file:// left out"));
            }
            finally { File.Delete(path); }
        }

        [Fact]
        public async Task EmbeddedImage_StillWorks()
        {
            var body = new { htmlContent = $"<img src='data:image/png;base64,{Convert.ToBase64String(Png())}'>" };
            using var resp = await PostAsync("/v2/pdf", body);
            Assert.Equal(1, CountImages(await resp.Content.ReadAsByteArrayAsync()));
        }

        [Theory]
        [InlineData("/v2/pdf"), InlineData("/v2/pdf/images"), InlineData("/v2/pdf/images/stream")]
        public async Task LocalImport_IsRejected(string route)
        {
            const string html = "<style>@import 'file:///styles/a.css';</style><p>x</p>";
            using var inBody = await PostAsync(route, new { htmlContent = html });
            using var inFooter = await PostAsync(route, new { htmlContent = "<p>x</p>", footerContent = html });
            Assert.Equal(HttpStatusCode.BadRequest, inBody.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, inFooter.StatusCode);
        }

        [Theory]
        [InlineData("<style>@import url(file:///styles/a.css);</style>", true)]
        [InlineData("<style>@ import '/styles/a.css';</style>", true)]
        [InlineData("<style>@import /styles/a.css;</style>", true)]
        [InlineData("<style>@import '//host/share';</style>", true)]
        [InlineData("<style>@import 'https://a.example/x';@import 'file:///styles/a.css';</style>", true)]
        [InlineData("<style title='</style>'>@import 'file:///styles/a.css';</style>", true)]
        [InlineData("<svg><style>@import 'file:///styles/a.css';</style></svg>", true)]
        [InlineData("<style>@import url('https://fonts.googleapis.com/css2?family=Nunito&display=swap');</style>", false)]
        [InlineData("<style>p{color:red}</style><p>Open @ import office; mail me@import.com</p>", false)]
        [InlineData("<p>no css</p>", false)]
        [InlineData(null, false)]
        public void LocalImport_IsRecognized(string? html, bool expected) =>
            Assert.Equal(expected, LocalCssImportCheck.IsPresent(html));

        [Fact]
        public void LocalImport_IsRecognizedInsideNestedEmbeddedData()
        {
            var inner = $"{Svg}<style>@import 'file:///styles/a.css';</style></svg>";
            var outer = $"{Svg}<image xlink:href='data:image/svg+xml;base64,{Base64(inner)}'/></svg>";
            Assert.True(LocalCssImportCheck.IsPresent($"<img src='data:image/svg+xml;base64,{Base64(outer)}'>"));

            var utf16 = Convert.ToBase64String(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(inner)).ToArray());
            Assert.True(LocalCssImportCheck.IsPresent($"<img src='data:image/svg+xml;base64,{utf16}'>"));
            Assert.False(LocalCssImportCheck.IsPresent($"<img src='data:image/png;base64,{Convert.ToBase64String(Png())}'>"));
        }

        [Fact]
        public void Retriever_LoadsOnlyHttpsFromAllowedHosts()
        {
            var sent = new List<string>();
            using var http = new HttpClient(new StubHandler(request =>
            {
                sent.Add(request.RequestUri!.AbsoluteUri);
                return request.RequestUri.AbsolutePath == "/redirect"
                    ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("http://169.254.169.254/") } }
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            }));
            var retriever = new RestrictedResourceRetriever(
                http, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cdn.example" }, "test", NullLogger.Instance, default);

            Assert.Equal([1, 2, 3], retriever.GetByteArrayByUrl(new Uri("https://CDN.example/a.png"))!);
            Assert.Null(retriever.GetByteArrayByUrl(new Uri("https://cdn.example/redirect")));
            Assert.Equal(2, sent.Count);

            foreach (var blocked in new[]
            {
                "http://cdn.example/a", "https://cdn.example:8443/a", "https://cdn.example.evil.test/a",
                "https://sub.cdn.example/a", "https://cdn.example@evil.test/a", "file:///images/a.png", "https://169.254.169.254/",
            })
                Assert.Null(retriever.GetByteArrayByUrl(new Uri(blocked)));
            Assert.Equal(2, sent.Count);
        }

        private static byte[] Png()
        {
            using var bitmap = new SKBitmap(20, 20);
            bitmap.Erase(SKColors.Navy);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static int CountImages(byte[] pdf)
        {
            using var doc = new PdfDocument(new PdfReader(new MemoryStream(pdf)));
            return doc.GetPage(1).GetResources().GetResourceNames(PdfName.XObject).Count;
        }

        private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
        {
            protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
        }
    }
}
