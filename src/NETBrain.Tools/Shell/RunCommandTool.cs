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

    /// <summary>
    /// Git write commands blocked via run_command — must use git_commit tool instead (has user confirmation).
    /// </summary>
    private static readonly string[] BlockedGitCommands =
    {
        "git init", "git add", "git commit", "git push",
        "git reset", "git rebase", "git merge", "git stash"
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

        // Block git write operations — must use git_commit tool (has user confirmation gate)
        foreach (var gitCmd in BlockedGitCommands)
        {
            if (lowerCmd.Contains(gitCmd))
                return new ToolResult { Success = false, Error = $"Git write operations are not allowed via run_command. Use the git_commit tool instead (it requires user confirmation). Blocked: '{gitCmd}'" };
        }

        // Block mkdir — write_file creates parent directories automatically
        if (lowerCmd.StartsWith("mkdir ") || lowerCmd.StartsWith("md ") || lowerCmd.Contains("new-item"))
            return new ToolResult { Success = false, Error = "Do not use mkdir/md/New-Item. The write_file tool creates parent directories automatically. Just use write_file to create your files — directories will be created as needed." };

        // Auto-correct common dotnet template mistakes (LLMs use outdated names)
        command = AutoCorrectDotnetCommand(command);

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

            var stdout = StripVerboseOutput(await outputTask);
            var stderr = StripVerboseOutput(await errorTask);

            // Truncate very long output
            const int maxOutput = 4000;
            if (stdout.Length > maxOutput)
                stdout = stdout[..maxOutput] + $"\n... (truncated, {stdout.Length - maxOutput} chars omitted)";
            if (stderr.Length > maxOutput)
                stderr = stderr[..maxOutput] + $"\n... (truncated, {stderr.Length - maxOutput} chars omitted)";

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

    /// <summary>
    /// Strips verbose/noisy lines from dotnet CLI output to reduce token consumption.
    /// Removes NuGet cache lines, restoration logs, X.509 certificate warnings, etc.
    /// </summary>
    private static string StripVerboseOutput(string output)
    {
        if (string.IsNullOrEmpty(output) || output.Length < 200) return output;

        var lines = output.Split('\n');
        var filtered = new StringBuilder();
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            // Skip verbose NuGet/restore/cert lines
            if (trimmed.StartsWith("info :", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("log  :", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("CACHE ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("GET ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("OK ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("Writing ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("X.509", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("CACHE https://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("Generaci\u00f3n de archivo MSBuild", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("Escribiendo el archivo de recursos", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("validaci\u00f3n de la cadena de certificados", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("vulnerability", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("almac\u00e9n de confianza", StringComparison.OrdinalIgnoreCase))
                continue;

            filtered.AppendLine(line);
        }

        return filtered.ToString().TrimEnd();
    }

    /// <summary>
    /// Auto-corrects common dotnet CLI mistakes that LLMs make:
    /// - Obsolete template names (blazorserver → blazor, blazorwasm-empty → blazorwasm)
    /// - Missing --version for EF Core packages on net9.0
    /// </summary>
    private static string AutoCorrectDotnetCommand(string command)
    {
        // Fix obsolete template names (removed in .NET 8+)
        foreach (var (obsolete, replacement) in ObsoleteTemplates)
        {
            // Match "dotnet new blazorserver" but not "dotnet new blazor" (avoid partial match)
            var pattern = $"dotnet new {obsolete}";
            var idx = command.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                // Ensure it's a full template name (next char is space, end, or -)
                var afterIdx = idx + pattern.Length;
                if (afterIdx >= command.Length || command[afterIdx] == ' ' || command[afterIdx] == '-')
                {
                    // Only replace if it's the obsolete name, not already the correct one
                    if (!command.Contains($"dotnet new {replacement}", StringComparison.OrdinalIgnoreCase) ||
                        obsolete != replacement)
                    {
                        command = command.Remove(idx, pattern.Length).Insert(idx, $"dotnet new {replacement}");
                    }
                }
            }
        }

        // Auto-add --version 9.* for known Microsoft packages when no version is specified
        if (command.Contains("dotnet add", StringComparison.OrdinalIgnoreCase) &&
            command.Contains("package", StringComparison.OrdinalIgnoreCase) &&
            !command.Contains("--version", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pkg in VersionSensitivePackages)
            {
                if (command.Contains(pkg, StringComparison.OrdinalIgnoreCase))
                {
                    command += " --version 9.*";
                    break;
                }
            }
        }

        return command;
    }

    /// <summary>
    /// Obsolete template short names mapped to their .NET 8+ replacements.
    /// </summary>
    private static readonly (string obsolete, string replacement)[] ObsoleteTemplates =
    {
        ("blazorserver", "blazor"),
        ("blazorserver-empty", "blazor"),
        ("blazorwasm-empty", "blazorwasm"),
        ("angular", "webapi"),
        ("react", "webapi"),
        ("webapi-aot", "webapiaot"),
    };

    /// <summary>
    /// Microsoft packages that must match the TFM version (e.g., 9.x for net9.0).
    /// </summary>
    private static readonly string[] VersionSensitivePackages =
    {
        "Microsoft.EntityFrameworkCore",
        "Microsoft.AspNetCore.",
        "Microsoft.Extensions.",
    };

    private static async Task<string> TryGetOutput(Task<string> task)
    {
        try { return await task; }
        catch { return "(output unavailable)"; }
    }
}
