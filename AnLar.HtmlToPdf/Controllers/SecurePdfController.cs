using AnLar.HtmlToPdf.DTOs;
using AnLar.HtmlToPdf.Security;
using AnLar.HtmlToPdf.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AnLar.HtmlToPdf.Controllers
{
    /// <summary>
    /// The secure endpoints. Same requests and responses as <see cref="PdfController"/>, plus:
    /// an API key is required, request HTML can only load resources from allowed hosts, and
    /// dpi is limited.
    /// </summary>
    [ApiController]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName)]
    public class SecurePdfController : PdfControllerBase
    {
        private const int MinDpi = 36;
        private const int MaxDpi = 600;

        private readonly RestrictedResourceRetrieverFactory _retrievers;

        public SecurePdfController(AccessiblePdfGenerator pdfGenerator, RestrictedResourceRetrieverFactory retrievers)
            : base(pdfGenerator)
        {
            _retrievers = retrievers;
        }

        [HttpPost("/v2/pdf")]
        public async Task<IActionResult> GeneratePdf([FromBody] PdfRequest request, CancellationToken cancellationToken)
        {
            if (FindHtmlError(request) is { } error)
                return BadRequest(error);

            return await CreatePdfAsync(request, CreateRetriever(cancellationToken), cancellationToken);
        }

        [HttpPost("/v2/pdf/images")]
        public async Task<IActionResult> GeneratePdfImages([FromBody] PdfRequest request, CancellationToken cancellationToken)
        {
            if ((FindDpiError(request) ?? FindHtmlError(request)) is { } error)
                return BadRequest(error);

            return await CreateImagesAsync(request, CreateRetriever(cancellationToken), cancellationToken);
        }

        /// <summary>Streaming variant of /v2/pdf/images for large jobs: one JSON object per line, per page.</summary>
        [HttpPost("/v2/pdf/images/stream")]
        public async Task GeneratePdfImagesStream([FromBody] PdfRequest request, CancellationToken cancellationToken)
        {
            if ((FindDpiError(request) ?? FindHtmlError(request)) is { } error)
                await WriteBadRequestAsync(error, cancellationToken);
            else
                await StreamImagesAsync(request, CreateRetriever(cancellationToken), cancellationToken);
        }

        private static string? FindDpiError(PdfRequest request) =>
            request.Dpi is null or (>= MinDpi and <= MaxDpi) ? null : $"dpi must be between {MinDpi} and {MaxDpi}.";

        private static string? FindHtmlError(PdfRequest request) =>
            LocalCssImportCheck.IsPresent(request.HtmlContent) || LocalCssImportCheck.IsPresent(request.FooterContent)
                ? "CSS @import must use an absolute https:// URL."
                : null;

        private RestrictedResourceRetriever CreateRetriever(CancellationToken cancellationToken) =>
            _retrievers.Create(User.Identity!.Name!, cancellationToken);
    }
}
