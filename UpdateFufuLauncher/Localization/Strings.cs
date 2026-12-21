/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml.Linq;

namespace Updater;

public sealed class Strings : INotifyPropertyChanged
{
    private const string ChineseLanguage = "zh-CN";
    private const string EnglishLanguage = "en-US";
    private const string VietnameseLanguage = "vi-VN";

    private Dictionary<string, string> _resources;
    private string _currentLanguage;
    private readonly bool _vietnameseEnabled;

    public static Strings Instance { get; } = new();

    public static event EventHandler? LanguageChanged;

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string CurrentLanguage => Instance._currentLanguage;

    internal static bool IsVietnameseMode => Instance._vietnameseEnabled;

    public string this[string key] => GetValue(key);

    private Strings()
    {
        _currentLanguage = DetectLanguage();
        _vietnameseEnabled = string.Equals(_currentLanguage, VietnameseLanguage, StringComparison.OrdinalIgnoreCase);
        _resources = LoadResources(_currentLanguage);
    }

    public static string Get(string key) => Instance.GetValue(key);

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Instance.GetValue(key), args);

    public static void ToggleLanguage()
    {
        if (!Instance._vietnameseEnabled)
        {
            Instance.SetLanguage(Instance._currentLanguage == ChineseLanguage ? EnglishLanguage : ChineseLanguage);
            return;
        }

        string next = Instance._currentLanguage switch
        {
            ChineseLanguage => EnglishLanguage,
            EnglishLanguage => VietnameseLanguage,
            _ => ChineseLanguage,
        };
        Instance.SetLanguage(next);
    }

    private string GetValue(string key) =>
        _resources.TryGetValue(key, out string? value) ? value : key;

    private void SetLanguage(string language)
    {
        if (string.Equals(_currentLanguage, language, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentLanguage = language;
        _resources = LoadResources(language);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string DetectLanguage() =>
        DetectLanguage(Environment.GetCommandLineArgs(), CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

    internal static string DetectLanguage(string[] args, string systemTwoLetterIsoLanguage)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string? raw = null;
            if (arg.StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
            {
                raw = arg["--lang=".Length..];
            }
            else if (string.Equals(arg, "--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                raw = args[++i];
            }

            if (raw != null && raw.Trim().StartsWith("vi", StringComparison.OrdinalIgnoreCase))
            {
                return VietnameseLanguage;
            }
        }

        if (string.Equals(systemTwoLetterIsoLanguage, "vi", StringComparison.OrdinalIgnoreCase))
            return VietnameseLanguage;
        return string.Equals(systemTwoLetterIsoLanguage, "zh", StringComparison.OrdinalIgnoreCase)
            ? ChineseLanguage
            : EnglishLanguage;
    }

    private static Dictionary<string, string> LoadResources(string language)
    {
        var resources = new Dictionary<string, string>(StringComparer.Ordinal);
        MergeResw(resources, "Updater.Strings.en-US.resw");

        if (language != EnglishLanguage)
        {
            MergeResw(resources, $"Updater.Strings.{language}.resw");
        }

        return resources;
    }

    private static void MergeResw(Dictionary<string, string> target, string resourceName)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            return;
        }

        XDocument document = XDocument.Load(stream);
        foreach (XElement data in document.Root?.Elements("data") ?? Enumerable.Empty<XElement>())
        {
            string? key = data.Attribute("name")?.Value;
            string? value = data.Element("value")?.Value;
            if (!string.IsNullOrEmpty(key) && value != null)
            {
                target[key] = value;
            }
        }
    }
}
