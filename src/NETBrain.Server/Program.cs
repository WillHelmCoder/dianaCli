using NETBrain.Core.Protocol;
using NETBrain.Tools.DotNet;
using NETBrain.Tools.CodeGeneration;
using NETBrain.Tools.Search;
using NETBrain.VectorDB;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// VectorDB
var dbPath = Path.Combine(Directory.GetCurrentDirectory(), ".netbrain", "vectors.db");
builder.Services.AddSingleton<IVectorStore>(sp =>
{
    var store = new SQLiteVectorStore(dbPath);
    store.InitializeAsync().Wait();
    return store;
});

builder.Services.AddSingleton<ProtocolHandler>(sp =>
{
    var handler = new ProtocolHandler(sp.GetRequiredService<ILogger<ProtocolHandler>>());
    handler.RegisterTool(new ProjectAnalyzer(sp.GetRequiredService<ILogger<ProjectAnalyzer>>()));
    handler.RegisterTool(new BuildTool(sp.GetRequiredService<ILogger<BuildTool>>()));
    handler.RegisterTool(new CodeGenerator(sp.GetRequiredService<ILogger<CodeGenerator>>()));
    handler.RegisterTool(new SemanticSearchTool(sp.GetRequiredService<IVectorStore>(), sp.GetRequiredService<ILogger<SemanticSearchTool>>()));
    return handler;
});

builder.Services.AddCors(o => o.AddPolicy("AllowAll", p => p.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

var app = builder.Build();
if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }
app.UseHttpsRedirection();
app.UseCors("AllowAll");
app.MapControllers();

// Index endpoint for VectorDB - accepts optional path, defaults to solution root
app.MapPost("/api/nbp/index", async (IVectorStore store, HttpRequest req) =>
{
    string projectPath;
    try
    {
        var body = await System.Text.Json.JsonSerializer.DeserializeAsync<Dictionary<string, string>>(req.Body);
        projectPath = body?.GetValueOrDefault("path") ?? Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    catch
    {
        // Go up from Server dir to solution root
        projectPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), ".."));
    }
    await store.IndexProjectAsync(projectPath, new Progress<string>(msg => Console.WriteLine(msg)));
    return Results.Ok(new { status = "indexed", path = projectPath });
});

Console.WriteLine("NETBrain Server: http://localhost:5000");
app.Run();
