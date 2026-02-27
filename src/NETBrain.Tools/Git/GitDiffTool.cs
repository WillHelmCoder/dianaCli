using NETBrain.Core.Protocol;

namespace NETBrain.Tools.Git;

public class GitDiffTool : IToolHandler
{
    public string Name => "git_diff";
    public string Description => "Show git diff of changes (unstaged by default, or staged with staged=true)";

    private readonly string _workingDirectory;
    private const int MaxDiffLength = 6000;

    public GitDiffTool(string workingDirectory)
    {
        _workingDirectory = workingDirectory;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            var args = "diff";

            // Check staged flag
            var staged = false;
            if (parameters.TryGetValue("staged", out var stagedObj))
            {
                staged = stagedObj switch
                {
                    bool b => b,
                    string s => s.Equals("true", StringComparison.OrdinalIgnoreCase),
                    _ => false
                };
            }

            if (staged)
                args += " --staged";

            // Optional path filter
            if (parameters.TryGetValue("path", out var pathObj) && !string.IsNullOrWhiteSpace(pathObj?.ToString()))
                args += $" -- \"{pathObj}\"";

            var (exitCode, output, error) = await GitHelper.RunGitAsync(args, _workingDirectory, ct);

            if (exitCode != 0)
                return new ToolResult { Success = false, Error = $"git diff failed: {error}" };

            if (string.IsNullOrWhiteSpace(output))
                return new ToolResult { Success = true, Content = "No differences found." };

            // Truncate if too long
            if (output.Length > MaxDiffLength)
                output = output[..MaxDiffLength] + $"\n... [truncated, {output.Length - MaxDiffLength} chars omitted]";

            return new ToolResult { Success = true, Content = output };
        }
        catch (Exception ex)
        {
            return new ToolResult { Success = false, Error = $"git_diff error: {ex.Message}" };
        }
    }
}
