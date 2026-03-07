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
    /// Gets read-only tools (for exploration/planning phases).
    /// </summary>
    public static IReadOnlyList<ToolDefinition> GetReadOnlyTools() =>
        AllTools.Where(t => ReadOnlyToolNames.Contains(t.Name)).ToList();

    /// <summary>
    /// Gets execution tools: all read + write tools, excluding rarely-used tools in execution phase
    /// (get_index_stats, search_knowledge).
    /// </summary>
    public static IReadOnlyList<ToolDefinition> GetExecutionTools() =>
        AllTools.Where(t => !ExecutionExcludedTools.Contains(t.Name)).ToList();

    /// <summary>
    /// Gets all tools, optionally including git write tools.
    /// By default excludes git_commit to prevent auto-commits.
    /// Pass includeGitWrite=true only when the user explicitly requests git operations.
    /// </summary>
    public static IReadOnlyList<ToolDefinition> GetInteractiveTools(bool includeGitWrite = false) =>
        AllTools.Where(t => includeGitWrite || !GitWriteTools.Contains(t.Name)).ToList();

    /// <summary>
    /// Gets tools that are safe to execute in parallel (read-only operations).
    /// </summary>
    public static IReadOnlySet<string> GetParallelSafeTools() => ParallelSafeTools;

    /// <summary>
    /// Gets tools that require user confirmation before execution (write operations).
    /// </summary>
    public static IReadOnlySet<string> GetConfirmableTools() => ConfirmableTools;

    /// <summary>
    /// Gets a minimal core tool set (~8 tools) plus extras triggered by task keywords.
    /// Reduces token usage from ~3000 to ~800 tokens per turn in tool definitions alone.
    /// </summary>
    public static IReadOnlyList<ToolDefinition> GetSmartTools(string userInput, bool includeGitWrite = false)
    {
        var toolNames = new HashSet<string>(CoreToolNames, StringComparer.OrdinalIgnoreCase);

        foreach (var (keyword, extras) in KeywordExtras)
        {
            if (userInput.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                foreach (var t in extras) toolNames.Add(t);
        }

        if (!includeGitWrite)
            foreach (var g in GitWriteTools) toolNames.Remove(g);

        return AllTools.Where(t => toolNames.Contains(t.Name)).ToList();
    }

    /// <summary>
    /// Gets exploration-only tools (no write capabilities).
    /// Forces analyze_file over read_file for the first turn.
    /// </summary>
    public static IReadOnlyList<ToolDefinition> GetExploreOnlyTools() =>
        AllTools.Where(t => ExploreOnlyToolNames.Contains(t.Name)).ToList();

    // Read-only tool names (exploration/planning phases)
    private static readonly HashSet<string> ReadOnlyToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "read_file", "analyze_file", "list_directory", "search_code", "search_knowledge", "analyze_project", "get_index_stats",
        "git_status", "git_diff", "web_search", "web_fetch"
    };

    // Tools excluded from execution phase (rarely useful during execution, or require explicit user request)
    private static readonly HashSet<string> ExecutionExcludedTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "get_index_stats", "search_knowledge", "git_commit"
    };

    // Git tools only shown when user explicitly requests git operations
    private static readonly HashSet<string> GitWriteTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "git_commit"
    };

    // Core tools: the minimal set for most tasks
    private static readonly HashSet<string> CoreToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "analyze_file", "read_file", "write_file", "bulk_write", "edit_file",
        "list_directory", "dotnet_build_and_fix", "run_command", "search_code"
    };

    // Explore-only: no writes, no read_file — forces analyze_file
    private static readonly HashSet<string> ExploreOnlyToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "analyze_file", "list_directory", "search_code", "analyze_project"
    };

    // Extra tools added by keyword detection
    private static readonly (string keyword, string[] tools)[] KeywordExtras =
    {
        ("test", new[] { "dotnet_test" }),
        ("tests", new[] { "dotnet_test" }),
        ("xunit", new[] { "dotnet_test" }),
        ("nunit", new[] { "dotnet_test" }),
        ("git", new[] { "git_status", "git_diff", "git_commit" }),
        ("commit", new[] { "git_status", "git_diff", "git_commit" }),
        ("web", new[] { "web_search", "web_fetch" }),
        ("http", new[] { "web_search", "web_fetch" }),
        ("busca", new[] { "web_search", "web_fetch" }),
        ("index", new[] { "reindex_project", "get_index_stats" }),
    };

    // Tool names that can safely run in parallel (read-only)
    private static readonly HashSet<string> ParallelSafeTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "read_file", "analyze_file", "list_directory", "search_code", "search_knowledge", "analyze_project", "get_index_stats",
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

            CreateTool("dotnet_build_and_fix", "Build .NET project and auto-fix common errors (missing usings, nullable warnings). Rebuilds automatically. Use INSTEAD of dotnet_build.",
                ("path", "string", "Path to .csproj or .sln"),
                ("configuration", "string", "Debug or Release")),

            CreateTool("dotnet_test", "Run .NET tests with structured pass/fail results",
                ("path", "string", "Path to .csproj or .sln"),
                ("configuration", "string", "Debug or Release"),
                ("filter", "string", "Test filter expression")),

            // File Operations
            CreateTool("analyze_file", "Analyze C# file structure with Roslyn. Returns compact summary (classes, methods, properties). Use for exploration instead of read_file. Use read_file only when you need exact content to edit.",
                ("path", "string", "Path to the file")),

            CreateTool("read_file", "Read full file contents. Use analyze_file first for exploration; only use this when you need exact content to edit.",
                ("path", "string", "Path to the file")),

            CreateTool("write_file", "Create a new file with content",
                ("path", "string", "Path to the file"),
                ("content", "string", "Content to write")),

            CreateTool("bulk_write", "Write multiple files at once. Use when creating 2+ files to save turns. Parameter 'files' is a JSON array: [{\"path\":\"...\",\"content\":\"...\"}]",
                ("files", "string", "JSON array of {path, content} objects")),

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

            CreateTool("search_knowledge", "Search knowledge base for best practices and patterns",
                ("query", "string", "What to search for"),
                ("topK", "integer", "Number of results")),

            // Index Management
            CreateTool("reindex_project", "Re-index project for semantic search",
                ("force", "boolean", "Full reindex if true, incremental if false")),

            CreateTool("get_index_stats", "Get search index stats"),

            // Git Operations
            CreateTool("git_status", "Get current git status (branch, modified/staged/untracked files)"),

            CreateTool("git_diff", "Show git diff of changes",
                ("path", "string", "Optional file path to diff"),
                ("staged", "boolean", "If true, show staged changes (--staged). Default: false")),

            CreateTool("git_commit", "Stage and commit changes to git",
                ("message", "string", "Commit message"),
                ("files", "string", "Comma-separated list of files to stage. If omitted, stages all changes (git add -A)")),

            // Shell Commands
            CreateTool("run_command", "Run a shell command. 'dotnet add' takes .csproj path, not .cs.",
                ("command", "string", "The command to execute"),
                ("working_directory", "string", "Subdirectory to run in (relative to project root)"),
                ("background", "boolean", "Run in background for long-running processes")),

            // Web Tools
            CreateTool("web_search", "Search the web. Returns titles, URLs, snippets.",
                ("query", "string", "Search query"),
                ("count", "integer", "Number of results (default 5)")),

            CreateTool("web_fetch", "Fetch URL and extract readable text.",
                ("url", "string", "URL to fetch"),
                ("max_length", "integer", "Max text length (default 8000)"))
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
