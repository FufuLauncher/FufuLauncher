/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Contracts.Services;
using FufuLauncher.Helpers;
using FufuLauncher.ViewModels;
using Microsoft.UI.Xaml;

namespace FufuLauncher.Views;

public sealed partial class GenshinDataWindow : WindowEx
{
    public GenshinViewModel ViewModel { get; } = App.GetService<GenshinViewModel>();

    public GenshinDataWindow()
    {
        InitializeComponent();
        RootGrid.DataContext = ViewModel;
        RootGrid.RequestedTheme = App.GetService<IThemeSelectorService>().Theme;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        WindowManagerHelper.ResizeWithDpi(AppWindow, this, 1120, 760);
        WindowManagerHelper.CenterWindowOnScreen(AppWindow, 1120, 760);
        Closed += (_, _) =>
        {
            RootGrid.DataContext = null;
            ViewModel.Dispose();
        };
    }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        RootGrid.Loaded -= RootGrid_Loaded;
        await ViewModel.LoadDataCommand.ExecuteAsync(null);
    }
}
