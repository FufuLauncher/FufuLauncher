/*
Copyright (c) FufuLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using FufuLauncher.Helpers;
using FufuLauncher.Services.CodeSigning;
using FufuLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FufuLauncher.Views
{
    public sealed partial class AgreementPage : Page
    {
        private enum OnboardingStep
        {
            Agreement,
            IconCheck,
            DataDir,
            Trust,
            Complete
        }

        private const int CompleteBadgeHoldMilliseconds = 1000;

        private readonly OnboardingMotion _motion = new();
        private bool _measuringAgreement;
        private bool _hasEntered;
        private bool _isTransitioning;
        private bool _isFinishing;
        private bool _isRestarting;

        public AgreementViewModel ViewModel
        {
            get;
        }

        public AgreementPage()
        {
            ViewModel = App.GetService<AgreementViewModel>();
            InitializeComponent();
            AgreementBody.RegisterPropertyChangedCallback(TextBlock.TextProperty, OnAgreementTextChanged);
        }

        private OnboardingStep CurrentStep => ViewModel.IsCompleteMode
            ? OnboardingStep.Complete
            : ViewModel.IsTrustMode
                ? OnboardingStep.Trust
                : ViewModel.IsDataDirMode
                    ? OnboardingStep.DataDir
                    : ViewModel.IsIconCheckMode
                        ? OnboardingStep.IconCheck
                        : OnboardingStep.Agreement;

        private IReadOnlyList<FrameworkElement> GetStepItems(OnboardingStep step)
        {
            return step switch
            {
                OnboardingStep.IconCheck => OnboardingMotion.CollectVisible(IconCheckSection),
                OnboardingStep.DataDir => OnboardingMotion.CollectVisible(DataDirSection),
                OnboardingStep.Trust => OnboardingMotion.CollectVisible(TrustSection),
                OnboardingStep.Complete => GetCompleteBadgeItems(),
                _ => new FrameworkElement[]
                {
                    IconImage,
                    TitleText,
                    DescText,
                    AgreementArea,
                    AgreementActionBar
                }
            };
        }

        private IReadOnlyList<FrameworkElement> GetAllMotionItems()
        {
            var items = new List<FrameworkElement>
            {
                IconImage,
                TitleText,
                DescText,
                AgreementArea,
                AgreementActionBar
            };

            items.AddRange(OnboardingMotion.CollectVisible(IconCheckSection));
            items.AddRange(OnboardingMotion.CollectVisible(DataDirSection));
            items.AddRange(OnboardingMotion.CollectVisible(TrustSection));
            items.AddRange(GetCompleteBadgeItems());
            items.AddRange(GetWelcomeItems());

            return items;
        }

        private IReadOnlyList<FrameworkElement> GetCompleteBadgeItems()
        {
            return OnboardingMotion.CollectVisible(CompleteBadgeArea);
        }

        private IReadOnlyList<FrameworkElement> GetWelcomeItems()
        {
            return OnboardingMotion.CollectVisible(WelcomePanel);
        }

        private void OnPageLoaded(object sender, RoutedEventArgs e)
        {
            if (_hasEntered) return;
            _hasEntered = true;

            _motion.Prepare(GetAllMotionItems());
            _ = EnterStepAsync(CurrentStep);
            _ = ViewModel.InitializeAgreementTextAsync();
            _ = ViewModel.InitTelemetryChoiceAsync();
        }

        private async void OnReloadAgreementClick(object sender, RoutedEventArgs e)
        {
            await ViewModel.InitializeAgreementTextAsync();
        }

        private void OnAgreementTextChanged(DependencyObject sender, DependencyProperty property)
        {
            if (_measuringAgreement) return;
            _measuringAgreement = true;
            DispatcherQueue.TryEnqueue(() =>
            {
                AgreementScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
                AgreementScrollViewer.UpdateLayout();
                ViewModel.Agreement.OnLayout(AgreementScrollViewer.ScrollableHeight);
                _measuringAgreement = false;
            });
        }

        private async void OnShowOriginalClick(object sender, RoutedEventArgs e)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "AgreementPage_Title".GetLocalized(),
                Content = new ScrollViewer
                {
                    MaxHeight = XamlRoot.Size.Height * 0.55,
                    Content = new TextBlock
                    {
                        Text = ViewModel.Agreement.OriginalText,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    }
                },
                CloseButtonText = "CloseBtn".GetLocalized()
            };
            await dialog.ShowAsync();
        }

        private async Task EnterStepAsync(OnboardingStep step)
        {
            if (step == OnboardingStep.Complete)
            {
                await EnterCompleteStepAsync();
                return;
            }

            var items = GetStepItems(step);
            _motion.Prepare(items);
            await _motion.EnterAsync(items);
        }

        private async Task EnterCompleteStepAsync()
        {
            if (!_motion.AnimationEnabled)
            {
                ShowWelcomePanel();
                _ = _motion.EnterAsync(GetWelcomeItems());
                return;
            }

            var badgeItems = GetCompleteBadgeItems();
            _motion.Prepare(badgeItems);
            await _motion.EnterAsync(badgeItems);

            await Task.Delay(CompleteBadgeHoldMilliseconds);

            await _motion.ExitAsync(badgeItems);

            ShowWelcomePanel();

            var welcomeItems = GetWelcomeItems();
            _motion.Prepare(welcomeItems);
            await _motion.EnterAsync(welcomeItems);
        }

        private void ShowWelcomePanel()
        {
            CompleteBadgeArea.Visibility = Visibility.Collapsed;
            WelcomePanel.Visibility = Visibility.Visible;
        }

        private async Task AdvanceAsync(Action advance)
        {
            if (_isTransitioning) return;
            _isTransitioning = true;

            try
            {
                var currentItems = GetStepItems(CurrentStep);
                _motion.Settle(currentItems);

                await _motion.ExitAsync(currentItems);

                advance();

                await EnterStepAsync(CurrentStep);
            }
            finally
            {
                _isTransitioning = false;
            }
        }

        private async void OnAgreementNextClick(object sender, RoutedEventArgs e)
        {
            if (!ViewModel.Agreement.IsChecked) return;

            await AdvanceAsync(ViewModel.EnterIconCheckStep);
        }

        private async void OnIconCheckConfirmClick(object sender, RoutedEventArgs e)
        {
            await AdvanceAsync(ViewModel.EnterDataDirStep);
        }

        private async void OnDataDirNextClick(object sender, RoutedEventArgs e)
        {
            if (!await ViewModel.TryPrepareDataDirStepAsync()) return;

            await AdvanceAsync(ViewModel.EnterTrustStep);
        }

        private void OnAgreementScrollChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_measuringAgreement) return;
            var sv = (ScrollViewer)sender;
            ViewModel.Agreement.OnScroll(sv.VerticalOffset, sv.ScrollableHeight);
        }

        private async void OnTrustInstallClick(object sender, RoutedEventArgs e)
        {
            if (_isFinishing) return;
            _isFinishing = true;

            try
            {
                var service = App.GetService<CodeSigningTrustService>();
                var result = await TrustInstallFlow.InstallAsync(service, XamlRoot, TrustStoreScope.CurrentUser);

                if (result == null)
                {
                    _isFinishing = false;
                    return;
                }

                TrustStatusText.Text = result.Message;

                if (!result.Ok)
                {
                    _isFinishing = false;
                    return;
                }
            }
            catch (Exception ex)
            {
                DebugLog.Info("AgreementPage", $"[Agreement] Failed to install platform certificate: {ex}");
                TrustStatusText.Text = string.Format("Agreement_InstallFailed_Format".GetLocalized(), ex.Message);
                _isFinishing = false;
                return;
            }

            await FinishTrustStepAsync();
            _isFinishing = false;
        }

        private async void OnTrustSkipClick(object sender, RoutedEventArgs e)
        {
            if (_isFinishing) return;
            _isFinishing = true;

            await FinishTrustStepAsync();
            _isFinishing = false;
        }

        private async Task FinishTrustStepAsync()
        {
            if (!await ViewModel.SaveAgreementAcceptedAsync())
            {
                TrustStatusText.Text = "Agreement_SaveFailed".GetLocalized();
                return;
            }

            await AdvanceAsync(ViewModel.EnterCompleteStep);
        }

        private void OnRestartClick(object sender, RoutedEventArgs e)
        {
            if (_isRestarting) return;
            _isRestarting = true;

            RestartButton.IsEnabled = false;
            RestartStatusText.Text = "Agreement_Restarting".GetLocalized();

            if (ViewModel.TryRestart()) return;

            RestartStatusText.Text = "Agreement_RestartFailed".GetLocalized();
            RestartButton.IsEnabled = true;
            _isRestarting = false;
        }
    }
}