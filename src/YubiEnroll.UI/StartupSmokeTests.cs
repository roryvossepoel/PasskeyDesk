using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    // Explicit CI mode: never uses the real Windows profile, CLI installation, tenant or hardware.
    internal async Task RunStartupSmokeTestsAsync(string mockExecutable)
    {
        var root = Path.Combine(Path.GetTempPath(), "YubiEnroll-UI-test-" + Guid.NewGuid().ToString("N"));
        // Suppress native Windows error dialogs in unattended CI only.
        if (!SetThreadErrorMode(0x0001 | 0x0002 | 0x8000, out var previousErrorMode))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            Assert(Title == $"Passkey Desk for YubiKeys — {App.CurrentVersion}", "Production upgrade window title shows the running application version");
            Assert(ManagementSignIn.SignInSuccessHtml.Contains("Sign-in complete") &&
                ManagementSignIn.SignInSuccessHtml.Contains("close this browser tab") &&
                !ManagementSignIn.SignInSuccessHtml.Contains("<script", StringComparison.OrdinalIgnoreCase) &&
                !ManagementSignIn.SignInSuccessHtml.Contains("http://", StringComparison.OrdinalIgnoreCase),
                "Browser callback uses a self-contained, script-free preview confirmation page");
            Assert(ManagementSignIn.SignInSuccessHtml.Contains("M12 3 H39") &&
                ManagementSignIn.SignInSuccessHtml.Contains("#A4D52A") &&
                ManagementSignIn.SignInErrorHtml.Contains("M12 3 H39") &&
                ManagementSignIn.SignInErrorHtml.Contains("default-src 'none'") &&
                !ManagementSignIn.SignInErrorHtml.Contains("<script", StringComparison.OrdinalIgnoreCase),
                "Browser completion and error screens use the real, script-free Passkey Desk brand");
            Assert(ManagementSignIn.SignInSuccessHtml.Contains("display:grid; place-items:center;") &&
                ManagementSignIn.SignInErrorHtml.Contains("display:grid; place-items:center;") &&
                ManagementSignIn.SignInSuccessHtml.Contains("class=\"result\"") &&
                ManagementSignIn.SignInErrorHtml.Contains("class=\"result\"") &&
                ManagementSignIn.SignInSuccessHtml.Contains("class=\"details\"") &&
                ManagementSignIn.SignInErrorHtml.Contains("class=\"details\""),
                "Entra callback cards are centered and the icon is aligned beside the heading");
            var loginPrompt = RegistrationOperationPresentation.From("Complete the sign-in in your browser.");
            Assert(loginPrompt.Heading == "Complete the sign-in" &&
                loginPrompt.Description.Contains("Microsoft Entra") &&
                loginPrompt.Icon == "cloud",
                "Microsoft Entra sign-in no longer shows misleading key preparation guidance");
            await TestStartupRequirementsAsync(mockExecutable);
            var startupPolicyView = new MainWindow(smokeTest: true);
            try
            {
                await startupPolicyView.ApplyStartupPolicyAsync(null, () => throw new Exception("Unmanaged startup accessed TOML"));
                Assert(!startupPolicyView._activityJournal.Read().Any(), "Unmanaged startup does not log policy detection");
                var appOnly = DeskPolicy.Read(k => k == @"AppSettings\Terminal" ? new Dictionary<string,object?> { ["EmbeddedTerminal"] = 0 } : null, root, root);
                await startupPolicyView.ApplyStartupPolicyAsync(appOnly, () => throw new Exception("App-only startup accessed TOML"));
                Assert(startupPolicyView.StartupPolicyStep.Visibility == Visibility.Visible && startupPolicyView.StartupPolicyStatus.Text.Contains("App settings applied"),
                    "App policy is visible without touching TOML");
                Assert(startupPolicyView._activityJournal.Read().Single() is { Level: "Info", Message: "Policy mode detected at startup. App settings applied. No TOML synchronization needed." },
                    "Preferences-only policy records one accurate startup outcome");
                var profilePath = Path.Combine(root, "preview-policy.toml");
                var states = new Dictionary<string, Dictionary<string,object?>> { [@"YubiEnroll\Tenants"] = new() { ["TenantsJson"] = "[]" } };
                var empty = DeskPolicy.Read(k => states.GetValueOrDefault(k), root, root);
                await startupPolicyView.ApplyStartupPolicyAsync(empty, () => profilePath);
                Assert(!File.Exists(profilePath) && startupPolicyView.StartupPolicyStatus.Text.Contains("No TOML file needed"), "Empty managed tenants do not report a file write");
                Directory.CreateDirectory(root);
                File.WriteAllText(profilePath, "# Local CLI settings");
                await startupPolicyView.ApplyStartupPolicyAsync(empty, () => profilePath);
                var policyRecords = startupPolicyView._activityJournal.Read();
                Assert(policyRecords.Count == 3 && policyRecords.Count(entry => entry.Level == "Info" && entry.Message == "Policy mode detected at startup. Configuration file already up to date.") == 1,
                    "Synchronization records a single persisted outcome without claiming an unchanged TOML was rewritten");
            }
            finally { startupPolicyView.Close(); }
            await TestKeyToolsAsync();
            await TestSdkProgressOverlayAsync();
            await TestEmbeddedTerminalAsync(mockExecutable);
            await TestExternalOutcomeAsync(mockExecutable);
            await TestLoginCancellationAsync(mockExecutable);
            await TestManagementCallbackAsync();
            TraceStartup("Initializing");
            await InitializeAsync(root, "");
            Assert(_config?.Providers.Count == 0 && Diagnostics.Text.Length == 0 && StatusText.Text.Contains("Add tenant"), "First run offers tenant setup without an error");
            Assert(WorkPanel.IsEnabled && !EnrollButton.IsEnabled, "Setup remains usable without enrollment");
            _enrollStep = TenantStepIndex; ShowPage(PreparePage); UpdateLayout();
            Assert(EmptyTenants.IsVisible && !TenantConnectionRow.IsVisible, "An empty tenant list shows Settings guidance instead of an empty connection form");
            CaptureWindow(this, "enroll-no-tenants.png");
            _enrollStep = 0; ShowPage(OverviewPage);
            var path = ConfigReader.FindPath(root);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            TraceStartup("Initializing");
            await InitializeAsync(root, "");
            Assert(_config?.Providers.Count == 0 && Diagnostics.Text.Length == 0, "Missing configuration file is an empty setup state");
            var setupDialog = new AddTenantWindow(ConfigSnapshot.Read(path)) { Owner = this };
            var saveOperation = setupDialog.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                setupDialog.TenantName.Text = "New tenant";
                setupDialog.TenantId.Text = "invalid";
                setupDialog.ClientId.Text = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
                Assert(!setupDialog.TrySave() && !File.Exists(path), "Invalid form leaves configuration untouched");
                setupDialog.TenantId.Text = "11111111-2222-3333-4444-555555555555";
                Assert(setupDialog.TrySave(), "Tenant form saves a valid tenant");
                }
                finally { if (setupDialog.IsVisible) setupDialog.Close(); }
            });
            var saved = setupDialog.ShowDialog();
            await saveOperation.Task;
            Assert(saved == true, "Tenant dialog closes after successful save");
            await InitializeAsync(root, mockExecutable);
            Assert(_config?.Providers.Single().Name == "New tenant" && Profiles.Items.Count == 0 && _config.Providers.Single().Profile == "",
                "Tenant setup creates no profile or default association");
            ProfileConfigWriter.Save(ConfigSnapshot.Read(path), new ProfileSetup("standard"));
            LoadConfiguration(path);
            var beforeCancel = File.ReadAllText(path);
            var cancelDialog = new AddTenantWindow(ConfigSnapshot.Read(path)) { Owner = this };
            var cancelOperation = cancelDialog.Dispatcher.InvokeAsync(() => cancelDialog.Close());
            var cancelled = cancelDialog.ShowDialog();
            await cancelOperation.Task;
            Assert(cancelled != true && File.ReadAllText(path) == beforeCancel, "Cancel does not change configuration");
            var localSettings = new AppPreferences(new(root, 30), true, true, false);
            foreach (bool? managed in new bool?[] { null, false, true })
            {
                var machine = DeskPolicy.Read(k => k == @"AppSettings\Handover" && managed.HasValue
                    ? new Dictionary<string, object?> { ["Enabled"] = managed.Value ? 1 : 0 } : null, root, root);
                var view = new SettingsWindow(path, _registrationJournal, _activityJournal,
                    policy: machine, localPreferences: localSettings with { AllowHandoverMessages = managed == false });
                Assert(view.HandoverChoice.IsChecked == (managed ?? false) && view.HandoverChoice.IsEnabled == (managed == null),
                    "The effective handover switch reflects policy and locks only while managed");
                view.Close();
            }
            var hiddenProfile = new ProfileWindow(ConfigSnapshot.Read(path));
            Assert(hiddenProfile.Handover.Visibility == Visibility.Collapsed, "Profile handover editor defaults to hidden");
            hiddenProfile.Close();
            var profileDialog = new ProfileWindow(ConfigSnapshot.Read(path), allowHandoverMessages: true) { Owner = this };
            var profileOperation = profileDialog.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    Assert(profileDialog.MinimumPinLength.Text.Length == 0 && profileDialog.ForcePinChange.IsChecked == true,
                        "New profile starts with a required first-use PIN change");
                    profileDialog.ForcePinChange.IsChecked = true;
                    Assert(profileDialog.RequirementsText.Text.Contains("forced PIN change") && profileDialog.MinimumPinLength.Text.Length == 0,
                        "Changing one PIN option updates compatibility without changing other options");
                    profileDialog.ForcePinChange.IsChecked = false;
                    profileDialog.UpdateLayout();
                    Assert(profileDialog.AlwaysUv.IsVisible && profileDialog.EnterpriseAttestation.IsVisible,
                        "Advanced options are directly visible in a new profile");
                    var generated = Center(profileDialog.GeneratedPinLength, profileDialog);
                    var generateChoice = Center(profileDialog.RandomPin, profileDialog);
                    var firstUse = Center(profileDialog.ForcePinChange, profileDialog);
                    var minimum = Center(profileDialog.MinimumPinLength, profileDialog);
                    var minimumHint = Center(profileDialog.MinimumLengthHint, profileDialog);
                    Assert(Math.Abs(generated.Y - generateChoice.Y) < 1 && generated.X > generateChoice.X &&
                        Math.Abs(generated.X - minimum.X) < 1 && minimum.Y < minimumHint.Y &&
                        minimumHint.Y < generateChoice.Y && generateChoice.Y < firstUse.Y,
                        "The minimum and its hint come first, followed by PIN generation and the first-use change option");
                    var pinLeft = profileDialog.RandomPin.TranslatePoint(new Point(), profileDialog).X;
                    Assert(Math.Abs(profileDialog.MinimumLengthLabel.TranslatePoint(new Point(), profileDialog).X - pinLeft) < 1 &&
                        Math.Abs(profileDialog.MinimumLengthHint.TranslatePoint(new Point(), profileDialog).X - pinLeft) < 1,
                        "The minimum PIN label and hint align with the section's checkboxes");
                    profileDialog.RandomPin.IsChecked = false;
                    profileDialog.UpdateLayout();
                    Assert(!profileDialog.GeneratedLengthFields.IsVisible && profileDialog.MinimumPinLength.IsVisible &&
                        profileDialog.MinimumPinLength.IsEnabled && (Center(profileDialog.MinimumPinLength, profileDialog) - minimum).Length < 1,
                        "Disabling generated PINs keeps the minimum field editable and in place");
                    profileDialog.RandomPin.IsChecked = true;
                    profileDialog.ProfileName.Text = "Second profile";
                    profileDialog.MinimumPinLength.Text = "8";
                    profileDialog.GeneratedPinLength.Text = "6";
                    Assert(!profileDialog.TrySave(), "Profile form rejects generated PIN shorter than minimum");
                    CaptureWindow(profileDialog, "profile-editor.png");
                    profileDialog.GeneratedPinLength.Text = "10";
                    Assert(profileDialog.ValidationText.Text.Length == 0, "Correcting the PIN length clears the previous validation message");
                    Assert(profileDialog.MessageText.IsVisible && profileDialog.MessageText.Text.Length == 0 &&
                        !profileDialog.MessagePreview.IsExpanded, "An empty profile shows the handover editor with its preview collapsed");
                    var fields = profileDialog.InsertField.ContextMenu;
                    profileDialog.MessageText.Text = "Hello name!";
                    profileDialog.MessageText.Select(6, 4);
                    profileDialog.InsertField.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var items = fields.Items.Cast<MenuItem>().ToArray();
                    Assert(fields.IsOpen && items.Select(i => i.Header).SequenceEqual(new[] { "{DisplayName}", "{UserPrincipalName}", "{SerialNumber}", "{Pin}" }),
                        "Insert field offers all four profile placeholders");
                    items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    fields.IsOpen = false;
                    Assert(profileDialog.MessageText.Text == "Hello {DisplayName}!" && profileDialog.MessageText.CaretIndex == 19 &&
                        profileDialog.PreviewText.Text == "Hello Alex Example!", "Selecting a field replaces only the selection and updates the preview");
                    profileDialog.MessageText.Select(19, 1);
                    profileDialog.MessageText.SelectedText = " / ";
                    profileDialog.MessageText.Select(profileDialog.MessageText.Text.Length, 0);
                    profileDialog.InsertField.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    items[3].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    fields.IsOpen = false;
                    profileDialog.MessagePreview.IsExpanded = true;
                    Assert(profileDialog.PreviewText.Text == "Hello Alex Example / 0123456789", "Live preview follows this profile's PIN length");
                    profileDialog.ForcePinChange.IsChecked = true;
                    Assert(profileDialog.PreviewText.Text == "Hello Alex Example / 0123456789", "Custom text is unchanged by the first-use setting");
                    profileDialog.ForcePinChange.IsChecked = false;
                    profileDialog.UpdateLayout();
                    profileDialog.MessagePreview.BringIntoView();
                    CaptureWindow(profileDialog, "profile-handover-preview.png");
                    Assert(profileDialog.TrySave(), "Independent profile can be created");
                }
                finally { if (profileDialog.IsVisible) profileDialog.Close(); }
            });
            Assert(profileDialog.ShowDialog() == true, "Profile dialog closes after save");
            await profileOperation.Task;
            var savedProfile = new ProfileWindow(ConfigSnapshot.Read(path), "Second profile", allowHandoverMessages: true);
            Assert(savedProfile.Handover.Visibility == Visibility.Visible && !savedProfile.MessagePreview.IsExpanded &&
                savedProfile.MessageText.Text == "Hello {DisplayName} / {Pin}", "Reopening a profile shows its saved message independently of the preview");
            savedProfile.Close();
            await InitializeAsync(root, mockExecutable);
            Assert(Profiles.Items.Count == 2 && _config?.Providers.Count == 1, "Multiple profiles load alongside existing tenant");
            var linkedProfile = "standard";
            var editDialog = new ProfileWindow(ConfigSnapshot.Read(path), linkedProfile) { Owner = this };
            var editOperation = editDialog.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    Assert(editDialog.UsageText.Text.Contains("any tenant") && !editDialog.ProfileName.IsReadOnly, "Editor describes independent profiles and permits renaming");
                    editDialog.ResetProfile.IsChecked = true;
                    editDialog.ForcePinChange.IsChecked = true;
                    editDialog.UpdateLayout();
                    Assert(editDialog.ResetWarning.IsVisible &&
                        editDialog.ProfileName.TranslatePoint(new Point(), editDialog).Y < editDialog.ResetProfile.TranslatePoint(new Point(), editDialog).Y &&
                        editDialog.ResetWarning.TranslatePoint(new Point(), editDialog).Y < editDialog.RandomPin.TranslatePoint(new Point(), editDialog).Y,
                        "The reset option and its warning appear below the profile name and above PIN settings");
                    CaptureWindow(editDialog, "profile-reset-before-setup.png");
                    Assert(editDialog.TrySave(), "Existing profile can be edited");
                }
                finally { if (editDialog.IsVisible) editDialog.Close(); }
            });
            Assert(editDialog.ShowDialog() == true, "Edited profile saved");
            await editOperation.Task;
            Assert(ProfileConfigWriter.Read(File.ReadAllText(path), linkedProfile).ForcePinChange == true &&
                ConfigReader.Read(path).Profiles.Count == 2, "Editing preserves other profiles");
            var beforeProfileCancel = File.ReadAllText(path);
            var cancelProfile = new ProfileWindow(ConfigSnapshot.Read(path), linkedProfile) { Owner = this };
            var cancelProfileOperation = cancelProfile.Dispatcher.InvokeAsync(() => cancelProfile.Close());
            Assert(cancelProfile.ShowDialog() != true, "Profile editor cancels");
            await cancelProfileOperation.Task;
            Assert(File.ReadAllText(path) == beforeProfileCancel, "Profile cancellation leaves config unchanged");
            var tenantEditor = new AddTenantWindow(ConfigSnapshot.Read(path), "New tenant") { Owner = this };
            var tenantEditOperation = tenantEditor.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    Assert(!tenantEditor.TenantName.IsReadOnly && tenantEditor.ClientId.Text.Length > 0, "Tenant editor loads existing values and permits renaming");
                    tenantEditor.ClientId.Text = "bbbbbbbb-bbbb-cccc-dddd-eeeeeeeeeeee";
                    Assert(tenantEditor.TrySave(), "Tenant form edits existing tenant without creating duplicates");
                }
                finally { if (tenantEditor.IsVisible) tenantEditor.Close(); }
            });
            tenantEditor.ShowDialog();
            await tenantEditOperation.Task;
            var scopedValues = new Dictionary<string, Dictionary<string,object?>> { [@"AppSettings\Terminal"] = new() { ["EmbeddedTerminal"] = 0 } };
            SettingsWindow PolicySettings()
            {
                var policy = DeskPolicy.Read(k => scopedValues.GetValueOrDefault(k), Path.Combine(root, "activity-logs"), Path.Combine(root, "registration-logs"));
                var registration = new RegistrationJournal(Path.Combine(root,"policy-registration.json"), root, policy?.Registration);
                var activity = new ActivityJournal(Path.Combine(root,"policy-activity.json"), root, policy?.Activity);
                return new SettingsWindow(path, registration, activity, policy:policy);
            }
            var terminalView = PolicySettings();
            Assert(terminalView.TenantActions.Visibility == Visibility.Visible && terminalView.ProfileActions.Visibility == Visibility.Visible
                && terminalView.ActivityControls.IsEnabled && terminalView.RegistrationControls.IsEnabled
                && terminalView.TenantTransfer.IsEnabled && terminalView.ProfileTransfer.IsEnabled && terminalView.TenantPolicyBadge.Visibility == Visibility.Collapsed
                && !terminalView.EmbeddedTerminal, "A legacy terminal policy remains readable and leaves native app settings editable");
            terminalView.PreviewImport(ConfigTransfer.Export(File.ReadAllText(path)));
            Assert(terminalView.ImportButton.IsEnabled, "App-only policy allows normal configuration import");
            Assert(terminalView.PolicyNotice.Visibility == Visibility.Collapsed && terminalView.StoragePolicyBadge.Visibility == Visibility.Collapsed,
                "A legacy terminal policy alone does not display a managed settings badge");
            terminalView.Close();
            scopedValues.Clear();
            scopedValues[@"AppSettings\Logging\Activity"] = new() { ["Enabled"] = 1, ["RetentionDays"] = 14 };
            scopedValues[@"AppSettings\Logging\Registration"] = new() { ["Enabled"] = 1, ["SaveGeneratedPin"] = 0, ["RetentionDays"] = 30 };
            var logView = PolicySettings();
            logView.Owner = this;
            logView.Show();
            logView.AppSettingsTab.IsSelected = true;
            CaptureWindow(logView, "settings-managed-logs.png");
            Assert(!logView.ActivityControls.IsEnabled && !logView.RegistrationControls.IsEnabled &&
                logView.StoragePolicyBadge.Visibility == Visibility.Visible && !logView.SaveLogSettingsButton.IsEnabled,
                "Both managed logs share a badge and do not produce pending local changes");
            logView.Close();
            scopedValues.Clear(); scopedValues[@"YubiEnroll\Tenants"] = new() { ["TenantsJson"] = "[]" };
            var tenantView = PolicySettings();
            Assert(tenantView.PolicyNotice.Visibility == Visibility.Visible && tenantView.AddTenantButton.Visibility == Visibility.Collapsed && Equals(tenantView.EditTenantButton.Content, "View tenant")
                && tenantView.AddProfileButton.Visibility == Visibility.Visible && tenantView.ActivityControls.IsEnabled,
                "Empty tenant policy locks only tenant edits; profiles and all preferences remain editable");
            Assert(tenantView.TenantTransfer.Visibility == Visibility.Collapsed && tenantView.TenantPolicyBadge.Visibility == Visibility.Visible
                && tenantView.ProfileTransfer.IsEnabled && tenantView.ProfilePolicyBadge.Visibility == Visibility.Collapsed, "Tenant badge replaces only the tenant transfer action");
            tenantView.Close();
            scopedValues.Clear(); scopedValues[@"YubiEnroll\Profiles\Profile1"] = new() { ["Name"] = "Managed" };
            foreach (var field in new[] { "Reset", "AlwaysUv", "RequireEa", "ForcePinChange", "RandomPin", "RandomPinLength", "MinPinLength" })
                scopedValues[@"YubiEnroll\Profiles\Profile1"][field] = 0;
            var profileView = PolicySettings();
            Assert(profileView.ProfilePolicyBadge.Visibility == Visibility.Visible && profileView.ProfileTransfer.Visibility == Visibility.Collapsed
                && profileView.TenantTransfer.IsEnabled && profileView.TenantPolicyBadge.Visibility == Visibility.Collapsed, "Profile badge is independent of tenant policy");
            profileView.Close();
            scopedValues[@"YubiEnroll\Tenants"] = new() { ["TenantsJson"] = "[]" };
            var bothView = PolicySettings();
            Assert(!bothView.ProfileTransfer.IsEnabled && !bothView.TenantTransfer.IsEnabled
                && bothView.ProfilePolicyBadge.Visibility == Visibility.Visible && bothView.TenantPolicyBadge.Visibility == Visibility.Visible, "Both managed lists show only their badge");
            bothView.Close();
            await TestManagedDetailViewsAsync(root);
            var settings = new SettingsWindow(path, _registrationJournal) { Owner = this };
            var settingsOperation = settings.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    Assert(settings.SettingsTabs.Items.Count == 6 && settings.TenantList.Items.Count == 1 && settings.ProfileList.Items.Count == 2,
                        "Settings includes app preferences alongside tenant, profile and tool management");
                    var inspectTransfer = Dispatcher.InvokeAsync(() =>
                    {
                        var dialog = Window.GetWindow(settings.TransferIntro) ?? throw new InvalidOperationException("The transfer dialog is missing.");
                        try
                        {
                            dialog.UpdateLayout();
                            Assert(settings.ExportInstructions.FontSize == settings.FontSize && settings.ImportInstructions.FontSize == settings.FontSize &&
                                new[] { settings.ExportFileButton, settings.ChooseFileButton }.All(button => button.IsVisible &&
                                    button.FontSize == settings.TenantTransfer.FontSize && button.FontFamily.Equals(settings.TenantTransfer.FontFamily) &&
                                    Math.Abs(button.ActualHeight - settings.TenantTransfer.ActualHeight) < 1),
                                "Import and export instructions and buttons match the typography and button height in Settings");
                            CaptureWindow(dialog, "settings-import-export.png");
                        }
                        finally { dialog.Close(); }
                    });
                    settings.TenantTransfer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await inspectTransfer.Task;
                    var transfer = ConfigTransfer.Export(File.ReadAllText(path));
                    var beforePreview = File.ReadAllText(path);
                    settings.PreviewImport(transfer);
                    Assert(settings.ImportButton.IsEnabled && File.ReadAllText(path) == beforePreview, "Import preview validates without writing");
                    File.AppendAllText(path, "\n# external change");
                    try { settings.ApplyImport(); throw new Exception("Stale import was accepted"); }
                    catch (InvalidOperationException) { Assert(!settings.Changed, "Stale import cannot overwrite external changes"); }
                    settings.PreviewImport(transfer);
                    settings.ApplyImport();
                    Assert(settings.Changed && ConfigReader.Read(path).Profiles.Count == 2, "Import applies both tenants and profiles");
                    CaptureWindow(settings, "settings-tenants.png");
                    settings.ProfilesTab.IsSelected = true;
                    CaptureWindow(settings, "settings-profiles.png");
                    settings.SetRequirements(new RequirementReport(true, new(true, "1.2.0"), new(true, "5.9.2"), mockExecutable));
                    settings.AboutTab.IsSelected = true;
                    CaptureWindow(settings, "settings-system.png");
                    settings.AppSettingsTab.IsSelected = true;
                    CaptureWindow(settings, "settings-transfer.png");
                    settings.HandoverChoice.BringIntoView();
                    CaptureWindow(settings, "settings-terminal-handover.png");
                    settings.AboutTab.IsSelected = true;
                    CaptureWindow(settings, "settings-about.png");
                    await TestRegistrationLogView(settings);
                }
                finally { settings.Close(); }
            });
            settings.ShowDialog();
            await settingsOperation.Task.Unwrap();
            await InitializeAsync(root, mockExecutable);
            Assert(!SearchPanel.IsEnabled && !PreparePanel.IsEnabled && ConnectButton.IsEnabled, "Connect gates user search and preparation");
            await TestBatchPageAsync();
            await TestLocalPasskeyPageAsync();
            await TestGuidedWorkflowAsync();
            var connectedBeforeProbe = _connectedProvider;
            var targetBeforeProbe = _selectedKey;
            var inventoryBeforeProbe = _knownKeys;
            await CheckRequirementsAsync(() => Task.FromResult(new RequirementReport(true, new(true, "1.2.0"), new(true, "5.9.2"), mockExecutable)));
            Assert(connectedBeforeProbe != null && ReferenceEquals(connectedBeforeProbe, _connectedProvider) &&
                ReferenceEquals(targetBeforeProbe, _selectedKey) && ReferenceEquals(inventoryBeforeProbe, _knownKeys),
                "Automatic software detection preserves the authenticated tenant and selected target");
            var previousCliReady = _cliReady;
            _cliReady = false; _connectedProvider = null;
            Manage_Click(this, new RoutedEventArgs()); UpdateLayout();
            Assert(ManageTenants.SelectedIndex == -1 && !ManageConnect.IsEnabled, "Management requires an explicit tenant choice");
            ManageTenants.SelectedItem = Tenants.SelectedItem;
            Assert(ManagePage.IsVisible && _manageStep == 0 && ManageConnect.IsEnabled,
                "Cloud management does not depend on the CLI, an enrollment login, or a target key");
            var directory = new SmokeGraphHandler();
            using var graphHttp = new System.Net.Http.HttpClient(directory);
            int signIns = 0;
            Task<ManagementGraph> ConnectTestGraph(TenantSetup tenant, CancellationToken ct)
            {
                ++signIns;
                return Task.FromResult(new ManagementGraph(graphHttp, _ => Task.FromResult("synthetic")));
            }
            await ConnectManagementAsync(ConnectTestGraph);
            Assert(_manageStep == 0 && ManageContinue.IsEnabled, "Connecting unlocks the separate user search step");
            ManageContinue_Click(this, new RoutedEventArgs());
            ManageQuery.Text = "Alex";
            await SearchManagedUsersAsync();
            ManageUsers.SelectedIndex = 0;
            var managedUser = (UserCandidate)ManageUsers.SelectedItem;
            await ReadManagedListAsync(); await ReadManagedListAsync();
            Assert(!IsConnected && signIns == 1 && directory.Reads == 3 && directory.Writes == 0,
                "Connect, search, view and refresh use one Graph session and only GET requests");
            Assert(ManageRows.Items.Count == 2 && _managedList!.Rows.All(row => row.Id != "phone-id") &&
                ManageFeedback.Text.StartsWith("2 YubiKey registrations"), "Only recognized hardware registrations are shown, counted and actionable");
            Assert(ManageRows.Items[0] is RegistrationCard { Dates.LastUsed: not null } &&
                ManageRows.Items[1] is RegistrationCard { Dates.LastUsed: null }, "Cards show dates from the same Graph list; missing dates stay unknown");
            CaptureWindow(this, "manage-user-passkeys.png");
            var office = (RegistrationCard)ManageRows.Items[0];
            var originalCards = ManageRows.ItemsSource;
            ManageRows.ItemsSource = new[] { office with { MatchedSerial = "12345678" } };
            UpdateLayout();
            Assert(VisualDescendants<TextBlock>(ManageRows).Any(t => t.IsVisible && t.Text == "On connected YubiKey · 12345678"),
                "Connected badge retains the serial when the name does not include it");
            ManageSuccess.ShowResult("Demo office key · YubiKey 5\nRemoved from Entra. The YubiKey is unchanged.");
            CaptureWindow(this, "removal-success.png");
            Assert(ManageSuccess.CheckIcon.IsVisible && !ManageSuccess.WarningIcon.IsVisible, "Verified removal shows the success card");
            ManageSuccess.ShowResult("Demo office key · Check the connected YubiKey before retrying.", partial: true);
            CaptureWindow(this, "removal-partial.png");
            Assert(!ManageSuccess.CheckIcon.IsVisible && ManageSuccess.WarningIcon.IsVisible &&
                !ManageSuccess.HeadingText.Text.Contains("success"), "Unverified local removal has a distinct warning");
            ManageSuccess.Dismiss.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!ManageSuccess.IsVisible && ManageSuccess.DetailText.Text == "", "Dismiss clears the removal details");
            ManageRows.ItemsSource = originalCards;
            var removalReview = new RemoveRegistrationWindow(this, SelectedProvider, managedUser, office.Credential, office.DateLine);
            var inspectReview = removalReview.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    Assert(removalReview.RegistrationId.Text == "office-id" && removalReview.KeyName.Text == "Demo office key" &&
                        removalReview.UserId.Text == managedUser.Id && removalReview.Account.Content is Grid account &&
                        account.Children.OfType<TextBlock>().Select(t => t.Text).Take(4).SequenceEqual(
                            new[] { "Tenant", SelectedProvider.Name, "Tenant ID", SelectedProvider.TenantId }) &&
                        removalReview.RegistrationId.IsReadOnly && removalReview.UserId.IsReadOnly &&
                        !VisualDescendants<Button>(removalReview).Any(b => Equals(b.Content, "Copy ID")),
                        "Removal review identifies exactly the selected registration, tenant and user");
                    Assert(removalReview.CancelAction.IsDefault && removalReview.CancelAction.IsCancel &&
                        !removalReview.RemoveAction.IsDefault && !removalReview.Details.IsExpanded &&
                        removalReview.RemovalHeading.Text == "Remove this registration from Entra?" &&
                        removalReview.Title == "Remove registration",
                        "Entra-only removal names the selected target and requires an explicit action");
                    CaptureWindow(removalReview, "remove-registration.png");
                }
                finally { removalReview.Close(); }
            });
            Assert(removalReview.ShowDialog() != true, "Closing the removal review does not confirm");
            await inspectReview.Task;
            var both = new RemoveRegistrationWindow(this, SelectedProvider, managedUser, office.Credential, office.DateLine, new ResetKey("12345678", "YubiKey 5"));
            Assert(both.RemoveLocal.IsChecked == false && both.RemoveAction.IsEnabled, "An exact match still defaults to Entra only");
            both.RemoveLocal.IsChecked = true;
            Assert(!both.RemoveAction.IsEnabled &&
                both.RemovalHeading.Text == "Remove from Entra and this YubiKey?" &&
                both.Title == "Remove from Entra and YubiKey" &&
                Equals(both.RemoveAction.Content, "Remove from both"),
                "Combined removal names both targets and requires a new PIN confirmation");
            both.ConfirmPin.Password = "test-only";
            Assert(both.RemoveAction.IsEnabled, "PIN entry enables combined removal");
            both.RemoveLocal.IsChecked = false;
            Assert(both.ConfirmPin.Password.Length == 0 &&
                both.RemovalHeading.Text == "Remove this registration from Entra?" &&
                both.Title == "Remove registration" &&
                Equals(both.RemoveAction.Content, "Remove"),
                "Switching back to Entra-only discards PIN and restores the correct dialog title");
            both.Close();
            var dismiss = Dispatcher.InvokeAsync(() =>
            {
                var cancel = OwnedWindows.OfType<RemoveRegistrationWindow>().Single().CancelAction;
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(cancel);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
            });
            ManageRemove_Click(new Button { DataContext = office }, new RoutedEventArgs());
            await dismiss.Task;
            Assert(directory.Writes == 0 && directory.Reads == 3, "Cancelling the actual Remove action sends no Graph request");
            ManageBack_Click(this, new RoutedEventArgs());
            Assert(_managedList == null && ManageRows.ItemsSource == null && !ManageView.IsEnabled,
                "Changing management user clears registrations and the removal target");
            ManageUsers.SelectedIndex = 0;
            directory.OnlyPhone = true; await ReadManagedListAsync();
            Assert(ManageRows.Items.Count == 0 && ManageFeedback.Text.Contains("No recognized YubiKey"),
                "Unknown models leave the list empty without saying the user has no passkeys");
            directory.Expired = true; await ReadManagedListAsync();
            Assert(_manageStep == 0 && _management == null && _managedList == null && signIns == 1 &&
                ManageTenantHint.Text.Contains("Connect again"), "An expired session offers Connect without opening a browser or replaying an action");
            _cliReady = previousCliReady;
            TenantConfigWriter.Save(ConfigSnapshot.Read(path), new TenantSetup("Another tenant", "22222222-2222-3333-4444-555555555555",
                "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "http://localhost/yubienroll-redirect", linkedProfile, false));
            LoadConfiguration(path);
            _connectedProvider = SelectedProvider;
            UpdateSummary();
            Tenants.SelectedIndex = 1;
            Assert(_managedList == null && ManageRows.ItemsSource == null && _manageStep == 0 && !ManageView.IsEnabled,
                "Changing tenant clears the passkey management context");
            ShowPage(OverviewPage);
            Assert(!IsConnected && !SearchPanel.IsEnabled && !EnrollButton.IsEnabled && Users.SelectedItem == null,
                "Changing tenants invalidates connection and selected user");
            File.WriteAllText(path, "[broken-secret-marker");
            TraceStartup("Initializing");
            await InitializeAsync(root, "");
            Assert(Diagnostics.Text.Contains("InvalidDataException") && !Diagnostics.Text.Contains("broken-secret-marker"), "Malformed config without leaking contents");
            File.WriteAllText(path, """
                active_provider = "demo"
                [providers.demo]
                provider = "ENTRA"
                tenant_id = "11111111-2222-3333-4444-555555555555"
                profile = "default"
                [profiles.default]
                min_pin_length = 6
                """);
            var brokenExe = Path.Combine(root, "broken.exe");
            File.WriteAllText(brokenExe, "not a Windows executable");
            TraceStartup("Initializing");
            await InitializeAsync(root, brokenExe);
            TraceStartup(Diagnostics.Text); // Synthetic paths/config only in this explicit test mode.
            Assert(_config?.Providers.Count == 1 && _cliReady && Diagnostics.Text.Length == 0,
                "Startup loads the configuration without requiring a successful version command");
            TraceStartup("Initializing");
            await InitializeAsync(root, mockExecutable);
            Assert((StatusText.Text.StartsWith("Ready") || StatusText.Text.StartsWith("Standard user")) && _cliReady, "Normal startup with valid configuration and mock CLI");
            Assert(Diagnostics.Text.Length == 0 && WorkPanel.IsEnabled, "Successful reload clears diagnostics and busy state");
            OpenSettings();
            Assert(HostedPage.Visibility == System.Windows.Visibility.Visible && HostedPage.Content != null, "Settings opens inside the main shell");
            UpdateLayout();
            var hosted = (SettingsWindow)_hostedWindow!;
            Assert(System.Windows.Documents.TextElement.GetFontSize((System.Windows.DependencyObject)HostedPage.Content!) == 14, "Hosted settings retains the shared body font size");
            hosted.ActivityTab.IsSelected = true;
            UpdateLayout();
            Assert(hosted.ActivityHost.Content == _activityView && _activityView.IsVisible, "Activity log is visible directly in its Settings tab");
            Assert(System.Windows.Documents.TextElement.GetFontWeight(_activityView) == System.Windows.FontWeights.Normal, "Selected tab does not make all activity text bold");
            hosted.TenantsTab.IsSelected = true;
            CaptureWindow(this, "shell-settings.png");
            ShowPage(OverviewPage);
            Assert(double.IsPositiveInfinity(MaxWidth) && double.IsPositiveInfinity(MaxHeight), "Main window does not constrain maximization to a reduced work area");
            _activityView.Add("Synthetic operation failed.", "Error", "HTTP status: 405");
            _activityView.Add("Synthetic summary only.", "Info", "   ");
            OpenSettings(s => s.ActivityTab); UpdateLayout();
            await _activityView.Loading;
            var activityGrid = VisualDescendants<DataGrid>(_activityView).Single();
            var diagnostic = activityGrid.Items.Cast<object>().Single(x => x.ToString()!.Contains("Synthetic operation failed."));
            activityGrid.ScrollIntoView(diagnostic);
            UpdateLayout();
            var diagnosticRow = (DataGridRow)activityGrid.ItemContainerGenerator.ContainerFromItem(diagnostic);
            Assert(diagnosticRow != null && !VisualDescendants<Expander>(diagnosticRow).Any()
                && VisualDescendants<TextBlock>(diagnosticRow).Any(x => x.IsVisible && x.Text == "HTTP status: 405"),
                "Activity diagnostics are visible directly in the row without expanding");
            AssertLogTimestamp(activityGrid, diagnostic);
            CaptureWindow(this, "activity-log.png");
            _activityView.Add("Synthetic wide entry", "Info", new string('W', 240));
            activityGrid.ScrollIntoView(activityGrid.Items[0]);
            AssertLogScrollsToCopy(activityGrid);
            ShowPage(OverviewPage);
            Width = 800; Height = 580;
            CaptureWindow(this, "overview-compact.png");
            ShowPage(PreparePage);
            CaptureWindow(this, "prepare-compact.png");
            AssertActionFooterVisible();
            Width = 1120; Height = 860;
            var panel = new TerminalPanel("Prepare Key — interactive operation", true);
            panel.Screen.Text = "Example output — synthetic test only\r\nTouch your YubiKey to continue.\r\n";
            TerminalOverlay.Content = panel; TerminalOverlay.Visibility = System.Windows.Visibility.Visible;
            CaptureWindow(this, "embedded-terminal.png");
            TerminalOverlay.Content = null; TerminalOverlay.Visibility = System.Windows.Visibility.Collapsed;

        }
        finally
        {
            SetThreadErrorMode(previousErrorMode, out _);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private async Task TestStartupRequirementsAsync(string mockExecutable)
    {
        _startupChecksComplete = true;
        Assert(StartupPolicyStep.Visibility == Visibility.Collapsed, "Unmanaged startup has no policy substep");
        var calls = 0;
        Task<CliResult> ReadyVersion(string path)
        {
            calls++;
            return Task.FromResult(new CliResult(0, calls % 2 == 1 ? "YubiEnroll version: 1.2.0" : "ykman 6.0.0", ""));
        }
        var missing = await Requirements.ProbeAsync(false, "", "", ReadyVersion);
        Assert(!missing.Ready && !missing.Enrollment.Installed && !missing.Manager.Installed && calls == 0,
            "Missing tools never launch a version probe");
        ShowPage(StartupPage);
        await CheckRequirementsAsync(() => Task.FromResult(missing));
        UpdateLayout();
        Assert(StartupPage.IsVisible && StartupElevate.IsVisible && StartupRequirements.IsVisible && SettingsButton.IsEnabled,
            "Missing requirements show recovery actions and leave Settings accessible");
        ShowPage(PreparePage);
        Assert(StartupPage.IsVisible && !PreparePage.IsVisible && !_inventoryLoaded, "Missing requirements route task navigation to recovery without reading keys");
        CaptureWindow(this, "startup-missing.png");
        var toolsReady = await Requirements.ProbeAsync(false, mockExecutable, mockExecutable, ReadyVersion);
        Assert(!toolsReady.Ready && toolsReady.Enrollment.Installed && toolsReady.Manager.Installed && calls == 2,
            "Installed tools do not bypass the administrator requirement");
        await CheckRequirementsAsync(() => Task.FromResult(toolsReady));
        UpdateLayout();
        Assert(StartupElevate.IsVisible && !StartupRequirements.IsVisible && StartupPage.IsVisible,
            "Standard user sees only the elevation action when both tools are ready");
        CaptureWindow(this, "startup-admin.png");
        calls = 0;
        var otherVersions = await Requirements.ProbeAsync(true, mockExecutable, mockExecutable, _ =>
            Task.FromResult(new CliResult(0, ++calls == 1 ? "YubiEnroll, version 2.0.0-beta.1+build.2" : "YubiKey Manager (ykman) version: 5.8.0", "")));
        Assert(!otherVersions.Ready && otherVersions.Manager.Version == "5.8.0" && otherVersions.Enrollment.Version == "2.0.0-beta.1+build.2",
            "Old ykman blocks tasks while YubiEnroll versions display in full");
        var unrecognized = await Requirements.ProbeAsync(true, mockExecutable, mockExecutable,
            _ => Task.FromResult(new CliResult(0, "unrecognized output", "")));
        Assert(!unrecognized.Ready && unrecognized.Enrollment.Version == null && unrecognized.Manager.Version == null, "Unknown ykman version cannot establish readiness");
        var failed = await Requirements.ProbeAsync(true, mockExecutable, mockExecutable,
            _ => Task.FromResult(new CliResult(2, "private error marker", "private error marker")));
        Assert(!failed.Ready && failed.Manager.Version == null && !failed.Manager.Detail.Contains("private error marker"),
            "Failed version queries do not hide installed tools or disclose process output");
        var timedOut = await Requirements.ProbeAsync(true, mockExecutable, mockExecutable,
            _ => Task.FromException<CliResult>(new TimeoutException()));
        Assert(!timedOut.Ready && timedOut.Enrollment.Version == null, "A stalled version query leaves recovery available");
        var ready = toolsReady with { Administrator = true };
        await CheckRequirementsAsync(() => Task.FromResult(ready));
        Assert(OverviewPage.IsVisible && !StartupPage.IsVisible && !_inventoryLoaded,
            "Successful startup opens Home without discovering hardware");
        var settings = new SettingsWindow(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "absent.toml"), _registrationJournal);
        Host(settings);
        var prerequisiteVisits = 0;
        settings.PrerequisitesOpened += () => prerequisiteVisits++;
        settings.AboutTab.IsSelected = true;
        Assert(prerequisiteVisits == 1, "Opening the Prerequisites tab requests automatic detection");
        // Preserve the actual object reference; probing must not reload the config or clear a session.
        var session = _connectedProvider;
        var inventory = _knownKeys;
        await CheckRequirementsAsync(() => Task.FromResult(ready));
        Assert(ReferenceEquals(_connectedProvider, session) && ReferenceEquals(_knownKeys, inventory) && HostedPage.IsVisible,
            "Returning to Prerequisites checks software without changing login or key inventory");
        Assert(settings.ManagerInfo.Text == "6.0.0" && settings.VersionInfo.Text == "1.2.0" &&
            settings.ManagerStatus.Text == "Installed" && settings.EnrollmentStatus.Text == "Installed" &&
            !settings.ManagerAction.IsVisible && !settings.EnrollmentAction.IsVisible && settings.RuntimeVersion.Text.Length > 0,
            "Installed CLI versions including ykman 6.0.0 and the loaded desktop runtime are shown without update actions");
        CaptureWindow(this, "prerequisites-ready.png");
        settings.SetRequirements(timedOut);
        Assert(settings.ManagerInfo.Text == "Version unavailable" && settings.ManagerStatus.Text == "Check version" &&
            settings.ManagerAction.IsVisible, "Unverified ykman exposes recovery");
        await CheckRequirementsAsync(() => Requirements.ProbeAsync(true, "", mockExecutable,
            _ => Task.FromResult(new CliResult(0, "ykman 6.0.0", ""))));
        UpdateLayout();
        Assert(settings.VersionInfo.Parent is Border { Visibility: Visibility.Collapsed } && settings.EnrollmentAction.IsVisible &&
            settings.ManagerInfo.Text == "6.0.0" && settings.ManagerStatus.Text == "Installed" && !settings.ManagerAction.IsVisible,
            "Only the missing YubiEnroll CLI offers a download alongside installed ykman 6.0.0");
        CaptureWindow(this, "prerequisites-installed-ykman.png");
        await CheckRequirementsAsync(() => Task.FromResult(missing with { Administrator = true }));
        Assert(settings.ManagerStatus.Text == "Missing" && ((System.Windows.Controls.Border)settings.ManagerInfo.Parent).Visibility == System.Windows.Visibility.Collapsed, "Removal is reflected in the prerequisite cards");
        UpdateLayout();
        foreach (var (pill, action) in new[] { (settings.EnrollmentStatusPill, settings.EnrollmentAction), (settings.ManagerStatusPill, settings.ManagerAction) })
        {
            Assert(action.IsVisible && pill.ActualHeight > 0 && pill.ActualHeight < action.ActualHeight &&
                Math.Abs(pill.ActualHeight - settings.RuntimeStatusPill.ActualHeight) < 1 &&
                Math.Abs(Center(pill, this).Y - Center(action, this).Y) < 1,
                "Missing prerequisite badges match the installed badge height and are centered beside Download");
        }
        var enrollmentY = Center(settings.EnrollmentStatusPill, this).Y;
        var managerY = Center(settings.ManagerStatusPill, this).Y;
        var runtimeY = Center(settings.RuntimeStatusPill, this).Y;
        Assert(managerY > enrollmentY && Math.Abs((managerY - enrollmentY) - (runtimeY - managerY)) < 1,
            "Requirement rows are evenly spaced when only the first two have Download buttons");
        CaptureWindow(this, "prerequisites-missing.png");
        var standard = Requirements.Included(false);
        Assert(standard.Integrated && standard.EnrollmentPath.Length == 0 && standard.ManagerReady &&
            !standard.Ready && (standard with { Administrator = true }).Ready,
            "Bundled components leave administrator access as the startup requirement");
        settings.SetRequirements(standard);
        UpdateLayout();
        Assert(settings.ComponentsHeading.Text == "Included components" && settings.EnrollmentStatus.Text == "Included" &&
            settings.ManagerStatus.Text == "Included" && settings.ManagerInfo.Text.StartsWith("1.18.2", StringComparison.Ordinal) &&
            settings.RuntimeStatus.Text == "Included" && settings.RuntimeVersion.Text.StartsWith("10.", StringComparison.Ordinal) &&
            !settings.EnrollmentAction.IsVisible && !settings.ManagerAction.IsVisible,
            "Help & About shows the integrated enrollment, Yubico SDK and .NET 10 Desktop Runtime");
        CaptureWindow(this, "included-components.png");
        _requirements = null; _startupChecksComplete = false;
        ShowPage(OverviewPage);
    }

    private async Task TestGuidedWorkflowAsync()
    {
        var e = new System.Windows.RoutedEventArgs();
        var target = new KeyStatus(new ResetKey("12345678", "YubiKey 5C NFC (5.7.1)"), FidoPinState.Blocked,
            new FidoCapabilities("12345678", "5.7.1", true, true, true, true, false, false, 4, 63, false, true, false));
        var admin = new KeyStatus(new ResetKey("87654321", "YubiKey 5 NFC (5.7.1)"), FidoPinState.Set);
        ShowPage(OverviewPage);
        Assert(OverviewPage.IsVisible && !PreparePage.IsVisible && !ResetPage.IsVisible && !StatusBar.IsVisible,
            "Home starts with task choices and no device form or technical footer");
        Width = 1180; Height = 840; CaptureWindow(this, "home.png");
        Assert(FindResource("BrandMark") is System.Windows.Media.DrawingImage &&
            new[] { "HomeGlyph", "EnrollGlyph", "ResetGlyph", "SettingsGlyph" }.All(key => FindResource(key) is System.Windows.Media.DrawingImage),
            "The shared app mark and navigation icons are vector resources");
        CaptureWindow(this, "home-150-percent.png", 144);
        CaptureWindow(this, "home-200-percent.png", 192);
        ShowPage(PreparePage);
        ApplyInventory(new[] { target, admin }, 0);
        Profiles.SelectedIndex = 0;
        Assert(_selectedKey == null && !EnrollNext.IsEnabled, "Discovery never selects a target automatically");
        EnrollmentKeys.SelectedIndex = 0;
        Assert(_selectedKey == null && OverviewKeys.SelectedItem is KeyStatus candidate && candidate == target && EnrollNext.IsEnabled,
            "Both task lists share an unconfirmed candidate");
        CaptureWindow(this, "enroll-key.png");
        EnrollNext_Click(this, e);
        Assert(_selectedKey == target && _enrollStep == 1 && ProfileStep.IsVisible && PreparePanel.IsEnabled && !TenantStep.IsVisible,
            "Key selection leads to an enabled profile step before authentication");
        Assert(EnrollNext.IsEnabled && !IsConnected, "Compatible profile can be chosen without a connected tenant");
        CaptureWindow(this, "enroll-profile.png");
        EnrollNext_Click(this, e);
        Assert(_enrollStep == 2 && TenantStep.IsVisible && ConnectButton.IsEnabled && !EnrollNext.IsEnabled, "Tenant follows profile and requires login");
        EnrollNext_Click(this, e);
        Assert(_enrollStep == 2, "Cannot skip authentication through the event handler");
        _connectedProvider = SelectedProvider; UpdateSummary();
        Assert(EnrollNext.IsEnabled && EnrollmentTargetNotice.Text.Contains(admin.Key.Serial), "Signed-in tenant identifies other keys to disconnect");
        CaptureWindow(this, "enroll-tenant.png");
        EnrollNext_Click(this, e);
        Assert(_enrollStep == 3 && UserCard.IsVisible && !TenantStep.IsVisible && !EnrollNext.IsEnabled, "Recipient is a separate gated step");
        Users.ItemsSource = new[] { new UserCandidate("11111111-2222-3333-4444-555555555555", "Alex Example  alex@example.test  alex@example.test") { DisplayName = "Alex Example", UserPrincipalName = "alex@example.test", Email = "alex@example.test" } };
        Users.SelectedIndex = 0;
        Assert(EnrollNext.IsEnabled && !KeyName.IsVisible && !EnrollmentScroll.IsVisible, "A recipient enables Review in a single scroll region");
        CaptureWindow(this, "enroll-user.png");
        EnrollNext_Click(this, e);
        Assert(_enrollStep == 4 && PreparationCard.IsVisible && !Profiles.IsVisible && !KeyName.IsVisible && !EnrollButton.IsEnabled && ReviewTargetNotice.Text.Contains(admin.Key.Serial),
            "Review blocks enrollment while another key is attached");
        EditName_Click(this, e); KeyName.Text = "Pilot custom name"; EditName_Click(this, e);
        var chosen = Profiles.SelectedItem;
        EnrollBack_Click(this, e); EnrollBack_Click(this, e); EnrollBack_Click(this, e);
        Assert(_enrollStep == 1 && EnrollNext.IsEnabled && Profiles.SelectedItem == chosen && StatusText.Text == "",
            "Returning to the profile retains the choice, readiness and a step-local status");
        EnrollNext_Click(this, e); EnrollNext_Click(this, e); EnrollNext_Click(this, e);
        Assert(_enrollStep == 4 && ReviewName.Text == "Pilot custom name", "Back and forward preserve the recipient and edited registration name");
        ApplyInventory(new[] { admin }, 0);
        Assert(_selectedKey == null && _selectionSerial == target.Key.Serial && !EnrollButton.IsEnabled, "Missing target is never replaced by the administrator key");
        ApplyInventory(new[] { target }, 0);
        Assert(_selectedKey == target && _enrollStep == 0 && !EnrollButton.IsEnabled, "Target reconnect requires choosing the key again before enrollment");
        EnrollNext_Click(this, e); EnrollNext_Click(this, e); EnrollNext_Click(this, e); EnrollNext_Click(this, e);
        Assert(_enrollStep == 4 && EnrollButton.IsEnabled, "Review is available again only after confirming the reconnected target");
        InvalidateDeviceInventory(); UpdateSummary();
        Assert(!EnrollButton.IsEnabled && !ResetTargetButton.IsEnabled && !EnrollNext.IsEnabled, "USB change immediately invalidates action readiness");
        ApplyInventory(new[] { target }, 0);
        KeyName.Text = "My custom key";
        ApplyInventory(new[] { target with { Pin = FidoPinState.Set } }, 0);
        Assert(KeyName.Text == "My custom key", "Refresh preserves the custom registration name");
        KeyName.Clear(); SuggestRegistrationName();
        Assert(KeyName.Text == "YubiKey 5C NFC (12345678)", "Default name contains model and serial without firmware");
        CaptureWindow(this, "enroll-review.png"); AssertActionFooterVisible();
        ApplyInventory(new[] { target with { Capabilities = target.Capabilities! with { PinPolicy = false } } }, 0);
        Assert(!EnrollButton.IsEnabled && ProfileCompatibilityText.Text.Contains("Forced PIN change"), "Unsupported PIN policy blocks enrollment with an actionable explanation");
        CaptureWindow(this, "profile-incompatible.png");
        ApplyInventory(new[] { target with { Capabilities = null } }, 0);
        Assert(!EnrollButton.IsEnabled && ProfileCompatibilityText.Text.Contains("unavailable"), "Unreadable capabilities cannot reuse an old successful check");
        ApplyInventory(new[] { target }, 0);
        Assert(EnrollButton.IsEnabled, "A fresh compatible capability snapshot restores enrollment");
        var staleGeneration = _deviceGeneration;
        ScheduleDeviceRefresh();
        Assert(!TryApplyInventory(new[] { target }, 0, staleGeneration) && _inventoryDirty && !EnrollButton.IsEnabled,
            "USB changes discard an in-flight discovery snapshot instead of re-enabling stale actions");
        TryApplyInventory(new[] { target }, 0, _deviceGeneration);
        Assert(!_inventoryDirty && EnrollButton.IsEnabled, "The latest USB inventory restores readiness when the confirmed target remains present");
        var cached = _selectedKey;
        ShowPage(OverviewPage); ShowPage(PreparePage);
        Assert(ReferenceEquals(cached, _selectedKey) && _enrollStep == 4 && !_busy, "Navigation preserves target and step without reading hardware");
        Assert(TaskbarIdentity.HasWindowIcons(this), "Published app exposes the shared icon at both native sizes");
        // A reset is an independent task and cannot start from enrollment selection alone.
        ShowPage(ResetPage); CaptureWindow(this, "reset-key.png");
        Assert(!ResetTargetButton.IsVisible && ResetNext.IsEnabled, "Reset begins with selection rather than a destructive button");
        ResetNext_Click(this, e);
        Assert(_resetStep == 1 && _resetReviewTarget == target.Key && !ResetTargetButton.IsEnabled, "Reset review captures exact target and requires acknowledgment");
        ResetAcknowledged.IsChecked = true;
        Assert(ResetTargetButton.IsEnabled == IsAdministrator(), "Reset action also requires Windows administrator access");
        ResetTargetButton.ApplyTemplate();
        var resetSurface = (System.Windows.Controls.Border)ResetTargetButton.Template.FindName("DangerSurface", ResetTargetButton);
        var resetLabel = (System.Windows.Controls.TextBlock)resetSurface.Child;
        Assert(((System.Windows.Media.SolidColorBrush)resetLabel.Foreground).Color == (ResetTargetButton.IsEnabled ? System.Windows.Media.Colors.White : System.Windows.Media.Color.FromRgb(82, 96, 107)), "Erase label has explicit readable contrast");
        CaptureWindow(this, "reset-confirm.png");
        InvalidateDeviceInventory();
        Assert(ResetAcknowledged.IsChecked == false && !ResetTargetButton.IsEnabled, "Device change revokes destructive acknowledgment");
        ApplyInventory(new[] { admin }, 0);
        Assert(_resetStep == 0 && _resetReviewTarget == null && ResetAcknowledged.IsChecked == false && !ResetTargetButton.IsVisible && EnrollmentKeys.SelectedItem == null,
            "Removing the reviewed target returns to key selection, clears confirmation and never selects the admin key");
        CaptureWindow(this, "reset-target-removed.png");
        ApplyInventory(new[] { target, admin }, 0);
        Assert(_resetStep == 0 && !ResetTargetButton.IsEnabled, "Reconnecting a key does not restore the old destructive confirmation");
        ResetNext_Click(this, e);
        ResetBack_Click(this, e);
        Assert(_resetStep == 0 && !ResetTargetButton.IsVisible, "Back from reset confirmation performs no operation");
        var tenant = _connectedProvider; var profile = Profiles.SelectedItem;
        OverviewKeys.SelectedIndex = 1; ResetNext_Click(this, e);
        Assert(_selectedKey == admin && Users.SelectedItem == null && KeyName.Text == admin.Key.RegistrationName,
            "Confirming a different target clears the previous recipient and name");
        Assert(_connectedProvider == tenant && ReferenceEquals(Profiles.SelectedItem, profile), "Changing target retains tenant login and profile");
        Assert(!StatusText.Text.StartsWith("Target ·"), "The reset review shows the serial only in the review");
        var failedKey = admin.Key with { Reader = "Test NFC 0" };
        var probes = 0;
        Task<bool?> ReadSameKey(ResetKey key, CancellationToken cancellation)
        {
            probes++;
            return Task.FromResult<bool?>(key == failedKey && !cancellation.IsCancellationRequested);
        }
        await FinishResetAsync(failedKey, null, true, "", ReadSameKey);
        Assert(probes == 0 && ResetResultText.Text.Contains("cancelled") &&
            ResetResultSuccessGlyph.Visibility == Visibility.Collapsed &&
            ResetResultReviewGlyph.Visibility == Visibility.Visible,
            "Cancellation before launch skips the PIN probe and never shows a success icon");
        await FinishResetAsync(failedKey, 1, true, InteractiveFailure.NfcResetError, ReadSameKey);
        Assert(probes == 1 && ResetResultText.Text.Contains("0x6D00") && ResetResultText.Text.Contains("USB") &&
            ResetPinCheck.Text.Contains("still set") && ResetReadButton.IsEnabled, "NFC failure automatically checks the same key and reader once");
        CaptureWindow(this, "reset-nfc-error.png");
        await FinishResetAsync(failedKey, 1, true, "", (_, _) => Task.FromResult<bool?>(false));
        Assert(ResetResultText.Text.Contains("not confirmed") && !ResetResultText.Text.Contains("0x6D00") &&
            ResetPinCheck.Text.Contains("not set"), "An unset PIN alone cannot confirm a failed reset");
        await FinishResetAsync(admin.Key, 1, true, "", (_, _) => throw new InvalidOperationException());
        Assert(ResetPinCheck.Text.Contains("unavailable") && ResetReadButton.IsEnabled, "Unavailable status allows manual refresh");
        var pendingStatus = new TaskCompletionSource<bool?>();
        var staleRead = FinishResetAsync(failedKey, 1, true, "", (_, _) => pendingStatus.Task);
        await FinishResetAsync(admin.Key, 0, true, "", (_, _) => Task.FromResult<bool?>(false));
        pendingStatus.SetResult(true);
        await staleRead;
        Assert(ResetPinCheck.Text.Contains("not set"), "A late status cannot replace the result for another key");
        ApplyInventory(new[] { target }, 0); UpdateLayout();
        Assert(_resetStep == 2 && ResetResult.IsVisible && !ResetReview.IsVisible && !ResetTargetButton.IsVisible && Equals(ResetBack.Content, "Back to Home")
            && ResetResultTarget.Text.Contains(admin.Key.Serial) && ResetResultText.Text.Contains("successful") &&
            ResetResultSuccessGlyph.Visibility == Visibility.Visible &&
            ResetResultReviewGlyph.Visibility == Visibility.Collapsed &&
            ResetResultText.Parent is StackPanel receiptCopy &&
            Grid.GetColumn(receiptCopy) == 1 &&
            ReferenceEquals(ResetResultTarget.Parent, receiptCopy) &&
            ResetPinCheck.Parent is StackPanel,
            "Successful FIDO reset receipt has a correct success icon and aligned title, device and PIN details");
        ApplyInventory(new[] { target, admin }, 0); CaptureWindow(this, "reset-result.png");
        ResetNext_Click(this, e);
        Assert(_resetStep == 0 && _selectedKey == null && !ResetNext.IsEnabled, "Reset another key requires a fresh explicit selection");
        ShowPage(PreparePage);
        EnrollmentKeys.SelectedIndex = 0; EnrollNext_Click(this, e); EnrollNext_Click(this, e);
        Users.ItemsSource = new[] { new UserCandidate("11111111-2222-3333-4444-555555555555", "Alex Example  alex@example.test  alex@example.test") { DisplayName = "Alex Example", UserPrincipalName = "alex@example.test", Email = "alex@example.test" } }; Users.SelectedIndex = 0;
        EnrollNext_Click(this, e); ApplyInventory(new[] { target }, 0);
        _receipt = new(target.Key, SelectedProvider, SelectedUser, ProfileCompatibility.Managed("PIN") with
            { HandoverMessage = "Beste {DisplayName} / {Pin}" }, "Office key", false);
        _receiptPin = "009876";
        var previousPreferences = _localPreferences;
        _localPreferences = new(new(Path.GetTempPath(), 30), true, true, false);
        ShowEnrollmentResult(0);
        Assert(SingleReceipt.ReceiptCopyHandover.Visibility == Visibility.Collapsed && CreateHandoverDialog(SingleReceipt) == null, "Disabled feature hides and blocks handover");
        _localPreferences = _localPreferences with { AllowHandoverMessages = true };
        var originalReceipt = _receipt!;
        _receipt = originalReceipt with { Profile = originalReceipt.Profile with { HandoverMessage = "  " } };
        ShowEnrollmentResult(0);
        Assert(SingleReceipt.ReceiptCopyHandover.Visibility == Visibility.Visible && !SingleReceipt.ReceiptCopyHandover.IsEnabled &&
            ToolTipService.GetShowOnDisabled(SingleReceipt.ReceiptCopyHandover) && SingleReceipt.ReceiptCopyHandover.ToolTip != null &&
            CreateHandoverDialog(SingleReceipt) == null, "An empty profile shows a disabled action with an explanatory tooltip");
        _receipt = originalReceipt;
        ShowEnrollmentResult(0);
        CheckHandoverDialog(SingleReceipt, "Beste Alex Example / 009876");
        UpdateLayout();
        Assert(Equals(SingleReceipt.RevealPin.ToolTip, "Hold to show PIN") && !VisualDescendants<TextBlock>(SingleReceipt.RevealPin).Any(),
            "The single receipt uses an icon-only hold button with a tooltip");
        Assert(SingleReceipt.ReceiptNextStep.Text == "You must change this PIN on first use." && SingleReceipt.ReceiptPin.Text == "••••••" && _receiptPin != null, "Receipt masks the PIN by default");
        SingleReceipt.RevealPin.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(SingleReceipt.ReceiptPin.Text == "••••••", "Click does not latch PIN visibility");
        SingleReceipt.RevealPin.IsChecked = true;
        Assert(SingleReceipt.ReceiptPin.Text == "009876", "Reveal only while held");
        SingleReceipt.RevealPin.IsChecked = false;
        CaptureWindow(this, "enroll-result.png");
        Assert(_enrollStep == 5 && !EnrollButton.IsVisible && EnrollNext.IsEnabled, "Enrollment result offers another key without repeating enrollment");
        AddPasskey_Click(this, e); UpdateLayout();
        Assert(_addPasskey && _enrollStep == 0 && AddPasskeyButton.Tag as string == "active", "Add passkey is a separate task starting at key selection");
        ApplyInventory(new[] { target }, 0); EnrollmentKeys.SelectedIndex = 0;
        Assert(!EnrollNext.IsEnabled, "Add passkey rejects a blocked PIN without proposing an automatic reset");
        var existing = target with { Pin = FidoPinState.Set };
        ApplyInventory(new[] { existing }, 0); EnrollmentKeys.SelectedIndex = 0;
        Assert(EnrollNext.IsEnabled, "Existing working PIN permits the addition flow");
        ApplyInventory([existing with { Capabilities = existing.Capabilities! with { ForcePinChange = true } }], 0);
        EnrollmentKeys.SelectedIndex = 0; UpdateLayout();
        Assert(!EnrollNext.IsEnabled && FooterInstruction.Visibility == Visibility.Collapsed
            && VisualDescendants<TextBlock>(EnrollmentKeys).Any(t => t.IsVisible && t.Text == "PIN change required"),
            "The selected key explains the required PIN change and blocks continuation");
        CaptureWindow(this, "add-passkey-pin-change.png");
        ApplyInventory([existing], 0); EnrollmentKeys.SelectedIndex = 0;
        EnrollNext_Click(this, e); EnrollNext_Click(this, e);
        Users.ItemsSource = new[] { new UserCandidate("11111111-2222-3333-4444-555555555555", "Alex") { DisplayName = "Alex Example", UserPrincipalName = "alex@example.test", Email = "alex@example.test" } }; Users.SelectedIndex = 0;
        Profiles.SelectedItem = null; EnrollNext_Click(this, e); UpdateLayout();
        Assert(_enrollStep == 3 && PreparationCard.IsVisible && !ProfileStep.IsVisible && EnrollButton.IsEnabled && !ReviewWarningBox.IsVisible,
            "Adding a passkey skips profile selection and reset warnings, and does not need any selected profile");
        CaptureWindow(this, "add-passkey-review.png"); AssertActionFooterVisible();
        ApplyInventory(new[] { existing with { Capabilities = existing.Capabilities! with { ForcePinChange = true } } }, 0);
        Assert(!EnrollButton.IsEnabled, "An existing required PIN change blocks preservation mode");
        ApplyInventory(new[] { existing }, 0);
        _receipt = new(existing.Key, SelectedProvider, SelectedUser, PasskeyAddition.Settings(existing.Capabilities!), existing.Key.RegistrationName, true);
        ShowEnrollmentResult(0);
        Assert(SingleReceipt.ReceiptCopyHandover.Visibility == Visibility.Collapsed && CreateHandoverDialog(SingleReceipt) == null &&
            VisualDescendants<TextBlock>(SingleReceipt.ReceiptDetails).Any(t => t.Text.Contains(existing.Key.Serial)) &&
            VisualDescendants<TextBlock>(SingleReceipt.ReceiptDetails).Any(t => t.Text.Contains(SelectedUser.UserPrincipalName)),
            "Add a passkey confirms account and serial without a handover action");
        var additionReceipt = _receipt!;
        _receipt = additionReceipt with { User = additionReceipt.User with { UserPrincipalName = "" } };
        ShowEnrollmentResult(0);
        Assert(VisualDescendants<TextBlock>(SingleReceipt.ReceiptDetails).Any(t => t.Text == additionReceipt.User.Id),
            "An account without a returned sign-in name is identified by its Entra object ID");
        _receipt = additionReceipt;
        _localPreferences = previousPreferences;
        ShowEnrollmentResult(1, InteractiveFailure.Describe("fido2.ctap.CtapError: CTAP error: 0x33 - PIN_AUTH_INVALID"));
        UpdateLayout();
        Assert(ReceiptOutcomeTitle.IsVisible && ReceiptOutcomeTitle.Text == "Passkey registration failed" && Equals(ReceiptOutcomeBox.Tag, "Error") &&
            EnrollmentResultText.Text.Contains("0x33") && !SingleReceipt.ReceiptPinPanel.IsVisible, "A rejected PIN authorization is a visible failure, never a successful registration or a PIN handoff");
        CaptureWindow(this, "add-passkey-failed.png");
        ShowEnrollmentResult(125, InteractiveFailure.OperatorInterrupted);
        Assert(ReceiptOutcomeTitle.Text == "Registration interrupted", "Operator cancellation has its own outcome");
        ShowEnrollmentResult(null);
        Assert(ReceiptOutcomeTitle.Text == "Registration outcome unknown" && Equals(ReceiptOutcomeBox.Tag, "Warning"), "An unobserved outcome is not presented as a definite failure");
        Prepare_Click(this, e);
        Assert(!_addPasskey && _enrollStep == 0 && !EnrollButton.IsVisible, "Switching tasks requires a fresh key choice");
        var nfc = existing with { Key = existing.Key with { Reader = "HID Global OMNIKEY 5022 Smart Card Reader 0" },
            Capabilities = existing.Capabilities! with { IsNfc = true, ResetOverNfc = true } };
        ApplyInventory([nfc, admin], 0); EnrollmentKeys.SelectedIndex = 0;
        CaptureWindow(this, "nfc-key-selection.png");
        EnrollNext_Click(this, e); Profiles.SelectedIndex = 0;
        Assert(_selectedKey == nfc && _reviewValid, "NFC target supports the same profile-first setup flow");
        AddPasskey_Click(this, e); ApplyInventory([nfc, admin], 0); EnrollmentKeys.SelectedIndex = 0;
        EnrollNext_Click(this, e); EnrollNext_Click(this, e);
        Users.ItemsSource = new[] { new UserCandidate("11111111-2222-3333-4444-555555555555", "Alex") { DisplayName = "Alex Example", UserPrincipalName = "alex@example.test" } }; Users.SelectedIndex = 0;
        EnrollNext_Click(this, e);
        Assert(EnrollButton.IsEnabled && _selectedKey == nfc, "NFC passkey addition can retain a USB admin key");
        CaptureWindow(this, "nfc-passkey-review.png");
        ShowPage(ResetPage); _resetStep = 0; ResetNext_Click(this, e); ResetAcknowledged.IsChecked = true;
        Assert(ResetTargetButton.IsEnabled && ResetConnectionHelp.Text == "Keep this YubiKey on the NFC reader. Remove and replace it only when prompted.", "NFC reset review shows reader instructions");
        CaptureWindow(this, "nfc-reset-review.png");
        ApplyInventory([existing, admin], 0);
        Assert(_selectedKey == null && !ResetTargetButton.IsEnabled && ResetAcknowledged.IsChecked != true,
            "NFC target removal cannot switch to a USB key with the same serial");
        ApplyInventory([nfc with { Key = nfc.Key with { Serial = "11112222" } }], 0);
        Assert(_selectedKey == null && !EnrollButton.IsEnabled, "Replacing a card on the same reader requires explicit selection");
        Assert(NfcPresenceMonitor.Snapshot().Length > 0, "Windows PC/SC presence probe handles readers or absent service without opening a card");
        BeginNextKey(); ShowPage(PreparePage);
        var emptyReader = new NfcReaderStatus(nfc.Key.Reader!, true, "empty");
        ApplyInventory([], 0, [emptyReader]);
        Assert(EnrollmentReaderStatus.IsVisible && ResetReaderStatus.Children.Count == 1 && EnrollmentKeys.Items.Count == 0 &&
            !EnrollNext.IsEnabled && EnrollmentKeysPlaceholder.IsVisible && (string?)EnrollmentKeysPlaceholder.Content == "Connect a YubiKey by USB or place it on the NFC reader.",
            "Empty connected NFC reader has a named status and one USB/NFC instruction");
        CaptureWindow(this, "nfc-reader-empty.png");
        ApplyInventory([nfc], 0, [emptyReader with { State = "ready" }, new("Internal contact reader", false, "unavailable"),
            new("Windows Hello for Business 1", true, "unavailable")]);
        Assert(EnrollmentReaderStatus.Children.Count == 1 && KeyInfo.Visibility == System.Windows.Visibility.Collapsed,
            "Unrelated reader failure does not warn about a successfully discovered NFC key");
        Assert(EnrollmentReaderStatus.ActualHeight < 50 &&
            !VisualDescendants<TextBlock>(EnrollmentReaderStatus).Any(t => t.Text.Contains("Windows Hello") || t.Text == "YubiKey detected"),
            "Reader presence is compact and excludes Windows Hello and redundant detection text");
        CaptureWindow(this, "nfc-reader-ready.png");
        EnrollmentKeys.SelectedIndex = 0;
        InvalidateDeviceInventory(); UpdateLayout();
        Assert(EnrollmentKeys.Items.Count == 1 && EnrollmentReaderStatus.Children.Count == 1 &&
            !EnrollNext.IsEnabled && !ResetNext.IsEnabled && !EnrollButton.IsEnabled &&
            KeyInfo.Visibility == Visibility.Collapsed && FooterInstruction.Visibility == Visibility.Collapsed &&
            VisualDescendants<TextBlock>(this).Count(t => t.IsVisible && t.Text == "Checking connected keys…") == 1,
            "Refreshing preserves inventory, gates actions and shows one progress message beside Refresh");
        CaptureWindow(this, "nfc-reader-refreshing.png");
        ApplyInventory([existing], 0, []); EnrollmentKeys.SelectedIndex = 0;
        Assert(EnrollmentReaderStatus.Visibility == System.Windows.Visibility.Collapsed && ResetReaderStatus.Visibility == System.Windows.Visibility.Collapsed && EnrollNext.IsEnabled,
            "USB remains selectable with no NFC block when the reader is disconnected");
        CaptureWindow(this, "usb-without-nfc-reader.png");
        ApplyInventory([], 0, [new("Windows Hello for Business 1", true, "unavailable")]);
        Assert(EnrollmentReaderStatus.Visibility == System.Windows.Visibility.Collapsed && EnrollmentKeysPlaceholder.IsVisible && (string?)EnrollmentKeysPlaceholder.Content == "Connect a YubiKey by USB." &&
            !EnrollNext.IsEnabled && EnrollmentInventoryProgress.Visibility == Visibility.Collapsed,
            "No reader and no key has simple USB guidance without NFC text");
        CaptureWindow(this, "no-reader-no-key.png");

        ShowPage(OverviewPage);

    }

    private void AssertActionFooterVisible()
    {
        UpdateLayout();
        var root = (System.Windows.FrameworkElement)Content;
        var action = EnrollButton.IsVisible ? EnrollButton : EnrollNext;
        var bottom = action.TranslatePoint(new System.Windows.Point(0, action.ActualHeight), root);
        Assert(action.IsVisible && action.ActualHeight > 0 && bottom.Y <= root.ActualHeight,
            "Prepare action remains visible outside the scrolling form");
    }

    private async Task TestSdkProgressOverlayAsync()
    {
        // Tests the real, top-aligned WPF wizard presentation with synthetic
        // progress messages. No actual YubiKey or Graph requests are performed.
        static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T match) yield return match;
            foreach (var child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject element)
                    foreach (var descendant in All<T>(element))
                        yield return descendant;
        }

        DockPanel ActivePanel() =>
            TerminalOverlay.Content as DockPanel ??
            throw new Exception("Native operation should use the integrated DockPanel wizard layout.");

        bool Label(string value) => All<TextBlock>(ActivePanel())
            .Any(text => text.IsVisible && text.Text == value);

        var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        IProgress<string>? liveProgress = null;
        var operation = RunNativeOperationAsync("Register a YubiKey", "Synthetic NFC test", "Checking registration options…",
            async (progress, ct) =>
            {
                liveProgress = progress;
                progress.Report("Remove the YubiKey from the NFC reader.");
                await finish.Task.WaitAsync(ct);
                return true;
            });
        try
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            UpdateLayout();
            var backdrop = TerminalOverlay.Template.FindName("OpaqueOperationBackdrop", TerminalOverlay) as Border;
            var panel = ActivePanel();
            Assert(TerminalOverlay.IsVisible &&
                backdrop?.Background is System.Windows.Media.SolidColorBrush brush &&
                brush.Color == System.Windows.Media.Colors.White,
                "The operation still fully covers the underlying wizard content");
            Assert(panel.Children.Count == 2 &&
                panel.Children[0] is Border footer &&
                DockPanel.GetDock(footer) == Dock.Bottom &&
                panel.Children[1] is ScrollViewer scroll &&
                scroll.Content is StackPanel page &&
                page.Children.OfType<Grid>().Any() &&
                page.Children.OfType<Border>().Count() == 1 &&
                All<ProgressBar>(panel).Count() == 1 &&
                All<ProgressBar>(panel).Single().Height == 6,
                
                "Operation uses the receipt layout, exactly one six-pixel progress bar and a separate footer");
            Assert(Label("Remove the YubiKey") && Label("Take the YubiKey off the NFC reader.") &&
                Label("Action required") && Label("SET UP A YUBIKEY"),
                "NFC removal renders as an action card under the existing wizard heading");
            CaptureWindow(this, "native-sdk-progress.png");

            liveProgress?.Report("Removal confirmed. Now put the same YubiKey back on the NFC reader and keep it there.");
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Assert(Label("Place the YubiKey back on the reader"),
                "NFC reinsertion renders in the same card without an extra navigation step");
        }
        finally
        {
            finish.TrySetResult(true);
            Assert(await operation, "Synthetic NFC operation completed");
        }
        Assert(!TerminalOverlay.IsVisible && TerminalOverlay.Content == null,
            "The integrated overlay closes cleanly after operation");
        Assert(RegistrationOperationPresentation.From("Remove the YubiKey from the NFC reader.").Icon == "nfc-remove" &&
            RegistrationOperationPresentation.From("Unplug the selected YubiKey and keep it disconnected until asked.").Icon == "remove" &&
            RegistrationOperationPresentation.From("Removal confirmed. Now put the same YubiKey back on the NFC reader and keep it there.").Icon == "nfc-insert" &&
            RegistrationOperationPresentation.From("Removal confirmed. Reinsert the same YubiKey and touch it.").Icon == "insert" &&
            RegistrationOperationPresentation.From(NativeYubiKey.MakeCredentialTouchPrompt(false, true)).Icon == "touch-again" &&
            RegistrationOperationPresentation.From(NativeYubiKey.MakeCredentialTouchPrompt(true, true)).Icon == "nfc-touch" &&
            RegistrationOperationPresentation.From("Setting the new FIDO2 PIN on the YubiKey...").Icon == "pin" &&
            RegistrationOperationPresentation.From("Submitting the new passkey to Microsoft Entra").Icon == "cloud",
            "Every registration action maps to the approved, device-specific vector icon");
        foreach (var iconName in new[] { "remove", "insert", "touch", "touch-again",
                     "nfc-remove", "nfc-insert", "nfc-touch", "pin", "key", "cloud" })
            Assert(RegistrationActionIcons.Create(iconName).Child is Canvas,
                "Approved action icon is rendered using local scalable WPF geometry: " + iconName);

        var resetDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resetView = RunNativeOperationAsync("Register a YubiKey", "Synthetic USB FIDO reset", "Awaiting reconnect…",
            async (progress, ct) =>
            {
                progress.Report(NativeYubiKey.ResetTouchPrompt(false, false));
                await resetDone.Task.WaitAsync(ct);
                return true;
            });
        try
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            UpdateLayout();
            Assert(Label("Touch the YubiKey") &&
                Label("Touch the flashing contact to confirm the FIDO reset."),
                "First USB touch has its own inline card instruction");
            Assert(All<Button>(ActivePanel()).All(b => !b.IsVisible || !Equals(b.Content, "Cancel")) &&
                Label("Action required"),
                "A pending FIDO touch shows a footer status, not a misleading disabled Cancel button");
            CaptureWindow(this, "native-sdk-reset-touch.png");
        }
        finally
        {
            resetDone.TrySetResult(true);
            Assert(await resetView, "Synthetic USB FIDO reset touch phase finished");
        }
        Assert(!TerminalOverlay.IsVisible && TerminalOverlay.Content == null,
            "The reset touch screen is closed after the reset operation");

        var passkeyDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var graphDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var passkeyView = RunNativeOperationAsync("Register a YubiKey", "Synthetic USB passkey creation",
            "Preparing the new passkey...", async (progress, ct) =>
            {
                progress.Report(NativeYubiKey.MakeCredentialTouchPrompt(false, true));
                await passkeyDone.Task.WaitAsync(ct);
                progress.Report("Submitting the new passkey to Microsoft Entra");
                await graphDone.Task.WaitAsync(ct);
                return true;
            });
        try
        {
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            UpdateLayout();
            Assert(Label("Touch the YubiKey again") &&
                Label("Touch the flashing contact again to create the new passkey."),
                "Second USB touch remains clearly distinct from FIDO reset in the card");
            Assert(All<Button>(ActivePanel()).All(b => !b.IsVisible || !Equals(b.Content, "Cancel")) &&
                Label("Action required"),
                "Physical touch cannot promise an immediate cancellation");
            CaptureWindow(this, "native-sdk-passkey-touch.png");

            passkeyDone.TrySetResult(true);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Assert(Label("Registering with Microsoft Entra") &&
                Label("The passkey has been created. Microsoft Entra is confirming the registration.") &&
                Label("In progress"),
                "After second touch show Entra confirmation in the same card, without claiming success");
            CaptureWindow(this, "native-sdk-entra-confirmation.png");
        }
        finally
        {
            passkeyDone.TrySetResult(true);
            graphDone.TrySetResult(true);
            Assert(await passkeyView, "Synthetic passkey creation and Entra confirmation phases finished");
        }
        Assert(!TerminalOverlay.IsVisible && TerminalOverlay.Content == null,
            "After Entra confirmation the overlay closes to reveal the original receipt");

        var beforeGraph = DescribeNativeEnrollmentFailure(
            new NativeYubiKey.NativeKeyException("The key returned APDU 0x6D00."), false);
        var afterGraph = DescribeNativeEnrollmentFailure(
            new OperationCanceledException("Synthetic network cancellation"), true);
        Assert(beforeGraph.Contains("APDU 0x6D00") && beforeGraph.Contains("not reached") &&
            afterGraph.Contains("timed out") && afterGraph.Contains("not confirmed"),
            "The registration summary distinguishes local FIDO failure from Microsoft Entra submission");
    }

    private async Task TestEmbeddedTerminalAsync(string mockExecutable)
    {
        Assert(TerminalPanel.PromptStatus("Enter PIN:") == "Enter your YubiKey PIN in the terminal" &&
            TerminalPanel.PromptStatus("settings. Proceed? [y/N]:").Contains("confirmation") &&
            TerminalPanel.PromptStatus("Remove your YubiKey from the NFC reader.").StartsWith("Remove") &&
            TerminalPanel.PromptStatus("Remove the YubiKey from the NFC reader...\nPlace the YubiKey back on the NFC reader...").StartsWith("Place") &&
            TerminalPanel.PromptStatus("Place your YubiKey back on the NFC reader now...\nFIDO application data reset.") == "Operation running",
            "Terminal status follows the current prompt only");
        using var terminal = new PseudoConsole();
        var output = new System.Text.StringBuilder();
        var sent = false;
        var sentHidden = false;
        terminal.Output += text =>
        {
            lock (output)
            {
                output.Append(text);
                if (!sent && output.ToString().Contains("TERMINAL_READY")) { sent = true; terminal.Write("confirm\r"); }
                if (!sentHidden && output.ToString().Contains("HIDDEN_READY")) { sentHidden = true; terminal.Write("synthetic-pin\r"); }
            }
        };
        var run = terminal.RunAsync(mockExecutable, ["--terminal-probe"]);
        var code = await run.WaitAsync(TimeSpan.FromSeconds(20)); // Synthetic test only; production operations have no timeout.
        Assert(code == 7 && output.ToString().Contains("INPUT_OK"), "Embedded ConPTY round-trips interactive input and preserves exit code");
        Assert(output.ToString().Contains("HIDDEN_OK") && !output.ToString().Contains("synthetic-pin"), "Native no-echo input is not displayed by embedded terminal");
        // Test the actual live renderer too, not just transport output after process completion.
        var panel = new TerminalPanel("Live prompt rendering", false);
        TerminalOverlay.Content = panel; TerminalOverlay.Visibility = System.Windows.Visibility.Visible;
        var live = panel.RunAsync(mockExecutable, ["--terminal-probe"]);
        async Task WaitForText(string expected)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!panel.Screen.Text.Contains(expected) && DateTime.UtcNow < deadline) await Task.Delay(50);
            Assert(panel.Screen.Text.Contains(expected), "Live terminal displays " + expected + " before input/process exit");
        }
        await WaitForText("TERMINAL_READY");
        CaptureWindow(this, "terminal-live-prompt.png");
        panel.SendInput("confirm\r");
        await WaitForText("HIDDEN_READY");
        panel.SendInput("synthetic-pin\r");
        await WaitForText("HIDDEN_OK");
        while (!live.IsCompleted) { panel.DismissCompleted(); await Task.Delay(50); }
        Assert(await live == 7 && !panel.Screen.Text.Contains("synthetic-pin"), "Live renderer retains outcome and clears hidden-input session");
        TerminalOverlay.Content = null; TerminalOverlay.Visibility = System.Windows.Visibility.Collapsed;
        var failedNfc = new TerminalPanel("Reset test", false, nfc: true);
        TerminalOverlay.Content = failedNfc; TerminalOverlay.Visibility = Visibility.Visible;
        var nfcRun = failedNfc.RunAsync(mockExecutable, ["--nfc-error-probe"]);
        var timeout = DateTime.UtcNow.AddSeconds(15);
        while (!nfcRun.IsCompleted && DateTime.UtcNow < timeout) { failedNfc.DismissCompleted(); await Task.Delay(50); }
        Assert(await nfcRun.WaitAsync(TimeSpan.FromSeconds(2)) == 1 && failedNfc.FailureDetail == InteractiveFailure.NfcResetError,
            "The embedded terminal recognizes the NFC reset failure and keeps only the safe diagnostic");
        TerminalOverlay.Content = null; TerminalOverlay.Visibility = Visibility.Collapsed;
        foreach (var single in new[] { true, false })
        {
            var pinPanel = new TerminalPanel("Successful setup", true, captureSerial: "00123456", single: single);
            TerminalOverlay.Content = pinPanel; TerminalOverlay.Visibility = System.Windows.Visibility.Visible;
            UpdateLayout();
            Assert(VisualDescendants<Button>(pinPanel).Any(b => Equals(b.Content, "View registration summary")),
                "Single and batch use the same registration summary action");
            var finalized = false;
            pinPanel.NativeFinished = (exit, pin, _) =>
            {
                Assert(exit == 0 && pin == "001234" && pinPanel.Screen.Text.Contains("Temporary PIN: 001234"),
                    $"Generated PIN is readable in the terminal before handoff (single={single})");
                finalized = true;
                return Task.FromResult<string?>(null);
            };
            var exitCode = await pinPanel.RunAsync(mockExecutable, ["--pin-summary-probe"]).WaitAsync(TimeSpan.FromSeconds(10));
            Assert(exitCode == 0 && finalized && pinPanel.Screen.Text.Length == 0,
                $"Clean setup closes the terminal after finalization without operator input (single={single})");
        }
        var addPasskey = new TerminalPanel("Add a passkey", enrollment: true, addPasskey: true, single: true);
        TerminalOverlay.Content = addPasskey;
        addPasskey.NativeFinished = (_, _, _) => Task.FromResult<string?>(null);
        var addExit = await addPasskey.RunAsync(mockExecutable, ["--pin-summary-probe"]).WaitAsync(TimeSpan.FromSeconds(10));
        Assert(addExit == 0 && addPasskey.GeneratedPin == null && addPasskey.Screen.Text.Length == 0,
            "Adding a passkey with an existing PIN proceeds to the summary without manual dismissal");
        foreach (var (probe, expectedSerial, notice, exitCode) in new[] {
            ("--pin-summary-probe", "12340000", (string?)null, 0), // Missing PIN for the targeted key.
            ("--pin-summary-probe", "00123456", "Check the registration in Entra.", 0),
            ("--exit-probe", "00123456", (string?)null, 7) })
        {
            var review = new TerminalPanel("Setup requiring review", true, captureSerial: expectedSerial);
            TerminalOverlay.Content = review;
            review.NativeFinished = (_, _, _) => Task.FromResult(notice);
            var pending = review.RunAsync(mockExecutable, [probe]);
            var end = DateTime.UtcNow.AddSeconds(10);
            while (review.CompletedExitCode == null && DateTime.UtcNow < end) await Task.Delay(50);
            Assert(review.CompletedExitCode == exitCode && !pending.IsCompleted, "Setup requiring review keeps the terminal open");
            review.DismissCompleted();
            Assert(await pending == exitCode, "Manual dismissal preserves the native result");
        }
        TerminalOverlay.Content = null; TerminalOverlay.Visibility = System.Windows.Visibility.Collapsed;
        var screen = new TerminalScreen(); screen.Feed(output.ToString());
        Assert(screen.Text.Contains("VT_OK"), "Embedded terminal renders native VT output");
    }

    private async Task TestExternalOutcomeAsync(string mockExecutable)
    {
        var result = Path.Combine(Path.GetTempPath(), "yubienroll-test-exit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var host = Path.Combine(AppContext.BaseDirectory, "PasskeyDesk.ConsoleHost.exe");
            using var process = System.Diagnostics.Process.Start(CliRunner.StartInfo(host, ["--result-file", result, mockExecutable, "--exit-probe"]))!;
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(10);
                string recorded = "";
                while (recorded.Length == 0 && DateTime.UtcNow < deadline)
                {
                    // The host creates and writes this file before waiting for Enter.
                    // Existence alone does not mean its write handle has closed.
                    try { if (File.Exists(result)) recorded = File.ReadAllText(result); }
                    catch (IOException) { }
                    if (recorded.Length == 0) await Task.Delay(100);
                }
                Assert(recorded == "7", "External host records the native result before waiting for Enter");
                process.Kill(); await process.WaitForExitAsync();
                Assert(CliRunner.ReadNativeOutcome(result, process.ExitCode) == 7, "Closing the host preserves the recorded native result");
            }
            finally { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } }
        }
        finally
        {
            // Cleanup must not hide an assertion or process failure.
            try { File.Delete(result); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        var terminal = new TerminalPanel("Login completion test", false, true);
        TerminalOverlay.Content = terminal; TerminalOverlay.Visibility = System.Windows.Visibility.Visible;
        try { Assert(await terminal.RunAsync(mockExecutable, ["--version"]).WaitAsync(TimeSpan.FromSeconds(10)) == 0, "Successful embedded login returns without a Done click"); }
        finally { TerminalOverlay.Content = null; TerminalOverlay.Visibility = System.Windows.Visibility.Collapsed; }
    }

    internal async Task RunNativeTerminalCheckAsync(string executable)
    {
        var panel = new TerminalPanel("Native CLI rendering check", false);
        TerminalOverlay.Content = panel; TerminalOverlay.Visibility = System.Windows.Visibility.Visible;
        bool helpRendered = false;
        // A successful CLI command clears its terminal on return. Inspect the final frame before that cleanup.
        panel.NativeFinished = (_, _, _) =>
        {
            helpRendered = panel.Screen.Text.Contains("Usage:");
            CaptureWindow(this, "terminal-native-help.png");
            return Task.FromResult<string?>(null);
        };
        var run = panel.RunAsync(executable, ["--help"]); // No login, configuration mutation or device operation.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (panel.CompletedExitCode == null && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert(panel.CompletedExitCode == 0 && helpRendered, "Actual YubiEnroll help renders inside the published terminal control");
        panel.DismissCompleted();
        Assert(await run == 0, "Native terminal check returns successfully");
        TerminalOverlay.Content = null; TerminalOverlay.Visibility = System.Windows.Visibility.Collapsed;
    }

    private static IEnumerable<T> VisualDescendants<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in VisualDescendants<T>(child)) yield return descendant;
        }
    }

    private sealed class SmokeGraphHandler : System.Net.Http.HttpMessageHandler
    {
        public int Reads, Writes;
        public bool OnlyPhone, Expired;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method != System.Net.Http.HttpMethod.Get) { Writes++; throw new InvalidOperationException("Unexpected write"); }
            Reads++;
            if (Expired) return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
            var json = req.RequestUri!.AbsolutePath switch
            {
                "/v1.0/users" => """{"value":[{"id":"11111111-2222-3333-4444-555555555555","displayName":"Alex Example","userPrincipalName":"alex@example.test"}]}""",
                "/v1.0/users/11111111-2222-3333-4444-555555555555/authentication/fido2Methods" => OnlyPhone ?
                    """{"value":[{"id":"phone-id","displayName":"Phone","model":"Unknown"}]}""" :
                    """{"value":[{"id":"phone-id","displayName":"YubiKey 5C NFC","model":"Microsoft Authenticator - Android"},{"id":"office-id","displayName":"Demo office key","model":"YubiKey 5 Series with NFC","createdDateTime":"2026-04-18T12:00:00Z","lastUsedDateTime":"2026-11-19T09:00:00Z"},{"id":"backup-id","displayName":"Backup","model":"YubiKey Bio Series - FIDO Edition"}]}""",
                _ => throw new InvalidOperationException("Unexpected Graph resource")
            };
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(json) });
        }
    }

    private static async Task TestManagementCallbackAsync()
    {
        // Verify the exact existing Entra callback path against the same Windows HTTP listener prefix MSAL uses.
        var redirect = ManagementSignIn.LoopbackAddress("http://localhost/yubienroll-redirect");
        using var listener = new System.Net.HttpListener();
        listener.Prefixes.Add(redirect.AbsoluteUri + "/"); listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var browser = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { UseProxy = false });
        var pending = listener.GetContextAsync().WaitAsync(timeout.Token);
        var post = browser.PostAsync(redirect, new System.Net.Http.StringContent("synthetic"), timeout.Token);
        var context = await pending;
        context.Response.Close();
        using var accepted = await post;
        Assert(accepted.IsSuccessStatusCode && context.Request.Url?.AbsolutePath == "/yubienroll-redirect",
            "The Windows management sign-in listener accepts the configured redirect path without a trailing slash");
    }

    private static Point Center(FrameworkElement element, Window window) =>
        element.TranslatePoint(new Point(element.ActualWidth / 2, element.ActualHeight / 2), window);

    private static void CaptureWindow(System.Windows.Window window, string file, int dpi = 96)
    {
        // Let the native resize and deferred templates settle before sampling the actual client area.
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        window.UpdateLayout();
        var content = (System.Windows.FrameworkElement)window.Content;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * dpi / 96), (int)Math.Ceiling(content.ActualHeight * dpi / 96), dpi, dpi, System.Windows.Media.PixelFormats.Pbgra32);
        var drawing = new System.Windows.Media.DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            var rect = new System.Windows.Rect(0, 0, content.ActualWidth, content.ActualHeight);
            dc.DrawRectangle(window.Background, null, rect);
            dc.DrawRectangle(new System.Windows.Media.VisualBrush(content) { Stretch = System.Windows.Media.Stretch.Fill }, null, rect);
        }
        bitmap.Render(drawing);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        var folder = Path.Combine(AppContext.BaseDirectory, "visual-checks");
        Directory.CreateDirectory(folder);
        using var stream = File.Create(Path.Combine(folder, file));
        encoder.Save(stream);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetThreadErrorMode(uint mode, out uint previousMode);

    internal static void TraceStartup(string message) =>
        File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "startup-smoke-test.txt"), message + Environment.NewLine);

    private async Task TestManagedDetailViewsAsync(string root)
    {
        const string tenantId = "11111111-2222-3333-4444-555555555555";
        const string clientId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        const string redirect = "http://localhost/cb";
        var entries = new Dictionary<string, Dictionary<string, object?>>
        {
            [@"YubiEnroll\Tenants\Tenant1"] = new() { ["Name"] = "Example tenant", ["TenantId"] = tenantId, ["ClientId"] = clientId, ["RedirectUri"] = redirect },
            [@"YubiEnroll\Profiles\Profile1"] = new() { ["Name"] = "Example profile", ["Reset"] = 0, ["MinPinLength"] = 4,
                ["AlwaysUv"] = 0, ["RequireEa"] = 0, ["ForcePinChange"] = 1, ["RandomPin"] = 1, ["RandomPinLength"] = 6, ["HandoverMessage"] = "Hello {DisplayName}" },
            [@"YubiEnroll\Profiles\Profile2"] = new() { ["Name"] = "Manual PIN", ["Reset"] = 0, ["MinPinLength"] = 4,
                ["AlwaysUv"] = 0, ["RequireEa"] = 0, ["ForcePinChange"] = 1, ["RandomPin"] = 0, ["RandomPinLength"] = 0 },
            [@"AppSettings\Handover"] = new() { ["Enabled"] = 1 }
        };
        var policy = DeskPolicy.Read(k => entries.GetValueOrDefault(k), root, root);
        var path = Path.Combine(root, "managed-details.toml");
        DeskPolicy.Synchronize(policy, () => path);
        var before = File.ReadAllText(path);
        var view = new SettingsWindow(path, _registrationJournal, _activityJournal,
            policy: policy, localPreferences: new AppPreferences(new(root, 30), true, true, false)) { Owner = this };
        view.Show();
        try
        {
            view.TenantList.SelectedIndex = 0;
            Assert(view.EditTenantButton.IsVisible && view.EditTenantButton.IsEnabled && Equals(view.EditTenantButton.Content, "View tenant") &&
                !view.AddTenantButton.IsVisible && !view.RemoveTenantButton.IsVisible, "A managed tenant has a View action");
            var inspectTenant = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.OfType<AddTenantWindow>().Single();
                try
                {
                    Assert(dialog.PolicyBadge.IsVisible && new[] { dialog.TenantName, dialog.TenantId, dialog.ClientId, dialog.RedirectUri }.All(x => x.IsEnabled && x.IsReadOnly) &&
                        dialog.TenantId.Text == tenantId && dialog.ClientId.Text == clientId && dialog.RedirectUri.Text == redirect &&
                        !dialog.SaveButton.IsVisible && !dialog.TrySave(), "Managed tenant details show the policy pill and selectable read-only identifiers");
                    CaptureWindow(dialog, "policy-tenant-view.png");
                }
                finally { dialog.Close(); }
            });
            view.EditTenantButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await inspectTenant.Task;

            view.ProfilesTab.IsSelected = true;
            view.ProfileList.SelectedIndex = 0;
            view.UpdateLayout();
            Assert(view.EditProfileButton.IsVisible && view.EditProfileButton.IsEnabled && Equals(view.EditProfileButton.Content, "View profile") &&
                !view.AddProfileButton.IsVisible && !view.RemoveProfileButton.IsVisible, "A managed profile has a View action");
            Point managedMinimum = default;
            var inspectProfile = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.OfType<ProfileWindow>().Single();
                try
                {
                    Assert(dialog.PolicyBadge.IsVisible && dialog.ProfileName.Text == "Example profile" && dialog.MinimumPinLength.Text == "4" &&
                        new[] { dialog.ProfileName, dialog.MinimumPinLength, dialog.GeneratedPinLength, dialog.MessageText }.All(x => x.IsEnabled && x.IsReadOnly) &&
                        new[] { dialog.ResetProfile, dialog.RandomPin, dialog.ForcePinChange, dialog.AlwaysUv, dialog.EnterpriseAttestation }.All(x => !x.IsEnabled) &&
                        dialog.MessageText.Text == "Hello {DisplayName}" && !dialog.InsertField.IsVisible && !dialog.SaveButton.IsVisible && !dialog.TrySave(),
                        "Managed profile shows its effective settings and policy pill with no write path");
                    dialog.MessagePreview.IsExpanded = true;
                    dialog.UpdateLayout();
                    Assert(dialog.PreviewText.IsVisible && dialog.PreviewText.Text == "Hello Alex Example", "Read-only handover preview can be expanded");
                    managedMinimum = Center(dialog.MinimumPinLength, dialog);
                    CaptureWindow(dialog, "policy-profile-view.png");
                }
                finally { dialog.Close(); }
            });
            view.EditProfileButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await inspectProfile.Task;
            view.ProfileList.SelectedIndex = 1;
            var inspectManual = Dispatcher.InvokeAsync(() =>
            {
                var dialog = OwnedWindows.OfType<ProfileWindow>().Single();
                try
                {
                    dialog.UpdateLayout();
                    Assert(dialog.ProfileName.Text == "Manual PIN" && !dialog.GeneratedLengthFields.IsVisible &&
                        dialog.MinimumPinLength.IsReadOnly && dialog.MinimumPinLength.Text == "4" &&
                        (Center(dialog.MinimumPinLength, dialog) - managedMinimum).Length < 1,
                        "A managed manual-PIN profile keeps the read-only minimum in place");
                }
                finally { dialog.Close(); }
            });
            view.EditProfileButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await inspectManual.Task;
            Assert(!view.Changed && File.ReadAllText(path) == before, "Inspecting managed entries leaves the configuration intact");

            view.AppSettingsTab.IsSelected = true;
            view.UpdateLayout();
            view.RestoreBaseButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(view.RestoreBaseButton.IsVisible && view.LogBase.Text == AppPreferences.DefaultBase, "Use default restores the log base folder");
            CaptureWindow(view, "app-settings-default-folder.png");
        }
        finally { view.Close(); }
    }

    private void CheckHandoverDialog(RegistrationReceiptCard receipt, string expectedBody)
    {
        var dialog = CreateHandoverDialog(receipt) ?? throw new InvalidOperationException("Missing handover dialog.");
        try
        {
            var body = (TextBox)LogicalTreeHelper.FindLogicalNode(dialog, "HandoverBody");
            Assert(body.IsReadOnly && body.Text == expectedBody && receipt.ReceiptCopyHandover.IsEnabled,
                "Handover review uses the registered profile, recipient and generated PIN");
            var copy = (Button)LogicalTreeHelper.FindLogicalNode(dialog, "CopyHandoverMessage");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Clipboard.GetText() == expectedBody, "Copy places exactly the reviewed text on the clipboard");
            Assert(Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing"), "Sensitive handover excludes clipboard history");
            SensitiveClipboard.Clear();
            Assert(!Clipboard.ContainsText(), "Sensitive clipboard can clear its own data");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Clipboard.SetText("replacement");
            SensitiveClipboard.Clear();
            Assert(Clipboard.GetText() == "replacement", "Cleanup preserves external clipboard replacements");
        }
        finally { dialog.Close(); }
    }

    private static void Assert(bool condition, string label)
    {
        TraceStartup((condition ? "PASS: " : "FAIL: ") + label);
        if (!condition) throw new InvalidOperationException("Startup smoke test failed: " + label);
    }
}
