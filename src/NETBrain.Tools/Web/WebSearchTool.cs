using System.Net;
using System.Text;
using HtmlAgilityPack;
// Note: does not use System.Web — URL parsing done manually for .NET 8 compatibility
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.Web;

/// <summary>
/// Searches the web using DuckDuckGo HTML interface. No API key required.
/// </summary>
public class WebSearchTool : IToolHandler
{
    public string Name => "web_search";
    public string Description => "Search the web using DuckDuckGo. Returns titles, URLs, and snippets.";

    private readonly ILogger<WebSearchTool> _logger;
    private static readonly HttpClient HttpClient;

    static WebSearchTool()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        HttpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        HttpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    }

    public WebSearchTool(ILogger<WebSearchTool> logger)
    {
        _logger = logger;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var query = parameters.GetValueOrDefault("query")?.ToString();
        if (string.IsNullOrWhiteSpace(query))
            return new ToolResult { Success = false, Error = "Parameter 'query' is required" };

        var count = 5;
        if (parameters.TryGetValue("count", out var countObj))
        {
            count = countObj switch
            {
                int i => i,
                long l => (int)l,
                string s when int.TryParse(s, out var parsed) => parsed,
                _ => 5
            };
            count = Math.Clamp(count, 1, 20);
        }

        _logger.LogInformation("Web search: {Query} (count={Count})", query, count);

        try
        {
            var formContent = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("q", query)
            });

            var response = await HttpClient.PostAsync("https://html.duckduckgo.com/html/", formContent, ct);
            response.EnsureSuccessStatusCode();

            var html = await response.Content.ReadAsStringAsync(ct);

            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            var results = new List<(string Title, string Url, string Snippet)>();

            var resultNodes = doc.DocumentNode.SelectNodes("//div[contains(@class,'result')]");
            if (resultNodes == null)
                return new ToolResult { Success = true, Content = "No results found." };

            foreach (var node in resultNodes)
            {
                if (results.Count >= count) break;

                var linkNode = node.SelectSingleNode(".//a[contains(@class,'result__a')]");
                var snippetNode = node.SelectSingleNode(".//*[contains(@class,'result__snippet')]");

                if (linkNode == null) continue;

                var title = WebUtility.HtmlDecode(linkNode.InnerText?.Trim() ?? "");
                var href = linkNode.GetAttributeValue("href", "");
                var snippet = snippetNode != null
                    ? WebUtility.HtmlDecode(snippetNode.InnerText?.Trim() ?? "")
                    : "";

                // DuckDuckGo wraps URLs in a redirect - extract the actual URL
                if (href.Contains("uddg="))
                {
                    try
                    {
                        var fullHref = href.StartsWith("http") ? href : "https://duckduckgo.com" + href;
                        var parsed = new Uri(fullHref);
                        var queryString = parsed.Query.TrimStart('?');
                        foreach (var pair in queryString.Split('&'))
                        {
                            var kv = pair.Split('=', 2);
                            if (kv.Length == 2 && kv[0] == "uddg")
                            {
                                href = Uri.UnescapeDataString(kv[1]);
                                break;
                            }
                        }
                    }
                    catch { /* keep original href */ }
                }

                if (!string.IsNullOrEmpty(title))
                    results.Add((title, href, snippet));
            }

            if (results.Count == 0)
                return new ToolResult { Success = true, Content = "No results found." };

            var sb = new StringBuilder();
            sb.AppendLine($"Search results for: \"{query}\"");
            sb.AppendLine();

            for (int i = 0; i < results.Count; i++)
            {
                var (title, url, snippet) = results[i];
                sb.AppendLine($"[{i + 1}] {title}");
                sb.AppendLine($"    {url}");
                if (!string.IsNullOrEmpty(snippet))
                    sb.AppendLine($"    {snippet}");
                sb.AppendLine();
            }

            return new ToolResult { Success = true, Content = sb.ToString() };
        }
        catch (TaskCanceledException)
        {
            return new ToolResult { Success = false, Error = "Search timed out after 15 seconds" };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Web search failed for: {Query}", query);
            return new ToolResult { Success = false, Error = $"Search failed: {ex.Message}" };
        }
    }
}
