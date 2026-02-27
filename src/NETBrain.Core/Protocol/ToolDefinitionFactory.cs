namespace NETBrain.Core.Protocol;

// ToolDefinition, ToolParameters, ToolProperty, and ToolCall are now defined in ToolModels.cs

/// <summary>
/// Centralized factory for all tool definitions used across the application.
/// Eliminates duplication between AgentLoop and PlanningAgentLoop.
/// </summary>
public static class ToolDefinitionFactory
{
    private static readonly List<ToolDefinition> AllTools;
    private static readonly Dictionary<string, ToolDefinition> ToolsByName;

    static ToolDefinitionFactory()
    {
        AllTools = CreateAllTools();
        ToolsByName = AllTools.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets all available tool definitions.
    /// </summary>
    public static IReadOnlyList<ToolDefinition> GetAllTools() => AllTools;

    /// <summary>
    /// Gets a specific tool by name.
    /// </summary>
    public static ToolDefinition? GetTool(string name) =>
        ToolsByName.TryGetValue(name, out var tool) ? tool : null;

    /// <summary>
    /// Gets tools that are safe to execute in parallel (read-only operations).
    /// </summary>
    public static IReadOnlySet<string> GetParallelSafeTools() => ParallelSafeTools;

    /// <summary>
    /// Gets tools that require user confirmation before execution (write operations).
    /// </summary>
    public static IReadOnlySet<string> GetConfirmableTools() => ConfirmableTools;

    // Tool names that can safely run in parallel (read-only)
    private static readonly HashSet<string> ParallelSafeTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "read_file", "list_directory", "search_code", "search_knowledge", "analyze_project", "get_index_stats",
        "git_status", "git_diff", "dotnet_test",
        "web_search", "web_fetch"
    };

    // Tool names that modify state and require confirmation
    private static readonly HashSet<string> ConfirmableTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "write_file", "edit_file", "insert_at_line", "find_and_replace",
        "delete_lines", "append_to_file", "run_command", "git_commit"
    };

    private static List<ToolDefinition> CreateAllTools()
    {
        return new List<ToolDefinition>
        {
            // Project Analysis
            CreateTool("analyze_project", "Analyze the .NET project structure",
                ("path", "string", "Path to the project directory")),

            // Build & Test
            CreateTool("dotnet_build", "Build the .NET project",
                ("path", "string", "Path to .csproj or .sln"),
                ("configuration", "string", "Debug or Release")),

            CreateTool("dotnet_test", "Run .NET tests and get structured results (passed/failed/skipped counts and failure details)",
                ("path", "string", "Path to .csproj, .sln, or test project"),
                ("configuration", "string", "Debug or Release"),
                ("filter", "string", "Test filter expression (e.g. 'FullyQualifiedName~MyTest')")),

            // File Operations
            CreateTool("read_file", "Read the contents of a file",
                ("path", "string", "Path to the file")),

            CreateTool("write_file", "Create a new file with content",
                ("path", "string", "Path to the file"),
                ("content", "string", "Content to write")),

            CreateTool("edit_file", "Edit existing file by replacing specific content",
                ("path", "string", "Path to the file"),
                ("old_content", "string", "Exact text to replace"),
                ("new_content", "string", "New text to insert")),

            CreateTool("insert_at_line", "Insert content at a specific line number",
                ("path", "string", "Path to the file"),
                ("line_number", "integer", "Line number (1-based)"),
                ("content", "string", "Content to insert")),

            CreateTool("find_and_replace", "Find and replace text in a file",
                ("path", "string", "Path to the file"),
                ("search", "string", "Text or pattern to find"),
                ("replace", "string", "Replacement text"),
                ("regex", "boolean", "Use regex matching")),

            CreateTool("delete_lines", "Delete lines from a file",
                ("path", "string", "Path to the file"),
                ("start_line", "integer", "Start line number"),
                ("end_line", "integer", "End line number"),
                ("content_match", "string", "Delete lines containing this text")),

            CreateTool("append_to_file", "Append content to the end of a file",
                ("path", "string", "Path to the file"),
                ("content", "string", "Content to append")),

            CreateTool("list_directory", "List files and directories",
                ("path", "string", "Directory path")),

            // Code Generation
            CreateTool("generate_code", "Generate C# code (class, interface, controller, record)",
                ("template", "string", "class, interface, controller, or record"),
                ("name", "string", "Name of the type"),
                ("namespace", "string", "Namespace for the generated code")),

            // Search
            CreateTool("search_code", "Search code semantically",
                ("query", "string", "Natural language query"),
                ("topK", "integer", "Number of results")),

            CreateTool("search_knowledge", "Search the knowledge base for best practices, patterns, and common errors",
                ("query", "string", "What to search for"),
                ("topK", "integer", "Number of results")),

            // Index Management
            CreateTool("reindex_project", "Re-index the project for semantic search after making changes",
                ("force", "boolean", "If true, full reindex. If false (default), only changed files.")),

            CreateTool("get_index_stats", "Get search index statistics (chunk count, file count, last update, embedding type)"),

            // Git Operations
            CreateTool("git_status", "Get current git status (branch, modified/staged/untracked files)"),

            CreateTool("git_diff", "Show git diff of changes",
                ("path", "string", "Optional file path to diff"),
                ("staged", "boolean", "If true, show staged changes (--staged). Default: false")),

            CreateTool("git_commit", "Stage and commit changes to git",
                ("message", "string", "Commit message"),
                ("files", "string", "Comma-separated list of files to stage. If omitted, stages all changes (git add -A)")),

            // Shell Commands
            CreateTool("run_command", "Execute a shell command in the project directory. Use for: dotnet run, dotnet test, dotnet ef, nuget, npm, git, or any CLI tool.",
                ("command", "string", "The command to execute (e.g., 'dotnet run --project Demo.Api', 'dotnet test', 'git status')"),
                ("working_directory", "string", "Optional subdirectory to run in (relative to project root)")),

            // Web Tools
            CreateTool("web_search", "Search the web using DuckDuckGo. Returns titles, URLs, and snippets.",
                ("query", "string", "Search query"),
                ("count", "integer", "Number of results (default 5, max 20)")),

            CreateTool("web_fetch", "Fetch a URL and extract readable text content. Strips HTML tags, scripts, and styles.",
                ("url", "string", "The URL to fetch (http or https)"),
                ("max_length", "integer", "Maximum text length to return (default 8000)"))
        };
    }

    private static ToolDefinition CreateTool(string name, string description, params (string name, string type, string desc)[] props)
    {
        var requiredParams = new[] { "path", "query", "template", "name", "old_content", "new_content", "search", "replace", "content", "command", "message", "url" };

        return new ToolDefinition
        {
            Name = name,
            Description = description,
            Parameters = new ToolParameters
            {
                Properties = props.ToDictionary(
                    p => p.name,
                    p => new ToolProperty { Type = p.type, Description = p.desc }),
                Required = props
                    .Where(p => requiredParams.Contains(p.name))
                    .Select(p => p.name)
                    .ToList()
            }
        };
    }
}
