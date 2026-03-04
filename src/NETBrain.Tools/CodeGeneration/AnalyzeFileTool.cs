using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.CodeGeneration;

/// <summary>
/// Uses Roslyn to parse a C# file and return a compact structural summary.
/// Much cheaper than read_file for exploration — returns ~50 tokens instead of ~800.
/// The LLM should use this for understanding structure, and read_file only when editing.
/// </summary>
public class AnalyzeFileTool : IToolHandler
{
    public string Name => "analyze_file";
    public string Description => "Analyze a C# file structure using Roslyn. Returns compact summary (classes, methods, properties, interfaces). Use this instead of read_file when exploring — much cheaper. Use read_file only when you need exact content for editing.";

    private readonly ILogger<AnalyzeFileTool> _logger;
    private readonly string _workingDirectory;

    public AnalyzeFileTool(ILogger<AnalyzeFileTool> logger, string workingDirectory)
    {
        _logger = logger;
        _workingDirectory = workingDirectory;
    }

    public async Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        if (!parameters.TryGetValue("path", out var pathObj) || string.IsNullOrWhiteSpace(pathObj?.ToString()))
            return new ToolResult { Success = false, Error = "Parameter 'path' is required" };

        var relativePath = pathObj.ToString()!;
        var fullPath = Path.IsPathRooted(relativePath)
            ? relativePath
            : Path.GetFullPath(Path.Combine(_workingDirectory, relativePath));

        if (!File.Exists(fullPath))
            return new ToolResult { Success = false, Error = $"File not found: {relativePath}" };

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();

        // For non-C# files, return a compact preview instead
        if (ext != ".cs")
        {
            var content = await File.ReadAllTextAsync(fullPath, ct);
            var lines = content.Split('\n');
            var preview = string.Join("\n", lines.Take(30));
            return new ToolResult
            {
                Success = true,
                Content = $"[{ext} file, {lines.Length} lines]\n{preview}" +
                          (lines.Length > 30 ? $"\n… [{lines.Length - 30} more lines]" : "")
            };
        }

        try
        {
            var code = await File.ReadAllTextAsync(fullPath, ct);
            var tree = CSharpSyntaxTree.ParseText(code);
            var root = await tree.GetRootAsync(ct);
            var summary = BuildSummary(root, relativePath, code.Split('\n').Length);

            return new ToolResult { Success = true, Content = summary };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to analyze {Path}", relativePath);
            return new ToolResult { Success = false, Error = $"Analysis failed: {ex.Message}" };
        }
    }

    private static string BuildSummary(SyntaxNode root, string filePath, int totalLines)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// {filePath} ({totalLines} lines)");

        // Usings (compact)
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().ToList();
        if (usings.Count > 0)
        {
            sb.AppendLine($"using: {string.Join(", ", usings.Select(u => u.Name?.ToString() ?? u.ToString().Trim()))}");
        }

        // Namespace
        var namespaces = root.DescendantNodes()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .ToList();

        foreach (var ns in namespaces)
        {
            sb.AppendLine($"namespace {ns.Name}");
        }

        // If file-scoped namespace, get it from the first line
        if (!namespaces.Any())
        {
            var fileScopedNs = root.DescendantNodes().OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault();
            if (fileScopedNs != null)
                sb.AppendLine($"namespace {fileScopedNs.Name}");
        }

        // Enums
        foreach (var enumDecl in root.DescendantNodes().OfType<EnumDeclarationSyntax>())
        {
            var members = enumDecl.Members.Select(m => m.Identifier.Text);
            sb.AppendLine($"enum {enumDecl.Identifier.Text} {{ {string.Join(", ", members)} }}");
        }

        // Records
        foreach (var recordDecl in root.DescendantNodes().OfType<RecordDeclarationSyntax>())
        {
            var modifiers = GetModifiers(recordDecl.Modifiers);
            var paramList = recordDecl.ParameterList?.ToString() ?? "";
            sb.AppendLine($"{modifiers}record {recordDecl.Identifier.Text}{paramList}");
        }

        // Interfaces
        foreach (var iface in root.DescendantNodes().OfType<InterfaceDeclarationSyntax>())
        {
            sb.AppendLine($"interface {iface.Identifier.Text}");
            foreach (var method in iface.Members.OfType<MethodDeclarationSyntax>())
            {
                sb.AppendLine($"  {method.ReturnType} {method.Identifier.Text}{method.ParameterList}");
            }
            foreach (var prop in iface.Members.OfType<PropertyDeclarationSyntax>())
            {
                sb.AppendLine($"  {prop.Type} {prop.Identifier.Text} {{ {GetAccessors(prop)} }}");
            }
        }

        // Classes and structs
        foreach (var classDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>()
            .Where(t => t is ClassDeclarationSyntax or StructDeclarationSyntax))
        {
            var modifiers = GetModifiers(classDecl.Modifiers);
            var kind = classDecl is StructDeclarationSyntax ? "struct" : "class";
            var baseList = classDecl.BaseList != null
                ? $" : {string.Join(", ", classDecl.BaseList.Types.Select(t => t.ToString()))}"
                : "";
            var attrs = GetAttributes(classDecl.AttributeLists);

            if (!string.IsNullOrEmpty(attrs))
                sb.AppendLine($"  {attrs}");
            sb.AppendLine($"{modifiers}{kind} {classDecl.Identifier.Text}{baseList}");

            // Properties
            foreach (var prop in classDecl.Members.OfType<PropertyDeclarationSyntax>())
            {
                sb.AppendLine($"  {prop.Type} {prop.Identifier.Text} {{ {GetAccessors(prop)} }}");
            }

            // Fields (public/internal only)
            foreach (var field in classDecl.Members.OfType<FieldDeclarationSyntax>()
                .Where(f => f.Modifiers.Any(m => m.IsKind(SyntaxKind.PublicKeyword) || m.IsKind(SyntaxKind.InternalKeyword))))
            {
                var fieldType = field.Declaration.Type;
                var names = string.Join(", ", field.Declaration.Variables.Select(v => v.Identifier.Text));
                sb.AppendLine($"  {fieldType} {names}");
            }

            // Constructors
            foreach (var ctor in classDecl.Members.OfType<ConstructorDeclarationSyntax>())
            {
                sb.AppendLine($"  {ctor.Identifier.Text}{ctor.ParameterList}");
            }

            // Methods
            foreach (var method in classDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                var methodMods = GetModifiers(method.Modifiers);
                var methodAttrs = GetAttributes(method.AttributeLists);
                if (!string.IsNullOrEmpty(methodAttrs))
                    sb.AppendLine($"    {methodAttrs}");
                sb.AppendLine($"  {methodMods}{method.ReturnType} {method.Identifier.Text}{method.ParameterList}");
            }
        }

        // Top-level statements detection (Program.cs style)
        var topLevelStatements = root.DescendantNodes().OfType<GlobalStatementSyntax>().ToList();
        if (topLevelStatements.Count > 0)
        {
            sb.AppendLine("// Top-level statements (Program.cs style)");
            // Extract key patterns: builder.Services.Add*, app.Use*, app.Map*
            foreach (var stmt in topLevelStatements)
            {
                var text = stmt.ToString().Trim();
                if (text.Contains("builder.Services") || text.Contains("app.Use") ||
                    text.Contains("app.Map") || text.Contains("builder.Configuration") ||
                    text.Contains("AddDbContext") || text.Contains("AddScoped") ||
                    text.Contains("AddTransient") || text.Contains("AddSingleton") ||
                    text.Contains("AddHttpClient") || text.Contains("AddCors") ||
                    text.Contains("AddSwagger") || text.Contains("AddControllers"))
                {
                    // Compact: just the first line
                    var firstLine = text.Split('\n')[0].Trim();
                    if (firstLine.Length > 120) firstLine = firstLine[..120] + "…";
                    sb.AppendLine($"  {firstLine}");
                }
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string GetModifiers(SyntaxTokenList modifiers)
    {
        if (!modifiers.Any()) return "";
        return string.Join(" ", modifiers.Select(m => m.Text)) + " ";
    }

    private static string GetAccessors(PropertyDeclarationSyntax prop)
    {
        if (prop.AccessorList == null) return "get;";
        return string.Join(" ", prop.AccessorList.Accessors.Select(a => a.Keyword.Text + ";"));
    }

    private static string GetAttributes(SyntaxList<AttributeListSyntax> attrLists)
    {
        if (!attrLists.Any()) return "";
        var attrs = attrLists.SelectMany(al => al.Attributes).Select(a => a.ToString());
        return $"[{string.Join(", ", attrs)}]";
    }
}
