using System.Text.Json;
using NETBrain.Interactive.Localization;
using NETBrain.LLM;
using Spectre.Console;

namespace NETBrain.Interactive.Onboarding;

public static class OnboardingWizard
{
    internal static readonly string OnboardingDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".netbrain");

    internal static readonly string OnboardingPath = Path.Combine(OnboardingDir, "onboarding.json");

    internal static readonly string ConfigPath = Path.Combine(OnboardingDir, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static bool IsOnboardingCompleted()
    {
        if (!File.Exists(OnboardingPath)) return false;

        try
        {
            var json = File.ReadAllText(OnboardingPath);
            var state = JsonSerializer.Deserialize<OnboardingState>(json, JsonOptions);
            return state?.Completed == true;
        }
        catch
        {
            return false;
        }
    }

    public static string? GetSavedLanguage()
    {
        if (!File.Exists(OnboardingPath)) return null;

        try
        {
            var json = File.ReadAllText(OnboardingPath);
            var state = JsonSerializer.Deserialize<OnboardingState>(json, JsonOptions);
            return state?.Language;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Runs the onboarding wizard. Returns true if accepted, false if declined.
    /// Flow: Language → Compliance → LLM Key → ONNX Model → Ready
    /// </summary>
    public static async Task<bool> RunAsync()
    {
        DianaBanner.Show();

        // ── Step 1: Language selection (always trilingual) ──
        var selectedLang = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("[blue]Select language / Selecciona idioma / Selecione idioma[/]")
                .HighlightStyle(Style.Parse("mediumpurple1"))
                .AddChoices("English", "Español", "Português"));

        var lang = selectedLang switch
        {
            "Español" => "es",
            "Português" => "pt",
            _ => "en"
        };

        Lang.Initialize(lang);

        // ── Step 2: Compliance (Terms & Privacy) ──
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine(Lang.Get("onboarding_compliance_info"));
        AnsiConsole.MarkupLine($"  [link=https://www.diana.tools/compliance][blue underline]https://www.diana.tools/compliance[/][/]");
        AnsiConsole.WriteLine();

        var accepted = AskYesNo(Lang.Get("onboarding_accept_prompt"));

        if (!accepted)
        {
            AnsiConsole.MarkupLine($"[red]{Lang.Get("onboarding_declined_exit")}[/]");
            return false;
        }

        AnsiConsole.MarkupLine($"[green]  ✓ {Lang.Get("onboarding_terms_accepted")}[/]");
        AnsiConsole.WriteLine();

        // ── Step 3: LLM API Key ──
        AnsiConsole.Write(new Rule($"[blue]{Lang.Get("onboarding_llm_title")}[/]").LeftJustified().RuleStyle(Style.Parse("dim")));
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("onboarding_llm_explanation")}[/]");
        AnsiConsole.WriteLine();

        var provider = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title(Lang.Get("config_select"))
                .HighlightStyle(Style.Parse("mediumpurple1"))
                .AddChoices("OpenAI", "Claude", "Kimi"));

        var apiKey = AnsiConsole.Prompt(
            new TextPrompt<string>(Lang.Get("config_apikey", provider))
                .Secret()
                .Validate(val => !string.IsNullOrWhiteSpace(val)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]API key cannot be empty[/]")));

        var (model, analysisModel) = provider switch
        {
            "Kimi" => ("kimi-k2-turbo-preview", "kimi-k2-thinking"),
            "OpenAI" => ("gpt-4o", "o3"),
            "Claude" => ("claude-sonnet-4-6", "claude-opus-4-6"),
            _ => ("gpt-4o", "o3")
        };

        var llmConfig = new LLMConfig
        {
            Provider = provider,
            ApiKey = apiKey,
            Model = model,
            AnalysisModel = analysisModel
        };

        // Save LLM config globally (~/.netbrain/config.json)
        SaveLLMConfig(llmConfig);
        AnsiConsole.MarkupLine($"[green]  ✓ {Lang.Get("onboarding_llm_saved", provider)}[/]");
        AnsiConsole.WriteLine();

        // ── Step 4: ONNX Model Download ──
        AnsiConsole.Write(new Rule($"[blue]{Lang.Get("onboarding_model_title")}[/]").LeftJustified().RuleStyle(Style.Parse("dim")));
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"[dim]{Lang.Get("onboarding_model_explanation")}[/]");
        AnsiConsole.WriteLine();

        var downloadModel = AskYesNo(Lang.Get("onboarding_model_prompt"));

        if (downloadModel)
        {
            await DownloadModelAsync();
        }
        else
        {
            AnsiConsole.MarkupLine($"[dim]{Lang.Get("onboarding_model_skipped")}[/]");
        }

        AnsiConsole.WriteLine();

        // ── Save onboarding state ──
        var now = DateTime.UtcNow;
        var state = new OnboardingState
        {
            Completed = true,
            CompletedAt = now,
            Language = lang,
            PrivacyAccepted = true,
            TermsAccepted = true,
            PrivacyAcceptedAt = now,
            TermsAcceptedAt = now
        };

        SaveState(state);

        // ── Step 5: Ready message ──
        AnsiConsole.Write(new Rule().RuleStyle(Style.Parse("green")));
        AnsiConsole.MarkupLine($"[green bold]{Lang.Get("onboarding_ready")}[/]");
        AnsiConsole.WriteLine();

        return true;
    }

    private static async Task DownloadModelAsync()
    {
        try
        {
            var downloader = new NETBrain.VectorDB.ModelDownloader();

            if (downloader.IsModelAvailable())
            {
                AnsiConsole.MarkupLine($"[green]  ✓ {Lang.Get("model_already_downloaded")}[/]");
                return;
            }

            await AnsiConsole.Progress()
                .AutoClear(false)
                .Columns(
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new PercentageColumn(),
                    new SpinnerColumn())
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask($"[dim]{Lang.Get("model_downloading")}[/]", maxValue: 100);

                    await downloader.EnsureModelExistsAsync(new Progress<string>(msg =>
                    {
                        if (msg.Contains('%'))
                        {
                            var pctStr = msg.Split('%')[0];
                            var lastSpace = pctStr.LastIndexOf(' ');
                            if (lastSpace >= 0 && int.TryParse(pctStr[(lastSpace + 1)..], out var pct))
                                task.Value = pct;
                        }
                        task.Description = $"[dim]{Markup.Escape(msg)}[/]";
                    }));

                    task.Value = 100;
                });

            AnsiConsole.MarkupLine($"[green]  ✓ {Lang.Get("model_download_ok")}[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[yellow]{Lang.Get("model_download_fail", Markup.Escape(ex.Message))}[/]");
            AnsiConsole.MarkupLine($"[dim]{Lang.Get("onboarding_model_later")}[/]");
        }
    }

    private static void SaveLLMConfig(LLMConfig config)
    {
        var configJson = JsonSerializer.Serialize(config, JsonOptions);
        Directory.CreateDirectory(OnboardingDir);
        File.WriteAllText(ConfigPath, configJson);
    }

    internal static void ShowLegalDocument(string content, string title)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(Markup.Escape(content))
            .Header($"[blue]{Markup.Escape(title)}[/]")
            .Border(BoxBorder.Rounded)
            .BorderColor(Color.Blue)
            .Padding(1, 1));
    }

    private static bool AskYesNo(string prompt)
    {
        var input = AnsiConsole.Prompt(
            new TextPrompt<string>($"[yellow]{Markup.Escape(prompt)}[/]")
                .DefaultValue("Y")
                .AddChoice("Y")
                .AddChoice("N")
                .AddChoice("y")
                .AddChoice("n")
                .AddChoice("S")
                .AddChoice("s")
                .InvalidChoiceMessage("[red]Y/N[/]"));

        return input.ToUpper() is "Y" or "S";
    }

    private static void SaveState(OnboardingState state)
    {
        Directory.CreateDirectory(OnboardingDir);
        var json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(OnboardingPath, json);
    }
}
