namespace NETBrain.Core.Planning;

/// <summary>
/// A structured plan to achieve an objective.
/// </summary>
public class ProjectPlan
{
    public string Objective { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<PlanPhase> Phases { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public PlanStatus Status { get; set; } = PlanStatus.Pending;

    public int TotalTasks => Phases.Sum(p => p.Tasks.Count);
    public int CompletedTasks => Phases.Sum(p => p.Tasks.Count(t => t.Status == PlanTaskStatus.Completed));
    public double Progress => TotalTasks > 0 ? (double)CompletedTasks / TotalTasks * 100 : 0;
}

public class PlanPhase
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public int Order { get; set; }
    public List<PlanTask> Tasks { get; set; } = new();
    public PlanPhaseStatus Status { get; set; } = PlanPhaseStatus.Pending;
    public List<string> Dependencies { get; set; } = new();
}

public class PlanTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Description { get; set; } = string.Empty;
    public PlanTaskType Type { get; set; }
    public PlanTaskStatus Status { get; set; } = PlanTaskStatus.Pending;
    public string TargetPath { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public List<string> Dependencies { get; set; } = new();
    public string Result { get; set; } = string.Empty;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class ProjectAnalysis
{
    public string BaseDirectory { get; set; } = string.Empty;
    public List<ProjectInfo> Projects { get; set; } = new();
    public Dictionary<string, List<string>> ProjectDependencies { get; set; } = new();
    public Dictionary<string, string> Patterns { get; set; } = new();

    public string GetSummary()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Project: {Path.GetFileName(BaseDirectory)}");
        sb.AppendLine($"Sub-projects: {Projects.Count}");

        foreach (var proj in Projects)
        {
            var deps = ProjectDependencies.TryGetValue(proj.Name, out var d)
                ? string.Join(", ", d)
                : "none";
            sb.AppendLine($"  - {proj.Name} -> [{deps}]");
        }

        if (Patterns.Count > 0)
            sb.AppendLine($"Patterns: {string.Join(", ", Patterns.Keys)}");

        return sb.ToString();
    }
}

public class ProjectInfo
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string Directory { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
}

public enum PlanStatus { Pending, InProgress, Completed, Failed }
public enum PlanPhaseStatus { Pending, InProgress, Completed, Failed }
public enum PlanTaskStatus { Pending, InProgress, Completed, Failed, Skipped }

public enum PlanTaskType
{
    CreateFile,
    ModifyFile,
    CreateDirectory,
    Analyze,
    Build,
    Test,
    Refactor,
    Configure
}
