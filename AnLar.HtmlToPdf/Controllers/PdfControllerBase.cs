using System.Text.Json;
using AnLar.HtmlToPdf.DTOs;
using AnLar.HtmlToPdf.Security;
using AnLar.HtmlToPdf.Services;
using Microsoft.AspNetCore.Mvc;

namespace AnLar.HtmlToPdf.Controllers
{
    /// <summary>
    /// Request handling shared by the anonymous and secure endpoints, so both produce the same
    /// output. Anything that differs between them is passed in by the derived controller.
    /// </summary>
    public abstract class PdfControllerBase : ControllerBase
    {
        // JsonSerializerOptions caches type metadata internally — reuse one
        // instance instead of rebuilding that cache on every streaming request.
        private static readonly JsonSerializerOptions NdjsonSerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        private static readonly byte[] NdjsonNewline = [(byte)'\n'];

        private readonly AccessiblePdfGenerator _pdfGenerator;

        protected PdfControllerBase(AccessiblePdfGenerator pdfGenerator)
        {
            _pdfGenerator = pdfGenerator;
        }

        protected async Task<IActionResult> CreatePdfAsync(
            PdfRequest request, RestrictedResourceRetriever? resourceRetriever, CancellationToken cancellationToken)
        {
            var validationError = ValidateRequest(request);
            if (validationError != null)
                return validationError;

            var orientation = request.PageOrientation?.ToLowerInvariant() ?? "portrait";

            // PDF generation is CPU-bound and synchronous in iText. Off-load it so
            // the request thread isn't tied up for the duration of a long render.
            var pdfBytes = await Task.Run(() => _pdfGenerator.GenerateAccessiblePdfFromHtml(
                request.HtmlContent,
                request.DocumentTitle ?? "Untitled",
                request.DocumentLanguage ?? "en-US",
                orientation,
                request.MarginTop ?? 10f,
                request.MarginRight ?? 10f,
                request.MarginBottom ?? 10f,
                request.MarginLeft ?? 10f,
                request.ShowPageNumbers ?? false,
                request.Watermark,
                request.FooterContent,
                request.Accessible ?? true,
                resourceRetriever), cancellationToken);

            return File(pdfBytes, "application/pdf");
        }

        protected async Task<IActionResult> CreateImagesAsync(
            PdfRequest request, RestrictedResourceRetriever? resourceRetriever, CancellationToken cancellationToken)
        {
            var validationError = ValidateRequest(request);
            if (validationError != null)
                return validationError;

            var orientation = request.PageOrientation?.ToLowerInvariant() ?? "portrait";

            var response = await Task.Run(() => _pdfGenerator.GeneratePdfPageImages(
                request.HtmlContent,
                request.DocumentTitle ?? "Untitled",
                request.DocumentLanguage ?? "en-US",
                orientation,
                request.MarginTop ?? 10f,
                request.MarginRight ?? 10f,
                request.MarginBottom ?? 10f,
                request.MarginLeft ?? 10f,
                request.ShowPageNumbers ?? false,
                request.Watermark,
                request.Dpi ?? 300,
                request.FooterContent,
                // Output is a rasterized PNG — the tag tree is pure waste here, so
                // default to the fast (untagged) path unless explicitly requested.
                request.Accessible ?? false,
                resourceRetriever), cancellationToken);

            return Ok(response);
        }

        protected async Task StreamImagesAsync(
            PdfRequest request, RestrictedResourceRetriever? resourceRetriever, CancellationToken cancellationToken)
        {
            var validationError = ValidateRequest(request);
            if (validationError != null)
            {
                await WriteBadRequestAsync(validationError.Value, cancellationToken);
                return;
            }

            var orientation = request.PageOrientation?.ToLowerInvariant() ?? "portrait";

            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "application/x-ndjson";
            // Disable response buffering so per-page flushes actually leave the box.
            Response.Headers.CacheControl = "no-cache";
            var bufferingFeature = HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>();
            bufferingFeature?.DisableBuffering();

            var pages = _pdfGenerator.GeneratePdfPageImagesStreamAsync(
                request.HtmlContent,
                request.DocumentTitle ?? "Untitled",
                request.DocumentLanguage ?? "en-US",
                orientation,
                request.MarginTop ?? 10f,
                request.MarginRight ?? 10f,
                request.MarginBottom ?? 10f,
                request.MarginLeft ?? 10f,
                request.ShowPageNumbers ?? false,
                request.Watermark,
                request.Dpi ?? 300,
                request.FooterContent,
                // Raster output — default to the fast (untagged) path.
                request.Accessible ?? false,
                resourceRetriever,
                cancellationToken);

            await foreach (var page in pages.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(Response.Body, page, NdjsonSerializerOptions, cancellationToken);
                await Response.Body.WriteAsync(NdjsonNewline, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }

        /// <summary>The streaming endpoints write their own response, so errors are written directly too.</summary>
        protected async Task WriteBadRequestAsync(object? error, CancellationToken cancellationToken)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            await Response.WriteAsJsonAsync(new { error }, cancellationToken);
        }

        private BadRequestObjectResult? ValidateRequest(PdfRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.HtmlContent))
                return BadRequest("htmlContent is required.");

            var orientation = request.PageOrientation?.ToLowerInvariant();
            if (orientation != null && orientation != "portrait" && orientation != "landscape")
                return BadRequest("pageOrientation must be \"portrait\" or \"landscape\".");

            return null;
        }
    }
}
