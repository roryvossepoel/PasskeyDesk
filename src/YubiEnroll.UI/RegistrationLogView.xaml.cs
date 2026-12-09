using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class RegistrationLogView : UserControl
{
    private sealed record TenantChoice(string? Id, string Label);
    private readonly RegistrationJournal _journal;
    private IReadOnlyList<RegistrationRecord> _records = [];
    private bool _loading;

    public RegistrationLogView(RegistrationJournal journal)
    {
        _journal = journal;
        InitializeComponent();
        LogColumns.Attach(Records, ResetWidths, "registrations");
    }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (!_loading && Records != null) ApplyFilter(); }
    private CancellationTokenSource? _read;
    internal Task Loading { get; private set; } = Task.CompletedTask;
    internal Task RefreshRecords() => Loading = LoadRecordsAsync();
    private async Task LoadRecordsAsync()
    {
        _read?.Cancel();
        using var request = new CancellationTokenSource();
        _read = request;
        _loading = true;
        InitialPinCell.HidePin();
        ClearPinsButton.IsEnabled = false;
        ExportButton.IsEnabled = false;
        _records = [];
        Records.ItemsSource = null;
        CountText.Visibility = EmptyMessage.Visibility = Visibility.Collapsed;
        TenantFilter.IsEnabled = false;
        var selected = TenantFilter.SelectedItem as TenantChoice;
        Feedback.Text = "Loading registrations…";
        PreferenceStatus.Text = _journal.Preferences.Enabled ? "Logging on" : "Logging is off";
        var pins = _journal.Preferences.Enabled && _journal.Preferences.SaveGeneratedPin;
        PinStatus.Text = pins ? "PIN logging on" : "PIN logging off";
        PinPill.Background = pins ? System.Windows.Media.Brushes.BlanchedAlmond : System.Windows.Media.Brushes.WhiteSmoke;
        RetryButton.Visibility = _journal.PendingCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            var records = await _journal.ReadAsync(request.Token);
            if (request.IsCancellationRequested) return;
            _records = records;
            Feedback.Text = _journal.RetentionError ?? "";
            var tenants = new[] { new TenantChoice(null, "All tenants") }.Concat(_records.GroupBy(r => r.TenantId)
                .Select(g => new TenantChoice(g.Key, g.First().TenantName)).OrderBy(t => t.Label)).ToList();
            // Refresh/export must not silently widen a tenant filter when its files disappear.
            if (selected?.Id != null && tenants.All(t => t.Id != selected.Id)) tenants.Add(selected);
            var previousProfile = ProfileFilter.SelectedIndex > 0 ? ProfileFilter.SelectedItem as string : null;
            var profiles = _records.Select(r => r.ProfileName).Distinct().Order().Prepend("All profiles").ToList();
            if (previousProfile != null && !profiles.Skip(1).Contains(previousProfile)) profiles.Add(previousProfile);
            ProfileFilter.ItemsSource = profiles;
            ProfileFilter.SelectedIndex = previousProfile == null ? 0 : Math.Max(0, profiles.IndexOf(previousProfile, 1));
            TenantFilter.ItemsSource = tenants;
            TenantFilter.SelectedItem = tenants.FirstOrDefault(t => t.Id == selected?.Id) ?? tenants[0];
            if (_journal.PendingCount > 0) Feedback.Text = $"{_journal.PendingCount} result(s) are not saved. Keep the app open and retry saving. CSV export includes these in-memory results.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (request.IsCancellationRequested && RegistrationJournal.IsStorageError(ex)) { }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        {
            _records = [];
            Feedback.Text = _journal.SettingsError ?? "Could not read the complete registration log. Check folder access and the database, then reopen this tab. Export is unavailable until the log can be read.";
        }
        finally { if (ReferenceEquals(_read, request)) { _read = null; _loading = false; TenantFilter.IsEnabled = true; ApplyFilter(); } }
    }
    private void Filter_Changed(object? sender, SelectionChangedEventArgs e) { if (!_loading && Records != null) ApplyFilter(); }
    private void Clear_Click(object sender, RoutedEventArgs e) { _loading = true; Search.Clear(); TenantFilter.SelectedIndex = ProfileFilter.SelectedIndex = 0; FromDate.SelectedDate = ThroughDate.SelectedDate = null; ResultFilter.SelectedIndex = 0; _loading = false; ApplyFilter(); }
    private void ApplyFilter()
    {
        InitialPinCell.HidePin();
        var invalidDates = FromDate.SelectedDate > ThroughDate.SelectedDate;
        IReadOnlyList<RegistrationRecord> visible = invalidDates ? [] : RegistrationJournal.Filter(_records, (TenantFilter.SelectedItem as TenantChoice)?.Id, FromDate.SelectedDate, ThroughDate.SelectedDate, ResultFilter.SelectedIndex == 1);
        if (ResultFilter.SelectedIndex >= 2) visible = visible.Where(r => r.Outcome == (ResultFilter.SelectedIndex == 2 ? RegistrationOutcome.FailedOrInterrupted : RegistrationOutcome.Unknown)).ToList();
        if (ProfileFilter.SelectedIndex > 0) visible = visible.Where(r => r.ProfileName == (string)ProfileFilter.SelectedItem).ToList();
        var query = Search.Text.Trim();
        if (query.Length > 0) visible = visible.Where(r => string.Join(" ",r.UserLabel,r.UserPrincipalName,r.Email,r.TenantName,r.ProfileName,r.TargetSerial).Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
        var filterCount = (ProfileFilter.SelectedIndex > 0 ? 1 : 0) + (FromDate.SelectedDate.HasValue ? 1 : 0) + (ThroughDate.SelectedDate.HasValue ? 1 : 0) + (ResultFilter.SelectedIndex > 0 ? 1 : 0);
        Filters.Header = filterCount == 0 ? "Filters" : $"Filters ({filterCount})";
        Records.ItemsSource = visible;
        EmptyMessage.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Visibility = visible.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyMessage.Text = invalidDates ? "Choose an end date on or after the start date." : visible.Count == 0 ? (_records.Count == 0 ? "No registrations to display." : "No registrations match your filters.") : "";
        CountText.Text = $"{visible.Count} enrollment record(s) · export uses these filters";
        ExportButton.IsEnabled = visible.Count > 0;
        ClearPinsButton.IsEnabled = !_loading && _journal.PendingCount == 0 && visible.Any(r => r.GeneratedPin != null);
    }
    private async void ClearPins_Click(object sender, RoutedEventArgs e)
    {
        if (_loading || !ClearPinsButton.IsEnabled) return;
        var ids = Records.Items.Cast<RegistrationRecord>().Where(r => r.GeneratedPin != null).Select(r => r.AttemptId).ToArray();
        if (MessageBox.Show(Window.GetWindow(this),
            $"Permanently remove PINs from {ids.Length} filtered registration(s)? The registrations will be kept.",
            "Clear PINs", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            var removed = _journal.ClearInitialPins(ids);
            await RefreshRecords();
            if (string.IsNullOrEmpty(Feedback.Text)) Feedback.Text = $"Removed {removed} PIN(s).";
        }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        { Feedback.Text = "Could not remove PINs. Check database access and retry."; }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        // Refresh before export so the file matches the currently displayed, complete filtered data.
        var refresh = RefreshRecords();
        await refresh;
        if (!ReferenceEquals(refresh, Loading) || !IsVisible || !ExportButton.IsEnabled) return;
        var rows = Records.Items.Cast<RegistrationRecord>().ToArray();
        bool? include = rows.Any(r => r.GeneratedPin != null) && Window.GetWindow(this) is MainWindow owner
            ? owner.ChoosePinExport("Export registration log") : false;
        if (include == null) return;
        var picker = new SaveFileDialog { Filter = "CSV file|*.csv", DefaultExt = ".csv", AddExtension = true, FileName = $"yubienroll-registrations-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            if (!Path.GetExtension(picker.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Choose a CSV file.");
            var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator == ";" ? ";" : ",";
            File.WriteAllText(picker.FileName, RegistrationJournal.Csv(rows, separator, includePins: include.Value), new UTF8Encoding(true));
            Feedback.Text = $"Exported {Records.Items.Count} record(s). The file contains personal data; share it deliberately.";
        }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex)) { Feedback.Text = "Could not export the CSV. Choose a writable location and try again."; }
    }
    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(_journal.Preferences.Directory)) { Feedback.Text = "The folder will be created when logging is enabled."; return; }
            Process.Start(new ProcessStartInfo(_journal.Preferences.Directory) { UseShellExecute = true });
        }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex) || ex is System.ComponentModel.Win32Exception) { Feedback.Text = "Could not open the log folder."; }
    }
    private void ViewVisibility_Changed(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            _read?.Cancel();
            _read = null;
            _loading = false;
            InitialPinCell.HidePin();
        }
    }
    private void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).DataContext is not RegistrationRecord record) return;
        if (!string.IsNullOrEmpty(record.GeneratedPin))
        {
            var choice = MessageBox.Show(Window.GetWindow(this), "Include the PIN on the clipboard?", "Copy CSV row", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (choice == MessageBoxResult.Cancel) return;
            if (choice != MessageBoxResult.Yes) record = record with { GeneratedPin = null };
        }
        var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator == ";" ? ";" : ",";
        try { SensitiveClipboard.Copy(RegistrationJournal.Csv([record], separator, includeHeader: false, includePins: record.GeneratedPin != null), record.GeneratedPin != null); }
        catch (System.Runtime.InteropServices.ExternalException) { Feedback.Text = "Clipboard unavailable. Try copying again."; }
    }
    private async void Retry_Click(object sender, RoutedEventArgs e) { _journal.RetryPending(); await RefreshRecords(); }
}
