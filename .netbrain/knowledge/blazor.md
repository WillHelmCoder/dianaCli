# Blazor Best Practices

## Component Design
- Keep components small and focused on a single responsibility.
- Use `[Parameter]` for input, `EventCallback<T>` for output.
- Avoid calling `StateHasChanged()` manually; Blazor handles it after event handlers and lifecycle methods.
- Use `@key` directive on list items to help the diffing algorithm.
- Prefer cascading parameters (`CascadingValue`/`CascadingParameter`) for deeply nested shared state (e.g., theme, auth).

## Performance
- Use `@implements IDisposable` to clean up event subscriptions and timers.
- Use `ShouldRender()` to prevent unnecessary re-renders in hot paths.
- Avoid expensive operations in `BuildRenderTree`; move logic to `OnParametersSetAsync`.
- Use virtualization (`<Virtualize>`) for large lists instead of rendering all items.
- Minimize JavaScript interop calls; batch them when possible.

## State Management
- For simple apps: use cascading parameters or a scoped service.
- For complex apps: use Fluxor or a custom state container with `INotifyPropertyChanged`.
- Never store state in static fields in Blazor Server (shared across users).
- Use `ProtectedSessionStorage` or `ProtectedLocalStorage` for client-side persistence.

## Forms and Validation
- Use `EditForm` with `DataAnnotationsValidator` for model validation.
- Create custom validators by inheriting `ValidationAttribute`.
- Use `ValidationSummary` for form-level errors and `ValidationMessage` for field-level.
- Handle `OnValidSubmit` and `OnInvalidSubmit` separately.

## Common Errors
- Error: "Cannot access a disposed object" - component was disposed but async operation completed. Use `CancellationToken`.
- Error: "JavaScript interop calls cannot be issued at this time" - don't call JS in `OnInitialized`, use `OnAfterRender`.
- Error: render loop / infinite re-render - calling `StateHasChanged` inside `OnParametersSet` with changing parameters.
- Error: "The current thread is not associated with the Dispatcher" - use `InvokeAsync(() => StateHasChanged())` from background threads.
