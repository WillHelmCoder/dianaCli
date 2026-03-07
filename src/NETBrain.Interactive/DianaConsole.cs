using NETBrain.Core.Protocol;
using NETBrain.Interactive.Localization;
using NETBrain.LLM;
using Spectre.Console;

namespace NETBrain.Interactive;

public enum ConfirmResult { Yes, No, All }

/// <summary>
/// Centralized console UX helpers for Diana CLI.
/// Presentation only — zero business logic.
/// </summary>
public static class DianaConsole
{
    private static string[] GetThinkingMessages() => new[]
    {
        Lang.Get("thinking"), Lang.Get("analyzing"), Lang.Get("reasoning"),
        Lang.Get("formulating"), Lang.Get("processing"), Lang.Get("evaluating")
    };

    public static int SafeWindowWidth
    {
        get
        {
            try { return Console.WindowWidth; }
            catch { return 80; }
        }
    }

    /// <summary>Rule line before each assistant response: ──── diana ────</summary>
    public static void ResponseHeader()
    {
        AnsiConsole.Write(new Rule("[blue]diana[/]") { Justification = Justify.Left, Style = Style.Parse("dim") });
    }

    /// <summary>Dim rule separator between turns.</summary>
    public static void Separator()
    {
        AnsiConsole.Write(new Rule { Style = Style.Parse("dim") });
    }

    /// <summary>Turn header shown from turn 2 onwards. Optionally shows model name.</summary>
    public static void TurnHeader(int turn, int max, string? model = null)
    {
        if (turn <= 1) return;
        var label = model != null ? $"[grey]turn {turn}/{max} · {model}[/]" : $"[grey]turn {turn}/{max}[/]";
        AnsiConsole.Write(new Rule(label) { Justification = Justify.Left, Style = Style.Parse("dim") });
    }

    /// <summary>
    /// Displays a tool result line:
    ///   ✓ read_file Program.cs            12ms
    ///   ✗ write_file Foo.cs  FAIL: ...
    /// </summary>
    public static void ToolResult(string name, string? displayArg, bool success, string? error, long ms)
    {
        var icon = success ? "[green]✓[/]" : "[red]✗[/]";
        var toolName = $"[blue]{Markup.Escape(name)}[/]";
        var arg = string.IsNullOrEmpty(displayArg) ? "" : $" [dim]{Markup.Escape(displayArg)}[/]";
        var timing = $"[dim]{ms}ms[/]";

        if (success)
        {
            // Right-align timing
            var plainLen = $"  ✓ {name} {displayArg ?? ""}".Length;
            var pad = Math.Max(1, SafeWindowWidth - plainLen - $"{ms}ms".Length - 2);
            AnsiConsole.MarkupLine($"  {icon} {toolName}{arg}{new string(' ', pad)}{timing}");
        }
        else
        {
            var errMsg = string.IsNullOrEmpty(error) ? "FAIL" : $"FAIL: {Markup.Escape(Truncate(error, 60))}";
            AnsiConsole.MarkupLine($"  {icon} {toolName}{arg}  [red]{errMsg}[/]");
        }
    }

    /// <summary>Extracts a short display arg from a tool call (filename, command, query).</summary>
    public static string? GetToolDisplayArg(ToolCall tc)
    {
        // Try common arg names in priority order
        foreach (var key in new[] { "path", "command", "query", "search", "template" })
        {
            if (tc.Arguments.TryGetValue(key, out var val) && val != null)
            {
                var s = val.ToString() ?? "";
                // For paths, show just the filename
                if (key == "path")
                    return Path.GetFileName(s);
                return Truncate(s, 40);
            }
        }
        return null;
    }

    /// <summary>Token count right-aligned.</summary>
    public static void TokenCount(int tokens)
    {
        if (tokens <= 0) return;
        var text = Lang.Get("token_count", tokens);
        var pad = Math.Max(0, SafeWindowWidth - text.Length - 1);
        AnsiConsole.MarkupLine($"[dim]{new string(' ', pad)}{text}[/]");
    }

    /// <summary>
    /// Wraps an async action with a Spectre spinner showing rotating thinking messages.
    /// </summary>
    public static async Task<T> WithThinkingAsync<T>(Func<Task<T>> action)
    {
        T result = default!;
        var messages = GetThinkingMessages();
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("blue"))
            .StartAsync(messages[0], async ctx =>
            {
                // Rotate messages in background
                using var cts = new CancellationTokenSource();
                var rotator = Task.Run(async () =>
                {
                    var i = 0;
                    while (!cts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(2000, cts.Token).ConfigureAwait(false);
                        i = (i + 1) % messages.Length;
                        ctx.Status(messages[i]);
                    }
                }, cts.Token);

                try
                {
                    result = await action();
                }
                finally
                {
                    cts.Cancel();
                    try { await rotator; } catch (OperationCanceledException) { }
                }
            });
        return result;
    }

    /// <summary>
    /// Shows "Thinking..." inline and clears it with \r when called back.
    /// Returns an Action to call when the first token arrives.
    /// </summary>
    public static Action InlineThinking()
    {
        var thinkingText = $"  {Lang.Get("thinking")}";
        Console.Write(thinkingText);
        return () =>
        {
            // Clear the thinking text
            Console.Write("\r" + new string(' ', thinkingText.Length + 2) + "\r");
        };
    }

    /// <summary>Tool spinner: shows ⠋ tool_name arg while tool executes.</summary>
    public static async Task<T> WithToolSpinnerAsync<T>(string toolName, string? displayArg, Func<Task<T>> action)
    {
        T result = default!;
        var label = string.IsNullOrEmpty(displayArg) ? toolName : $"{toolName} {displayArg}";
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("blue"))
            .StartAsync($"  [blue]{Markup.Escape(label)}[/]", async _ =>
            {
                result = await action();
            });
        return result;
    }

    /// <summary>
    /// Prompts the user to confirm execution of a write/dangerous tool.
    /// Returns Yes, No, or All (skip future confirmations).
    /// </summary>
    public static ConfirmResult ConfirmToolExecution(ToolCall tc)
    {
        var preview = GetToolPreview(tc);
        AnsiConsole.MarkupLine($"  [yellow]⚡ {Markup.Escape(tc.Name)}[/] [dim]{Markup.Escape(preview)}[/]");

        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("    [grey]Execute this operation?[/]")
                .HighlightStyle(Style.Parse("yellow"))
                .AddChoices("Yes", "No", "All (skip future confirmations)"));

        return choice switch
        {
            "Yes" => ConfirmResult.Yes,
            "All (skip future confirmations)" => ConfirmResult.All,
            _ => ConfirmResult.No
        };
    }

    /// <summary>Generates a short preview string for a tool call.</summary>
    private static string GetToolPreview(ToolCall tc)
    {
        switch (tc.Name)
        {
            case "write_file":
            {
                var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
                var content = tc.Arguments.TryGetValue("content", out var c) ? c?.ToString() ?? "" : "";
                var contentPreview = Truncate(content.ReplaceLineEndings(" "), 100);
                return $"{path}\n      Preview: {contentPreview} ({content.Length} chars)";
            }
            case "edit_file":
            {
                var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
                var old = tc.Arguments.TryGetValue("old_content", out var o) ? Truncate(o?.ToString()?.ReplaceLineEndings(" ") ?? "", 50) : "";
                var nw = tc.Arguments.TryGetValue("new_content", out var n) ? Truncate(n?.ToString()?.ReplaceLineEndings(" ") ?? "", 50) : "";
                return $"{path}\n      {old} → {nw}";
            }
            case "insert_at_line":
            {
                var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
                var line = tc.Arguments.TryGetValue("line_number", out var l) ? l?.ToString() ?? "" : "";
                var content = tc.Arguments.TryGetValue("content", out var c) ? Truncate(c?.ToString()?.ReplaceLineEndings(" ") ?? "", 80) : "";
                return $"{path} line {line}\n      {content}";
            }
            case "find_and_replace":
            {
                var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
                var search = tc.Arguments.TryGetValue("search", out var s) ? Truncate(s?.ToString() ?? "", 40) : "";
                var replace = tc.Arguments.TryGetValue("replace", out var r) ? Truncate(r?.ToString() ?? "", 40) : "";
                return $"{path}\n      \"{search}\" → \"{replace}\"";
            }
            case "delete_lines":
            {
                var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
                var start = tc.Arguments.TryGetValue("start_line", out var s) ? s?.ToString() : null;
                var end = tc.Arguments.TryGetValue("end_line", out var e) ? e?.ToString() : null;
                var match = tc.Arguments.TryGetValue("content_match", out var m) ? m?.ToString() : null;
                var detail = start != null && end != null ? $"lines {start}-{end}" : match != null ? $"matching \"{Truncate(match, 40)}\"" : "";
                return $"{path} {detail}";
            }
            case "append_to_file":
            {
                var path = tc.Arguments.TryGetValue("path", out var p) ? p?.ToString() ?? "" : "";
                var content = tc.Arguments.TryGetValue("content", out var c) ? Truncate(c?.ToString()?.ReplaceLineEndings(" ") ?? "", 80) : "";
                return $"{path}\n      {content}";
            }
            case "run_command":
            {
                var cmd = tc.Arguments.TryGetValue("command", out var c) ? c?.ToString() ?? "" : "";
                return cmd;
            }
            default:
                return GetToolDisplayArg(tc) ?? tc.Name;
        }
    }

    private static string Truncate(string s, int max)
    {
        if (s.Length <= max) return s;
        return s[..(max - 3)] + "...";
    }
}
