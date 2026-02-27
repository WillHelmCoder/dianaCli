# .NET Security Best Practices

## Input Validation
- Always validate input at the boundary (controllers, API endpoints).
- Use Data Annotations and FluentValidation for model validation.
- Never trust client-side validation alone.
- Sanitize HTML output with libraries like HtmlSanitizer to prevent XSS.
- Use parameterized queries or EF Core to prevent SQL injection; never concatenate user input into SQL.

## Authentication
- Use ASP.NET Core Identity for user management.
- Hash passwords with bcrypt/PBKDF2 (Identity does this automatically).
- Implement account lockout after failed attempts: `options.Lockout.MaxFailedAccessAttempts = 5`.
- Use multi-factor authentication (MFA) for sensitive applications.
- Rotate JWT signing keys periodically; use asymmetric keys in production.

## Authorization
- Use claims-based authorization over role-based when possible.
- Define granular policies: `policy.RequireClaim("Permission", "users.write")`.
- Use resource-based authorization for object-level permissions.
- Never rely on client-side logic for authorization decisions.

## Data Protection
- Use `IDataProtector` for encrypting sensitive data at rest.
- Store secrets in Azure Key Vault, AWS Secrets Manager, or `dotnet user-secrets` (dev only).
- Never hardcode connection strings, API keys, or passwords in code.
- Use `[SensitiveData]` attribute and configure logging to redact sensitive fields.
- Encrypt sensitive database columns or use Always Encrypted (SQL Server).

## HTTPS and Transport Security
- Enforce HTTPS in production with `UseHttpsRedirection` and HSTS headers.
- Set `Secure` and `HttpOnly` flags on cookies.
- Use `SameSite=Strict` or `SameSite=Lax` for CSRF protection.
- Configure CORS policies restrictively; avoid `AllowAnyOrigin` with credentials.

## Common Vulnerabilities
- XSS: Razor auto-encodes by default; avoid `@Html.Raw()` with user input.
- CSRF: Use anti-forgery tokens in forms (`@Html.AntiForgeryToken()`). APIs using Bearer tokens are inherently CSRF-safe.
- Mass Assignment: Use `[Bind]` attribute or DTOs to limit bindable properties.
- Open Redirect: Validate redirect URLs with `Url.IsLocalUrl()`.
- Insecure Deserialization: Avoid `BinaryFormatter`; use `System.Text.Json` with strict type handling.
