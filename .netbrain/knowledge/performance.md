# .NET Performance Best Practices

## Memory Management
- Use `Span<T>` and `Memory<T>` to avoid heap allocations in hot paths.
- Use `ArrayPool<T>.Shared` for temporary arrays instead of allocating new ones.
- Use `StringBuilder` for string concatenation in loops (not `string +=`).
- Avoid closures that capture variables in hot paths (causes delegate allocation).
- Use `stackalloc` for small temporary buffers (< 1KB).
- Use `record struct` instead of `record class` for small value types.

## Async Best Practices
- Use `ValueTask<T>` instead of `Task<T>` for methods that often complete synchronously.
- Avoid `async void` except in event handlers; always return `Task` or `ValueTask`.
- Use `ConfigureAwait(false)` in library code (not in ASP.NET controllers).
- Avoid blocking async code with `.Result` or `.Wait()` - causes deadlocks.
- Use `Task.WhenAll()` for independent parallel operations.
- Use `Channel<T>` for producer-consumer patterns instead of `BlockingCollection`.

## Collection Performance
- Use `List<T>` with initial capacity when size is known: `new List<T>(expectedCount)`.
- Use `Dictionary<TKey, TValue>` with initial capacity for known sizes.
- Use `FrozenDictionary<TKey, TValue>` (.NET 8+) for read-only lookup tables.
- Use `HashSet<T>` for membership checks instead of `List.Contains()`.
- Prefer `IReadOnlyList<T>` over `IEnumerable<T>` for materialized collections.
- Avoid LINQ in extremely hot paths; use loops with pre-allocated buffers.

## ASP.NET Core Performance
- Enable response compression: `app.UseResponseCompression()`.
- Use response caching and output caching for static or semi-static content.
- Use `IMemoryCache` for frequently accessed data with short TTL.
- Use `IDistributedCache` (Redis) for multi-instance deployments.
- Enable HTTP/2 and HTTP/3 for connection multiplexing.
- Use minimal APIs for highest throughput endpoints.

## Database Performance
- Add indexes on frequently filtered/sorted columns.
- Use `AsNoTracking()` for read-only EF Core queries.
- Use compiled queries for hot paths: `EF.CompileAsyncQuery(...)`.
- Batch operations with `ExecuteUpdateAsync`/`ExecuteDeleteAsync` (EF Core 7+).
- Use pagination (`Skip/Take`) instead of loading entire tables.
- Monitor with `dotnet-counters` and EF Core logging to detect N+1 queries.

## Profiling and Diagnostics
- Use `BenchmarkDotNet` for micro-benchmarks.
- Use `dotnet-counters` to monitor GC pressure, thread pool, and HTTP metrics.
- Use `dotnet-trace` for detailed performance analysis.
- Use `Activity` and `DiagnosticSource` for distributed tracing.
- Set up health checks: `app.MapHealthChecks("/health")`.
