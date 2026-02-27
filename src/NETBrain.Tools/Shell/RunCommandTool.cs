using System.Diagnostics;
using System.Text;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.Shell;

/// <summary>
/// Executes shell commands within the project directory.
/// Restricted to the working directory for security.
/// Commands have a timeout to prevent hanging.
/// Supports background mode for long-running processes (servers, watchers).
/// </summary>
public class RunCommandTool : IToolHandler
{
    public string Name => "run_command";
    public string Description => "Execute a shell command in the project directory (e.g., dotnet run, dotnet test, dotnet ef, npm, git). Returns stdout, stderr, and exit code. Set background=true for long-running processes like 'dotnet run', 'npm start', or any server/watcher — this launches the process and returns immediately with the PID and initial output instead of waiting for it to finish.";

    private readonly ILogger<RunCommandTool> _logger;
    private readonly string _workingDirectory;
    private readonly int _timeoutSeconds;

    /// <summary>Tracks background processes so they can be stopped later.</summary>
    private static readonly Dictionary<int, Process> BackgroundProcesses = new();

    /// <summary>
    /// Blocked commands that could be destructive or dangerous.
    /// </summary>
    private static readonly string[] BlockedCommands =
    {
        "rm -rf /", "format", "del /s /q C:", "shutdown",
        "mkfs", "dd if=", ":(){:|:&};:", "fork bomb"
    };

    public RunCommandTool(ILogger<RunCommandTool> logger, string workingDirectory, int timeoutSeconds = 120)
    {
        _logger = logger;
        _workingDirectory = workingDirectory;
        _timeoutSeconds = timeoutSeconds;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        if (!parameters.TryGetValue("command", out var cmdObj) || string.IsNullOrWhiteSpace(cmdObj?.ToString()))
            return new ToolResult { Success = false, Error = "Parameter 'command' is required" };

        var command = cmdObj.ToString()!.Trim();

        // Optional working directory override (must be within project)
        var cwd = _workingDirectory;
        if (parameters.TryGetValue("working_directory", out var cwdObj) && !string.IsNullOrWhiteSpace(cwdObj?.ToString()))
        {
            var requestedDir = cwdObj.ToString()!;
            var fullPath = Path.GetFullPath(Path.IsPathRooted(requestedDir)
                ? requestedDir
                : Path.Combine(_workingDirectory, requestedDir));

            var baseDir = Path.GetFullPath(_workingDirectory);
            if (!fullPath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
                return new ToolResult { Success = false, Error = "working_directory must be within the project directory" };

            if (!Directory.Exists(fullPath))
                return new ToolResult { Success = false, Error = $"Directory not found: {requestedDir}" };

            cwd = fullPath;
        }

        // Security: block obviously dangerous commands
        var lowerCmd = command.ToLowerInvariant();
        foreach (var blocked in BlockedCommands)
        {
            if (lowerCmd.Contains(blocked))
                return new ToolResult { Success = false, Error = $"Command blocked for safety: contains '{blocked}'" };
        }

        // Check for background mode
        var isBackground = false;
        if (parameters.TryGetValue("background", out var bgObj))
        {
            isBackground = bgObj switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase),
                _ => false
            };
        }

        // Auto-detect long-running commands if not explicitly set
        if (!isBackground)
            isBackground = IsLikelyLongRunning(lowerCmd);

        _logger.LogInformation("Running command{Mode}: {Command} in {Dir}",
            isBackground ? " (background)" : "", command, cwd);

        // Determine shell based on OS
        string shell, shellArgs;
        if (OperatingSystem.IsWindows())
        {
            shell = "cmd.exe";
            shellArgs = $"/c {command}";
        }
        else
        {
            shell = "/bin/bash";
            shellArgs = $"-c \"{command.Replace("\"", "\\\"")}\"";
        }

        var psi = new ProcessStartInfo
        {
            FileName = shell,
            Arguments = shellArgs,
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        try
        {
            var process = Process.Start(psi);
            if (process == null)
                return new ToolResult { Success = false, Error = "Failed to start process" };

            if (isBackground)
                return await RunBackgroundAsync(process, command);

            return await RunForegroundAsync(process, ct);
        }
        catch (Exception ex)
        {
            return new ToolResult { Success = false, Error = $"Failed to execute: {ex.Message}" };
        }
    }

    /// <summary>
    /// Runs the process in the foreground, waiting for it to complete with a timeout.
    /// </summary>
    private async Task<ToolResult> RunForegroundAsync(Process process, CancellationToken ct)
    {
        using (process)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));

            var outputTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new ToolResult
                {
                    Success = false,
                    Error = $"Command timed out after {_timeoutSeconds}s and was killed",
                    Content = await TryGetOutput(outputTask)
                };
            }

            var stdout = await outputTask;
            var stderr = await errorTask;

            // Truncate very long output
            const int maxOutput = 8000;
            if (stdout.Length > maxOutput)
                stdout = stdout[..maxOutput] + $"\n... (truncated, {stdout.Length} total chars)";
            if (stderr.Length > maxOutput)
                stderr = stderr[..maxOutput] + $"\n... (truncated, {stderr.Length} total chars)";

            var result = new ToolResult
            {
                Success = process.ExitCode == 0,
                Content = string.IsNullOrEmpty(stdout) ? "(no output)" : stdout,
                Error = string.IsNullOrEmpty(stderr) ? null : stderr
            };

            // Include exit code in content for non-zero exits
            if (process.ExitCode != 0)
            {
                result.Content = $"Exit code: {process.ExitCode}\n\nStdout:\n{result.Content}";
                if (!string.IsNullOrEmpty(stderr))
                    result.Content += $"\n\nStderr:\n{stderr}";
            }

            return result;
        }
    }

    /// <summary>
    /// Starts the process in the background. Waits a few seconds to capture initial output
    /// (startup messages, URLs, errors), then returns with PID and initial output.
    /// The process keeps running independently.
    /// </summary>
    private async Task<ToolResult> RunBackgroundAsync(Process process, string command)
    {
        const int startupWaitMs = 5000;

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        // Capture output asynchronously
        process.OutputDataReceived += (_, e) => { if (e.Data != null) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // Wait briefly for startup output (URLs, errors, etc.)
        await Task.Delay(startupWaitMs);

        // Check if process already exited (startup error)
        if (process.HasExited)
        {
            var exitCode = process.ExitCode;
            process.Dispose();

            if (exitCode != 0)
            {
                return new ToolResult
                {
                    Success = false,
                    Error = $"Process exited immediately with code {exitCode}",
                    Content = $"Stdout:\n{stdout}\n\nStderr:\n{stderr}"
                };
            }

            return new ToolResult
            {
                Success = true,
                Content = $"Process completed quickly (exit code 0).\n\nOutput:\n{stdout}"
            };
        }

        // Process is still running — track it
        var pid = process.Id;
        lock (BackgroundProcesses)
        {
            BackgroundProcesses[pid] = process;
        }

        // Clean up when process eventually exits
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            lock (BackgroundProcesses)
            {
                BackgroundProcesses.Remove(pid);
            }
            process.Dispose();
        };

        var output = new StringBuilder();
        output.AppendLine($"Process started in background (PID: {pid})");
        output.AppendLine($"Command: {command}");
        output.AppendLine();

        if (stdout.Length > 0)
        {
            output.AppendLine("Initial output:");
            output.AppendLine(stdout.ToString().TrimEnd());
        }

        if (stderr.Length > 0)
        {
            output.AppendLine("Stderr:");
            output.AppendLine(stderr.ToString().TrimEnd());
        }

        output.AppendLine();
        output.AppendLine($"To stop: use run_command with command \"taskkill /PID {pid} /F\" (Windows) or \"kill {pid}\" (Linux/macOS)");

        return new ToolResult
        {
            Success = true,
            Content = output.ToString()
        };
    }

    /// <summary>
    /// Detects commands that are likely long-running (servers, watchers, etc.).
    /// </summary>
    private static bool IsLikelyLongRunning(string command)
    {
        string[] patterns =
        {
            "dotnet run", "dotnet watch",
            "npm start", "npm run dev", "npm run serve",
            "yarn start", "yarn dev",
            "npx ", "ng serve", "vite",
            "python -m http", "python manage.py runserver",
            "flask run", "uvicorn", "gunicorn",
            "docker compose up", "docker-compose up",
            "hugo server", "jekyll serve",
            "live-server", "http-server"
        };

        return patterns.Any(p => command.Contains(p));
    }

    private static async Task<string> TryGetOutput(Task<string> task)
    {
        try { return await task; }
        catch { return "(output unavailable)"; }
    }
}
