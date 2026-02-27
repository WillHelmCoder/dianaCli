# .NET Testing Best Practices

## Test Organization
- Name tests: `MethodName_Scenario_ExpectedBehavior` (e.g., `CreateUser_WithInvalidEmail_ThrowsValidationException`).
- One assertion per test when possible; multiple related assertions are OK.
- Use the AAA pattern: Arrange, Act, Assert.
- Separate unit tests from integration tests in different projects.

## Unit Testing with xUnit
- Use `[Fact]` for single-case tests, `[Theory]` with `[InlineData]` for parameterized tests.
- Use `[MemberData]` or `[ClassData]` for complex test data.
- Implement `IAsyncLifetime` for async setup/teardown instead of constructor/Dispose.
- Use `Assert.Throws<T>()` or `await Assert.ThrowsAsync<T>()` for exception testing.

## Mocking with Moq/NSubstitute
- Mock interfaces, not concrete classes.
- Use `Mock.Of<T>()` for simple mocks without verification.
- Verify only meaningful interactions; avoid over-specifying.
- Use `Callback()` to capture arguments for complex assertions.
- Prefer NSubstitute for simpler syntax: `var service = Substitute.For<IService>()`.

## Integration Testing
- Use `WebApplicationFactory<Program>` for ASP.NET Core integration tests.
- Override services with `WithWebHostBuilder(b => b.ConfigureServices(...))`.
- Use Testcontainers for real database testing (SQLite for speed, PostgreSQL/SQL Server for fidelity).
- Test the full HTTP pipeline: serialization, routing, middleware, filters.

## EF Core Testing
- Use `InMemoryDatabase` only for simple scenarios; it doesn't enforce constraints.
- Prefer SQLite in-memory for closer-to-real behavior: `options.UseSqlite("DataSource=:memory:")`.
- Always call `context.Database.EnsureCreated()` after opening connection.
- Use a separate DbContext instance for assertions (avoids cached entities).

## Common Errors
- Error: "No service for type ILogger" in tests - register `NullLoggerFactory` or use `TestOutputHelper`.
- Error: flaky tests - check for shared state, time dependencies, or async race conditions.
- Error: "Cannot access disposed object" - DbContext disposed before async operation completed.
- Error: "Collection fixture not initialized" - implement `ICollectionFixture<T>` and `[Collection]` attribute correctly.
