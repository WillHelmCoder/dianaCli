using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using NETBrain.Core.Protocol;
using Microsoft.Extensions.Logging;

namespace NETBrain.Tools.CodeGeneration;

public class CodeGenerator : IToolHandler
{
    public string Name => "generate_code";
    public string Description => "Generates C# code";
    private readonly ILogger<CodeGenerator> _logger;

    public CodeGenerator(ILogger<CodeGenerator> logger) => _logger = logger;

    public Task<ToolResult> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken ct = default)
    {
        var template = parameters.GetValueOrDefault("template")?.ToString();
        var name = parameters.GetValueOrDefault("name")?.ToString();
        if (string.IsNullOrEmpty(template))
            return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: template" });
        if (string.IsNullOrEmpty(name))
            return Task.FromResult(new ToolResult { Success = false, Error = "Missing required parameter: name" });
        var ns = parameters.GetValueOrDefault("namespace")?.ToString() ?? "Generated";

        string code = template.ToLower() switch
        {
            "class" => GenerateClass(name, ns),
            "interface" => GenerateInterface(name, ns),
            "controller" => GenerateController(name, ns),
            _ => "// Unknown template: " + template
        };

        return Task.FromResult(new ToolResult { Success = true, Content = code });
    }

    private string GenerateClass(string name, string ns)
    {
        var classDecl = SyntaxFactory.ClassDeclaration(name)
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword));
        var nsDecl = SyntaxFactory.NamespaceDeclaration(SyntaxFactory.ParseName(ns)).AddMembers(classDecl);
        return Format(SyntaxFactory.CompilationUnit()
            .AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("System")))
            .AddMembers(nsDecl));
    }

    private string GenerateInterface(string name, string ns)
    {
        var interfaceDecl = SyntaxFactory.InterfaceDeclaration(name)
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword));
        var nsDecl = SyntaxFactory.NamespaceDeclaration(SyntaxFactory.ParseName(ns)).AddMembers(interfaceDecl);
        return Format(SyntaxFactory.CompilationUnit().AddMembers(nsDecl));
    }

    private string GenerateController(string name, string ns)
    {
        if (!name.EndsWith("Controller")) name += "Controller";
        var classDecl = SyntaxFactory.ClassDeclaration(name)
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword))
            .AddBaseListTypes(SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName("ControllerBase")))
            .AddAttributeLists(
                SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Attribute(SyntaxFactory.ParseName("ApiController")))),
                SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Attribute(SyntaxFactory.ParseName("Route"))
                    .WithArgumentList(SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(
                        SyntaxFactory.AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal("[controller]")))))))));
        var nsDecl = SyntaxFactory.NamespaceDeclaration(SyntaxFactory.ParseName(ns)).AddMembers(classDecl);
        return Format(SyntaxFactory.CompilationUnit()
            .AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("Microsoft.AspNetCore.Mvc")))
            .AddMembers(nsDecl));
    }

    private string Format(CompilationUnitSyntax unit) => Formatter.Format(unit, new AdhocWorkspace()).ToFullString();
}
