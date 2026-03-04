using Spectre.Console;

namespace NETBrain.Interactive;

public static class DianaBanner
{
    public const string Version = "1.3.2";

    /// <summary>
    /// Renders a clean banner using Spectre.Console FigletText.
    /// </summary>
    public static void Show()
    {
        try
        {
            AnsiConsole.WriteLine();

            var figlet = new FigletText("DIANA")
                .Color(Color.MediumPurple1);
            AnsiConsole.Write(figlet);

            AnsiConsole.Write(new Rule($"[dim].NET Development Agent v{Version}[/]")
                .RuleStyle(Style.Parse("purple"))
                .LeftJustified());

            AnsiConsole.WriteLine();
        }
        catch
        {
            AnsiConsole.MarkupLine("[mediumpurple1 bold]DIANA[/]");
            AnsiConsole.MarkupLine($"[dim].NET Development Agent v{Version}[/]");
            AnsiConsole.WriteLine();
        }
    }
}
