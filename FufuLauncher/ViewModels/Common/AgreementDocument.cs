/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.ComponentModel;

namespace FufuLauncher.ViewModels;

public sealed partial class AgreementDocument : ObservableObject
{
    private bool _userInteracted;

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private bool _hasTranslation;
    [ObservableProperty] private bool _hasRead;
    [ObservableProperty] private bool _isChecked;

    public string OriginalText { get; private set; } = string.Empty;

    public void ShowOriginal(string text)
    {
        IsChecked = false;
        _userInteracted = false;
        HasRead = false;
        HasTranslation = false;
        OriginalText = Text = text;
    }

    public void TryShowTranslation(string original, string translated)
    {
        if (_userInteracted || HasTranslation || Text != original ||
            string.IsNullOrWhiteSpace(translated) || translated == original)
            return;

        HasRead = false;
        HasTranslation = true;
        Text = translated;
    }

    partial void OnIsCheckedChanged(bool value)
    {
        // Checking and then unchecking is still an explicit choice about this text.
        if (value) _userInteracted = true;
    }

    public void OnLayout(double scrollableHeight)
    {
        if (!_userInteracted && Text.Length > 0)
            HasRead = scrollableHeight <= 0;
    }

    public void OnScroll(double verticalOffset, double scrollableHeight)
    {
        if (Text.Length == 0 || scrollableHeight <= 0 || verticalOffset <= 0 ||
            verticalOffset < scrollableHeight - 10) return;
        _userInteracted = true;
        HasRead = true;
    }
}
