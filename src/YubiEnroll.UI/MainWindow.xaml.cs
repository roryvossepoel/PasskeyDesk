using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow : Window
{
    private readonly TextBox Diagnostics = new();
    private readonly TextBox Details = new();
    private ActivityLogView? _cachedActivityView;
    private ActivityLogView _activityView => _cachedActivityView ??= new(_activityJournal);
    private readonly ActivityJournal _activityJournal;
    private Configuration? _config;
    private bool _busy;
    private string _exePath = "";
    private string _configPath = "";
    private bool _cliReady;
    private Provider? _connectedProvider;
    private ManagementSignIn.EnrollmentConnection? _enrollmentConnection;
    private bool IsConnected => _connectedProvider != null && Tenants.SelectedItem is Provider p && p == _connectedProvider;
    private void RequireConnection()
    {
        if (!IsConnected) throw new InvalidOperationException("Connect to the selected tenant first.");
    }
    private bool _loading;
    private readonly bool _smokeTest;
    private readonly DeskPolicy? _policy;
    private AppPreferences? _localPreferences;
    private Provider SelectedProvider => Tenants.SelectedItem as Provider
        ?? throw new InvalidOperationException("Select an Entra tenant first.");
    private EnrollmentProfile SelectedProfile => (Profiles.SelectedItem as ProfileChoice)?.Profile
        ?? throw new InvalidOperationException("Select a configuration profile first.");
    private UserCandidate SelectedUser => Users.SelectedItem as UserCandidate
        ?? throw new InvalidOperationException("Search and select a user first.");
    public MainWindow(bool smokeTest = false, DeskPolicy? policy = null)
    {
        _smokeTest = smokeTest;
        _policy = policy;
        if (smokeTest)
        {
            var root = Path.Combine(Path.GetTempPath(), "YubiEnroll-log-test-" + Guid.NewGuid().ToString("N"));
            _activityJournal = new ActivityJournal(Path.Combine(root, "activity.json"), Path.Combine(root, "Documents"));
            _registrationJournal = new RegistrationJournal(Path.Combine(root, "preferences.json"), Path.Combine(root, "Documents"));
        }
        else
        {
            _localPreferences = AppPreferences.Load();
            var effective = _localPreferences.Effective(policy);
            _registrationJournal = new RegistrationJournal(RegistrationJournal.DefaultSettingsPath, policy: effective.Registration);
            _activityJournal = new ActivityJournal(policy: effective.Activity);
            EmbeddedTerminal = effective.EmbeddedTerminal;
        }
        InitializeComponent();
        Closing += (_, args) => { if (!args.Cancel) SensitiveClipboard.Clear(); };
        Title = $"Passkey Desk for YubiKeys — {App.CurrentVersion}";
        Closed += (_, _) => EndManagementSession();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Activated += Window_Activated;
        SizeChanged += (_, _) => ResizePreparation();
        ShowPage(OverviewPage);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_smokeTest) await StartApplicationAsync();
    }

    private async Task InitializeAsync(string? appDataOverride = null, string? executableOverride = null)
    {
        _connectedProvider = null;
        _enrollmentConnection = null;
        Diagnostics.Clear();
        Details.Clear();
        var issues = new List<string>();
        _exePath = _smokeTest ? executableOverride ?? "" : "";
        _cliReady = !_smokeTest || File.Exists(_exePath);
        _configPath = ConfigReader.FindPath(appDataOverride);
        if (!_cliReady)
        {
            issues.Add("YubiEnroll prerequisite not found. Install Yubico YubiEnroll in its standard location, then open Settings → Help & About → Required software.");
        }
        // Config loading is independent of executable discovery/version probing. An error in one
        // must not hide the other or disable Settings and prerequisite recovery.
        if (!await RunWithResultAsync(() =>
        {
            LoadConfiguration(_configPath);
            return Task.CompletedTask;
        }, "Load configuration", showDialog: false)) issues.Add(StatusText.Text);
        StatusText.Text = issues.Count == 0 ? SetupOrReadyMessage() : string.Join("\n", issues);
        if (issues.Count > 0 && _config?.Providers.Count == 0) StatusText.Text += "\n" + SetupOrReadyMessage();
        if (_smokeTest && issues.Count > 0)
        {
            StatusText.Text += "\nUse the same Windows account as your working YubiEnroll setup, then return to Settings → Help & About → Required software.";

        }
    }

    private string EmptyTenantGuidance => _policy?.ManagesTenants == true
        ? "No tenants available. Ask your administrator to configure a tenant."
        : "No tenants yet. Open Settings → Tenants → Add tenant to get started.";

    private string SetupOrReadyMessage() => _config?.Providers.Count > 0 ? ReadyMessage() : EmptyTenantGuidance;

    private string ReadyMessage() => IsAdministrator() ? $"Ready · administrator · {App.CurrentVersion}" : "Standard user · administrator rights required for key inspection and FIDO reset";

    private void LoadConfiguration(string? configPath = null)
    {
        ResetManagement();
        _connectedProvider = null;
        _enrollmentConnection = null;
        var oldTenant = (Tenants.SelectedItem as Provider)?.Name;
        var oldProfile = (Profiles.SelectedItem as ProfileChoice)?.Profile.Name;
        // The CLI uses this Windows user's configuration. Never silently open another tenant config.
        _configPath = configPath ?? ConfigReader.FindPath();
        // Invalidate stale selections even if the new config is missing or malformed.
        _loading = true;
        try
        {
            _config = null;
            Tenants.ItemsSource = null;
            Profiles.ItemsSource = null;
            ResetSelection();
        }
        finally { _loading = false; }
        UpdateSummary();
        Configuration config;
        try { config = ConfigReader.Read(_configPath); }
        catch (FileNotFoundException) { config = ConfigReader.Parse("", _configPath); }
        catch (DirectoryNotFoundException) { config = ConfigReader.Parse("", _configPath); }
        _loading = true;
        try
        {
            _config = config;
            Tenants.ItemsSource = config.Providers;
            Profiles.ItemsSource = config.Profiles.Select(p => new ProfileChoice(p)).ToArray();
            Tenants.SelectedItem = config.Providers.FirstOrDefault(x => x.Name == oldTenant)
                ?? config.Providers.FirstOrDefault(x => x.Name == config.ActiveProvider)
                ?? config.Providers.FirstOrDefault();
            var tenant = Tenants.SelectedItem as Provider;
            Profiles.SelectedItem = Profiles.Items.Cast<ProfileChoice>().FirstOrDefault(x => x.Profile.Name == oldProfile);
            ResetSelection();
        }
        finally { _loading = false; }
        UpdateSummary();

        Record("Configuration loaded.");
    }

    private void Tenant_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _connectedProvider = null;
        _enrollmentConnection = null;
        ResetManagement();
        ResetSelection();
        Query.Clear();
        KeyName.Clear();
        SuggestRegistrationName();
        Details.Clear();
        var provider = Tenants.SelectedItem as Provider;
        UpdateSummary();
    }

    private void Profile_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var provider = Tenants.SelectedItem as Provider;
        var hasTenants = Tenants.Items.Count > 0;
        TenantConnectionRow.Visibility = hasTenants ? Visibility.Visible : Visibility.Collapsed;
        EmptyTenants.Text = EmptyTenantGuidance;
        EmptyTenants.Visibility = hasTenants ? Visibility.Collapsed : Visibility.Visible;
        ContextBanner.Visibility = hasTenants ? Visibility.Visible : Visibility.Collapsed;
        ContextBanner.Text = provider == null ? "Select a tenant." :
            IsConnected ? $"Connected to {provider.Name}" : $"Not connected · {provider.Name}";
        ConnectButton.Content = IsConnected ? "Reconnect" : "Connect";
        ConnectButton.IsEnabled = provider != null && _cliReady;
        SearchPanel.IsEnabled = IsConnected;
        if (!IsConnected) SelectedUserText.Text = "Connect to a tenant first.";
        PreparePanel.IsEnabled = TargetReady;
        // Wizard rendering determines which action is available at the current step.
        SelectedUserText.Visibility = Visibility.Visible;
        UpdateEnrollmentGuidance();
        RenderManagement();
    }

    private void ResetSelection()
    {
        Users.ItemsSource = null;
        SelectedUserText.Text = "Search and select a user.";
        EnrollButton.IsEnabled = false;
        PreparePanel.IsEnabled = false;
    }

    private void User_Changed(object sender, SelectionChangedEventArgs e)
    {
        var user = Users.SelectedItem as UserCandidate;
        SelectedUserText.Text = user == null ? "Select a user." : $"Selected: {user.DisplayName} · {user.UserPrincipalName}";
        if (user != null) StatusText.Text = "";
        UpdateSummary();
    }

    private Task CheckEnrollmentContextAsync(Provider provider, EnrollmentProfile? profile)
    {
        RequireEnrollmentConnection(provider);
        ConfigReader.EnsureUnchanged(ConfigReader.Read(_configPath), provider, profile);
        return Task.CompletedTask;
    }

    private ManagementSignIn.EnrollmentConnection RequireEnrollmentConnection(Provider provider)
    {
        RequireConnection();
        if (provider != _connectedProvider || _enrollmentConnection == null)
            throw new InvalidOperationException("Connect to the selected tenant first.");
        return _enrollmentConnection;
    }

    private async Task RunAsync(Func<Task> action, string operation = "Operation")
    {
        await RunWithResultAsync(action, operation);
    }

    private async Task<bool> RunWithResultAsync(Func<Task> action, string operation = "Operation", bool showDialog = true)
    {
        if (_busy) return false;
        _busy = true;
        WorkPanel.IsEnabled = false;
        Navigation.IsEnabled = false;
        SettingsButton.IsEnabled = false;
        try { await action(); return true; }
        catch (Exception ex)
        {
            var report = FailureReport.Create(ex, operation, _configPath, _exePath);
            StatusText.Text = report.Summary;
            Diagnostics.AppendText($"Application: Passkey Desk for YubiKeys {App.CurrentVersion}\n{report.Diagnostic}\n\n");

            Record($"{operation} failed.", "Error", report.Diagnostic);
            if (showDialog)
                MessageBox.Show(this, report.Summary, "Passkey Desk for YubiKeys", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally { WorkPanel.IsEnabled = true; Navigation.IsEnabled = true; SettingsButton.IsEnabled = true; _busy = false; UpdateSummary(); if (_closeAfterLogin) { _closeAfterLogin = false; Close(); } }
    }

    private void Record(string text, string level = "Info", string detail = "")
    {
        _activityView.Add(text, level, detail);
    }

    private async void ResetTarget_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _resetStep != 1 || !TargetReady || _selectedKey?.Key != _resetReviewTarget || ResetAcknowledged.IsChecked != true || !IsAdministrator()) return;
        var target = _selectedKey!.Key;
        if (target.IsNfc && _selectedKey.Capabilities?.ResetAllowed != true) return;
        var resetExit = 1;
        var failureDetail = "";
        var resetCompleted = await RunWithResultAsync(async () =>
        {
            try
            {
                await RunNativeOperationAsync("Clear passkeys & PIN", target.Label,
                    "Keep the selected YubiKey connected. Follow the prompts when asked to reconnect it.",
                    async (progress, ct) =>
                    {
                        await NativeYubiKey.ResetAsync(target, progress, ct);
                        return true;
                    });
                resetExit = 0;
                Record($"FIDO reset completed · serial {target.Serial}.");
            }
            catch (InvalidOperationException ex) when (target.IsNfc && ex.Message.Contains("APDU 0x6D00", StringComparison.Ordinal))
            {
                failureDetail = InteractiveFailure.NfcResetError;
                throw;
            }
        }, "Reset target key", showDialog: false);
        await FinishResetAsync(target, resetExit, true, failureDetail, ProbeResetPinAsync);
        if (!resetCompleted) Record($"FIDO reset outcome unverified · serial {target.Serial}.", "Warning");
    }

    private ResetKey? _resultKey;
    private CancellationTokenSource? _pinRead;
    private void StopPinRead() { var pending = _pinRead; _pinRead = null; pending?.Cancel(); }
    private async Task FinishResetAsync(ResetKey target, int? exit, bool completed, string failure,
        Func<ResetKey, CancellationToken, Task<bool?>> probe)
    {
        StopPinRead(); _resultKey = target;
        _resetStep = 2; _resetReviewTarget = null; ResetAcknowledged.IsChecked = false;
        // Only a confirmed native success gets a success check; cancelled or
        // unverified operations keep the neutral review mark.
        var resetSucceeded = exit == 0;
        ResetResultSuccessGlyph.Visibility = resetSucceeded ? Visibility.Visible : Visibility.Collapsed;
        ResetResultReviewGlyph.Visibility = resetSucceeded ? Visibility.Collapsed : Visibility.Visible;
        ResetResultStatusBadge.Background = new System.Windows.Media.SolidColorBrush(resetSucceeded
            ? System.Windows.Media.Color.FromRgb(234, 244, 214)
            : System.Windows.Media.Color.FromRgb(255, 241, 217));
        ResetResultTarget.Text = target.Label + (target.IsNfc ? "" : " · USB");
        ResetResultText.Text = exit == 0 ? "Passkey Desk verified a successful FIDO reset." :
            completed && exit == null ? "Reset cancelled before the erase command." :
            exit != null && target.IsNfc && failure == InteractiveFailure.NfcResetError
                ? $"Reset not confirmed. {failure} Check the PIN status below. If another reset is needed, try USB."
                : "Reset not confirmed. Inspect this key before starting another reset.";
        ResetPinCheck.Text = "FIDO PIN status has not been checked.";
        ResetReadButton.IsEnabled = true; StatusText.Text = ""; RenderWizard();
        InvalidateDeviceInventory();
        // Read after every native exit. A PIN check can never promote a failed reset to success.
        if (completed && exit.HasValue) await ReadResetPinAsync(probe);
    }

    private static async Task<bool?> ProbeResetPinAsync(ResetKey target, CancellationToken cancellation)
    {
        return (await NativeYubiKey.ReadStatusAsync(target, cancellation)).Capabilities?.PinConfigured;
    }

    private async void ResetRead_Click(object sender, RoutedEventArgs e) => await ReadResetPinAsync(ProbeResetPinAsync);
    private async Task ReadResetPinAsync(Func<ResetKey, CancellationToken, Task<bool?>> probe)
    {
        if (_resetStep != 2 || _resultKey is not { } target || _pinRead != null) return;
        using var request = new CancellationTokenSource();
        _pinRead = request; ResetReadButton.IsEnabled = false;
        ResetPinCheck.Text = "Checking the FIDO PIN on this key…";
        try
        {
            var configured = await probe(target, request.Token);
            if (ReferenceEquals(_pinRead, request)) ResetPinCheck.Text = configured switch
            {
                false => "FIDO PIN: not set (verified on this key).",
                true => "FIDO PIN: still set. Inspect this key before continuing.",
                _ => "FIDO PIN status could not be verified."
            };
        }
        catch (Exception) when (!request.IsCancellationRequested)
        {
            if (ReferenceEquals(_pinRead, request))
                ResetPinCheck.Text = "FIDO PIN status unavailable. Reconnect this key and select Refresh key status.";
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_pinRead, request)) { _pinRead = null; ResetReadButton.IsEnabled = true; } }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private async void Login_Click(object sender, RoutedEventArgs e) => await LoginAsync();
    private async Task LoginAsync() => await RunAsync(async () =>
    {
        var provider = SelectedProvider;
        _connectedProvider = null;
        _enrollmentConnection = null;
        ResetSelection();
        var snapshot = File.ReadAllText(_configPath);
        ConfigReader.EnsureUnchanged(ConfigReader.Parse(snapshot), provider, null);
        var tenant = TenantConfigWriter.Read(snapshot, provider.Name, requirePublicCloud: true).Validate();
        try
        {
            var connection = await RunNativeOperationAsync("Connect to Microsoft Entra", provider.Name,
                "Complete the sign-in in your browser.",
                (_, ct) => ManagementSignIn.ConnectEnrollmentAsync(tenant, ct), TimeSpan.FromMinutes(3));
            ConfigReader.EnsureUnchanged(ConfigReader.Read(_configPath), provider, null);
            if (SelectedProvider != provider) throw new InvalidOperationException("The selected tenant changed. Connect again.");
            _enrollmentConnection = connection;
            _connectedProvider = provider;
            StatusText.Text = $"Signed in to {provider.Name}. Disconnect any administrator security key before enrollment.";
            Record($"Sign-in completed · {provider.Name}.");
        }
        catch (Exception ex)
        {
            StatusText.Text = ManagementError(ex);
            Record($"Sign-in did not complete · {provider.Name}.", "Warning");
        }
        UpdateSummary();
        if (IsConnected && !ManagePage.IsVisible && !BatchPage.IsVisible) _ = Dispatcher.BeginInvoke(() => Query.Focus());
    }, "Connect tenant");

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void Query_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await SearchAsync(); }
    }

    private async Task SearchAsync() => await RunAsync(async () =>
    {
        ResetSelection();
        StatusText.Text = "Searching users…";
        var users = await FindUsersAsync(Query.Text.Trim());
        Users.ItemsSource = users;
        SelectedUserText.Text = users.Count == 0 ? "No users found." : users.Count == 1 ? "1 result. Select the user." : $"{users.Count} results. Select a user.";
        Record($"User search completed: {users.Count} user(s) found.");
        StatusText.Text = "";
    });

    private async Task<IReadOnlyList<UserCandidate>> FindUsersAsync(string query)
    {
        var provider = SelectedProvider;
        var session = RequireEnrollmentConnection(provider);
        await CheckEnrollmentContextAsync(provider, null);
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var users = await session.Directory.SearchAsync(query, request.Token);
        await CheckEnrollmentContextAsync(provider, null);
        return users;
    }

    private async void CheckCredentialRequest_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(async () =>
        {
            if (_enrollStep != ReviewStep || !EnrollmentReady || !_reviewValid)
                throw new InvalidOperationException("Review the selected key, tenant and user first.");
            var provider = SelectedProvider;
            var profile = _addPasskey ? null : SelectedProfile;
            var target = _selectedKey?.Key ?? throw new InvalidOperationException("Choose a YubiKey.");
            var user = SelectedUser;
            if (!Guid.TryParse(user.Id, out var userId) || userId == Guid.Empty)
                throw new InvalidOperationException("Select an Entra user with a verified object ID.");
            var setup = _addPasskey
                ? PasskeyAddition.Settings(_selectedKey?.Capabilities ?? throw new InvalidOperationException("Refresh the selected key."))
                : DeskPolicy.ReadProfile(File.ReadAllText(_configPath), profile!.Name, _policy).Validate();
            var connection = RequireEnrollmentConnection(provider);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await CheckEnrollmentContextAsync(provider, profile);
            var options = await connection.Registration.GetCreationOptionsAsync(userId, user.UserPrincipalName, timeout.Token);
            var result = await NativeYubiKey.CheckCredentialRequestAsync(target, options, setup, _addPasskey, timeout.Token);
            await CheckEnrollmentContextAsync(provider, profile);
            CredentialCheckResult.Text = result.Summary;
            Record("Read-only CTAP request check completed.", result.IsWithinLimits ? "Info" : "Warning", result.Summary);
        }, "Read-only CTAP request check");

    private async void Enroll_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (_enrollStep != ReviewStep || !EnrollmentReady || !_reviewValid) throw new InvalidOperationException("Review the target, tenant, user and profile first.");
        var provider = SelectedProvider;
        EnrollmentProfile? profile = _addPasskey ? null : SelectedProfile;
        var user = SelectedUser;
        var target = _selectedKey?.Key ?? throw new InvalidOperationException("Choose a target key first.");
        int? code;
        ClearReceipt(); _registrationResultMessage = ""; SetNameEditing(false);
        try { code = await ExecuteEnrollmentAsync(provider, profile, user, target, KeyName.Text); }
        catch (EnrollmentOutcomeUnknownException ex)
        {
            // The registration summary is the single error surface. The structured
            // stage and sanitized diagnostic have already been recorded in Activity log.
            ShowEnrollmentResult(null, ex.Message);
            return;
        }
        if (code.HasValue) ShowEnrollmentResult(code);
    });

    private sealed class EnrollmentOutcomeUnknownException(string message, Exception inner) : InvalidOperationException(message, inner) { }

    internal static string DescribeNativeEnrollmentFailure(Exception error, bool reachedEntraSubmission)
    {
        // Only messages generated by Passkey Desk are displayed. Raw SDK / Graph
        // exception messages may contain request data or account information.
        var reason = error switch
        {
            NativeYubiKey.NativeKeyException key => key.Message,
            NativeEnrollmentSubmissionException submission => submission.Message,
            OperationCanceledException => "The operation was cancelled or timed out.",
            _ => $"The operation failed ({error.GetType().Name}). See Settings → Activity log for the failing stage."
        };
        return reachedEntraSubmission
            ? $"{reason} Microsoft Entra registration was not confirmed. Check the user registration and this YubiKey before retrying."
            : $"{reason} The Microsoft Entra registration submission was not reached. The YubiKey may still have changed; check its current FIDO status before retrying.";
    }

    private async Task<int?> ExecuteEnrollmentAsync(Provider provider, EnrollmentProfile? profile, UserCandidate user, ResetKey target,
        string name, EnrollmentBatch? batch = null)
    {
        var session = RequireEnrollmentConnection(provider);
        if (provider != SelectedProvider || (batch != null && (_addPasskey || batch.Tenant != provider || batch.Profile != profile || batch.Current?.User != user)))
            throw new InvalidOperationException("The selected tenant, profile or recipient changed.");
        await CheckEnrollmentContextAsync(provider, profile);
        var setup = _addPasskey
            ? PasskeyAddition.Settings(_selectedKey?.Capabilities ?? throw new InvalidOperationException("Refresh the selected key."))
            : DeskPolicy.ReadProfile(File.ReadAllText(_configPath), profile!.Name, _policy).Validate();
        if (batch != null && setup != _batchPolicy)
            throw new InvalidOperationException("The reviewed profile changed. Review the batch again.");
        var adding = _addPasskey;
        if (setup.Reset == true && !ConfirmResetRegistration(provider, target, user)) return null;
        if (!Guid.TryParse(user.Id, out var userId) || userId == Guid.Empty || string.IsNullOrWhiteSpace(user.UserPrincipalName))
            throw new InvalidOperationException("Search again and select an Entra user with a verified sign-in name.");
        name = name.Trim();
        if (name.Length is < 1 or > 100 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a registration name between 1 and 100 characters.");

        RegistrationAttempt? registration = null;
        var started = false;
        var stage = "Requesting Microsoft Entra registration options";
        var reachedEntraSubmission = false;
        var localCredentialCreated = false;
        try
        {
            var result = await RunNativeOperationAsync(adding ? "Add a passkey" : "Register a YubiKey",
                $"{provider.Name} · {user.UserPrincipalName}\n{target.Label}", "Checking account and registration options…",
                async (progress, ct) =>
                {
                    progress.Report(stage);
                    var options = await session.Registration.GetCreationOptionsAsync(userId, user.UserPrincipalName, ct);
                    progress.Report(stage = "Checking YubiKey identity, PIN status and profile");
                    var fresh = await CheckEnrollmentTargetAsync(target, setup, batch);
                    await CheckEnrollmentContextAsync(provider, profile);
                    options.ThrowIfUnavailable();
                    ct.ThrowIfCancellationRequested();
                    progress.Report(stage = "Checking CTAP request size before changing the YubiKey");
                    var preflight = await NativeYubiKey.CheckCredentialRequestAsync(target, options, setup, adding, ct);
                    Record("CTAP request size checked before FIDO changes.", preflight.IsWithinLimits ? "Info" : "Warning", preflight.Summary);
                    if (!preflight.IsWithinLimits)
                        throw new InvalidOperationException("Registration blocked before FIDO reset. " + preflight.Summary);

                    registration = BeginRegistrationRecord(provider, user, target, setup, name, fresh.Pin, integrated: true);
                    if (batch == null) _receipt = new(target, provider, user, setup, name, adding);
                    batch?.Start(user, target, fresh.Pin, setup);
                    started = true;
                    Record($"Enrollment started · tenant {provider.Name} · user {user.Id} · serial {target.Serial} · profile {setup.Name}.");
                    progress.Report(stage = "Preparing YubiKey and creating the FIDO2 credential");

                    var issued = await NativeYubiKey.RegisterAsync(target, setup, options, adding,
                        kind => Dispatcher.Invoke(() => RequestEnrollmentPin(target, kind, ct)), progress, ct);
                    localCredentialCreated = true; // The YubiKey returned a verified local passkey.

                    reachedEntraSubmission = true;
                    progress.Report(stage = "Submitting the new passkey to Microsoft Entra");
                    await session.Registration.RegisterAsync(options, issued.Credential, name, ct, () => Dispatcher.Invoke(() =>
                    {
                        if (!ReferenceEquals(_enrollmentConnection, session) || !IsConnected || SelectedProvider != provider) return false;
                        ConfigReader.EnsureUnchanged(ConfigReader.Read(_configPath), provider, profile);
                        return true;
                    }));
                    return issued;
                }, TimeSpan.FromMinutes(5));

            batch?.Complete(0, result.GeneratedPin);
            if (batch == null) _receiptPin = result.GeneratedPin;
            CompleteRegistrationRecord(registration, 0, registration?.SaveGeneratedPin == true ? result.GeneratedPin : null);
            if (result.GeneratedPin != null && registration?.SaveGeneratedPin != true)
            {
                _registrationResultMessage += batch == null
                    ? " PIN logging is off. Record the PIN before leaving this summary."
                    : " PIN logging is off. Record or export the PIN before leaving this batch.";
                RenderRegistrationLogStatus();
            }
            Record($"Enrollment confirmed by Microsoft Entra · tenant {provider.Name} · user {user.Id} · serial {target.Serial}.");
            return 0;
        }
        catch (Exception ex) when (started)
        {
            var notice = DescribeNativeEnrollmentFailure(ex, reachedEntraSubmission);
            if (localCredentialCreated)
                notice += " A FIDO2 credential was created on the YubiKey, but Microsoft Entra has not confirmed it. Do not reset the key; inspect its local passkeys and the user's Entra methods before another attempt.";
            if (batch?.Current?.Status == IssueStatus.InProgress) batch.Complete(null, reason: notice);
            CompleteRegistrationRecord(registration, null);
            // Keep the failure step and underlying type/HRESULT without persisting
            // raw Graph responses, passkey contents, challenge data or PINs.
            var diagnostic = $"Stage: {stage}\nReached Entra submission: {reachedEntraSubmission}\nLocal credential created: {localCredentialCreated}\n" +
                $"Exception: {ex.GetType().FullName}\nHRESULT: 0x{ex.HResult:X8}\nReason: {notice}";
            Record($"Enrollment stopped at {stage} · tenant {provider.Name} · user {user.Id} · serial {target.Serial}.",
                "Warning", diagnostic);
            throw new EnrollmentOutcomeUnknownException(notice, ex);
        }
        finally
        {
            // A reset or PIN change can leave the same physical key connected with different capabilities.
            InvalidateDeviceInventory();
            if (batch != null) _deviceRefresh?.Start();
        }
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (IsAdministrator()) { StatusText.Text = "Already running as administrator."; return; }
        try
        {
            // No arguments/config/tokens cross the account boundary. The new instance reloads its own config.
            var restarted = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            if (restarted == null) { StartupFeedback.Text = "Unable to start the elevated instance. Please try again. "; return; }
            Close();
        }
        catch (Win32Exception) { StartupFeedback.Text = "Administrator restart cancelled or unavailable. No changes were made. You can try again or close the app. "; }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy && _nativeOperation is { } pending)
        {
            e.Cancel = true;
            if (MessageBox.Show(this, "Cancel the current operation and close Passkey Desk when it stops?", "Operation in progress", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            { _closeAfterLogin = true; pending.Cancel(); }
        }
        else if (_busy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "Wait for the active operation to finish before closing Passkey Desk.", "Operation in progress");
        }
        else if (_registrationJournal.PendingCount > 0)
            e.Cancel = MessageBox.Show(this, $"{_registrationJournal.PendingCount} enrollment result(s) have not been saved. Closing loses their final outcomes; the on-disk attempts will remain unknown. Close anyway?", "Unsaved enrollment records", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes;
        if (!e.Cancel && _hostedWindow is SettingsWindow settings) e.Cancel = !settings.ConfirmLeavePreferences();
        if (!e.Cancel) { StopPinRead(); ClearReceipt(); _batch?.ClearPins(); InitialPinCell.HidePin(); }
    }
}
