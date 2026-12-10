using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private string[] BatchStepLabels => ["Tenant", "Profile", "Users", "Review", "Set up keys", "Results"];

    private static string RecipientNoun(int count) => count == 1 ? "recipient" : "recipients";
    private enum BatchStage { Setup, Profile, Users, Review, Issue, Results }
    private BatchStage _batchStage;
    private EnrollmentBatch? _batch;
    private IssuanceRow? _batchReviewRow;
    private IReadOnlyList<UserCandidate> _verified = [];
    private ProfileSetup? _batchPolicy;
    private bool _batchLoading;
    private const string PinNotSavedWarning = "PINs are not saved. Record each PIN securely before continuing.";
    private const string BatchPinNotice = "PIN logging is off. You can view generated PINs in the batch results until you leave this batch.";
    private bool InitialPinLogging => _registrationJournal.Preferences.Enabled && _registrationJournal.Preferences.SaveGeneratedPin;
    private sealed record BatchKeyChoice(KeyStatus Device, string? Problem, IssuanceRow? Previous)
    {
        public bool Eligible => Previous == null && Problem == null;
        public bool Used => Previous != null;
        public string Warning => Previous?.Status == IssueStatus.Registered
            ? "YubiKey already registered in this batch" : "Registration previously attempted";
        public string Detail => $"{Device.Label} · {Previous?.User.UserPrincipalName}";
        public string Instruction => Device.Key.IsNfc ? "Remove this YubiKey from the NFC reader and place a different one on it."
            : "Unplug this YubiKey and connect a different one.";

    }
    private sealed record BatchReviewRow(int Number, UserCandidate User);
    private void Stage(BatchStage stage)
    {
        _batchStage = stage;
        BatchScroll.ScrollToTop();
        if (stage == BatchStage.Results)
        {
            // SizeToCells can retain the width of review details from a previous batch.
            BatchResultColumn.Width = _batch?.Rows.Any(row => row.NeedsReview) == true
                ? DataGridLength.SizeToCells : new DataGridLength(BatchResultColumn.MinWidth);
            ApplyBatchResultFilter();
        }
        RenderBatch();
    }

    private void BatchOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_batchReviewRow != null && ManagePage.IsVisible) { ShowPage(BatchPage); return; }
        if (RequirementsBlockTasks) { ShowPage(StartupPage); return; }
        if (_addPasskey) { _addPasskey = false; BeginNextKey(); }
        PrepareBatch();
        ShowPage(BatchPage);
    }

    private void BatchAgain_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !BatchPage.IsVisible || _batchStage != BatchStage.Results || _batch is not { Current: null } completed) return;
        if (RequirementsBlockTasks) { ShowPage(StartupPage); return; }
        PrepareBatch(completed.Tenant, completed.Profile);
        Stage(!BatchSignedIn ? BatchStage.Setup : _batchPolicy == null ? BatchStage.Profile : BatchStage.Users);
        if (_batchStage == BatchStage.Users) BatchText.Focus();
    }

    private void PrepareBatch(Provider? tenant = null, EnrollmentProfile? profile = null)
    {
        ResetBatch();
        _batchLoading = true;
        try
        {
            BatchTenant.ItemsSource = _config?.Providers;
            BatchTenant.SelectedItem = _config?.Providers.FirstOrDefault(p => p == tenant);
            BatchProfile.ItemsSource = _config?.Profiles.Select(BatchProfileCard).ToArray();
            BatchProfile.SelectedItem = BatchProfile.Items.OfType<ProfileChoice>().FirstOrDefault(c => c.Compatible && c.Profile == profile);
        }
        finally { _batchLoading = false; }
        ReadBatchProfile();
        BatchKeys.SelectedItem = null;
        StatusText.Text = "";
    }

    private ProfileChoice BatchProfileCard(EnrollmentProfile profile)
    {
        var card = new ProfileChoice(profile);
        try
        {
            var setup = DeskPolicy.ReadProfile(File.ReadAllText(_configPath), profile.Name, _policy).Validate();
            var issues = new List<string>();
            if (setup.Reset == null) issues.Add("Choose an explicit FIDO reset setting in Settings → Profiles.");
            if (setup.RandomPin == null || setup.RequireAlwaysUv == null || setup.RequireEa == null || setup.ForcePinChange == null ||
                setup.RandomPin == true && setup.RandomPinLength == null)
                issues.Add("Choose explicit PIN and FIDO settings in Settings → Profiles.");
            card.Set(new(issues), setup);
        }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex) || ex is InvalidDataException or ArgumentException)
        {
            card.Set(new(["This profile could not be read. Check Settings → Profiles."]), null);
        }
        return card;
    }

    private void ReadBatchProfile()
    {
        var card = BatchProfile.SelectedItem as ProfileChoice;
        _batchPolicy = card is { Compatible: true } ? card.Setup : null;
        BatchPolicy.Text = _batchPolicy?.RandomPin == true && !InitialPinLogging ? BatchPinNotice : "";
    }

    private void BatchTenant_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_batchLoading || _batch != null || BatchBack == null) return;
        ResetBatchIssues();
        Tenants.SelectedItem = BatchTenant.SelectedItem; _verified = []; RenderBatch();
    }
    private void BatchProfile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_batchLoading || _batch != null || BatchBack == null) return;
        ReadBatchProfile(); _verified = []; RenderBatch();
    }
    private bool BatchSignedIn => IsConnected && _connectedProvider == (_batch?.Tenant ?? BatchTenant.SelectedItem as Provider);
    private async void BatchConnect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var provider = _batch?.Tenant ?? BatchTenant.SelectedItem as Provider;
        if (provider == null || _config?.Providers.Contains(provider) != true) return;
        Tenants.SelectedItem = provider;
        await LoginAsync();
        RenderBatch();
    }
    private void BatchToProfile_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && BatchSignedIn && _batchStage == BatchStage.Setup) Stage(BatchStage.Profile);
    }
    private void BatchToUsers_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy && BatchSignedIn && _batchPolicy != null && _batchStage == BatchStage.Profile) Stage(BatchStage.Users);
    }
    private void BatchText_Changed(object sender, TextChangedEventArgs e)
    {
        _verified = [];
        if (BatchProblems != null) UpdateBatchIssues();
        RenderBatch();
    }

    private readonly Dictionary<string, Guid?> _checkedAccounts = new(StringComparer.OrdinalIgnoreCase);
    private bool _batchChecked;

    private void ResetBatchIssues()
    {
        _batchChecked = false;
        _checkedAccounts.Clear();
        _invalidBatchLines.Clear();
        _gutterFirst = -1;
        BatchProblems.Text = "";
        BatchIssueNavigation.Visibility = Visibility.Collapsed;
    }

    // Only re-map the last check while editing. All users are checked again before Review.
    private void UpdateBatchIssues()
    {
        if (!_batchChecked) return;
        _invalidBatchLines.Clear();
        _gutterFirst = -1;
        BatchIssueNavigation.Visibility = Visibility.Collapsed;
        var lines = new List<int>();
        string[] names;
        try { names = BatchRoster.Import(BatchText.Text, lines); }
        catch (ArgumentException ex) { BatchProblems.Text = string.IsNullOrWhiteSpace(BatchText.Text) ? "" : ex.Message; return; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        var problems = new List<string>();
        for (int i = 0; i < names.Length; i++)
        {
            var name = names[i];
            string? reason = null;
            if (!BatchRoster.ValidUpn(name)) reason = "enter the full sign-in name (UPN).";
            else if (!seen.Add(name)) reason = "duplicate sign-in name (UPN).";
            else if (_checkedAccounts.TryGetValue(name, out var id))
            {
                if (id == null) reason = "no unique exact match in this tenant.";
                else if (!ids.Add(id.Value)) reason = "this account already appears in the list.";
            }
            if (reason == null) continue;
            _invalidBatchLines.Add(lines[i]);
            problems.Add($"Row {lines[i]} · {name}: {reason}");
        }
        BatchIssueNavigation.Visibility = Visible(problems.Count > 0);
        IssueCount.Text = problems.Count == 1 ? "1 issue" : $"{problems.Count} issues";
        BatchProblems.Text = string.Join("\n", problems);
    }

    private void MoveIssue_Click(object sender, RoutedEventArgs e)
    {
        if (_invalidBatchLines.Count == 0) return;
        var lines = _invalidBatchLines.Order().ToArray();
        var current = BatchText.GetLineIndexFromCharacterIndex(BatchText.SelectionStart) + 1;
        var line = (sender == PreviousIssue ? lines.LastOrDefault(x => x < current, lines[^1]) :
            lines.FirstOrDefault(x => x > current, lines[0])) - 1;
        if (line < 0 || line >= BatchText.LineCount) return;
        BatchText.Focus();
        BatchText.Select(BatchText.GetCharacterIndexFromLineIndex(line), BatchText.GetLineText(line).TrimEnd('\r','\n').Length);
        BatchText.ScrollToLine(line);
    }

    private readonly HashSet<int> _invalidBatchLines = [];
    private int _gutterFirst = -1, _gutterLast = -1;
    private double _gutterTop = double.NaN;

    private void BatchEditor_LayoutUpdated(object? sender, EventArgs e)
    {
        if (BatchText?.IsVisible != true || !BatchText.IsArrangeValid || BatchText.LineCount < 1) return;
        var first = BatchText.GetFirstVisibleLineIndex();
        var last = BatchText.GetLastVisibleLineIndex();
        if (first < 0 || last < first) return;
        var top = BatchText.GetRectFromCharacterIndex(BatchText.GetCharacterIndexFromLineIndex(first)).Top;
        if (!double.IsFinite(top) || (first == _gutterFirst && last == _gutterLast && top == _gutterTop)) return;
        (_gutterFirst, _gutterLast, _gutterTop) = (first, last, top);
        BatchLineNumbers.Children.Clear();
        BatchErrorBands.Children.Clear();
        for (var line = first; line <= last; line++)
        {
            var rect = BatchText.GetRectFromCharacterIndex(BatchText.GetCharacterIndexFromLineIndex(line));
            if (rect.IsEmpty) continue;
            var invalid = _invalidBatchLines.Contains(line + 1);
            if (invalid)
            {
                var band = new Border
                {
                    Background = System.Windows.Media.Brushes.MistyRose,
                    BorderBrush = System.Windows.Media.Brushes.Firebrick,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Height = rect.Height
                };
                band.SetBinding(WidthProperty, new System.Windows.Data.Binding("ActualWidth") { Source = BatchErrorBands });
                Canvas.SetTop(band, rect.Top);
                BatchErrorBands.Children.Add(band);
            }
            var number = new TextBlock
            {
                Text = (line + 1).ToString(CultureInfo.CurrentCulture),
                Foreground = invalid
                    ? System.Windows.Media.Brushes.Firebrick : (System.Windows.Media.Brush)FindResource("Muted")
            };
            Canvas.SetTop(number, rect.Top);
            Canvas.SetRight(number, 8);
            BatchLineNumbers.Children.Add(number);
        }
    }

    private void BatchImport_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "CSV file|*.csv|Text file|*.txt", Title = "Import batch users" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(picker.FileName).Length > BatchRoster.MaxCharacters * 4L) throw new ArgumentException("The selected file is too large.");
            var imported = string.Join(Environment.NewLine, BatchRoster.Import(File.ReadAllText(picker.FileName)));
            var prior = BatchText.Text.TrimEnd('\r', '\n');
            var combined = prior.Length == 0 ? imported : prior + Environment.NewLine + imported;
            if (combined.Length > BatchRoster.MaxCharacters) throw new ArgumentException("The combined user list is too large.");
            BatchText.Text = combined;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { BatchProblems.Text = ex is ArgumentException ? ex.Message : "Could not read the file. Check access and try again."; }
    }

    private async Task<IReadOnlyList<UserCandidate>> LookupBatchUserAsync(Provider provider, string upn)
    {
        void VerifyTenant()
        {
            var config = ConfigReader.Read(_configPath);
            ConfigReader.EnsureUnchanged(config, provider, null);
            if (!IsConnected || SelectedProvider != provider || config.ActiveProvider != provider.Name)
                throw new InvalidOperationException("The active tenant changed. Reconnect before checking this account.");
        }
        VerifyTenant();
        var result = await Runner.CaptureAsync("users", "--", upn);
        RequireSuccess(result, "Batch user lookup");
        VerifyTenant();
        return UserSearch.Parse(result.Output);
    }

    private async void BatchValidate_Click(object sender, RoutedEventArgs e) =>
        await ValidateBatchAsync(ActivateAsync, LookupBatchUserAsync);

    private async Task ValidateBatchAsync(Func<Provider, EnrollmentProfile, Task> activate, Func<Provider, string, Task<IReadOnlyList<UserCandidate>>> lookup)
    {
        if (_busy || !BatchSignedIn || _batchStage != BatchStage.Users || BatchProfile.SelectedValue is not EnrollmentProfile profile) return;
        await RunAsync(async () =>
        {
            _verified = [];
            ResetBatchIssues();
            string[] upns;
            try { upns = BatchRoster.Import(BatchText.Text); }
            catch (ArgumentException ex) { BatchProblems.Text = ex.Message; return; }
            var provider = SelectedProvider;
            await activate(provider, profile);
            var users = new List<UserCandidate>();
            for (var i = 0; i < upns.Length; i++)
            {
                var upn = upns[i];
                if (!BatchRoster.ValidUpn(upn) || _checkedAccounts.ContainsKey(upn)) continue;
                BatchProblems.Text = $"Checking {i + 1} of {upns.Length}…";
                var user = BatchRoster.Exact(upn, await lookup(provider, upn));
                _checkedAccounts[upn] = user == null ? null : Guid.Parse(user.Id);
                if (user != null) users.Add(user);
            }
            _batchChecked = true;
            UpdateBatchIssues();
            if (_invalidBatchLines.Count > 0 || users.Count != upns.Length) return;
            _verified = users.ToArray(); BatchReviewUsers.ItemsSource = users.Select((user, index) => new BatchReviewRow(index + 1, user)).ToArray();
            BatchReviewCount.Text = $"{users.Count} verified {RecipientNoun(users.Count)}. Starting the batch opens the first recipient.";
            if (_batchPolicy is { } policy)
            {
                BatchProfileSummary.IsExpanded = false;
                BatchResetNotice.Visibility = Visible(policy.Reset == true);
                var settings = new List<string> {
                    policy.RandomPin == true ? $"Generated PIN ({policy.RandomPinLength?.ToString() ?? "default"} characters)" : "PIN set during setup",
                    $"Minimum PIN length · {policy.MinPinLength?.ToString() ?? "key default"}",
                    $"Change at first use · {(policy.ForcePinChange == true ? "required" : "optional")}",
                    $"Handover message · {(HandoverEnabled && !string.IsNullOrWhiteSpace(policy.HandoverMessage) ? "enabled" : "off")}"
                };
                if (policy.RequireAlwaysUv == true) settings.Add("Always require verification");
                if (policy.RequireEa == true) settings.Add("Enterprise attestation required");
                BatchPolicyText.Text = string.Join(Environment.NewLine, settings);
            }
            Stage(BatchStage.Review);
        }, "Check batch recipients");
    }
    private async void BatchStart_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !BatchSignedIn || _batch != null || _batchStage != BatchStage.Review || _verified.Count == 0 ||
            BatchProfile.SelectedValue is not EnrollmentProfile profile || _batchPolicy == null) return;
        var started = await RunWithResultAsync(() =>
        {
            ConfigReader.EnsureUnchanged(ConfigReader.Read(_configPath), SelectedProvider, profile);
            _batch = new(SelectedProvider, profile, _verified);
            Record($"Batch started · tenant {SelectedProvider.Name} · {_verified.Count} {RecipientNoun(_verified.Count)}.");
            _registrationResultMessage = ""; BatchKeys.SelectedItem = null;
            UpdateBatchKeyCards();
            Stage(BatchStage.Issue);
            return Task.CompletedTask;
        }, "Start batch");
        if (started && !_smokeTest && (!_inventoryLoaded || _inventoryDirty)) await RefreshOverviewAsync();
    }

    private string? BatchProfileProblem(KeyStatus device)
    {
        if (_batchPolicy == null) return null;
        if (!EnrollmentBatch.AllowsPin(_batchPolicy.Reset, device.Pin))
            return _batchPolicy.Reset == false ? "This profile requires a key without a FIDO PIN." : "Cannot verify the FIDO PIN state on this key.";
        var result = ProfileCompatibility.Evaluate(_batchPolicy, device.Capabilities, device.Pin);
        return result.Compatible ? null : string.Join(" ", result.Issues);
    }

    private void UpdateBatchKeyCards()
    {
        var selected = (BatchKeys.SelectedValue as KeyStatus)?.Key;
        var cards = _knownKeys.Select(device => new BatchKeyChoice(device, BatchProfileProblem(device),
            _batch?.Rows.FirstOrDefault(r => r.Serial == device.Key.Serial && r.Status is IssueStatus.Registered or IssueStatus.CheckRequired))).ToArray();
        BatchKeys.ItemsSource = cards;
        BatchKeys.SelectedItem = cards.FirstOrDefault(c => c.Eligible && c.Device.Key == selected);
    }

    private string? BatchKeyProblem(EnrollmentBatch batch, KeyStatus? candidate)
    {
        if (!BatchSignedIn) return "Reconnect to the reviewed tenant before registering a key.";
        if (_inventoryDirty) return "Checking connected keys…";
        if (batch.StillConnected(_knownKeys.Select(k => k.Key)) is { } previous)
            return $"Remove YubiKey {previous} before selecting a different key for {batch.Current?.User.UserPrincipalName}.";
        if (candidate == null || !_knownKeys.Contains(candidate)) return _knownKeys.Count == 0
            ? "Connect a YubiKey by USB or place it on the NFC reader." : "Select a YubiKey to continue.";
        if (!EnrollmentTargetGuard.CanStart(candidate.Key, _knownKeys.Select(k => k.Key).ToArray(), _unavailableKeys))
            return EnrollmentTargetGuard.Explain(candidate.Key, _knownKeys.Select(k => k.Key).ToArray(), _unavailableKeys);
        if (_batchPolicy == null) return "Check the reviewed profile before proceeding.";
        return BatchProfileProblem(candidate);
    }
    private void BatchKey_Changed(object sender, SelectionChangedEventArgs e) => RenderBatch();
    private async void BatchRegister_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _batchStage != BatchStage.Issue || _batch is not { Current: { Status: IssueStatus.Pending } row } batch ||
            BatchKeys.SelectedValue is not KeyStatus key || BatchKeyProblem(batch, key) != null) return;
        await RunAsync(async () =>
        {
            await ExecuteEnrollmentAsync(batch.Tenant, batch.Profile, row.User, key.Key, key.Key.RegistrationName, batch);
        }, "Register batch YubiKey");
        StatusText.Text = "";
        RenderBatch();
    }
    private void BatchSkip_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _batchStage != BatchStage.Issue || _batch?.Current?.Status != IssueStatus.Pending) return;
        Record($"Batch recipient skipped · tenant {_batch.Tenant.Name} · user {_batch.Current.User.Id}.");
        _batch.Skip(); BatchRowChanged();
    }
    private void BatchNext_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _batchStage != BatchStage.Issue || _batch?.Current?.Status is not (IssueStatus.Registered or IssueStatus.CheckRequired)) return;
        Record($"Batch handoff reviewed · tenant {_batch.Tenant.Name} · user {_batch.Current.User.Id} · {_batch.Current.Status}.");
        _batch.Advance(); BatchRowChanged();
    }
    private void BatchRowChanged()
    {
        InitialPinCell.HidePin();
        BatchReceipt.Tag = null;
        BatchReceipt.SetPin(null, false, false);
        BatchReceipt.SetHandover(false, null);
        BatchReceipt.ReceiptDetails.Children.Clear();
        BatchKeys.SelectedItem = null; _registrationResultMessage = ""; StatusText.Text = "";
        UpdateBatchKeyCards();
        if (_batch?.Current == null) { Record("Batch finished."); Stage(BatchStage.Results); } else RenderBatch();
    }
    private void BatchRetryLog_Click(object sender, RoutedEventArgs e) { RetryRegistrationLog_Click(sender, e); RenderBatch(); }
    private void BatchBack_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_batchStage == BatchStage.Profile) Stage(BatchStage.Setup);
        else if (_batchStage == BatchStage.Users) Stage(BatchStage.Profile);
        else if (_batchStage == BatchStage.Review) Stage(BatchStage.Users);
        else ShowPage(OverviewPage);
    }
    private BatchResultFilter CurrentBatchFilter => new(BatchSearch.Text,
        (BatchResultStatus.SelectedItem as ComboBoxItem)?.Tag as IssueStatus?);

    private void BatchFilter_Changed(object sender, RoutedEventArgs e) => ApplyBatchResultFilter();

    private void ApplyBatchResultFilter()
    {
        if (_batchStage != BatchStage.Results || _batch is not { } batch) return;
        InitialPinCell.HidePin();
        var rows = batch.Rows.Where(CurrentBatchFilter.Matches).ToArray();
        BatchRows.ItemsSource = rows;
        BatchTotals.Text = rows.Length == 0 ? "No recipients match these filters." :
            $"Showing {rows.Length} of {batch.Rows.Count} · Export uses these filters";
        BatchExport.IsEnabled = rows.Length > 0;
    }

    private void BatchExport_Click(object sender, RoutedEventArgs e)
    {
        if (_batch is not { } batch || _batchStage != BatchStage.Results || BatchRows.Items.Count == 0) return;
        var filter = CurrentBatchFilter;
        var includePins = batch.Rows.Any(r => filter.Matches(r) && r.GeneratedPin != null)
            ? ChoosePinExport("Export batch results") : false;
        if (includePins == null) return;
        var dialog = new SaveFileDialog { Filter = "CSV file|*.csv", DefaultExt = ".csv", FileName = $"yubikey-batch-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator == ";" ? ";" : ",";
            File.WriteAllText(dialog.FileName, batch.Csv(separator, includePins.Value, filter), new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, "Could not save this CSV. Check the destination and try again."); }
    }
    private void BatchReviewEntra_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !BatchPage.IsVisible || _batch is not { } batch) return;
        var row = sender == BatchHandoffReview ? batch.Current : (sender as Button)?.DataContext as IssuanceRow;
        if (row is not { NeedsReview: true } || !batch.Rows.Contains(row)) return;
        InitialPinCell.HidePin();
        _batchReviewRow = row;
        ShowPage(ManagePage);
        ManageTenants.SelectedItem = batch.Tenant;
        ResetManagement();
    }

    private void ResetBatch()
    {
        if (_batch is { Current: not null } batch && _batchStage == BatchStage.Issue)
        {
            var finished = batch.Rows.All(row => row.Status is IssueStatus.Registered or IssueStatus.Skipped or IssueStatus.CheckRequired);
            Record(finished ? "Batch finished." : "Batch cancelled.");
        }
        InitialPinCell.HidePin();
        BatchReceipt.Tag = null;
        BatchReceipt.SetPin(null, false, false);
        BatchReceipt.SetHandover(false, null);
        BatchReceipt.ReceiptDetails.Children.Clear();
        _batch?.ClearPins();
        _batchReviewRow = null;
        _batch = null;
        _batchStage = BatchStage.Setup;
        _batchPolicy = null;
        _verified = [];
        BatchRows.ItemsSource = BatchReviewUsers.ItemsSource = null;
        ClearBatchInput(BatchSearch);
        BatchResultStatus.SelectedIndex = 0;
        ResetBatchIssues();
        ClearBatchInput(BatchText);
        BatchProblems.Text = "";
        BatchReviewCount.Text = "";
        BatchKeys.SelectedIndex = -1;
        _registrationResultMessage = "";
    }

    private static void ClearBatchInput(TextBox input)
    {
        // Undo in the next batch must not restore the previous recipient list or search.
        var allowUndo = input.IsUndoEnabled;
        input.IsUndoEnabled = false;
        input.Clear();
        input.IsUndoEnabled = allowUndo;
    }

    private void RenderBatch()
    {
        if (BatchExport == null || BatchPage.Visibility != Visibility.Visible) return;
        var stage = _batchStage;
        RenderProgress(BatchProgress, BatchStepLabels, (int)stage);
        BatchTitle.Text = stage switch { BatchStage.Setup => "Connect to a tenant", BatchStage.Profile => "Choose a configuration profile", BatchStage.Users => "Add users", BatchStage.Review => "Review the batch", BatchStage.Issue => "Issue YubiKeys", _ => "Batch results" };
        BatchProfileStep.Visibility = BatchToUsers.Visibility = Visible(stage == BatchStage.Profile);
        BatchToProfile.Visibility = Visible(stage == BatchStage.Setup);
        BatchToProfile.IsEnabled = !_busy && BatchSignedIn;
        BatchCheck.Visibility = Visible(stage == BatchStage.Users);
        BatchStart.Visibility = Visible(stage == BatchStage.Review);
        BatchSetup.Visibility = Visible(stage == BatchStage.Setup); BatchInput.Visibility = Visible(stage == BatchStage.Users);
        BatchReview.Visibility = Visible(stage == BatchStage.Review); BatchIssue.Visibility = Visible(stage == BatchStage.Issue);
        BatchResults.Visibility = Visible(stage == BatchStage.Results);
        BatchContext.Text = stage == BatchStage.Setup ? "Choose the tenant for this batch and sign in." :
            stage == BatchStage.Profile ? "Choose one profile to apply to every YubiKey in this batch." :
            $"{_batch?.Tenant.Name ?? (BatchTenant.SelectedItem as Provider)?.Name}  ·  {_batch?.Profile.Name ?? (BatchProfile.SelectedValue as EnrollmentProfile)?.Name}";
        BatchConnection.Text = BatchSignedIn ? $"Connected to {_connectedProvider!.Name}" : "Sign in to verify the recipients.";
        BatchConnect.IsEnabled = !_busy && BatchTenant.SelectedItem != null && _cliReady;
        BatchConnect.Content = BatchSignedIn ? "Reconnect" : "Connect";
        BatchToUsers.IsEnabled = !_busy && BatchSignedIn && _batchPolicy != null;
        BatchCheck.IsEnabled = !_busy && BatchSignedIn && !string.IsNullOrWhiteSpace(BatchText.Text);
        var issuing = stage == BatchStage.Issue;
        var pendingRecipient = issuing && _batch?.Current?.Status == IssueStatus.Pending;
        var handoff = issuing && _batch?.Current?.Status is IssueStatus.Registered or IssueStatus.CheckRequired;
        var lastHandoff = handoff && _batch!.Position + 1 == _batch.Rows.Count;
        BatchSkip.Visibility = BatchRegister.Visibility = Visible(pendingRecipient);
        BatchNext.Visibility = Visible(handoff);
        BatchBack.Visibility = Visible(!lastHandoff);
        BatchAgain.Visibility = BatchExport.Visibility = Visible(stage == BatchStage.Results);
        BatchAgain.IsEnabled = !_busy;
        BatchPinWarning.Text = _batchPolicy?.RandomPin == true && !InitialPinLogging ? BatchPinNotice : "";
        BatchPinWarning.Visibility = Visible(BatchPinWarning.Text.Length != 0);
        SetBackAction(BatchBack, stage is BatchStage.Profile or BatchStage.Users or BatchStage.Review ? "Back" : null,
            issuing ? "Cancel batch" : "Back to Home");
        BatchResumeConnect.Visibility = Visible(stage == BatchStage.Issue && !BatchSignedIn);
        if (_batch is not { } batch) return;
        if (stage == BatchStage.Results)
        {
            BatchHandoverColumn.Visibility = Visible(BatchResultHandoverEnabled);
            BatchResultPinNotice.Visibility = Visible(!InitialPinLogging && batch.Rows.Any(r => r.GeneratedPin != null));
            BatchResultPinNotice.Text = "PIN logging is off. Record or export any PINs you need before leaving this page.";
            BatchRegistered.Text = $"{batch.Rows.Count(r => r.Status == IssueStatus.Registered)} Registered";
            BatchCheckRequired.Text = $"{batch.Rows.Count(r => r.NeedsReview)} Check required";
            BatchSkipped.Text = $"{batch.Rows.Count(r => r.Status == IssueStatus.Skipped)} Skipped";
            return;
        }
        if (batch.Current is not { } row || stage != BatchStage.Issue) return;
        if (lastHandoff) BatchTitle.Text = $"Batch complete · {batch.Rows.Count} of {batch.Rows.Count} {RecipientNoun(batch.Rows.Count)} processed";
        BatchNumber.Text = $"Recipient {batch.Position + 1} of {batch.Rows.Count}";
        BatchRecipient.Text = string.IsNullOrWhiteSpace(row.User.DisplayName) ? row.User.UserPrincipalName : row.User.DisplayName;
        BatchUpn.Text = row.User.UserPrincipalName;
        var pending = row.Status == IssueStatus.Pending;
        var registered = row.Status == IssueStatus.Registered;
        BatchRecipientBox.Visibility = Visible(!registered);
        BatchReceipt.Visibility = Visible(registered);
        if (registered && !ReferenceEquals(BatchReceipt.Tag, row) && row.Target is { } target)
        {
            BatchReceipt.Tag = row;
            var details = BatchReceipt.ReceiptDetails;
            details.Children.Clear();
            SummaryRow(details, "YubiKey", target.Label);
            SummaryRow(details, "User", string.Join(" · ", new[] { row.User.DisplayName, row.User.UserPrincipalName }
                .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)));
            SummaryRow(details, "Registration name", target.RegistrationName);
            SummaryRow(details, "Finished", row.Finished?.ToString("g") ?? "—");
            BatchReceipt.SetPin(row.GeneratedPin, _batchPolicy?.ForcePinChange == true,
                row.GeneratesPin == true);
        }
        BatchReceipt.SetHandover(BatchHandoverAvailable, _batchPolicy?.HandoverMessage);
        BatchHandoffReview.Visibility = Visible(row.NeedsReview);
        BatchChoose.Visibility = Visible(pending); BatchHandoff.Visibility = Visible(!pending);
        BatchLogNotice.Text = _registrationResultMessage;
        BatchRetryLog.Visibility = Visible(_registrationJournal.PendingCount > 0);
        if (pending)
        {
            var key = BatchKeys.SelectedValue as KeyStatus;
            var problem = BatchKeyProblem(batch, key);
            BatchKeyHint.Text = problem ?? $"Register YubiKey {key!.Key.Serial} for {row.User.UserPrincipalName}.";
            // The placeholder and the blocked card already explain how to proceed.
            BatchKeyHint.Visibility = Visible(_knownKeys.Count > 0 && batch.StillConnected(_knownKeys.Select(k => k.Key)) == null);
            BatchRegister.IsEnabled = !_busy && problem == null;
        }
        else
        {
            BatchOutcome.Text = registered ? $"{BatchNumber.Text} · Registration successful" : $"{row.StatusLabel} · Serial {row.Serial} · {row.User.UserPrincipalName}";
            BatchInstructions.Text = registered switch
            {
                false => row.ReviewReason + " Check this user’s registrations in Entra before retrying.",
                true when BatchResultHandoverEnabled => "Label this YubiKey now. You can reopen its handover message in Batch results.",
                _ => "Label and hand over this YubiKey and its PIN before moving on."
            };
            BatchNext.Content = batch.Position + 1 == batch.Rows.Count ? "View results" : "Next user";
        }
    }
}
