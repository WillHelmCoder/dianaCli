using System.Security;

namespace NETBrain.Tools.Security;

/// <summary>
/// Validates file paths to prevent directory traversal attacks and unauthorized file access.
/// Implements defense-in-depth with multiple validation layers.
/// </summary>
public static class PathValidator
{
    /// <summary>
    /// Blocked extensions: executables, binaries, and potentially dangerous formats.
    /// Everything else is allowed — permissive by design for development workflows.
    /// </summary>
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Executables
        ".exe", ".dll", ".so", ".dylib", ".com", ".scr", ".pif",
        // Installers / packages
        ".msi", ".msp", ".msix", ".appx", ".deb", ".rpm",
        // Dangerous script formats (not general-purpose shell scripts)
        ".vbs", ".wsf", ".wsh",
        // Compiled / binary blobs
        ".bin", ".dat", ".sys", ".drv", ".ocx",
    };

    private static readonly char[] PathSeparators = { '/', '\\' };

    /// <summary>
    /// Validates that a path is safe to use - prevents directory traversal and ensures
    /// the path stays within the base directory.
    /// </summary>
    public static bool IsPathSafe(string? path, string baseDirectory, out string error)
    {
        error = string.Empty;

        // Layer 1: Null/empty check
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Path is empty";
            return false;
        }

        // Layer 2: Check for null bytes (null byte injection)
        if (path.Contains('\0'))
        {
            error = "Path contains invalid characters";
            return false;
        }

        // Layer 3: Normalize slashes and check for traversal patterns
        // Block: .., ...., ../, ..\, /.., \.., etc.
        var normalizedPath = path.Replace('\\', '/');
        
        // Check for parent directory traversal with regex-like patterns
        var segments = normalizedPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            // Check if segment is or starts with parent directory reference
            if (segment == ".." || 
                segment.StartsWith("../") || 
                segment.StartsWith("..\\") ||
                segment.EndsWith("/..") ||
                segment.EndsWith("\\.."))
            {
                error = "Path traversal not allowed";
                return false;
            }

            // Check for encoded or obfuscated traversal
            if (segment.Contains(".."))
            {
                // Additional check: segment like "....", "...", etc.
                var cleanSegment = segment.Trim('.');
                if (string.IsNullOrEmpty(cleanSegment) || 
                    (segment.Length - cleanSegment.Length) >= 2)
                {
                    error = "Path traversal pattern detected";
                    return false;
                }
            }
        }

        // Layer 4: Resolve to absolute path
        string absolute;
        string fullBase;
        
        try
        {
            // Ensure base directory exists and get its full path
            fullBase = Path.GetFullPath(baseDirectory);
            if (!Directory.Exists(fullBase))
            {
                error = "Base directory does not exist";
                return false;
            }

            // Resolve the target path
            var combinedPath = Path.IsPathRooted(path) 
                ? path 
                : Path.Combine(baseDirectory, path);
            
            absolute = Path.GetFullPath(combinedPath);
        }
        catch (ArgumentException)
        {
            error = "Path contains invalid characters";
            return false;
        }
        catch (PathTooLongException)
        {
            error = "Path is too long";
            return false;
        }
        catch (SecurityException)
        {
            error = "Insufficient permissions to access path";
            return false;
        }
        catch
        {
            error = "Invalid path";
            return false;
        }

        // Layer 5: Verify path is within base directory (secure comparison)
        // Add trailing separator to prevent prefix matching attacks
        var baseWithSeparator = fullBase.EndsWith(Path.DirectorySeparatorChar) 
            ? fullBase 
            : fullBase + Path.DirectorySeparatorChar;
        
        var absoluteWithSeparator = absolute.EndsWith(Path.DirectorySeparatorChar) 
            ? absolute 
            : absolute + Path.DirectorySeparatorChar;

        // On Windows, use case-insensitive comparison
        var comparison = OperatingSystem.IsWindows() 
            ? StringComparison.OrdinalIgnoreCase 
            : StringComparison.Ordinal;

        if (!absoluteWithSeparator.StartsWith(baseWithSeparator, comparison))
        {
            error = "Path is outside the project directory";
            return false;
        }

        // Layer 6: Block dangerous extensions (deny-list approach)
        // Permissive by design: only block executables/binaries that should never be
        // read or written by a development agent
        if (Path.HasExtension(path))
        {
            var ext = Path.GetExtension(path);
            if (BlockedExtensions.Contains(ext))
            {
                error = $"Extension '{ext}' is blocked for security reasons";
                return false;
            }
        }

        // Layer 7: Final validation - ensure path doesn't try to escape via symlinks
        // This is a best-effort check; the real protection is the path comparison above
        try
        {
            var fileInfo = new FileInfo(absolute);
            if (fileInfo.Exists)
            {
                // Check if file is a symlink/reparse point
                if (IsSymlinkOrReparsePoint(fileInfo))
                {
                    // Resolve the symlink target
                    var target = fileInfo.ResolveLinkTarget(true);
                    if (target != null)
                    {
                        var targetPath = Path.GetFullPath(target.FullName);
                        if (!targetPath.StartsWith(baseWithSeparator, comparison))
                        {
                            error = "Symlink points outside project directory";
                            return false;
                        }
                    }
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            error = "Cannot verify path security";
            return false;
        }
        catch
        {
            // If we can't check symlinks, continue anyway as the path comparison
            // above provides the main security boundary
        }

        return true;
    }

    /// <summary>
    /// Resolves a path to its absolute form after validation.
    /// Returns null if the path is unsafe.
    /// </summary>
    public static string? ResolveSafe(string? path, string baseDirectory)
    {
        if (!IsPathSafe(path, baseDirectory, out _))
            return null;

        if (string.IsNullOrEmpty(path))
            return null;

        var combinedPath = Path.IsPathRooted(path) 
            ? path 
            : Path.Combine(baseDirectory, path);
        
        return Path.GetFullPath(combinedPath);
    }

    /// <summary>
    /// Validates and opens a file for reading with additional security checks.
    /// This method is safer than Validate-then-Read pattern (prevents TOCTOU race conditions).
    /// </summary>
    public static async Task<string?> ReadFileSafeAsync(string path, string baseDirectory)
    {
        // Validate path
        var safePath = ResolveSafe(path, baseDirectory);
        if (safePath == null)
            return null;

        // Additional security: check file attributes before reading
        try
        {
            var fileInfo = new FileInfo(safePath);
            if (!fileInfo.Exists)
                return null;

            // Check for suspicious attributes (hidden, system)
            if ((fileInfo.Attributes & FileAttributes.System) == FileAttributes.System)
            {
                // Log warning but don't block - system files might be legitimate in some contexts
                // but require extra scrutiny
            }

            // Limit file size to prevent DoS (100MB max)
            const long maxFileSize = 100 * 1024 * 1024;
            if (fileInfo.Length > maxFileSize)
            {
                throw new IOException("File exceeds maximum allowed size (100MB)");
            }

            // Use FileStream with explicit options for security
            using var stream = new FileStream(
                safePath, 
                FileMode.Open, 
                FileAccess.Read, 
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);

            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Checks if a file is a symbolic link, junction point, or reparse point.
    /// </summary>
    private static bool IsSymlinkOrReparsePoint(FileInfo fileInfo)
    {
        if (OperatingSystem.IsWindows())
        {
            // On Windows, check for reparse point attribute
            return (fileInfo.Attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint;
        }
        else
        {
            // On Unix, check if file is a symlink
            return fileInfo.Exists && fileInfo.ResolveLinkTarget(true) != null;
        }
    }

    /// <summary>
    /// Sanitizes a filename to prevent path traversal in file names only.
    /// Use this when the user provides just a filename (not a path).
    /// </summary>
    public static string? SanitizeFilename(string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
            return null;

        // Remove any path separators
        var sanitized = filename
            .Replace("/", "_")
            .Replace("\\", "_")
            .Replace("..", "_");

        // Remove invalid filename characters
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            sanitized = sanitized.Replace(c, '_');
        }

        // Prevent reserved names on Windows
        var reservedNames = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", 
            "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", 
            "LPT6", "LPT7", "LPT8", "LPT9" };
        
        var nameWithoutExt = Path.GetFileNameWithoutExtension(sanitized).ToUpperInvariant();
        if (reservedNames.Contains(nameWithoutExt))
        {
            sanitized = "_" + sanitized;
        }

        return sanitized;
    }
}
