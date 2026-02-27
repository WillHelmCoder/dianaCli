# ASP.NET Core Best Practices

## Project Structure
- Use Clean Architecture: Domain, Application, Infrastructure, Presentation layers.
- Keep controllers thin; move logic to services or MediatR handlers.
- Use `IOptions<T>` for configuration; avoid magic strings.
- Place DTOs/ViewModels in a separate folder from domain entities.

## Middleware and Pipeline
- Order matters: UseExceptionHandler > UseHsts > UseHttpsRedirection > UseStaticFiles > UseRouting > UseCors > UseAuthentication > UseAuthorization > MapControllers.
- Create custom middleware for cross-cutting concerns (logging, correlation IDs).
- Use `app.UseExceptionHandler` with a ProblemDetails factory for consistent error responses.
- Prefer `IExceptionHandler` (ASP.NET 8+) over middleware for exception handling.

## API Design
- Use `[ApiController]` attribute for automatic model validation and 400 responses.
- Return `IActionResult` or `ActionResult<T>` consistently.
- Use `TypedResults` (minimal APIs) for compile-time type checking.
- Version APIs using URL segments (`/api/v1/`) or headers.
- Use `ProblemDetails` (RFC 7807) for error responses.

## Dependency Injection
- Register services with correct lifetime: Singleton, Scoped, Transient.
- Never inject Scoped into Singleton (captive dependency).
- Use `IServiceScopeFactory` if a Singleton needs scoped services.
- Prefer constructor injection; use `[FromServices]` only in minimal APIs.

## Authentication and Authorization
- Use JWT Bearer tokens for APIs, Cookie auth for web apps.
- Store tokens securely; never in localStorage for web apps.
- Use policy-based authorization: `[Authorize(Policy = "AdminOnly")]`.
- Validate tokens properly: issuer, audience, lifetime, signing key.

## Common Errors
- Error: "Unable to resolve service for type" - service not registered in DI container.
- Error: "A second operation was started on this DbContext" - DbContext used across threads; use IDbContextFactory.
- Error: CORS blocked - configure CORS policy before UseAuthorization.
- Error: 415 Unsupported Media Type - missing `[FromBody]` or wrong Content-Type header.
- Error: "Synchronous operations are disallowed" - use async I/O; set AllowSynchronousIO only as last resort.
