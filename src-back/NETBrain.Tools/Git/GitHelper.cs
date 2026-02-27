using System.Diagnostics;

namespace NETBrain.Tools.Git;

/// <summary>
/// Shared helper to execute git commands via Process.
/// </summary>
public static class GitHelper
{
    /// <summary>
    /// Runs a git command and returns (exitCode, stdout, stderr).
    /// </summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunGitAsync(
        string arguments, string workingDirectory, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi);
        if (process == null)
            return (-1, "", "Failed to start git process");

        var output = await process.StandardOutput.ReadToEndAsync(ct);
        var error = await process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);

        return (process.ExitCode, output, error);
    }
}
