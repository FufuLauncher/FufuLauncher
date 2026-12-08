namespace FufuLauncher.Helpers;

// Resource lookup is outside the HTTP/refresh tests; keep message keys observable.
internal static class LocalizationStub
{
    public static string GetLocalized(this string key) => key;
}
