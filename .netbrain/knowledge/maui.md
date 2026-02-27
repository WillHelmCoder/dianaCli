# .NET MAUI Best Practices

## Architecture
- Use MVVM pattern: Views (XAML) bind to ViewModels, ViewModels use Services.
- Register ViewModels and Services in `MauiProgram.cs` using DI.
- Use `CommunityToolkit.Mvvm` for `ObservableObject`, `RelayCommand`, and source generators.
- Keep platform-specific code in `Platforms/` folders or use `#if` directives sparingly.

## XAML and UI
- Use `x:DataType` for compiled bindings (better performance, compile-time checking).
- Prefer `Grid` over nested `StackLayout` for complex layouts.
- Use `CollectionView` instead of `ListView` for better performance.
- Define reusable styles in `App.xaml` or resource dictionaries.
- Use `Shell` for navigation; define routes with `Routing.RegisterRoute`.

## Navigation
- Use Shell navigation: `await Shell.Current.GoToAsync("route", parameters)`.
- Pass data via `IQueryAttributable` interface on target pages/ViewModels.
- Use `..` for relative back navigation.
- Register routes in `AppShell.xaml` or `MauiProgram.cs`.

## Performance
- Use `MainThread.BeginInvokeOnMainThread()` for UI updates from background threads.
- Avoid large images; use appropriate resolution per platform.
- Enable trimming and AOT compilation for release builds.
- Use `LazyView` from CommunityToolkit for deferred page loading.
- Profile with `dotnet-trace` and the MAUI diagnostics tools.

## Common Errors
- Error: "Specified cast is not valid" in bindings - check `x:DataType` matches the actual BindingContext.
- Error: "Unable to find an entry point" - ensure `MauiProgram.CreateMauiApp()` is properly configured.
- Error: UI not updating - ensure ViewModel properties raise `OnPropertyChanged` (use `[ObservableProperty]`).
- Error: "Object reference not set" on navigation - ensure page is registered and DI services are available.
- Error: app crashes on Android startup - check `AndroidManifest.xml` permissions and minimum SDK version.
