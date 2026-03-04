using NETBrain.Core.Protocol;
using Spectre.Console;

namespace NETBrain.Interactive;

/// <summary>
/// Renders rich detail below tool one-liners and LLM commentary between tool calls.
/// Presentation only — zero business logic.
/// </summary>
public static class ToolResultRenderer
{
    private const int MaxCommentaryLength = 300;
    private const int MaxDiffLines = 8;
    private const int MaxPreviewLines = 5;
    private const int MaxOutputLines = 4;

    /// <summary>
    /// Displays LLM reasoning/commentary text (dim italic) before tool calls.
    /// </summary>
    public static void RenderLLMCommentary(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return;

        var text = content.Trim();
        if (text.Length > MaxCommentaryLength)
            text = text[..MaxCommentaryLength] + "...";

        AnsiConsole.MarkupLine($"  [dim italic]{Markup.Escape(text)}[/]");
        AnsiConsole.WriteLine();
    }

    /// <summary>
    /// Renders rich detail below a tool one-liner based on tool type.
    /// </summary>
    public static void RenderDetail(ToolCall tc, ToolResult result)
    {
        var maxWidth = DianaConsole.SafeWindowWidth - 8;

        try
        {
            switch (tc.Name)
            {
                case "edit_file":
                    RenderEditFile(tc, maxWidth);
                    break;
                case "find_and_replace":
                    RenderFindAndReplace(tc, maxWidth);
                    break;
                case "write_file":
                    RenderWriteFile(tc, result, maxWidth);
                    break;
                case "read_file":
                    RenderReadFile(result);
                    break;
                case "run_command":
                    RenderRunCommand(result, maxWidth);
                    break;
                case "search_code":
                case "search_knowledge":
                    RenderSearchResult(result);
                    break;
                case "list_directory":
                    RenderListDirectory(result);
                    break;
                case "insert_at_line":
                    RenderInsertAtLine(tc, maxWidth);
                    break;
                case "delete_lines":
                    RenderDeleteLines(tc);
                    break;
            }
        }
        catch
        {
            // Never crash the agent loop for rendering
        }
    }

    private static void RenderEditFile(ToolCall tc, int maxWidth)
    {
        var oldContent = GetArg(tc, "old_content");
        var newContent = GetArg(tc, "new_content");
        if (string.IsNullOrEmpty(oldContent) && string.IsNullOrEmpty(newContent)) return;

        var oldLines = (oldContent ?? "").Split('\n');
        var newLines = (newContent ?? "").Split('\n');

        foreach (var line in oldLines.Take(MaxDiffLines))
        {
            var escaped = Markup.Escape(TruncateLine(line.TrimEnd('\r'), maxWidth));
            AnsiConsole.MarkupLine($"    [red]-{escaped}[/]");
        }
        if (oldLines.Length > MaxDiffLines)
            AnsiConsole.MarkupLine($"    [dim]... ({oldLines.Length - MaxDiffLines} more lines)[/]");

        foreach (var line in newLines.Take(MaxDiffLines))
        {
            var escaped = Markup.Escape(TruncateLine(line.TrimEnd('\r'), maxWidth));
            AnsiConsole.MarkupLine($"    [green]+{escaped}[/]");
        }
        if (newLines.Length > MaxDiffLines)
            AnsiConsole.MarkupLine($"    [dim]... ({newLines.Length - MaxDiffLines} more lines)[/]");
    }

    private static void RenderFindAndReplace(ToolCall tc, int maxWidth)
    {
        var search = GetArg(tc, "search");
        var replace = GetArg(tc, "replace");
        if (string.IsNullOrEmpty(search) && string.IsNullOrEmpty(replace)) return;

        var searchEsc = Markup.Escape(TruncateLine(search ?? "", maxWidth));
        var replaceEsc = Markup.Escape(TruncateLine(replace ?? "", maxWidth));
        AnsiConsole.MarkupLine($"    [red]{searchEsc}[/] [dim]\u2192[/] [green]{replaceEsc}[/]");
    }

    private static void RenderWriteFile(ToolCall tc, ToolResult result, int maxWidth)
    {
        var path = GetArg(tc, "path") ?? "";
        var content = GetArg(tc, "content") ?? "";
        var lines = content.Split('\n');

        foreach (var line in lines.Take(MaxPreviewLines))
        {
            var escaped = Markup.Escape(TruncateLine(line.TrimEnd('\r'), maxWidth));
            AnsiConsole.MarkupLine($"    [green]{escaped}[/]");
        }
        if (lines.Length > MaxPreviewLines)
            AnsiConsole.MarkupLine($"    [dim]... ({lines.Length} lines total)[/]");
    }

    private static void RenderReadFile(ToolResult result)
    {
        if (!result.Success || string.IsNullOrEmpty(result.Content)) return;

        var lineCount = result.Content.Split('\n').Length;
        AnsiConsole.MarkupLine($"    [dim]Read {lineCount} lines[/]");
    }

    private static void RenderRunCommand(ToolResult result, int maxWidth)
    {
        if (string.IsNullOrEmpty(result.Content)) return;

        var lines = result.Content.Split('\n');
        if (lines.Length <= MaxOutputLines * 2)
        {
            // Short output: show all
            foreach (var line in lines)
            {
                var escaped = Markup.Escape(TruncateLine(line.TrimEnd('\r'), maxWidth));
                AnsiConsole.MarkupLine($"    [dim]{escaped}[/]");
            }
        }
        else
        {
            // Long output: first N and last N
            foreach (var line in lines.Take(MaxOutputLines))
            {
                var escaped = Markup.Escape(TruncateLine(line.TrimEnd('\r'), maxWidth));
                AnsiConsole.MarkupLine($"    [dim]{escaped}[/]");
            }
            AnsiConsole.MarkupLine($"    [dim]... ({lines.Length - MaxOutputLines * 2} more lines) ...[/]");
            foreach (var line in lines.TakeLast(MaxOutputLines))
            {
                var escaped = Markup.Escape(TruncateLine(line.TrimEnd('\r'), maxWidth));
                AnsiConsole.MarkupLine($"    [dim]{escaped}[/]");
            }
        }
    }

    private static void RenderSearchResult(ToolResult result)
    {
        if (!result.Success || string.IsNullOrEmpty(result.Content)) return;

        // Count results by counting non-empty lines or JSON entries
        var lines = result.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var count = lines.Length;
        AnsiConsole.MarkupLine($"    [dim]Found {count} result(s)[/]");
    }

    private static void RenderListDirectory(ToolResult result)
    {
        if (!result.Success || string.IsNullOrEmpty(result.Content)) return;

        var lines = result.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var dirs = lines.Count(l => l.TrimEnd().EndsWith('/') || l.TrimEnd().EndsWith('\\') || l.Contains("[DIR]"));
        var files = lines.Length - dirs;
        AnsiConsole.MarkupLine($"    [dim]{dirs} directories, {files} files[/]");
    }

    private static void RenderInsertAtLine(ToolCall tc, int maxWidth)
    {
        var lineNum = GetArg(tc, "line_number") ?? "?";
        var content = GetArg(tc, "content") ?? "";
        var firstLine = content.Split('\n').FirstOrDefault() ?? "";
        var escaped = Markup.Escape(TruncateLine(firstLine.TrimEnd('\r'), maxWidth));
        var totalLines = content.Split('\n').Length;
        var suffix = totalLines > 1 ? $" [dim]({totalLines} lines)[/]" : "";
        AnsiConsole.MarkupLine($"    [dim]Line {Markup.Escape(lineNum)}:[/] [green]{escaped}[/]{suffix}");
    }

    private static void RenderDeleteLines(ToolCall tc)
    {
        var start = GetArg(tc, "start_line");
        var end = GetArg(tc, "end_line");
        var match = GetArg(tc, "content_match");

        if (start != null && end != null)
            AnsiConsole.MarkupLine($"    [dim]Deleted lines {Markup.Escape(start)}-{Markup.Escape(end)}[/]");
        else if (match != null)
            AnsiConsole.MarkupLine($"    [dim]Deleted matching: {Markup.Escape(TruncateLine(match, 60))}[/]");
    }

    private static string? GetArg(ToolCall tc, string key)
    {
        return tc.Arguments.TryGetValue(key, out var val) ? val?.ToString() : null;
    }

    private static string TruncateLine(string line, int maxWidth)
    {
        if (maxWidth <= 0) maxWidth = 72;
        if (line.Length <= maxWidth) return line;
        return line[..(maxWidth - 3)] + "...";
    }
}
