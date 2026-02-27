using System.Text;
using NETBrain.Core.Protocol;

namespace NETBrain.Tools.Git;

public class GitStatusTool : IToolHandler
{
    public string Name => "git_status";
    public string Description => "Get current git status: branch name, modified, staged, and untracked files";

    private readonly string _workingDirectory;

    public GitStatusTool(string workingDirectory)
    {
        _workingDirectory = workingDirectory;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            // Get current branch
            var (branchExit, branchOut, _) = await GitHelper.RunGitAsync(
                "branch --show-current", _workingDirectory, ct);

            var branch = branchExit == 0 ? branchOut.Trim() : "(unknown)";

            // Get porcelain status
            var (statusExit, statusOut, statusErr) = await GitHelper.RunGitAsync(
                "status --porcelain", _workingDirectory, ct);

            if (statusExit != 0)
                return new ToolResult { Success = false, Error = $"git status failed: {statusErr}" };

            var sb = new StringBuilder();
            sb.AppendLine($"Branch: {branch}");

            if (string.IsNullOrWhiteSpace(statusOut))
            {
                sb.AppendLine("Working tree clean — no changes.");
                return new ToolResult { Success = true, Content = sb.ToString() };
            }

            var staged = new List<string>();
            var modified = new List<string>();
            var untracked = new List<string>();
            var deleted = new List<string>();

            foreach (var line in statusOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length < 3) continue;
                var index = line[0];
                var work = line[1];
                var file = line[3..];

                // Staged changes (index column)
                if (index is 'A' or 'M' or 'D' or 'R')
                    staged.Add($"  {index} {file}");

                // Working tree changes (work column)
                if (work == 'M')
                    modified.Add($"  {file}");
                else if (work == 'D')
                    deleted.Add($"  {file}");
                else if (index == '?')
                    untracked.Add($"  {file}");
            }

            if (staged.Count > 0)
            {
                sb.AppendLine($"\nStaged ({staged.Count}):");
                staged.ForEach(f => sb.AppendLine(f));
            }
            if (modified.Count > 0)
            {
                sb.AppendLine($"\nModified ({modified.Count}):");
                modified.ForEach(f => sb.AppendLine(f));
            }
            if (deleted.Count > 0)
            {
                sb.AppendLine($"\nDeleted ({deleted.Count}):");
                deleted.ForEach(f => sb.AppendLine(f));
            }
            if (untracked.Count > 0)
            {
                sb.AppendLine($"\nUntracked ({untracked.Count}):");
                untracked.ForEach(f => sb.AppendLine(f));
            }

            return new ToolResult { Success = true, Content = sb.ToString() };
        }
        catch (Exception ex)
        {
            return new ToolResult { Success = false, Error = $"git_status error: {ex.Message}" };
        }
    }
}
