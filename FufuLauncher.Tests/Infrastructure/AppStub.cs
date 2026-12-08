namespace FufuLauncher;

// Source-linked service tests inject dependencies instead of bootstrapping WinUI.
internal static class App
{
    public static T GetService<T>() => throw new InvalidOperationException("Inject services in tests.");
}
