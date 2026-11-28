using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AudiobookApp.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AudiobookApp.Views
{
    public sealed partial class SettingsPage : Page
    {
        public event Action? ClearLibraryRequested;

        private CancellationTokenSource? _updateCts;
        private bool _updateBusy;

        public SettingsPage()
        {
            InitializeComponent();
            Loaded += (_, _) =>
            {
                AppThemeService.ThemeChanged -= UpdateThemeButtonLabel;
                AppThemeService.ThemeChanged += UpdateThemeButtonLabel;
                UpdateThemeButtonLabel();
                UpdateVersionText.Text = $"Current version: {AppUpdateService.CurrentVersion}";
            };
            Unloaded += (_, _) =>
            {
                AppThemeService.ThemeChanged -= UpdateThemeButtonLabel;
                _updateCts?.Cancel();
                _updateCts?.Dispose();
                _updateCts = null;
            };
        }

        private void ThemeButton_Click(object sender, RoutedEventArgs e)
        {
            if (App.MainWindow is not Window window)
                return;

            AppThemeService.Toggle(window);
            UpdateThemeButtonLabel();
        }

        private void UpdateThemeButtonLabel()
        {
            ThemeButtonLabel.Text = AppThemeService.ToggleButtonLabel(App.MainWindow);
        }

        private void ClearLibraryButton_Click(object sender, RoutedEventArgs e) =>
            ClearLibraryRequested?.Invoke();

        private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_updateBusy)
                return;

            _updateBusy = true;
            CheckUpdatesButton.IsEnabled = false;
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateProgressBar.Value = 0;
            UpdateStatusText.Text = "Checking for updates…";

            _updateCts?.Cancel();
            _updateCts?.Dispose();
            _updateCts = new CancellationTokenSource();
            var token = _updateCts.Token;

            try
            {
                var check = await AppUpdateService.CheckForUpdateAsync(token);
                if (token.IsCancellationRequested)
                    return;

                if (!check.UpdateAvailable)
                {
                    UpdateStatusText.Text = check.Message ?? "You're up to date.";
                    await ShowMessageAsync(
                        "Updates",
                        check.Message ?? "You're up to date.");
                    return;
                }

                UpdateStatusText.Text = check.Message ?? "Update available.";

                var confirm = await new ContentDialog
                {
                    Title = "Update available",
                    Content =
                        $"{check.Message}\n\nDownload and install Setup.exe now? The app will close so files can be replaced.",
                    PrimaryButtonText = "Update",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = XamlRoot
                }.ShowAsync();

                if (confirm != ContentDialogResult.Primary ||
                    string.IsNullOrWhiteSpace(check.SetupDownloadUrl))
                {
                    UpdateStatusText.Text = "Update canceled.";
                    return;
                }

                var setupPath = Path.Combine(
                    Path.GetTempPath(),
                    "AudiobookApp-Setup-x64.exe");

                UpdateStatusText.Text = "Downloading update…";
                UpdateProgressBar.Visibility = Visibility.Visible;
                CheckUpdatesButtonLabel.Text = "Downloading…";

                var progress = new Progress<double>(value =>
                {
                    UpdateProgressBar.Value = value;
                    UpdateStatusText.Text = $"Downloading update… {value:P0}";
                });

                await AppUpdateService.DownloadSetupAsync(
                    check.SetupDownloadUrl!,
                    setupPath,
                    progress,
                    token);

                if (token.IsCancellationRequested)
                    return;

                UpdateStatusText.Text = "Starting installer…";
                AppUpdateService.LaunchSetupAndExit(setupPath);

                // Give the installer a moment to start, then quit so Program Files unlocks.
                await Task.Delay(400, CancellationToken.None);
                Application.Current.Exit();
            }
            catch (OperationCanceledException)
            {
                UpdateStatusText.Text = "Update canceled.";
            }
            catch (Exception ex)
            {
                UpdateStatusText.Text = $"Update failed: {ex.Message}";
                await ShowMessageAsync("Update failed", ex.Message);
            }
            finally
            {
                _updateBusy = false;
                CheckUpdatesButton.IsEnabled = true;
                CheckUpdatesButtonLabel.Text = "Check for updates";
                UpdateProgressBar.Visibility = Visibility.Collapsed;
            }
        }

        private async Task ShowMessageAsync(string title, string message)
        {
            if (XamlRoot == null)
                return;

            await new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = "OK",
                XamlRoot = XamlRoot
            }.ShowAsync();
        }
    }
}
