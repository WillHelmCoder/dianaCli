using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.Web;

// Pre-compiled regexes for whitespace collapsing

/// <summary>
/// Fetches a URL and extracts readable text content. Strips scripts, styles, nav, and footer.
/// </summary>
public class WebFetchTool : IToolHandler
{
    public string Name => "web_fetch";
    public string Description => "Fetch a URL and extract readable text content. Strips HTML tags, scripts, and styles.";

    private readonly ILogger<WebFetchTool> _logger;
    private static readonly HttpClient HttpClient;
    private static readonly Regex CollapseSpaces = new(@"[^\S\n]+", RegexOptions.Compiled);
    private static readonly Regex CollapseNewlines = new(@"\n\s*\n(\s*\n)+", RegexOptions.Compiled);

    static WebFetchTool()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        };
        HttpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        HttpClient.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*");
    }

    public WebFetchTool(ILogger<WebFetchTool> logger)
    {
        _logger = logger;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var url = parameters.GetValueOrDefault("url")?.ToString();
        if (string.IsNullOrWhiteSpace(url))
            return new ToolResult { Success = false, Error = "Parameter 'url' is required" };

        // Validate URL scheme
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
            return new ToolResult { Success = false, Error = "URL must use http or https scheme" };

        var maxLength = 8000;
        if (parameters.TryGetValue("max_length", out var maxObj))
        {
            maxLength = maxObj switch
            {
                int i => i,
                long l => (int)l,
                string s when int.TryParse(s, out var parsed) => parsed,
                _ => 8000
            };
            maxLength = Math.Clamp(maxLength, 500, 50000);
        }

        _logger.LogInformation("Fetching URL: {Url} (max_length={MaxLength})", url, maxLength);

        try
        {
            var response = await HttpClient.GetAsync(uri, ct);
            response.EnsureSuccessStatusCode();

            var html = await response.Content.ReadAsStringAsync(ct);

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            // Extract title
            var titleNode = doc.DocumentNode.SelectSingleNode("//title");
            var title = titleNode != null
                ? WebUtility.HtmlDecode(titleNode.InnerText?.Trim() ?? "")
                : "";

            // Remove unwanted elements
            var tagsToRemove = new[] { "script", "style", "nav", "footer", "noscript", "svg", "iframe" };
            foreach (var tag in tagsToRemove)
            {
                var nodes = doc.DocumentNode.SelectNodes($"//{tag}");
                if (nodes != null)
                    foreach (var node in nodes)
                        node.Remove();
            }

            // Extract text from body
            var bodyNode = doc.DocumentNode.SelectSingleNode("//body") ?? doc.DocumentNode;
            var rawText = WebUtility.HtmlDecode(bodyNode.InnerText ?? "");

            // Collapse whitespace: multiple spaces/tabs to single space, multiple newlines to double
            var text = CollapseSpaces.Replace(rawText, " ");
            text = CollapseNewlines.Replace(text, "\n\n");
            text = text.Trim();

            // Build output
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(title))
                sb.AppendLine($"Title: {title}");
            sb.AppendLine($"URL: {url}");
            sb.AppendLine();

            if (text.Length > maxLength)
            {
                sb.Append(text[..maxLength]);
                sb.AppendLine($"\n\n... [truncated, {text.Length} total chars]");
            }
            else
            {
                sb.Append(text);
            }

            return new ToolResult { Success = true, Content = sb.ToString() };
        }
        catch (TaskCanceledException)
        {
            return new ToolResult { Success = false, Error = "Request timed out after 15 seconds" };
        }
        catch (HttpRequestException ex)
        {
            return new ToolResult { Success = false, Error = $"HTTP error: {ex.Message}" };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Web fetch failed for: {Url}", url);
            return new ToolResult { Success = false, Error = $"Fetch failed: {ex.Message}" };
        }
    }
}
