namespace FufuLauncher.Helpers;

// Resource lookup is outside the HTTP/refresh tests; keep message keys observable.
internal static class LocalizationStub
{
    public static string GetLocalized(this string key) => key;
}

internal static class ResourceExtensions
{
    private static readonly AsyncLocal<string?> Culture = new();
    public static string? CurrentCulture
    {
        get => Culture.Value;
        set => Culture.Value = value;
    }
}
