using System.Text;
using NETBrain.Core.Protocol;

namespace NETBrain.Tools.Git;

public class GitCommitTool : IToolHandler
{
    public string Name => "git_commit";
    public string Description => "Stage and commit changes to git. Specify files to stage specific files, or omit to stage all changes (git add -A).";

    private readonly string _workingDirectory;

    public GitCommitTool(string workingDirectory)
    {
        _workingDirectory = workingDirectory;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        try
        {
            // Validate required message parameter
            if (!parameters.TryGetValue("message", out var msgObj) || string.IsNullOrWhiteSpace(msgObj?.ToString()))
                return new ToolResult { Success = false, Error = "Parameter 'message' is required" };

            var message = msgObj.ToString()!;

            // Stage files
            string addArgs;
            if (parameters.TryGetValue("files", out var filesObj) && filesObj != null)
            {
                var filesStr = filesObj.ToString()!.Trim();
                if (!string.IsNullOrEmpty(filesStr))
                {
                    // Support comma-separated or space-separated file list
                    var files = filesStr.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    var quoted = string.Join(" ", files.Select(f => $"\"{f.Trim()}\""));
                    addArgs = $"add {quoted}";
                }
                else
                {
                    addArgs = "add -A";
                }
            }
            else
            {
                addArgs = "add -A";
            }

            // Run git add
            var (addExit, _, addErr) = await GitHelper.RunGitAsync(addArgs, _workingDirectory, ct);
            if (addExit != 0)
                return new ToolResult { Success = false, Error = $"git add failed: {addErr}" };

            // Run git commit
            var escapedMessage = message.Replace("\"", "\\\"");
            var (commitExit, commitOut, commitErr) = await GitHelper.RunGitAsync(
                $"commit -m \"{escapedMessage}\"", _workingDirectory, ct);

            if (commitExit != 0)
            {
                // Check for "nothing to commit" — not really an error
                if (commitOut.Contains("nothing to commit") || commitErr.Contains("nothing to commit"))
                    return new ToolResult { Success = true, Content = "Nothing to commit — working tree clean." };

                return new ToolResult { Success = false, Error = $"git commit failed: {commitErr}\n{commitOut}" };
            }

            // Parse commit hash from output (first line usually contains it)
            var sb = new StringBuilder();
            sb.AppendLine("Commit successful.");
            sb.AppendLine(commitOut.Trim());

            return new ToolResult { Success = true, Content = sb.ToString() };
        }
        catch (Exception ex)
        {
            return new ToolResult { Success = false, Error = $"git_commit error: {ex.Message}" };
        }
    }
}
