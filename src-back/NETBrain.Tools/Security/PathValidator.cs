namespace NETBrain.Tools.Security;

public static class PathValidator
{
    private static readonly string[] AllowedExtensions =
    {
        ".cs", ".csproj", ".sln", ".json", ".xml", ".md", ".txt",
        ".yml", ".yaml", ".config", ".razor", ".cshtml", ".js", ".ts",
        ".css", ".html", ".props", ".targets", ".editorconfig"
    };

    public static bool IsPathSafe(string path, string baseDirectory, out string error)
    {
        error = null!;

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Path is empty";
            return false;
        }

        // Block path traversal
        if (path.Contains(".."))
        {
            error = "Path traversal not allowed";
            return false;
        }

        // Resolve to absolute
        string absolute;
        try
        {
            absolute = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
        }
        catch
        {
            error = "Invalid path";
            return false;
        }

        // Must stay within base directory
        var fullBase = Path.GetFullPath(baseDirectory);
        if (!absolute.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
        {
            error = "Path is outside the project directory";
            return false;
        }

        // Check extension only for files, not directories
        var isDirectory = Directory.Exists(absolute);
        if (!isDirectory && Path.HasExtension(path))
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (!AllowedExtensions.Contains(ext))
            {
                error = $"Extension '{ext}' not allowed";
                return false;
            }
        }

        return true;
    }

    public static string ResolveSafe(string path, string baseDirectory)
    {
        if (!IsPathSafe(path, baseDirectory, out _))
            return null!;

        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
    }
}
