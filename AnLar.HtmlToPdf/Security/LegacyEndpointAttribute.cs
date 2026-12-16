using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>
    /// Marks the anonymous endpoints that the /v2 endpoints will replace. They work normally
    /// unless <c>LegacyEndpoints:Enabled</c> is set to <c>false</c>, which is how they are
    /// retired once every calling system has moved.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class LegacyEndpointAttribute : Attribute, IResourceFilter
    {
        public const string EnabledSetting = "LegacyEndpoints:Enabled";

        public void OnResourceExecuting(ResourceExecutingContext context)
        {
            var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();

            // Only an explicit "false" retires them; a missing or mistyped value leaves them on.
            if (bool.TryParse(configuration[EnabledSetting], out var enabled) && !enabled)
            {
                var replacement = "/v2" + context.HttpContext.Request.Path;
                context.Result = new ObjectResult(new { error = $"This endpoint has been retired. Use {replacement} with an API key." })
                {
                    StatusCode = StatusCodes.Status410Gone,
                };
            }
        }

        public void OnResourceExecuted(ResourceExecutedContext context) { }
    }
}
