using Spectre.Console;
using NETBrain.Interactive;
using NETBrain.Interactive.DependencyInjection;
using NETBrain.Interactive.Localization;
using NETBrain.Interactive.Onboarding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Parse --lang before any output
string? langArg = null;
var langIndex = Array.IndexOf(args, "--lang");
if (langIndex >= 0 && langIndex + 1 < args.Length)
    langArg = args[langIndex + 1];

// If no explicit --lang, try to load saved language from onboarding
if (langArg == null)
{
    var savedLang = OnboardingWizard.GetSavedLanguage();
    if (savedLang != null)
        langArg = savedLang;
}

Lang.Initialize(langArg);

// Parse --AtomicBlonde (skip all write confirmations)
var atomicBlonde = Array.IndexOf(args, "--AtomicBlonde") >= 0;

// Parse --Xtrict (test-guarded workflow: run tests before & after each change)
var xtrict = Array.IndexOf(args, "--Xtrict") >= 0;

// Parse --max-iterations N (max agent turns per request, default 30)
var maxIterations = 30;
var maxIterIndex = Array.IndexOf(args, "--max-iterations");
if (maxIterIndex >= 0 && maxIterIndex + 1 < args.Length && int.TryParse(args[maxIterIndex + 1], out var parsedMaxIter))
    maxIterations = parsedMaxIter;

// Run onboarding wizard if not completed yet
if (!OnboardingWizard.IsOnboardingCompleted())
{
    var accepted = await OnboardingWizard.RunAsync();
    if (!accepted)
        return 1;

    // Re-initialize Lang with the language chosen during onboarding
    var onboardingLang = OnboardingWizard.GetSavedLanguage();
    if (onboardingLang != null)
        Lang.Initialize(onboardingLang);
}

// Handle Ctrl+C gracefully
var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

// Detect project directory (walk up looking for .csproj or .sln)
var detectedDir = DetectProjectDirectory();
var isEmptyProject = detectedDir == null;
var projectDir = detectedDir ?? Directory.GetCurrentDirectory();

// Setup Dependency Injection
var services = new ServiceCollection();

// Logging
services.AddLogging(builder =>
    builder.SetMinimumLevel(LogLevel.Warning).AddConsole());

// NETBrain services - ILLMClient is loaded internally if config exists
services.AddNETBrain(projectDir, skipConfirmations: atomicBlonde, strictTestMode: xtrict, maxIterations: maxIterations);

// Build service provider
var serviceProvider = services.BuildServiceProvider();

// Get the InteractiveAgent from DI
var agent = serviceProvider.GetRequiredService<InteractiveAgent>();

// Non-interactive mode: netbrain -c "analyze"
var commandIndex = Array.IndexOf(args, "--command");
if (commandIndex < 0) commandIndex = Array.IndexOf(args, "-c");

if (commandIndex >= 0 && commandIndex + 1 < args.Length)
{
    var command = args[commandIndex + 1];
    await WaitForIndexing(agent);
    try
    {
        await agent.ProcessAsync(command);
    }
    catch (Exception ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(Lang.Get("error_prefix", ex.Message))}[/]");
        return 1;
    }
    return 0;
}

// Autonomous mode (legacy alias): diana --auto "Create an inventory system"
var autoIndex = Array.IndexOf(args, "--auto");
if (autoIndex >= 0 && autoIndex + 1 < args.Length)
{
    var goal = args[autoIndex + 1];
    if (!agent.IsLLMConfigured)
    {
        AnsiConsole.MarkupLine($"[red]{Lang.Get("llm_not_configured_auto")}[/]");
        return 1;
    }
    await WaitForIndexing(agent);
    try
    {
        await agent.ProcessAsync(goal);
    }
    catch (Exception ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(Lang.Get("error_prefix", ex.Message))}[/]");
        return 1;
    }
    return 0;
}

// Single query mode: netbrain "what does this project do?"
if (args.Length > 0 && !args[0].StartsWith("-"))
{
    var query = string.Join(" ", args);
    await WaitForIndexing(agent);
    try
    {
        await agent.ProcessAsync(query);
    }
    catch (Exception ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(Lang.Get("error_prefix", ex.Message))}[/]");
        return 1;
    }
    return 0;
}

// Interactive chat mode
await PrintBannerAsync(projectDir, agent, isEmptyProject, maxIterations);

while (!cts.Token.IsCancellationRequested)
{
    string input;
    try
    {
        input = ReadMultiLineInput();
    }
    catch (OperationCanceledException)
    {
        break;
    }

    if (string.IsNullOrWhiteSpace(input)) continue;

    var lower = input.Trim().ToLower();
    if (lower == "exit" || lower == "quit" || lower == "/exit" || lower == "/quit")
        break;

    try
    {
        await agent.ProcessAsync(input);
    }
    catch (OperationCanceledException)
    {
        AnsiConsole.MarkupLine($"[yellow]{Lang.Get("cancelled")}[/]");
    }
    catch (Exception ex)
    {
        var errorMsg = ex.Message ?? ex.GetType().Name;
        AnsiConsole.MarkupLine($"[red]Error: {Markup.Escape(errorMsg)}[/]");
        if (ex.InnerException != null)
            AnsiConsole.MarkupLine($"[dim red]  → {Markup.Escape(ex.InnerException.Message)}[/]");
    }
}

AnsiConsole.MarkupLine($"[dim]{Lang.Get("goodbye")}[/]");
return 0;

// --- Helpers ---

static string? DetectProjectDirectory()
{
    var dir = Directory.GetCurrentDirectory();

    for (int i = 0; i < 6; i++)
    {
        if (Directory.GetFiles(dir, "*.sln").Any() ||
            Directory.GetFiles(dir, "*.csproj").Any())
        {
            return dir;
        }

        var parent = Directory.GetParent(dir);
        if (parent == null) break;
        dir = parent.FullName;
    }

    return null;
}

static async Task WaitForIndexing(InteractiveAgent agent)
{
    if (!agent.IsIndexing) return;
    await AnsiConsole.Status()
        .Spinner(Spinner.Known.Dots)
        .SpinnerStyle(Style.Parse("blue"))
        .StartAsync(Lang.Get("indexing_project"), async _ =>
        {
            while (agent.IsIndexing)
                await Task.Delay(200);
        });
}

/// <summary>
/// Reads multiline input from the console.
/// - Automatically detects pastes (buffered input after Enter)
/// - Backslash (\) at end of line = explicit continuation
/// - Empty submit on a continuation line finishes input
/// </summary>
static string ReadMultiLineInput()
{
    AnsiConsole.Markup("[green]>[/] ");
    var lines = new List<string>();
    var isFirstLine = true;

    while (true)
    {
        var line = Console.ReadLine();
        if (line == null) throw new OperationCanceledException(); // Ctrl+C / EOF

        // Check for backslash continuation
        if (line.EndsWith('\\'))
        {
            lines.Add(line[..^1]); // strip trailing backslash
            AnsiConsole.Markup("[green].[/] ");
            isFirstLine = false;
            continue;
        }

        lines.Add(line);

        // Paste detection: if more input is immediately buffered, keep reading
        // Small delay to let paste buffer flush into stdin
        Thread.Sleep(30);
        if (Console.KeyAvailable)
        {
            isFirstLine = false;
            continue;
        }

        // No more buffered input → done
        break;
    }

    var result = string.Join("\n", lines);

    // If multiline, show a dim indicator of how many lines were captured
    if (!isFirstLine)
        AnsiConsole.MarkupLine($"[dim]({lines.Count} lines)[/]");

    return result;
}

static async Task PrintBannerAsync(string projectDir, InteractiveAgent agent, bool isEmptyProject = false, int maxIterations = 30)
{
    DianaBanner.Show();

    // Wait for indexing with spinner if still running
    if (agent.IsIndexing)
    {
        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("blue"))
            .StartAsync(Lang.Get("indexing_project_files", agent.IndexedFileCount), async ctx =>
            {
                while (agent.IsIndexing)
                {
                    ctx.Status(Lang.Get("indexing_project_files", agent.IndexedFileCount));
                    await Task.Delay(250);
                }
            });
    }

    // Info grid
    var grid = new Grid();
    grid.AddColumn(new GridColumn().NoWrap().PadRight(2));
    grid.AddColumn(new GridColumn());

    if (isEmptyProject)
    {
        grid.AddRow("[dim]Directory[/]", $"[blue]{Markup.Escape(projectDir)}[/]");
        grid.AddRow("[dim]Mode[/]", $"[yellow]{Lang.Get("banner_empty_mode")}[/]");
    }
    else
    {
        grid.AddRow("[dim]Project[/]", $"[blue]{Markup.Escape(projectDir)}[/]");
    }

    if (agent.ProviderInfo != null)
        grid.AddRow("[dim]LLM[/]", $"[green]{Markup.Escape(agent.ProviderInfo)}[/]");
    else
        grid.AddRow("[dim]LLM[/]", $"[yellow]{Lang.Get("banner_llm_not_configured")}[/]");

    grid.AddRow("[dim]Max turns[/]", $"[blue]{maxIterations}[/]");

    // Index summary
    if (!isEmptyProject)
    {
        var indexText = agent.IndexSummary != null
            ? $"[green]✓ {Markup.Escape(agent.IndexSummary)}[/]"
            : agent.IndexedFileCount > 0
                ? $"[green]✓ {agent.IndexedFileCount} files indexed ({agent.EmbeddingLabel})[/]"
                : "[dim]no index[/]";
        grid.AddRow("[dim]Index[/]", indexText);
    }

    AnsiConsole.Write(grid);
    AnsiConsole.WriteLine();

    if (isEmptyProject)
    {
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("banner_empty_hint")}[/]");
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("banner_empty_example")}[/]");
    }
    else
    {
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("banner_prompt_hint")}[/]");
    }

    DianaConsole.Separator();
    AnsiConsole.WriteLine();
}
