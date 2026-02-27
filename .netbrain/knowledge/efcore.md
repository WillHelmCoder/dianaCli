# Entity Framework Core Best Practices

## DbContext Configuration
- Register `DbContext` as scoped (`AddDbContext<T>`) - never singleton.
- Use `IDbContextFactory<T>` in Blazor Server to avoid concurrency issues.
- Enable sensitive data logging only in development: `options.EnableSensitiveDataLogging()`.
- Use `options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)` for read-heavy scenarios.

## Querying
- Always use `AsNoTracking()` for read-only queries.
- Use `Include()` and `ThenInclude()` for eager loading; avoid N+1 queries.
- Use `Select()` projections to load only needed columns.
- Avoid `ToList()` before filtering - apply `Where()` before materializing.
- Use `AsSplitQuery()` for complex includes to avoid cartesian explosion.
- Prefer `FirstOrDefaultAsync()` over `SingleOrDefaultAsync()` unless uniqueness must be enforced.

## Migrations
- Name migrations descriptively: `Add-Migration AddUserEmailIndex`.
- Review generated migration code before applying.
- Use `HasData()` for seed data in `OnModelCreating`.
- Never edit applied migrations; create a new one instead.
- Use `dotnet ef migrations script` to generate SQL for production deployments.

## Performance
- Use compiled queries (`EF.CompileAsyncQuery`) for hot paths.
- Add indexes on frequently queried columns: `entity.HasIndex(e => e.Email)`.
- Use `ExecuteUpdateAsync` / `ExecuteDeleteAsync` (EF Core 7+) for bulk operations.
- Avoid loading entire entities for updates; use `Attach` + modify specific properties.
- Use `DbContext.ChangeTracker.Clear()` after bulk operations to free memory.

## Common Errors
- Error: "A second operation was started on this DbContext" - use `IDbContextFactory` or ensure scoped lifetime.
- Error: "Cannot insert duplicate key" - check unique constraints and handle `DbUpdateException`.
- Error: "The instance of entity type cannot be tracked" - entity with same key already tracked. Use `AsNoTracking` or detach.
- Error: migration pending - run `dotnet ef database update` or check `Database.Migrate()` in startup.
