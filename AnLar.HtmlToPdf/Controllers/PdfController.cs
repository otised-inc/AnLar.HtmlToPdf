using AnLar.HtmlToPdf.DTOs;
using AnLar.HtmlToPdf.Security;
using AnLar.HtmlToPdf.Services;
using Microsoft.AspNetCore.Mvc;

namespace AnLar.HtmlToPdf.Controllers
{
    /// <summary>
    /// The original anonymous endpoints. They stay in production, unchanged, until every
    /// calling system uses <see cref="SecurePdfController"/>.
    /// </summary>
    [ApiController]
    [LegacyEndpoint]
    public class PdfController : PdfControllerBase
    {
        public PdfController(AccessiblePdfGenerator pdfGenerator) : base(pdfGenerator) { }

        [HttpPost("/pdf")]
        public Task<IActionResult> GeneratePdf([FromBody] PdfRequest request, CancellationToken cancellationToken) =>
            CreatePdfAsync(request, resourceRetriever: null, cancellationToken);

        [HttpPost("/pdf/images")]
        public Task<IActionResult> GeneratePdfImages([FromBody] PdfRequest request, CancellationToken cancellationToken) =>
            CreateImagesAsync(request, resourceRetriever: null, cancellationToken);

        /// <summary>
        /// Streaming variant of /pdf/images for large jobs. Emits NDJSON
        /// (one PageImage JSON object per line) and flushes after every page,
        /// so server memory stays bounded regardless of total page count.
        /// </summary>
        [HttpPost("/pdf/images/stream")]
        public Task GeneratePdfImagesStream([FromBody] PdfRequest request, CancellationToken cancellationToken) =>
            StreamImagesAsync(request, resourceRetriever: null, cancellationToken);
    }
}
