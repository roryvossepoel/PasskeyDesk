using System.IO;
using System.Windows;
using YubiEnroll.Core;
using System.Windows.Media;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private RequirementReport? _requirements;
    private bool _checkingRequirements;
    private bool _startupChecksComplete;
    private bool RequirementsBlockTasks => (!_smokeTest || _startupChecksComplete) && (_requirements?.Ready != true || _checkingRequirements);

    private async Task StartApplicationAsync()
    {
        ShowPage(StartupPage);
        Navigation.IsEnabled = SettingsButton.IsEnabled = false;
        try { await ApplyStartupPolicyAsync(_policy, () => ConfigReader.FindPath()); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ReportStartupPolicy("Could not synchronize settings from policy.", "Error");
            App.StopForPolicyError(ex);
            return;
        }
        await InitializeAsync();
        await CheckRequirementsAsync();
        _startupChecksComplete = true;
    }

    // Refreshing the startup report never reapplies policy.
    private async Task ApplyStartupPolicyAsync(DeskPolicy? policy, Func<string> resolvePath)
    {
        if (policy == null) return;
        StartupPolicyStep.Visibility = Visibility.Visible;
        if (!policy.ManagesTenants && !policy.ManagesProfiles)
        {
            ReportStartupPolicy("App settings applied. No TOML synchronization needed.");
            return;
        }
        StartupPolicyStatus.Text = "Policy detected. Synchronizing tenants and profiles…";
        // Allow the startup page to paint before starting file I/O; no artificial delay.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        var result = await Task.Run(() => DeskPolicy.Synchronize(policy, resolvePath));
        ReportStartupPolicy(result switch
        {
            PolicySyncResult.TomlCreated => "Configuration file created from policy.",
            PolicySyncResult.TomlUpdated => "Configuration file updated from policy.",
            PolicySyncResult.TomlUnchanged => "Configuration file already up to date.",
            PolicySyncResult.NoTomlNeeded => "Policy loaded. No TOML file needed for an empty tenant list.",
            _ => throw new InvalidOperationException("Unexpected policy synchronization result.")
        });
    }

    private void ReportStartupPolicy(string outcome, string level = "Info")
    {
        StartupPolicyStatus.Text = outcome;
        Record("Policy mode detected at startup. " + outcome, level);
    }

    private async void Window_Activated(object? sender, EventArgs e)
    {
        if (_smokeTest || !_startupChecksComplete || _busy || _checkingRequirements) return;
        // Refresh the startup report independently of keys, configuration and tenant sign-in.
        if (StartupPage.Visibility == Visibility.Visible ||
            _hostedWindow is SettingsWindow { AboutTab.IsSelected: true })
            await CheckRequirementsAsync();
    }

    private async Task CheckRequirementsAsync(Func<Task<RequirementReport>>? probe = null)
    {
        if (_checkingRequirements || _busy) return;
        _checkingRequirements = true;
        Navigation.IsEnabled = SettingsButton.IsEnabled = false;
        StartupElevate.IsEnabled = StartupRequirements.IsEnabled = false;
        try
        {
            var report = probe is null ? Requirements.Included(IsAdministrator()) : await probe.Invoke();
            if (_smokeTest && !report.Integrated)
            {
                _exePath = report.EnrollmentPath;
                _cliReady = report.Enrollment.Installed;
            }
            _requirements = report;
            RenderRequirements(report);
            if (_hostedWindow is SettingsWindow settings) settings.SetRequirements(report);
        }
        finally
        {
            _checkingRequirements = false;
            Navigation.IsEnabled = SettingsButton.IsEnabled = true;
            StartupElevate.IsEnabled = StartupRequirements.IsEnabled = true;
            UpdateSummary();
        }
        if (_requirements?.Ready == true && StartupPage.Visibility == Visibility.Visible) ShowPage(OverviewPage);
    }

    private void RenderRequirements(RequirementReport report)
    {
        StartupSummary.Text = report.Ready ? "Everything is ready. Opening Home…" :
            report.Integrated ? "Restart as administrator to work with YubiKeys." :
            "Complete these requirements before working with a key.";
        StartupAdminStatus.Text = report.Administrator ? "Ready" : "Administrator access is required";
        StartupEnrollmentLabel.Text = report.Integrated ? "Entra enrollment" : "YubiEnroll CLI";
        StartupManagerLabel.Text = report.Integrated ? "Yubico YubiKey .NET SDK" : "YubiKey Manager CLI (ykman)";
        StartupEnrollStatus.Text = report.Integrated ? "Built into Passkey Desk" : report.Enrollment.Detail;
        StartupManagerStatus.Text = report.Integrated
            ? $"Included · version {report.Manager.Version ?? "unavailable"}"
            : report.Manager.Detail + (report.ManagerReady ? "" : $" · Requires {KeyResetService.MinimumVersion} or later");
        StartupRuntimeRow.Visibility = report.Integrated ? Visibility.Visible : Visibility.Collapsed;
        StartupRuntimeStatus.Text = $"Included · version {Requirements.DesktopRuntimeVersion()}";
        var normal = new SolidColorBrush(Color.FromRgb(38, 50, 56));
        var attention = new SolidColorBrush(Color.FromRgb(133, 64, 24));
        StartupAdminStatus.Foreground = report.Administrator ? normal : attention;
        StartupEnrollStatus.Foreground = report.Enrollment.Installed ? normal : attention;
        StartupManagerStatus.Foreground = report.ManagerReady ? normal : attention;
        StartupElevate.Visibility = report.Administrator ? Visibility.Collapsed : Visibility.Visible;
        StartupRequirements.Visibility = report.Enrollment.Installed && report.ManagerReady ? Visibility.Collapsed : Visibility.Visible;
        StartupFeedback.Text = report.Administrator ? "" : "Restarting opens the Windows permission prompt. Using a different administrator account loads that account’s configuration and sign-in.";
        StartupRefreshHint.Text = report.Integrated ? "" : " Requirements are checked automatically when you return to this window.";
    }
}
