using System.Text.RegularExpressions;
using NETBrain.Core.Planning;

namespace NETBrain.Interactive.Agent;

/// <summary>
/// Explores and analyzes project structure before execution.
/// Uses direct filesystem access (no ToolRegistry dependency).
/// </summary>
public class ProjectExplorer
{
    private readonly string _baseDir;

    public ProjectExplorer(string baseDir)
    {
        _baseDir = baseDir;
    }

    public ProjectAnalysis Explore()
    {
        var analysis = new ProjectAnalysis { BaseDirectory = _baseDir };
        analysis.Projects = FindProjects();
        analysis.ProjectDependencies = AnalyzeProjectDependencies(analysis.Projects);
        analysis.Patterns = DetectPatterns();
        return analysis;
    }

    private List<ProjectInfo> FindProjects()
    {
        var projects = new List<ProjectInfo>();

        try
        {
            var csprojFiles = Directory.GetFiles(_baseDir, "*.csproj", SearchOption.AllDirectories)
                .Where(f => !f.Replace('\\', '/').Contains("/bin/") && !f.Replace('\\', '/').Contains("/obj/"))
                .ToList();

            foreach (var csproj in csprojFiles)
            {
                projects.Add(new ProjectInfo
                {
                    Name = Path.GetFileNameWithoutExtension(csproj),
                    Path = csproj,
                    Directory = Path.GetDirectoryName(csproj) ?? "",
                    RelativePath = Path.GetRelativePath(_baseDir, csproj)
                });
            }
        }
        catch { /* directory access errors */ }

        return projects;
    }

    private Dictionary<string, List<string>> AnalyzeProjectDependencies(List<ProjectInfo> projects)
    {
        var dependencies = new Dictionary<string, List<string>>();
        var refPattern = new Regex(@"Include=""([^""]+)""", RegexOptions.Compiled);

        foreach (var project in projects)
        {
            var deps = new List<string>();
            try
            {
                var content = File.ReadAllText(project.Path);
                foreach (var line in content.Split('\n'))
                {
                    if (!line.Contains("<ProjectReference")) continue;
                    var match = refPattern.Match(line);
                    if (match.Success)
                        deps.Add(Path.GetFileNameWithoutExtension(match.Groups[1].Value));
                }
            }
            catch { }
            dependencies[project.Name] = deps;
        }

        return dependencies;
    }

    private Dictionary<string, string> DetectPatterns()
    {
        var patterns = new Dictionary<string, string>();

        try
        {
            var csFiles = Directory.GetFiles(_baseDir, "*.cs", SearchOption.AllDirectories)
                .Where(f =>
                {
                    var normalized = f.Replace('\\', '/');
                    return !normalized.Contains("/bin/") && !normalized.Contains("/obj/");
                })
                .Take(30)
                .ToList();

            foreach (var file in csFiles)
            {
                try
                {
                    var content = File.ReadAllText(file);
                    if (content.Contains("public interface I") && !patterns.ContainsKey("Interfaces"))
                        patterns["Interfaces"] = "Yes";
                    if (content.Contains("record ") && !patterns.ContainsKey("Records"))
                        patterns["Records"] = "Yes";
                    if (content.Contains("async Task") && !patterns.ContainsKey("Async"))
                        patterns["Async"] = "Yes";
                    if (content.Contains("[Parameter]") && !patterns.ContainsKey("Blazor"))
                        patterns["Blazor"] = "Yes";
                    if (content.Contains("DbContext") && !patterns.ContainsKey("EFCore"))
                        patterns["EFCore"] = "Yes";
                    if (content.Contains("ILogger") && !patterns.ContainsKey("Logging"))
                        patterns["Logging"] = "Yes";
                }
                catch { }
            }
        }
        catch { }

        return patterns;
    }
}
