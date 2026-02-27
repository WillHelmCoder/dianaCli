using System.Diagnostics;
using System.Text;
using NETBrain.CLI.DianaDeploy.Models;

namespace NETBrain.CLI.DianaDeploy.Services;

/// <summary>
/// Implementation of nginx service
/// </summary>
public class NginxService : INginxService
{
    private readonly DeployConfig _config;

    public NginxService(DeployConfig config)
    {
        _config = config;
    }

    public Task<bool> ConfigureProjectAsync(Project project, string environment)
    {
        try
        {
            var configContent = GenerateConfig(project, environment);
            var configPath = Path.Combine(_config.NginxConfigPath, $"diana-{project.Id}-{environment}.conf");
            
            Directory.CreateDirectory(_config.NginxConfigPath);
            File.WriteAllText(configPath, configContent);
            
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public Task<bool> RemoveProjectAsync(string projectId)
    {
        try
        {
            foreach (var env in _config.Environments)
            {
                var configPath = Path.Combine(_config.NginxConfigPath, $"diana-{projectId}-{env}.conf");
                if (File.Exists(configPath))
                {
                    File.Delete(configPath);
                }
            }
            return Task.FromResult(true);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public async Task<bool> ReloadNginxAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                Arguments = $"-c \"{_config.NginxReloadCommand}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            using var process = Process.Start(psi);
            if (process == null) return false;

            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task<(bool Success, string Output)> TestConfigAsync()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nginx",
                Arguments = "-t",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };

            using var process = Process.Start(psi);
            if (process == null) return (false, "Failed to start nginx");

            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            var fullOutput = $"{output}\n{error}".Trim();
            return (process.ExitCode == 0, fullOutput);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public string GenerateConfig(Project project, string environment)
    {
        var domain = project.GetDomainForEnvironment(environment);
        var rootPath = Path.Combine(_config.BasePath, project.Name, environment);
        
        var sb = new StringBuilder();
        
        sb.AppendLine($"# Diana Deploy - {project.Name} ({environment})");
        sb.AppendLine($"# Generated at {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine();
        sb.AppendLine("server {");
        sb.AppendLine($"    listen 80;");
        sb.AppendLine($"    server_name {domain};");
        sb.AppendLine();
        sb.AppendLine($"    root {rootPath};");
        sb.AppendLine($"    index index.html index.htm;");
        sb.AppendLine();
        sb.AppendLine("    # Security headers");
        sb.AppendLine("    add_header X-Frame-Options \"SAMEORIGIN\" always;");
        sb.AppendLine("    add_header X-Content-Type-Options \"nosniff\" always;");
        sb.AppendLine("    add_header X-XSS-Protection \"1; mode=block\" always;");
        sb.AppendLine();
        sb.AppendLine("    # Gzip compression");
        sb.AppendLine("    gzip on;");
        sb.AppendLine("    gzip_types text/plain text/css application/json application/javascript text/xml application/xml;");
        sb.AppendLine();
        sb.AppendLine("    location / {");
        sb.AppendLine("        try_files $uri $uri/ /index.html;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    # Cache static assets");
        sb.AppendLine("    location ~* \\.(js|css|png|jpg|jpeg|gif|ico|svg|woff|woff2|ttf|eot)$ {");
        sb.AppendLine("        expires 1y;");
        sb.AppendLine("        add_header Cache-Control \"public, immutable\";");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    # Logs");
        sb.AppendLine($"    access_log /var/log/nginx/diana-{project.Id}-{environment}-access.log;");
        sb.AppendLine($"    error_log /var/log/nginx/diana-{project.Id}-{environment}-error.log;");
        sb.AppendLine("}");

        return sb.ToString();
    }
}
