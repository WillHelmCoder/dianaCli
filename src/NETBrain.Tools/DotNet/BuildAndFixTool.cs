using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.DotNet;

/// <summary>
/// SuperTool: builds a .NET project and auto-fixes common compilation errors.
/// Eliminates 3-6 LLM turns per build-fix cycle.
/// Handles: CS0246 (missing using), CS0234 (missing namespace), CS8618 (non-nullable property).
/// </summary>
public class BuildAndFixTool : IToolHandler
{
    public string Name => "dotnet_build_and_fix";
    public string Description => "Build .NET project and auto-fix common errors (missing usings, nullable warnings). Rebuilds automatically after fixes.";
    private readonly ILogger<BuildAndFixTool> _logger;
    private const int MaxFixRounds = 3;

    // Common .NET type → namespace mappings
    private static readonly Dictionary<string, string> TypeToNamespace = new(StringComparer.Ordinal)
    {
        // Collections
        ["List"] = "System.Collections.Generic",
        ["Dictionary"] = "System.Collections.Generic",
        ["HashSet"] = "System.Collections.Generic",
        ["Queue"] = "System.Collections.Generic",
        ["Stack"] = "System.Collections.Generic",
        ["LinkedList"] = "System.Collections.Generic",
        ["SortedSet"] = "System.Collections.Generic",
        ["SortedDictionary"] = "System.Collections.Generic",
        ["IEnumerable"] = "System.Collections.Generic",
        ["IList"] = "System.Collections.Generic",
        ["ICollection"] = "System.Collections.Generic",
        ["IReadOnlyList"] = "System.Collections.Generic",
        ["IReadOnlyCollection"] = "System.Collections.Generic",
        ["KeyValuePair"] = "System.Collections.Generic",
        ["ConcurrentDictionary"] = "System.Collections.Concurrent",
        ["ConcurrentBag"] = "System.Collections.Concurrent",
        ["ConcurrentQueue"] = "System.Collections.Concurrent",
        ["BlockingCollection"] = "System.Collections.Concurrent",
        // Async
        ["Task"] = "System.Threading.Tasks",
        ["ValueTask"] = "System.Threading.Tasks",
        ["CancellationToken"] = "System.Threading",
        ["CancellationTokenSource"] = "System.Threading",
        // Text
        ["StringBuilder"] = "System.Text",
        ["Encoding"] = "System.Text",
        ["Regex"] = "System.Text.RegularExpressions",
        // JSON
        ["JsonSerializer"] = "System.Text.Json",
        ["JsonElement"] = "System.Text.Json",
        ["JsonDocument"] = "System.Text.Json",
        ["JsonSerializerOptions"] = "System.Text.Json",
        ["JsonPropertyName"] = "System.Text.Json.Serialization",
        ["JsonPropertyNameAttribute"] = "System.Text.Json.Serialization",
        ["JsonIgnore"] = "System.Text.Json.Serialization",
        ["JsonConverter"] = "System.Text.Json.Serialization",
        // LINQ
        ["Enumerable"] = "System.Linq",
        // Logging
        ["ILogger"] = "Microsoft.Extensions.Logging",
        ["ILoggerFactory"] = "Microsoft.Extensions.Logging",
        ["LogLevel"] = "Microsoft.Extensions.Logging",
        // DI
        ["IServiceCollection"] = "Microsoft.Extensions.DependencyInjection",
        ["IServiceProvider"] = "Microsoft.Extensions.DependencyInjection",
        ["ServiceProvider"] = "Microsoft.Extensions.DependencyInjection",
        // EF Core
        ["DbContext"] = "Microsoft.EntityFrameworkCore",
        ["DbSet"] = "Microsoft.EntityFrameworkCore",
        ["ModelBuilder"] = "Microsoft.EntityFrameworkCore",
        // ASP.NET
        ["Controller"] = "Microsoft.AspNetCore.Mvc",
        ["ControllerBase"] = "Microsoft.AspNetCore.Mvc",
        ["IActionResult"] = "Microsoft.AspNetCore.Mvc",
        ["ActionResult"] = "Microsoft.AspNetCore.Mvc",
        ["HttpGet"] = "Microsoft.AspNetCore.Mvc",
        ["HttpPost"] = "Microsoft.AspNetCore.Mvc",
        ["HttpPut"] = "Microsoft.AspNetCore.Mvc",
        ["HttpDelete"] = "Microsoft.AspNetCore.Mvc",
        ["Route"] = "Microsoft.AspNetCore.Mvc",
        ["ApiController"] = "Microsoft.AspNetCore.Mvc",
        ["FromBody"] = "Microsoft.AspNetCore.Mvc",
        ["FromQuery"] = "Microsoft.AspNetCore.Mvc",
        ["WebApplication"] = "Microsoft.AspNetCore.Builder",
        ["HttpContext"] = "Microsoft.AspNetCore.Http",
        // Diagnostics
        ["Process"] = "System.Diagnostics",
        ["Stopwatch"] = "System.Diagnostics",
        // IO
        ["File"] = "System.IO",
        ["Directory"] = "System.IO",
        ["Path"] = "System.IO",
        ["Stream"] = "System.IO",
        ["StreamReader"] = "System.IO",
        ["StreamWriter"] = "System.IO",
        ["FileInfo"] = "System.IO",
        ["DirectoryInfo"] = "System.IO",
        ["MemoryStream"] = "System.IO",
        // Net
        ["HttpClient"] = "System.Net.Http",
        ["HttpResponseMessage"] = "System.Net.Http",
        ["HttpRequestMessage"] = "System.Net.Http",
        // ComponentModel
        ["INotifyPropertyChanged"] = "System.ComponentModel",
        ["ObservableCollection"] = "System.Collections.ObjectModel",
    };

    public BuildAndFixTool(ILogger<BuildAndFixTool> logger) => _logger = logger;

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var path = parameters.GetValueOrDefault("path")?.ToString();
        if (string.IsNullOrEmpty(path))
            return new ToolResult { Success = false, Error = "Missing required parameter: path" };

        var config = parameters.GetValueOrDefault("configuration")?.ToString() ?? "Debug";
        var report = new StringBuilder();

        for (int round = 1; round <= MaxFixRounds; round++)
        {
            var (exitCode, output, errors) = await RunBuildAsync(path, config, ct);

            if (exitCode == 0)
            {
                if (round == 1)
                    report.AppendLine("BUILD SUCCESS");
                else
                    report.AppendLine($"BUILD SUCCESS after {round - 1} auto-fix round(s)");
                return new ToolResult { Success = true, Content = report.ToString().Trim() };
            }

            var buildOutput = output + "\n" + errors;
            var fixes = ApplyFixes(buildOutput);

            if (fixes.Count == 0)
            {
                report.AppendLine("BUILD FAILED — cannot auto-fix:");
                report.Append(SummarizeErrors(buildOutput));
                return new ToolResult { Success = false, Content = report.ToString().Trim(), Error = "Build failed" };
            }

            report.AppendLine($"[Round {round}] Auto-fixed {fixes.Count} error(s):");
            foreach (var fix in fixes)
                report.AppendLine($"  {fix}");
        }

        // Final build after all fix rounds
        var final = await RunBuildAsync(path, config, ct);
        if (final.exitCode == 0)
        {
            report.AppendLine("BUILD SUCCESS after auto-fixes");
            return new ToolResult { Success = true, Content = report.ToString().Trim() };
        }

        report.AppendLine("BUILD FAILED — remaining errors:");
        report.Append(SummarizeErrors(final.output + "\n" + final.errors));
        return new ToolResult { Success = false, Content = report.ToString().Trim(), Error = "Build failed after auto-fix" };
    }

    private static async Task<(int exitCode, string output, string errors)> RunBuildAsync(
        string path, string config, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"build \"{path}\" --configuration {config} --no-incremental",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var process = Process.Start(psi);
        if (process == null) return (-1, "", "Failed to start dotnet");

        var output = await process.StandardOutput.ReadToEndAsync(ct);
        var errors = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return (process.ExitCode, output, errors);
    }

    private List<string> ApplyFixes(string buildOutput)
    {
        var fixes = new List<string>();
        var lines = buildOutput.Split('\n');

        // Track what we've added per file to avoid duplicates
        var usingsAdded = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var nullableFixed = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();

            // CS0246: The type or namespace name 'X' could not be found
            var m = Regex.Match(line, @"^(.+?)\((\d+),\d+\).*error CS0246.*?'([^']+)'");
            if (m.Success)
            {
                var file = m.Groups[1].Value.Trim();
                var typeName = StripGenericSuffix(m.Groups[3].Value);
                if (TryAddMissingUsing(file, typeName, usingsAdded))
                    fixes.Add($"CS0246: added using for '{typeName}' in {Path.GetFileName(file)}");
                continue;
            }

            // CS0234: The type or namespace name 'X' does not exist in the namespace 'Y'
            m = Regex.Match(line, @"^(.+?)\((\d+),\d+\).*error CS0234.*?'([^']+)'.*?'([^']+)'");
            if (m.Success)
            {
                var file = m.Groups[1].Value.Trim();
                var typeName = StripGenericSuffix(m.Groups[3].Value);
                if (TryAddMissingUsing(file, typeName, usingsAdded))
                    fixes.Add($"CS0234: added using for '{typeName}' in {Path.GetFileName(file)}");
                continue;
            }

            // CS8618: Non-nullable property 'X' must contain a non-null value
            m = Regex.Match(line, @"^(.+?)\((\d+),\d+\).*(?:error|warning) CS8618.*?'([^']+)'");
            if (m.Success)
            {
                var file = m.Groups[1].Value.Trim();
                var lineNum = int.Parse(m.Groups[2].Value);
                var propName = m.Groups[3].Value;

                if (!nullableFixed.ContainsKey(file))
                    nullableFixed[file] = new List<string>();
                if (!nullableFixed[file].Contains(propName))
                    nullableFixed[file].Add(propName);
            }
        }

        // Apply CS8618 fixes (batch per file)
        foreach (var (file, props) in nullableFixed)
        {
            var count = FixNullableProperties(file, props);
            if (count > 0)
                fixes.Add($"CS8618: initialized {count} non-nullable prop(s) in {Path.GetFileName(file)}");
        }

        return fixes;
    }

    private static bool TryAddMissingUsing(
        string filePath,
        string typeName,
        Dictionary<string, HashSet<string>> usingsAdded)
    {
        if (!TypeToNamespace.TryGetValue(typeName, out var ns))
            return false;

        if (!usingsAdded.ContainsKey(filePath))
            usingsAdded[filePath] = new HashSet<string>();
        if (!usingsAdded[filePath].Add(ns))
            return false; // Already added this round

        try
        {
            if (!File.Exists(filePath)) return false;
            var content = File.ReadAllText(filePath);

            var usingLine = $"using {ns};";
            if (content.Contains(usingLine)) return false;

            // Insert after last existing using statement
            var lastUsing = Regex.Matches(content, @"^using\s+[^;]+;\s*$", RegexOptions.Multiline);
            if (lastUsing.Count > 0)
            {
                var last = lastUsing[^1];
                var insertPos = last.Index + last.Length;
                content = content.Insert(insertPos, usingLine + Environment.NewLine);
            }
            else
            {
                // No usings — add before namespace or at top
                var nsMatch = Regex.Match(content, @"^namespace\s+", RegexOptions.Multiline);
                if (nsMatch.Success)
                    content = content.Insert(nsMatch.Index, usingLine + Environment.NewLine + Environment.NewLine);
                else
                    content = usingLine + Environment.NewLine + content;
            }

            File.WriteAllText(filePath, content);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static int FixNullableProperties(string filePath, List<string> propNames)
    {
        try
        {
            if (!File.Exists(filePath)) return 0;
            var content = File.ReadAllText(filePath);
            var fixCount = 0;

            foreach (var propName in propNames)
            {
                // Match: SomeType PropName { get; set; } (without existing initializer)
                // Captures up to the closing } of the accessor block
                var pattern = new Regex(
                    @"(\s" + Regex.Escape(propName) + @"\s*\{[^}]*\})\s*$",
                    RegexOptions.Multiline);

                var match = pattern.Match(content);
                if (!match.Success) continue;

                // Check there's no = initializer already
                var afterBrace = match.Index + match.Length;
                var remaining = afterBrace < content.Length ? content[afterBrace..].TrimStart() : "";
                if (remaining.StartsWith("=")) continue;

                // Insert = null!; after the closing brace
                content = content[..(match.Index + match.Length)] + " = null!;" + content[(match.Index + match.Length)..];
                fixCount++;
            }

            if (fixCount > 0)
                File.WriteAllText(filePath, content);
            return fixCount;
        }
        catch
        {
            return 0;
        }
    }

    private static string StripGenericSuffix(string typeName)
    {
        // "List<int>" → "List", "Dictionary<string, int>" → "Dictionary"
        var idx = typeName.IndexOf('<');
        return idx > 0 ? typeName[..idx] : typeName;
    }

    private static string SummarizeErrors(string buildOutput)
    {
        var sb = new StringBuilder();
        var errorLines = buildOutput.Split('\n')
            .Where(l => l.Contains(" error CS") || l.Contains(" error FS") || l.Contains(" warning CS8618"))
            .Select(l => l.Trim())
            .Distinct()
            .Take(15)
            .ToList();

        foreach (var line in errorLines)
            sb.AppendLine(line);

        if (errorLines.Count == 0)
        {
            // Fallback: show raw output
            var trimmed = buildOutput.Trim();
            sb.AppendLine(trimmed.Length > 1500 ? trimmed[..1500] + "..." : trimmed);
        }

        return sb.ToString();
    }
}
