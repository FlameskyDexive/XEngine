using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using XHub.Infrastructure;
using XHub.ViewModels;

namespace XHub.Views;

public partial class MainWindow : Window
{
    private DateTimeOffset _lastVersionRefreshUtc = DateTimeOffset.MinValue;
    private bool _confirmingExit;

    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
        Activated += OnWindowActivated;
    }

    /// <summary>
    /// Quitting while an engine downloads or installs needs a confirmation. Programmatic closes
    /// (self-update, screenshots) and OS shutdown go through; unfinished work resumes on the next start.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || e.IsProgrammatic || e.CloseReason == WindowCloseReason.OSShutdown) return;
        if (DataContext is not MainWindowViewModel { HasActiveInstalls: true } hub) return;

        // The question is asynchronous, so hold the window open and close it once it is answered.
        e.Cancel = true;
        if (_confirmingExit) return;
        _confirmingExit = true;
        bool quit = await hub.ConfirmExitAsync();
        _confirmingExit = false;
        if (quit) Close();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now - _lastVersionRefreshUtc < TimeSpan.FromSeconds(2))
            return;
        _lastVersionRefreshUtc = now;
        (DataContext as MainWindowViewModel)?.Projects.RefreshProjectVersions();
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        HubLog.Info("main window opened"); // performance baseline marker (§8 startup P95)
        // Acceptance/automation seam: --screenshot captures the settled UI and quits so every
        // node can record real interface evidence without a human at the keyboard.
        string? screenshotPath = Program.Options?.ScreenshotPath;
        if (string.IsNullOrWhiteSpace(screenshotPath)) return;
        if (Program.Options?.Modules == true)
            return; // the modules dialog captures itself (DialogService.ShowModulesAsync)

        int delayMs = Program.Options?.ScreenshotDelayMs ?? 500;
        DispatcherTimer.RunOnce(() =>
        {
            try
            {
                WindowCapture.Save(this, screenshotPath);
                HubLog.Info($"Screenshot saved: {screenshotPath}");
            }
            catch (Exception ex)
            {
                HubLog.Error($"Screenshot failed: {screenshotPath}", ex);
            }
            finally
            {
                Close();
            }
        }, TimeSpan.FromMilliseconds(delayMs));
    }
}
