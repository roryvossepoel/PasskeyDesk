using System.Net.Http;
using System.Text.Json;
using System.Windows;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class SettingsWindow
{
    private static readonly HttpClient UpdateClient = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
    private CancellationTokenSource? _activeCheck;
    private bool UpdatesEnabled => _policy?.AutomaticUpdateChecks ?? _localPreferences?.AutomaticUpdateChecks ?? true;

    private async void UpdateChoice_Click(object sender, RoutedEventArgs e)
    {
        if (_localPreferences == null || _policy?.AutomaticUpdateChecks != null) return;
        var updated = _localPreferences with { AutomaticUpdateChecks = UpdateChoice.IsChecked == true };
        try { updated.Save(); }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        {
            UpdateChoice.IsChecked = UpdatesEnabled;
            MessageBox.Show(DialogOwner, "Could not save the update preference. " + ex.Message,
                "Update checks", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _localPreferences = updated;
        PreferencesSaved?.Invoke(updated);
        _activeCheck?.Cancel();
        _activeCheck = null;
        _nextUpdateCheck = default;
        await RefreshUpdateStatusAsync();
    }

    private DateTimeOffset _nextUpdateCheck;

    private async Task RefreshUpdateStatusAsync()
    {
        if (!UpdatesEnabled)
        {
            UpdatePill.Visibility = Visibility.Collapsed;
            return;
        }
        if (_activeCheck != null || DateTimeOffset.UtcNow < _nextUpdateCheck) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _activeCheck = deadline;
        UpdatePill.Visibility = Visibility.Visible;
        UpdateStatus.Text = "Checking…";
        UpdatePill.Style = (Style)FindResource("VersionPill");
        try
        {
            var releases = new List<PublishedRelease>();
            // Include published preview releases for this community preview app.
            for (var page = 1; page <= 10; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{ReleaseUpdates.Repository}/releases?per_page=100&page={page}");
                request.Headers.UserAgent.ParseAdd("PasskeyDesk/" + App.CurrentVersion);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
                using var response = await UpdateClient.SendAsync(request, deadline.Token);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(deadline.Token);
                releases.AddRange(ReleaseUpdates.Parse(json));
                using var count = JsonDocument.Parse(json);
                if (count.RootElement.GetArrayLength() < 100) break;
                if (page == 10) throw new InvalidOperationException("Too many releases to check completely.");
            }
            if (_activeCheck != deadline) return;
            var latest = releases.OrderByDescending(r => r.Version).FirstOrDefault();
            var current = ReleaseVersion.Parse(App.CurrentVersion) ?? throw new InvalidOperationException();
            if (latest == null) UpdateStatus.Text = "No releases published";
            else if (latest.Version.CompareTo(current) > 0)
                UpdateStatus.Text = $"Update available · {latest.Tag}" + (latest.Preview ? " (preview)" : "");
            else
            {
                UpdateStatus.Text = "Up to date";
                UpdatePill.Style = (Style)FindResource("StatusPill");
            }
            _nextUpdateCheck = DateTimeOffset.UtcNow.AddHours(1);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            if (_activeCheck != deadline) return;
            UpdateStatus.Text = "Update status unavailable";
            _nextUpdateCheck = DateTimeOffset.UtcNow.AddMinutes(1);
        }
        finally { if (_activeCheck == deadline) _activeCheck = null; }
    }
}
