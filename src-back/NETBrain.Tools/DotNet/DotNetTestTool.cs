using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.DotNet;

public class DotNetTestTool : IToolHandler
{
    public string Name => "dotnet_test";
    public string Description => "Run .NET tests and get structured results (passed/failed/skipped counts and failure details)";
    private readonly ILogger<DotNetTestTool> _logger;

    public DotNetTestTool(ILogger<DotNetTestTool> logger) => _logger = logger;

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var path = parameters.GetValueOrDefault("path")?.ToString();
        if (string.IsNullOrEmpty(path))
            return new ToolResult { Success = false, Error = "Missing required parameter: path" };

        var config = parameters.GetValueOrDefault("configuration")?.ToString() ?? "Debug";
        var filter = parameters.GetValueOrDefault("filter")?.ToString();

        var args = $"test \"{path}\" --configuration {config} --verbosity normal";
        if (!string.IsNullOrEmpty(filter))
            args += $" --filter \"{filter}\"";

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(120));

        using var process = Process.Start(psi);
        if (process == null)
            return new ToolResult { Success = false, Error = "Failed to start dotnet test" };

        var stdout = await process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = await process.StandardError.ReadToEndAsync(cts.Token);
        await process.WaitForExitAsync(cts.Token);

        var parsed = ParseTestOutput(stdout);
        var allPassed = process.ExitCode == 0;

        var result = new StringBuilder();
        result.AppendLine($"Test run {(allPassed ? "PASSED" : "FAILED")}");
        result.AppendLine($"  Passed: {parsed.Passed}  Failed: {parsed.Failed}  Skipped: {parsed.Skipped}  Total: {parsed.Total}");

        if (parsed.Failures.Count > 0)
        {
            result.AppendLine();
            result.AppendLine("FAILURES:");
            foreach (var f in parsed.Failures)
            {
                result.AppendLine($"  X {f.TestName}");
                if (!string.IsNullOrEmpty(f.ErrorMessage))
                    result.AppendLine($"    Error: {f.ErrorMessage}");
                if (!string.IsNullOrEmpty(f.Location))
                    result.AppendLine($"    at {f.Location}");
            }
        }

        // Append raw output (truncated) when there are failures for extra context
        if (!allPassed)
        {
            var raw = stdout;
            if (!string.IsNullOrEmpty(stderr))
                raw += "\n" + stderr;
            if (raw.Length > 3000)
                raw = raw[..3000] + "\n... [truncated]";
            result.AppendLine();
            result.AppendLine("RAW OUTPUT:");
            result.AppendLine(raw);
        }

        return new ToolResult
        {
            Success = allPassed,
            Content = result.ToString(),
            Error = allPassed ? null : $"{parsed.Failed} test(s) failed"
        };
    }

    private static TestParseResult ParseTestOutput(string output)
    {
        var result = new TestParseResult();

        // Parse summary line: "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3"
        // or "Failed!  - Failed:     1, Passed:     2, Skipped:     0, Total:     3"
        var summaryMatch = Regex.Match(output,
            @"(?:Passed|Failed)!\s*-\s*Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)");
        if (summaryMatch.Success)
        {
            result.Failed = int.Parse(summaryMatch.Groups[1].Value);
            result.Passed = int.Parse(summaryMatch.Groups[2].Value);
            result.Skipped = int.Parse(summaryMatch.Groups[3].Value);
            result.Total = int.Parse(summaryMatch.Groups[4].Value);
        }

        // Parse individual failures: "  Failed TestMethodName [< 1 ms]"
        // followed by error message and stack trace
        var lines = output.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            var failMatch = Regex.Match(line, @"^\s*Failed\s+(\S+)");
            if (!failMatch.Success) continue;

            var failure = new TestFailure { TestName = failMatch.Groups[1].Value };

            // Look ahead for error message and stack trace
            for (int j = i + 1; j < lines.Length && j < i + 20; j++)
            {
                var nextLine = lines[j].TrimEnd();
                if (string.IsNullOrWhiteSpace(nextLine)) continue;

                // Stack trace line with file path
                var stackMatch = Regex.Match(nextLine, @"in\s+(.+):line\s+(\d+)");
                if (stackMatch.Success)
                {
                    failure.Location = $"{stackMatch.Groups[1].Value}:{stackMatch.Groups[2].Value}";
                    break;
                }

                // Error message (usually starts with spaces after "Failed TestName")
                if (string.IsNullOrEmpty(failure.ErrorMessage) && nextLine.TrimStart().Length > 0
                    && !nextLine.TrimStart().StartsWith("Stack Trace:")
                    && !nextLine.TrimStart().StartsWith("at "))
                {
                    failure.ErrorMessage = nextLine.Trim();
                }
            }

            result.Failures.Add(failure);
        }

        return result;
    }

    private class TestParseResult
    {
        public int Passed { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public int Total { get; set; }
        public List<TestFailure> Failures { get; set; } = new();
    }

    private class TestFailure
    {
        public string TestName { get; set; } = "";
        public string? ErrorMessage { get; set; }
        public string? Location { get; set; }
    }
}
