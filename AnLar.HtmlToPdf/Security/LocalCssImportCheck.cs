using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using iText.StyledXmlParser.Jsoup;

namespace AnLar.HtmlToPdf.Security
{
    /// <summary>
    /// Finds CSS <c>@import</c> rules that don't name a web address, so they can be rejected before
    /// conversion. iText resolves these itself, without consulting
    /// <see cref="RestrictedResourceRetriever"/> or <see cref="RestrictedWebProxy"/>.
    /// </summary>
    public static partial class LocalCssImportCheck
    {
        private const int MaxNesting = 4;

        public static bool IsPresent(string? html)
        {
            if (string.IsNullOrEmpty(html)
                || !(html.Contains("<style", StringComparison.OrdinalIgnoreCase)
                    || html.Contains("base64", StringComparison.OrdinalIgnoreCase)))
                return false;

            // The same parser iText converts with, so both agree on what is a style element.
            // Looking only at CSS keeps ordinary text such as "open @ import office;" valid.
            foreach (var element in Jsoup.Parse(html).GetAllElements())
            {
                if (element.TagName().Equals("style", StringComparison.OrdinalIgnoreCase)
                    && IsPresentInCss(element.Data(), 0))
                    return true;

                foreach (var attribute in element.Attributes())
                {
                    if (IsPresentInEmbeddedData(attribute.Value, 0))
                        return true;
                }
            }
            return false;
        }

        private static bool IsPresentInCss(string css, int depth)
        {
            foreach (Match import in ImportRule().Matches(Comment().Replace(css, " ")))
            {
                if (!WebAddress().IsMatch(import.Groups["target"].Value))
                    return true;
            }
            return IsPresentInEmbeddedData(css, depth);
        }

        // Style sheets and SVG images can be embedded as base64, and can embed more of the same.
        private static bool IsPresentInEmbeddedData(string? text, int depth)
        {
            if (text == null || !text.Contains("base64", StringComparison.OrdinalIgnoreCase))
                return false;
            if (depth >= MaxNesting)
                return true;

            foreach (Match match in Base64Data().Matches(text))
            {
                var data = Whitespace().Replace(match.Groups["data"].Value, "").TrimEnd('=');
                data = data[..(data.Length - (data.Length % 4 == 1 ? 1 : 0))];
                var bytes = Convert.FromBase64String(data.PadRight((data.Length + 3) / 4 * 4, '='));

                // Dropping zero bytes makes UTF-16 content readable as well.
                var content = WebUtility.HtmlDecode(Encoding.Latin1.GetString(bytes).Replace("\0", ""));
                if (IsPresentInCss(content, depth + 1))
                    return true;
            }
            return false;
        }

        [GeneratedRegex(@"@\s*import(?![\w.\-])(?<target>[^;{}]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ImportRule();

        [GeneratedRegex(@"^\s*(url\(\s*)?[""']?\s*https?://", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex WebAddress();

        [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
        private static partial Regex Comment();

        [GeneratedRegex(@"base64\s*,(?<data>[A-Za-z0-9+/\s]+=*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex Base64Data();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();
    }
}
