using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NETBrain.CLI.DianaDeploy.Models;
using NETBrain.CLI.DianaDeploy.Services;
using System.Text.Json;

namespace NETBrain.CLI.DianaDeploy.Api;

/// <summary>
/// Minimal API for Diana Deploy
/// </summary>
public static class DeployApi
{
    public static WebApplication CreateApp(DeployConfig config, IProjectService projectService, 
        IDeployService deployService, INginxService nginxService)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://{config.ApiHost}:{config.ApiPort}");

        var app = builder.Build();

        // CORS para la UI
        app.UseCors(policy => policy
            .AllowAnyOrigin()
            .AllowAnyMethod()
            .AllowAnyHeader());

        // Health check
        app.MapGet("/health", () => Results.Ok(new { status = "ok", time = DateTime.UtcNow }));

        // Projects
        app.MapGet("/api/projects", async () =>
        {
            var projects = await projectService.ListProjectsAsync();
            return Results.Ok(projects);
        });

        app.MapGet("/api/projects/{id}", async (string id) =>
        {
            var project = await projectService.GetProjectAsync(id) 
                ?? await projectService.GetProjectByNameAsync(id);
            
            return project == null ? Results.NotFound() : Results.Ok(project);
        });

        app.MapPost("/api/projects", async ([FromBody] CreateProjectRequest request) =>
        {
            try
            {
                var project = await projectService.CreateProjectAsync(
                    request.Name, request.Template, request.SourcePath);
                return Results.Created($"/api/projects/{project.Id}", project);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapDelete("/api/projects/{id}", async (string id) =>
        {
            var success = await projectService.DeleteProjectAsync(id);
            return success ? Results.NoContent() : Results.NotFound();
        });

        // Deployments
        app.MapPost("/api/projects/{id}/deploy/preview", async (string id, [FromBody] DeployPreviewRequest? request) =>
        {
            try
            {
                var project = await projectService.GetProjectAsync(id);
                if (project == null) return Results.NotFound();

                var deployment = await deployService.DeployPreviewAsync(
                    id, request?.GitCommit, request?.GitBranch);
                
                return deployment.Status == DeploymentStatus.Success 
                    ? Results.Ok(deployment) 
                    : Results.BadRequest(new { error = deployment.ErrorMessage });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/projects/{id}/promote/stage", async (string id) =>
        {
            try
            {
                var deployment = await deployService.PromoteToStageAsync(id);
                return deployment.Status == DeploymentStatus.Success 
                    ? Results.Ok(deployment) 
                    : Results.BadRequest(new { error = deployment.ErrorMessage });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/projects/{id}/promote/production", async (string id) =>
        {
            try
            {
                var deployment = await deployService.PromoteToProductionAsync(id);
                return deployment.Status == DeploymentStatus.Success 
                    ? Results.Ok(deployment) 
                    : Results.BadRequest(new { error = deployment.ErrorMessage });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/projects/{id}/logs/{environment}", async (string id, string environment, int? lines) =>
        {
            var logs = await deployService.GetLogsAsync(id, environment, lines ?? 100);
            return Results.Ok(new { logs });
        });

        app.MapGet("/api/projects/{id}/status/{environment}", async (string id, string environment) =>
        {
            var status = await deployService.GetStatusAsync(id, environment);
            return Results.Ok(new { status });
        });

        // Nginx
        app.MapPost("/api/nginx/reload", async () =>
        {
            var success = await nginxService.ReloadNginxAsync();
            return success ? Results.Ok() : Results.BadRequest(new { error = "Failed to reload nginx" });
        });

        app.MapPost("/api/nginx/test", async () =>
        {
            var result = await nginxService.TestConfigAsync();
            return Results.Ok(new { success = result.Success, output = result.Output });
        });

        // Templates
        app.MapGet("/api/templates", () =>
        {
            return Results.Ok(config.Templates);
        });

        return app;
    }
}

public class CreateProjectRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Template { get; set; }
    public string? SourcePath { get; set; }
}

public class DeployPreviewRequest
{
    public string? GitCommit { get; set; }
    public string? GitBranch { get; set; }
}
