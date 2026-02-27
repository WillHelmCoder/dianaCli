using SQLite;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using NETBrain.Core.Embeddings;

namespace NETBrain.VectorDB;

public class SQLiteVectorStore : IVectorStore
{
    private readonly string _dbPath;
    private readonly IEmbeddingService _embeddingService;
    private SQLiteConnection? _db;

    /// <summary>
    /// File extensions to index. Covers .NET, web, config, and project files.
    /// </summary>
    private static readonly string[] IndexableExtensions =
    {
        ".cs", ".csproj", ".sln", ".razor", ".cshtml",
        ".json", ".xml", ".yml", ".yaml", ".config",
        ".props", ".targets", ".editorconfig",
        ".css", ".js", ".ts", ".html", ".md", ".txt",
        ".fs", ".fsx", ".fsproj", ".vb", ".vbproj"
    };

    /// <summary>
    /// Directories to always exclude from indexing.
    /// </summary>
    private static readonly string[] ExcludedDirs =
    {
        "obj", "bin", ".git", ".vs", "node_modules",
        "wwwroot/lib", "packages", "TestResults", ".diana", ".netbrain"
    };

    /// <summary>
    /// Specific filenames to exclude (large generated files, lock files, etc.)
    /// </summary>
    private static readonly string[] ExcludedFileNames =
    {
        "package-lock.json", "yarn.lock", "pnpm-lock.yaml",
        ".DS_Store", "Thumbs.db"
    };

    public SQLiteVectorStore(string dbPath, IEmbeddingService? embeddingService = null)
    {
        _dbPath = dbPath;
        _embeddingService = embeddingService ?? new SimpleEmbeddingService();
        Directory.CreateDirectory(Path.GetDirectoryName(_dbPath)!);
    }

    /// <summary>
    /// True if using real ONNX embeddings instead of the simple fallback.
    /// </summary>
    public bool UsesSemanticEmbeddings => _embeddingService is OnnxEmbeddingService;

    public async Task InitializeAsync()
    {
        _db = new SQLiteConnection(_dbPath);
        _db.CreateTable<CodeChunk>();
        _db.CreateTable<FileHash>(); // Tabla nueva para hashes
        await Task.CompletedTask;
    }

    /// <summary>
    /// Get index statistics (chunk count, file count, last indexed time).
    /// </summary>
    public IndexStats GetStats()
    {
        if (_db == null || !File.Exists(_dbPath))
            return new IndexStats { IsIndexed = false };

        var chunkCount = _db.Table<CodeChunk>().Count();
        var fileCount = _db.Table<CodeChunk>().Select(c => c.FilePath).Distinct().Count();
        var dbInfo = new FileInfo(_dbPath);

        return new IndexStats
        {
            IsIndexed = chunkCount > 0,
            ChunkCount = chunkCount,
            FileCount = fileCount,
            LastIndexed = dbInfo.LastWriteTime,
            DatabaseSize = dbInfo.Length,
            EmbeddingType = UsesSemanticEmbeddings ? "ONNX (all-MiniLM-L6-v2)" : "Simple (hash-based)"
        };
    }

    /// <summary>
    /// Incremental index with content-based hashing. Only re-indexes files whose content has changed.
    /// Returns statistics about what was indexed.
    /// </summary>
    public async Task<IncrementalIndexResult> IndexProjectIncrementalAsync(string projectPath, IProgress<string>? progress = null)
    {
        if (_db == null) throw new InvalidOperationException("Call InitializeAsync first");

        var stats = new IncrementalIndexResult();
        var files = DiscoverFiles(projectPath);
        
        // Load existing hashes into memory for fast lookup
        var existingHashes = _db.Table<FileHash>().ToDictionary(fh => fh.FilePath, fh => fh.ContentHash);

        progress?.Report($"Scanning {files.Count} files for changes...");

        // Categorize files
        var filesToIndex = new List<string>();
        foreach (var file in files)
        {
            var currentHash = await ComputeFileHashAsync(file);
            var relativePath = GetRelativePath(projectPath, file);

            if (existingHashes.TryGetValue(relativePath, out var existingHash))
            {
                if (existingHash == currentHash)
                {
                    stats.UnchangedFiles++;
                    continue; // No changes, skip
                }
                else
                {
                    stats.ModifiedFiles++;
                    // Remove old chunks - will be re-added
                    _db.Execute("DELETE FROM CodeChunk WHERE FilePath = ?", relativePath);
                    // Update hash
                    _db.Execute("UPDATE FileHash SET ContentHash = ?, LastIndexed = ? WHERE FilePath = ?",
                        currentHash, DateTime.UtcNow, relativePath);
                }
            }
            else
            {
                stats.NewFiles++;
                // Insert new hash record
                _db.Insert(new FileHash
                {
                    FilePath = relativePath,
                    ContentHash = currentHash,
                    LastIndexed = DateTime.UtcNow
                });
            }

            filesToIndex.Add(file);
        }

        // Check for deleted files
        var currentFiles = new HashSet<string>(files.Select(f => GetRelativePath(projectPath, f)));
        var deletedFiles = existingHashes.Keys.Where(eh => !currentFiles.Contains(eh)).ToList();
        
        foreach (var deleted in deletedFiles)
        {
            _db.Execute("DELETE FROM CodeChunk WHERE FilePath = ?", deleted);
            _db.Execute("DELETE FROM FileHash WHERE FilePath = ?", deleted);
            stats.DeletedFiles++;
        }

        if (filesToIndex.Count == 0 && deletedFiles.Count == 0)
        {
            progress?.Report($"Index is up-to-date ({stats.UnchangedFiles} unchanged files)");
            return stats;
        }

        progress?.Report($"Indexing {filesToIndex.Count} changed files ({stats.NewFiles} new, {stats.ModifiedFiles} modified)...");

        // Process files in parallel with controlled concurrency
        var processed = 0;
        var lockObj = new object();
        var semaphore = new SemaphoreSlim(4, 4); // Limit ONNX concurrency

        await Parallel.ForEachAsync(
            filesToIndex,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            async (file, ct) =>
            {
                await semaphore.WaitAsync(ct);
                try
                {
                    var relativePath = GetRelativePath(projectPath, file);
                    var content = await File.ReadAllTextAsync(file, ct);
                    var chunks = ChunkCode(content, file);
                    
                    if (chunks.Count == 0) return;

                    // Batch embedding: generate all vectors in ONE ONNX call
                    var embeddings = await _embeddingService.GenerateEmbeddingsAsync(
                        chunks.Select(c => c.Content), ct);

                    lock (lockObj)
                    {
                        for (int i = 0; i < chunks.Count; i++)
                        {
                            _db.Insert(new CodeChunk
                            {
                                FilePath = relativePath,
                                Content = chunks[i].Content,
                                EmbeddingJson = System.Text.Json.JsonSerializer.Serialize(embeddings[i]),
                                LineStart = chunks[i].StartLine,
                                LineEnd = chunks[i].EndLine,
                                LastModified = File.GetLastWriteTime(file)
                            });
                        }
                        stats.TotalChunks += chunks.Count;
                        processed++;
                        if (processed % 10 == 0 || processed == filesToIndex.Count)
                        {
                            progress?.Report($"Indexing: {processed}/{filesToIndex.Count} - {Path.GetFileName(file)}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    lock (lockObj)
                    {
                        stats.Errors++;
                        progress?.Report($"Error indexing {file}: {ex.Message}");
                    }
                }
                finally
                {
                    semaphore.Release();
                }
            });
        
        semaphore.Dispose();

        var embeddingType = UsesSemanticEmbeddings ? "ONNX semantic" : "simple hash";
        progress?.Report($"Indexed {stats.NewFiles + stats.ModifiedFiles} files ({stats.TotalChunks} chunks, {stats.UnchangedFiles} unchanged, {embeddingType})");
        
        return stats;
    }

    /// <summary>
    /// Legacy full re-index. Use IndexProjectIncrementalAsync for better performance.
    /// </summary>
    public async Task IndexProjectAsync(string projectPath, IProgress<string>? progress = null)
    {
        if (_db == null) throw new InvalidOperationException("Call InitializeAsync first");

        // Clear everything and do fresh incremental index
        _db.DeleteAll<CodeChunk>();
        _db.DeleteAll<FileHash>();
        
        await IndexProjectIncrementalAsync(projectPath, progress);
    }

    public async Task<List<CodeSearchResult>> SearchAsync(string query, int topK = 5)
    {
        if (_db == null) throw new InvalidOperationException("Call InitializeAsync first");

        var queryVector = await _embeddingService.GenerateEmbeddingAsync(query);

        var allChunks = _db.Table<CodeChunk>().ToList();

        var results = allChunks
            .Select(chunk => new
            {
                Chunk = chunk,
                Score = _embeddingService.CosineSimilarity(queryVector,
                    System.Text.Json.JsonSerializer.Deserialize<float[]>(chunk.EmbeddingJson)!)
            })
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .Select(x => new CodeSearchResult
            {
                FilePath = x.Chunk.FilePath,
                Content = x.Chunk.Content,
                Score = x.Score,
                LineStart = x.Chunk.LineStart,
                LineEnd = x.Chunk.LineEnd
            })
            .ToList();

        return results;
    }

    /// <summary>
    /// Index markdown knowledge files from a directory.
    /// Each file is split by ## headers into sections, stored with FilePath = "kb:{topic}".
    /// </summary>
    public async Task IndexKnowledgeAsync(string knowledgeDir, IProgress<string>? progress = null)
    {
        if (_db == null) throw new InvalidOperationException("Call InitializeAsync first");

        if (!Directory.Exists(knowledgeDir))
        {
            progress?.Report("Knowledge directory not found, skipping.");
            return;
        }

        // Remove existing knowledge chunks
        _db.Execute("DELETE FROM CodeChunk WHERE FilePath LIKE 'kb:%'");
        _db.Execute("DELETE FROM FileHash WHERE FilePath LIKE 'kb:%'");

        var mdFiles = Directory.GetFiles(knowledgeDir, "*.md");
        if (mdFiles.Length == 0)
        {
            progress?.Report("No .md files in knowledge directory.");
            return;
        }

        var totalChunks = 0;
        foreach (var file in mdFiles)
        {
            var topic = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            var content = await File.ReadAllTextAsync(file);
            var sections = SplitMarkdownSections(content);

            // Batch embedding for KB sections
            if (sections.Count > 0)
            {
                var embeddings = await _embeddingService.GenerateEmbeddingsAsync(
                    sections.Select(s => s.Content), CancellationToken.None);

                for (int i = 0; i < sections.Count; i++)
                {
                    _db.Insert(new CodeChunk
                    {
                        FilePath = $"kb:{topic}",
                        Content = sections[i].Content,
                        EmbeddingJson = System.Text.Json.JsonSerializer.Serialize(embeddings[i]),
                        LineStart = sections[i].StartLine,
                        LineEnd = sections[i].EndLine,
                        LastModified = File.GetLastWriteTime(file)
                    });
                    totalChunks++;
                }
            }

            // Also track hash for KB files
            var hash = await ComputeFileHashAsync(file);
            _db.Insert(new FileHash
            {
                FilePath = $"kb:{topic}",
                ContentHash = hash,
                LastIndexed = DateTime.UtcNow
            });

            progress?.Report($"KB indexed: {topic} ({sections.Count} sections)");
        }

        progress?.Report($"Knowledge base: {mdFiles.Length} files, {totalChunks} chunks indexed.");
    }

    /// <summary>
    /// Search only knowledge base chunks (FilePath LIKE 'kb:%').
    /// </summary>
    public async Task<List<CodeSearchResult>> SearchKnowledgeAsync(string query, int topK = 3)
    {
        if (_db == null) throw new InvalidOperationException("Call InitializeAsync first");

        var queryVector = await _embeddingService.GenerateEmbeddingAsync(query);

        var kbChunks = _db.Table<CodeChunk>().Where(c => c.FilePath.StartsWith("kb:")).ToList();

        if (kbChunks.Count == 0)
            return new List<CodeSearchResult>();

        return kbChunks
            .Select(chunk => new CodeSearchResult
            {
                FilePath = chunk.FilePath,
                Content = chunk.Content,
                Score = _embeddingService.CosineSimilarity(queryVector,
                    System.Text.Json.JsonSerializer.Deserialize<float[]>(chunk.EmbeddingJson)!),
                LineStart = chunk.LineStart,
                LineEnd = chunk.LineEnd
            })
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .ToList();
    }

    /// <summary>
    /// Compute fast content hash for a file using MD5 (sufficient for change detection).
    /// </summary>
    private static async Task<string> ComputeFileHashAsync(string filePath)
    {
        await using var stream = File.OpenRead(filePath);
        using var md5 = MD5.Create();
        var hash = await md5.ComputeHashAsync(stream);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// Get relative path from project root.
    /// </summary>
    private static string GetRelativePath(string projectPath, string filePath)
    {
        // Normalize to forward slashes for consistency
        var projectUri = new Uri(Path.GetFullPath(projectPath) + Path.DirectorySeparatorChar);
        var fileUri = new Uri(Path.GetFullPath(filePath));
        return Uri.UnescapeDataString(projectUri.MakeRelativeUri(fileUri).ToString());
    }

    /// <summary>
    /// Split markdown content by ## headers into sections.
    /// </summary>
    private static List<CodeChunkInfo> SplitMarkdownSections(string content)
    {
        var lines = content.Split('\n');
        var chunks = new List<CodeChunkInfo>();
        var currentChunk = new StringBuilder();
        int startLine = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("## ") && currentChunk.Length > 0)
            {
                chunks.Add(new CodeChunkInfo
                {
                    Content = currentChunk.ToString().Trim(),
                    StartLine = startLine + 1,
                    EndLine = i
                });
                currentChunk.Clear();
                startLine = i;
            }
            currentChunk.AppendLine(lines[i]);
        }

        if (currentChunk.Length > 0)
        {
            chunks.Add(new CodeChunkInfo
            {
                Content = currentChunk.ToString().Trim(),
                StartLine = startLine + 1,
                EndLine = lines.Length
            });
        }

        return chunks;
    }

    public async Task<List<CodeSearchResult>> SearchSimilarAsync(string filePath, int topK = 5)
    {
        if (_db == null) throw new InvalidOperationException("Call InitializeAsync first");

        var chunk = _db.Table<CodeChunk>().FirstOrDefault(c => c.FilePath == filePath);
        if (chunk == null) return new List<CodeSearchResult>();

        var vector = System.Text.Json.JsonSerializer.Deserialize<float[]>(chunk.EmbeddingJson)!;

        var results = _db.Table<CodeChunk>()
            .Where(c => c.FilePath != filePath)
            .ToList()
            .Select(c => new
            {
                Chunk = c,
                Score = _embeddingService.CosineSimilarity(vector,
                    System.Text.Json.JsonSerializer.Deserialize<float[]>(c.EmbeddingJson)!)
            })
            .OrderByDescending(x => x.Score)
            .Take(topK)
            .Select(x => new CodeSearchResult
            {
                FilePath = x.Chunk.FilePath,
                Content = x.Chunk.Content,
                Score = x.Score
            })
            .ToList();

        return results;
    }

    /// <summary>
    /// Discover all indexable files in a project, respecting extension and directory filters.
    /// Uses forward-slash normalized paths for cross-platform exclusion.
    /// </summary>
    private static List<string> DiscoverFiles(string projectPath)
    {
        var allFiles = Directory.GetFiles(projectPath, "*.*", SearchOption.AllDirectories);
        var result = new List<string>();

        foreach (var file in allFiles)
        {
            // Normalize to forward slashes for reliable matching
            var normalized = file.Replace('\\', '/');

            // Check excluded directories
            var skip = false;
            foreach (var dir in ExcludedDirs)
            {
                if (normalized.Contains($"/{dir}/") || normalized.Contains($"/{dir}\\"))
                {
                    skip = true;
                    break;
                }
            }
            if (skip) continue;

            // Check excluded filenames
            var fileName = Path.GetFileName(file);
            if (ExcludedFileNames.Contains(fileName, StringComparer.OrdinalIgnoreCase)) continue;

            // Check extension
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (string.IsNullOrEmpty(ext)) continue;
            if (!IndexableExtensions.Contains(ext)) continue;

            // Skip very large files (>500KB - likely generated/minified)
            var info = new FileInfo(file);
            if (info.Length > 512 * 1024) continue;

            result.Add(file);
        }

        return result;
    }

    /// <summary>
    /// Smart chunking that handles C# code, Razor, config files, etc.
    /// For C# files: splits on type/member declarations.
    /// For other files: splits on logical boundaries or fixed-size chunks.
    /// </summary>
    private List<CodeChunkInfo> ChunkCode(string content, string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        return ext switch
        {
            ".cs" => ChunkCSharp(content),
            ".razor" or ".cshtml" => ChunkRazor(content),
            ".csproj" or ".fsproj" or ".vbproj" or ".sln" or ".props" or ".targets" => ChunkAsWhole(content),
            ".json" or ".xml" or ".yml" or ".yaml" or ".config" => ChunkAsWhole(content),
            _ => ChunkByLines(content, 60)
        };
    }

    /// <summary>
    /// Improved C# chunking: splits on class, struct, record, interface, enum,
    /// and method declarations (any access modifier + return type).
    /// </summary>
    private static List<CodeChunkInfo> ChunkCSharp(string content)
    {
        var lines = content.Split('\n');
        var chunks = new List<CodeChunkInfo>();
        var currentChunk = new StringBuilder();
        int startLine = 0;

        // Regex for type declarations: class, struct, record, interface, enum
        var typeDeclPattern = new Regex(
            @"^\s*(public|private|protected|internal)\s+(static\s+|abstract\s+|sealed\s+|partial\s+)*" +
            @"(class|struct|record|interface|enum)\s+",
            RegexOptions.Compiled);

        // Regex for method/property declarations
        var memberDeclPattern = new Regex(
            @"^\s*(public|private|protected|internal)\s+(static\s+|virtual\s+|override\s+|abstract\s+|async\s+)*" +
            @"\S+.*[\(\{]",
            RegexOptions.Compiled);

        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();

            bool isBoundary = currentChunk.Length > 100 &&
                (typeDeclPattern.IsMatch(lines[i]) || memberDeclPattern.IsMatch(lines[i]));

            if (!isBoundary && currentChunk.Length > 100)
            {
                isBoundary = trimmed.StartsWith("namespace ") || trimmed.StartsWith("#region ");
            }

            if (isBoundary && currentChunk.Length > 0)
            {
                chunks.Add(new CodeChunkInfo
                {
                    Content = currentChunk.ToString(),
                    StartLine = startLine + 1,
                    EndLine = i
                });
                currentChunk.Clear();
                startLine = i;
            }

            currentChunk.AppendLine(lines[i]);

            if (i - startLine >= 200 && currentChunk.Length > 0)
            {
                chunks.Add(new CodeChunkInfo
                {
                    Content = currentChunk.ToString(),
                    StartLine = startLine + 1,
                    EndLine = i + 1
                });
                currentChunk.Clear();
                startLine = i + 1;
            }
        }

        if (currentChunk.Length > 0)
        {
            chunks.Add(new CodeChunkInfo
            {
                Content = currentChunk.ToString(),
                StartLine = startLine + 1,
                EndLine = lines.Length
            });
        }

        return chunks;
    }

    private static List<CodeChunkInfo> ChunkRazor(string content)
    {
        var lines = content.Split('\n');
        var chunks = new List<CodeChunkInfo>();
        var currentChunk = new StringBuilder();
        int startLine = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();

            bool isBoundary = currentChunk.Length > 100 &&
                (trimmed.StartsWith("@code") || trimmed.StartsWith("@page") ||
                 trimmed.StartsWith("@section") || trimmed.StartsWith("@functions") ||
                 trimmed.StartsWith("@inject") ||
                 (trimmed.StartsWith("<") && !trimmed.StartsWith("</") && !trimmed.StartsWith("<!") &&
                  trimmed.Length > 1 && char.IsUpper(trimmed[1])));

            if (isBoundary && currentChunk.Length > 0)
            {
                chunks.Add(new CodeChunkInfo
                {
                    Content = currentChunk.ToString(),
                    StartLine = startLine + 1,
                    EndLine = i
                });
                currentChunk.Clear();
                startLine = i;
            }

            currentChunk.AppendLine(lines[i]);

            if (i - startLine >= 150 && currentChunk.Length > 0)
            {
                chunks.Add(new CodeChunkInfo
                {
                    Content = currentChunk.ToString(),
                    StartLine = startLine + 1,
                    EndLine = i + 1
                });
                currentChunk.Clear();
                startLine = i + 1;
            }
        }

        if (currentChunk.Length > 0)
        {
            chunks.Add(new CodeChunkInfo
            {
                Content = currentChunk.ToString(),
                StartLine = startLine + 1,
                EndLine = lines.Length
            });
        }

        return chunks;
    }

    private static List<CodeChunkInfo> ChunkAsWhole(string content)
    {
        var lineCount = content.Split('\n').Length;
        return new List<CodeChunkInfo>
        {
            new() { Content = content, StartLine = 1, EndLine = lineCount }
        };
    }

    private static List<CodeChunkInfo> ChunkByLines(string content, int linesPerChunk)
    {
        var lines = content.Split('\n');
        var chunks = new List<CodeChunkInfo>();

        for (int i = 0; i < lines.Length; i += linesPerChunk)
        {
            var end = Math.Min(i + linesPerChunk, lines.Length);
            var chunkLines = lines[i..end];
            chunks.Add(new CodeChunkInfo
            {
                Content = string.Join('\n', chunkLines),
                StartLine = i + 1,
                EndLine = end
            });
        }

        return chunks;
    }
}

public class CodeChunk
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string EmbeddingJson { get; set; } = string.Empty;
    public int LineStart { get; set; }
    public int LineEnd { get; set; }
    public DateTime LastModified { get; set; }
}

/// <summary>
/// Stores content hash for incremental indexing.
/// </summary>
public class FileHash
{
    [PrimaryKey]
    public string FilePath { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public DateTime LastIndexed { get; set; }
}

public class CodeChunkInfo
{
    public string Content { get; set; } = string.Empty;
    public int StartLine { get; set; }
    public int EndLine { get; set; }
}

public class IndexStats
{
    public bool IsIndexed { get; set; }
    public int ChunkCount { get; set; }
    public int FileCount { get; set; }
    public DateTime LastIndexed { get; set; }
    public long DatabaseSize { get; set; }
    public string EmbeddingType { get; set; } = string.Empty;
}

/// <summary>
/// Result of an incremental indexing operation.
/// </summary>
public class IncrementalIndexResult
{
    public int NewFiles { get; set; }
    public int ModifiedFiles { get; set; }
    public int UnchangedFiles { get; set; }
    public int DeletedFiles { get; set; }
    public int TotalChunks { get; set; }
    public int Errors { get; set; }
}
