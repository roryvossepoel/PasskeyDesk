using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private async Task TestBatchPageAsync()
    {
        var e = new RoutedEventArgs();
        var previousPreferences = _localPreferences;
        _localPreferences = new(new(System.IO.Path.GetTempPath(), 30), true, true, false, AllowHandoverMessages: true);
        _addPasskey = false; _enrollStep = 0;
        ShowPage(PreparePage);
        BatchOpen_Click(this, e);
        UpdateLayout();
        Assert(BatchTenant.SelectedItem == null && !BatchConnect.IsEnabled && !BatchToProfile.IsEnabled, "New batch requires explicit tenant selection");
        var expectedRight = WorkPanel.ActualWidth - 28;
        var expectedBottom = WorkPanel.ActualHeight - 16;
        foreach (var statusMessage in new[] { "", "Checking connected keys…" })
        {
            StatusText.Text = statusMessage; UpdateLayout();
            var corner = BatchToProfile.TranslatePoint(new Point(BatchToProfile.ActualWidth, BatchToProfile.ActualHeight), WorkPanel);
            Assert(Math.Abs(corner.X - expectedRight) <= 1 && Math.Abs(corner.Y - expectedBottom) <= 1,
                "The primary action stays anchored with both empty and populated status text");
        }
        StatusText.Text = "";
        BatchTenant.SelectedItem = _config!.Providers.Single();
        _connectedProvider = SelectedProvider; UpdateSummary(); BatchToProfile_Click(this,e);
        UpdateLayout();
        Assert(_batchStage == BatchStage.Profile && BatchProfileStep.IsVisible, $"Profile is a separate step after tenant connection (stage={_batchStage}, page={BatchPage.IsVisible}, profile={BatchProfileStep.Visibility}, signedIn={BatchSignedIn}, busy={_busy})");
        BatchProfile.SelectedValue = _config!.Profiles.Single(p => p.Name == "standard");
        Assert(BatchToUsers.IsEnabled && BatchProfile.SelectedItem is ProfileChoice { Pills.Count: > 0, Compatible: true }, "Batch setup accepts the test profile with FIDO reset before selecting a key");
        BatchProfile.SelectedValue = _config.Profiles.Single(p => p.Name == "Second profile");
        _connectedProvider = SelectedProvider;
        UpdateSummary(); BatchToUsers_Click(this, e);
        var a = new UserCandidate("aaaaaaaa-1111-2222-3333-444444444444", "") { DisplayName = "Alex Example", UserPrincipalName = "alex@example.test" };
        var b = new UserCandidate("bbbbbbbb-1111-2222-3333-444444444444", "") { DisplayName = "Robin Example", UserPrincipalName = "robin@example.test" };
        Task<IReadOnlyList<UserCandidate>> Lookup(Provider _, string upn) => Task.FromResult<IReadOnlyList<UserCandidate>>([a, b]);
        BatchText.Text = a.UserPrincipalName + "\n" + a.UserPrincipalName;
        await ValidateBatchAsync((_, _) => Task.CompletedTask, Lookup);
        Assert(_batchStage == BatchStage.Users && BatchProblems.Text.Contains("duplicate"), "Duplicate input blocks review until corrected");
        BatchText.Text += "\nunknown@example.test\ninvalid";
        await ValidateBatchAsync((_, _) => Task.CompletedTask, Lookup);
        BatchText.Text = a.UserPrincipalName + "\n\nunknown@example.test\ninvalid";
        Assert(_invalidBatchLines.SetEquals([3,4]), "Erasing a duplicate preserves the remaining issues");
        BatchText.Text = a.UserPrincipalName + "\nunknown@example.test\ninvalid";
        Assert(_invalidBatchLines.SetEquals([2,3]), "Deleting the line renumbers the remaining issues");
        BatchText.Text = a.UserPrincipalName + "\n" + b.UserPrincipalName;
        var configuredPolicy = _batchPolicy!;
        _batchPolicy = configuredPolicy with { Reset = true };
        await ValidateBatchAsync((_, _) => Task.CompletedTask, Lookup);
        CaptureWindow(this, "batch-review-reset.png");
        Assert(BatchResetNotice.IsVisible && Equals(BatchResetNotice.Tag, "Warning") &&
            ReferenceEquals(BatchResetNotice.Style, ReviewNotice.Style), "Resetting batch uses the single-registration warning style");
        BatchBack_Click(this, e);
        _batchPolicy = configuredPolicy;
        await ValidateBatchAsync((_, _) => Task.CompletedTask, Lookup);
        Assert(BatchResetNotice.IsVisible == (configuredPolicy.Reset == true), "Review follows the current profile reset setting");
        Assert(_batchStage == BatchStage.Review && BatchReviewUsers.Items.Count == 2, "Batch review lists exactly the two verified people");
        Assert(BatchReviewCount.Text.StartsWith("2 verified recipients.") && RecipientNoun(1) == "recipient",
            "Batch wording follows the actual recipient count");
        CaptureWindow(this, "batch-review.png");
        var review = ResetRegistrationDialog(SelectedProvider, new ResetKey("12345678", "YubiKey 5 NFC"), a);
        try
        {
            review.Show();
            CaptureWindow(review, "reset-registration.png");
            var values = VisualDescendants<TextBlock>(review).Select(t => t.Text).ToArray();
            Assert(new[] { "Tenant", SelectedProvider.Name, "Tenant ID", SelectedProvider.TenantId, "User", a.DisplayName,
                "UPN", a.UserPrincipalName }.All(values.Contains), "Reset confirmation separates all four account fields");
        }
        finally { review.Close(); }
        BatchStart_Click(this, e);
        var batch = _batch ?? throw new Exception("Batch did not start");
        var key = new ResetKey("12345678", "YubiKey 5C NFC (5.7.1)");
        var status = new KeyStatus(key, FidoPinState.NotSet, new FidoCapabilities(key.Serial, "5.7.1", true, true, true, true, false, false, 4, 63, false, true, false));
        ApplyInventory([status], 0);
        Assert(BatchKeyHint.Text == "Select a YubiKey to continue." && !BatchRegister.IsEnabled,
            "Detected keys need selection instead of another connection");
        BatchKeys.SelectedValue = status; UpdateLayout();
        Assert(BatchRegister.IsEnabled && BatchKeyHint.Text.Contains(a.UserPrincipalName) && BatchKeyHint.Text.Contains(key.Serial),
            "Issuance binds the visible serial and UPN before the operator can register");
        var incompatible = status with { Key = key with { Serial = "321" }, Capabilities = null };
        ApplyInventory([incompatible], 0);
        Assert(BatchKeys.Items.OfType<BatchKeyChoice>().Single() is { Eligible: false, Problem.Length: > 0 } &&
            !BatchRegister.IsEnabled, "An incompatible key explains the profile problem before selection");
        ApplyInventory([status], 0);
        BatchKeys.SelectedValue = status;
        CaptureWindow(this, "batch-issue.png");
        // Exercise the real queue, handoff and device-change handlers without a native write or tenant.
        var preferences = _registrationJournal.Preferences;
        _registrationJournal.Configure(true, preferences.Directory, false, preferences.RetentionDays);
        batch.Start(a, key, status.Pin, _batchPolicy! with { RandomPin = true });
        var attempt = BeginRegistrationRecord(batch.Tenant, a, key, _batchPolicy!, key.RegistrationName)!;
        batch.Complete(0, "004815");
        Assert(CompleteRegistrationRecord(attempt, 0) && _registrationJournal.Read()
            .Single(record => record.AttemptId == attempt.Record.AttemptId).GeneratedPin == null,
            "The journal omits the PIN when PIN logging is off");
        RenderBatch();
        Assert(BatchHandoff.IsVisible && !BatchRegister.IsVisible && VisualDescendants<TextBlock>(BatchReceipt.ReceiptDetails).Any(text => text.Text.Contains(key.Serial)), "Handoff stays on the completed recipient");
        UpdateLayout();
        CheckHandoverDialog(BatchReceipt, "Hello Alex Example / 004815");
        var handover = CreateHandoverDialog(BatchReceipt)!;
        try
        {
            handover.Show(); handover.UpdateLayout();
            var copy = (Button)LogicalTreeHelper.FindLogicalNode(handover, "CopyHandoverMessage");
            var countdown = (StackPanel)LogicalTreeHelper.FindLogicalNode(handover, "ClipboardCountdown");
            var start = copy.TranslatePoint(new Point(), handover);
            var width = copy.ActualWidth;
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CaptureWindow(handover, "handover-countdown.png");
            Assert(countdown.IsVisible && countdown.TranslatePoint(new Point(countdown.ActualWidth, 0), handover).X <= start.X &&
                !VisualDescendants<StackPanel>(WorkPanel).Any(p => p.Name == "ClipboardCountdown"),
                "A single countdown is shown left of the copy button in the handover dialog");
            Assert(Equals(copy.Content, "Copied") && width == copy.ActualWidth && start == copy.TranslatePoint(new Point(), handover),
                "Copy feedback does not move or resize the button");
        }
        finally { handover.Close(); }
        await Task.Delay(500);
        Assert(Clipboard.GetText() == "Hello Alex Example / 004815", "Closing the dialog keeps the clipboard available during the countdown");
        await Task.Delay(10300);
        Assert(!Clipboard.ContainsText(), "The protected clipboard clears automatically after ten seconds");
        var handoffValue = BatchReceipt.ReceiptPin;
        Assert(handoffValue.IsVisible && handoffValue.Text == "••••••", "The current recipient's handoff PIN starts masked");
        BatchReceipt.RevealPin.IsChecked = true;
        Assert(handoffValue.Text == "004815", "The handoff button reveals the current recipient's PIN");
        BatchNext_Click(this, e);
        Assert(!BatchReceipt.IsVisible && handoffValue.Text == "", "The next recipient cannot see the previous PIN");
        Assert(!BatchRegister.IsEnabled && BatchRecipient.Text == b.DisplayName && BatchKeys.SelectedItem == null && BatchKeys.Items.OfType<BatchKeyChoice>().Single() is { Eligible: false, Previous.Status: IssueStatus.Registered },
            "Leaving the first key on the reader cannot register it for the next person");
        CaptureWindow(this, "batch-used-key.png");
        var alreadyIssuedNotice = VisualDescendants<Border>(BatchKeys).FirstOrDefault(b => b.Name == "UsedKey" && b.IsVisible);
        Assert(alreadyIssuedNotice != null && alreadyIssuedNotice.BorderThickness.Left == 1 &&
            alreadyIssuedNotice.Background is System.Windows.Media.SolidColorBrush { Color: var fillColor } &&
            fillColor == System.Windows.Media.Colors.White &&
            alreadyIssuedNotice.BorderBrush is System.Windows.Media.SolidColorBrush { Color: var borderColor } &&
            borderColor == System.Windows.Media.Color.FromRgb(218, 175, 106),
            "An already issued YubiKey is a white warning card with a thin amber outline, not a yellow filled block");
        Assert(!BatchKeyHint.IsVisible && VisualDescendants<Grid>(BatchKeys).Any(g => g.Name == "ChoiceIndicator" && !g.IsVisible),
            "An already issued key has one warning and no selection indicator");
        var second = status with { Key = key with { Serial = "98765432", Reader = "Test NFC 0" }, Capabilities = status.Capabilities! with { Serial = "98765432", IsNfc = true } };
        ApplyInventory([status, second], 0); BatchKeys.SelectedValue = second;
        Assert(!BatchRegister.IsEnabled, "An issued USB key still connected blocks the next NFC target");
        ApplyInventory([second], 0); BatchKeys.SelectedValue = second;
        Assert(!StatusText.Text.Contains("Target unavailable") && BatchRegister.IsEnabled, "Removing the issued key unlocks the new serial for the next recipient");
        BatchSkip_Click(this, e);
        Assert(_batchStage == BatchStage.Results && BatchRows.Items.Count == 2 && BatchSkipped.Text == "1 Skipped" &&
            BatchRegistered.Text == "1 Registered" && BatchCheckRequired.Text == "0 Check required" &&
            BatchRows.CanUserResizeColumns && BatchRows.Columns.All(column => column.CanUserResize),
            "Results distinguish an issued YubiKey from a skipped user");
        UpdateLayout();
        Button[] HandoverActions() => VisualDescendants<Button>(BatchRows)
            .Where(button => button.Name == "ResultHandover" && button.IsVisible).ToArray();
        var handoverAction = HandoverActions().Single();
        Assert(handoverAction.Content is System.Windows.Shapes.Path && Equals(handoverAction.ToolTip, "View handover message") &&
            System.Windows.Automation.AutomationProperties.GetName(handoverAction).Contains(a.UserPrincipalName),
            "The handover icon has a tooltip and a recipient-specific accessible name");
        Assert(ReferenceEquals(handoverAction.DataContext, batch.Rows[0]) &&
            CreateHandoverDialog(new Button { DataContext = batch.Rows[1] }) == null,
            "Only the registered recipient has a handover action");
        var eye = VisualDescendants<ToggleButton>(BatchRows).Single(button => button.Name == "Reveal" && button.IsVisible);
        var value = VisualDescendants<TextBlock>(BatchRows).Single(text => text.Name == "PinValue" && text.IsVisible);
        Assert(value.Text == "••••••" && ReferenceEquals(eye.DataContext, batch.Rows[0]), "The verified session PIN is masked in batch results with PIN logging off");
        eye.IsChecked = true;
        UpdateLayout();
        Assert(value.Text == "004815" && BatchResultPinNotice.IsVisible,
            "The PIN remains available for handoff with a notice to record or export it before leaving");
        bool? ChooseExport(bool optIn = false)
        {
            bool? initial = null;
            bool warningVisible = false;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var dialog = OwnedWindows.Cast<Window>().Single(window => window.Title == "Export batch results");
                var choice = VisualDescendants<CheckBox>(dialog).Single();
                initial = choice.IsChecked;
                if (optIn) choice.IsChecked = true;
                warningVisible = VisualDescendants<TextBlock>(dialog).Any(t => t.Text.Contains("can read the exported PINs"));
                dialog.DialogResult = true;
            }));
            var include = ChoosePinExport("Export batch results");
            Assert(initial == false && warningVisible == optIn, "Each export starts without PINs and warns on explicit opt-in");
            return include;
        }
        Assert(ChooseExport() == false && !batch.Csv(";").Contains("004815") &&
            ChooseExport(optIn: true) == true && batch.Csv(";", true).Contains("004815") && ChooseExport() == false,
            "An explicit PIN export does not enable PINs for the next export, even with journal PIN logging off");
        BatchSearch.Text = "  ROBIN ";
        UpdateLayout();
        Assert(eye.IsChecked == false && BatchRows.Items.Count == 1 && ReferenceEquals(BatchRows.Items[0], batch.Rows[1]) &&
            BatchRegistered.Text == "1 Registered" && HandoverActions().Length == 0,
            "Filtering masks the PIN and preserves full-batch totals");
        BatchResultStatus.SelectedIndex = 1;
        Assert(BatchRows.Items.Count == 0 && !BatchExport.IsEnabled, "An empty combined filter prevents export");
        BatchSearch.Text = "123456";
        Assert(BatchRows.Items.Count == 1 && ReferenceEquals(BatchRows.Items[0], batch.Rows[0]) && BatchExport.IsEnabled,
            "Serial search selects the matching registered row");
        BatchResultStatus.SelectedIndex = 0;
        BatchSearch.Clear();
        // A contextual Entra review must preserve other recipients' PINs.
        var reviewBatch = new EnrollmentBatch(batch.Tenant, batch.Profile, [a, b]);
        reviewBatch.Start(a, key, status.Pin, _batchPolicy! with { RandomPin = true });
        reviewBatch.Complete(0, "004815"); reviewBatch.Advance();
        reviewBatch.Start(b, second.Key, status.Pin, _batchPolicy!);
        reviewBatch.Complete(null, reason: "The selected YubiKey could not be verified after the NFC reset.");
        _batch = reviewBatch; Stage(BatchStage.Issue);
        BatchReviewEntra_Click(BatchHandoffReview, e);
        Assert(ManagePage.IsVisible && Equals(ManageTenants.SelectedItem, batch.Tenant) &&
            _batchReviewRow?.User == b && ManageContext.Text.Contains(b.UserPrincipalName),
            "Check required opens the reviewed tenant and recipient");
        ManageBack_Click(this, e);
        Assert(BatchPage.IsVisible && ReferenceEquals(_batch, reviewBatch) && BatchInstructions.Text.Contains("NFC reset") &&
            reviewBatch.Rows[0].GeneratedPin == "004815", "Returning to the batch preserves its queue and session PINs");
        BatchNext_Click(this, e);
        BatchResultStatus.SelectedIndex = 2;
        UpdateLayout();
        Assert(BatchCheckRequired.Text == "1 Check required" && BatchRows.Items.Count == 1 &&
            HandoverActions().Length == 0 && CreateHandoverDialog(new Button { DataContext = reviewBatch.Rows[1] }) == null,
            "Check required rows can be isolated and cannot generate a handover");
        BatchResultStatus.SelectedIndex = 0;
        var issuedBatch = new EnrollmentBatch(batch.Tenant, batch.Profile, [a, b]);
        issuedBatch.Start(a, key, status.Pin, _batchPolicy!);
        issuedBatch.Complete(0, "004815");
        issuedBatch.Advance();
        issuedBatch.Start(b, second.Key, status.Pin, _batchPolicy!);
        issuedBatch.Complete(0, "006729");
        _batch = issuedBatch;
        var issuedProfile = _batchPolicy!;
        _batchPolicy = issuedProfile with { HandoverMessage = "{UserPrincipalName} / {SerialNumber} / {Pin}" };
        Stage(BatchStage.Issue);
        CheckHandoverDialog(BatchReceipt, $"{b.UserPrincipalName} / {second.Key.Serial} / 006729");
        BatchNext_Click(this, e);
        UpdateLayout();
        CaptureWindow(this, "batch-results.png");
        Assert(HandoverActions().Length == 2 && BatchAgain.IsVisible, "Each issued key offers a message at the end of the batch");
        if (BatchRows.ActualWidth >= 668)
        {
            var messageButton = HandoverActions().First();
            var right = messageButton.TranslatePoint(new Point(messageButton.ActualWidth, 0), BatchRows).X;
            var scroll = VisualDescendants<ScrollViewer>(BatchRows).First().ScrollableWidth;
            var serial = VisualDescendants<TextBlock>(BatchRows).First(text => text.Text == second.Key.Serial);
            Assert(right <= BatchRows.ActualWidth && scroll < 1 && serial.ActualHeight <= 26,
                $"The full handover action fits alongside the serial and PIN at the default column widths " +
                $"(right {right}, grid {BatchRows.ActualWidth}, scroll {scroll}, serial height {serial.ActualHeight})");
        }
        BatchSearch.Text = b.UserPrincipalName.ToUpperInvariant();
        UpdateLayout();
        var selected = HandoverActions().Single();
        var message = CreateHandoverDialog(selected) ?? throw new Exception("Missing filtered handover");
        try
        {
            var body = (TextBox)LogicalTreeHelper.FindLogicalNode(message, "HandoverBody");
            Assert(body.Text == $"{b.UserPrincipalName} / {second.Key.Serial} / 006729",
                "The filtered row reopens its own handover with the session PIN even when logging is off");
        }
        finally { message.Close(); }
        _localPreferences = _localPreferences! with { AllowHandoverMessages = false };
        RenderBatch();
        Assert(BatchHandoverColumn.Visibility == Visibility.Collapsed && CreateHandoverDialog(selected) == null,
            "Disabling handovers hides and blocks result messages");
        _localPreferences = _localPreferences with { AllowHandoverMessages = true };
        _batchPolicy = issuedProfile with { HandoverMessage = "" };
        RenderBatch();
        Assert(BatchHandoverColumn.Visibility == Visibility.Collapsed && CreateHandoverDialog(selected) == null,
            "An empty profile template cannot generate result messages");
        _batchPolicy = issuedProfile;
        BatchResultStatus.SelectedIndex = 1;
        BatchAgain.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(_batchStage == BatchStage.Users && Equals(BatchTenant.SelectedItem, issuedBatch.Tenant) &&
            Equals(BatchProfile.SelectedValue, issuedBatch.Profile) && BatchSignedIn && _batchPolicy == issuedProfile,
            "Another batch retains the signed-in tenant and selected profile");
        Assert(_batch == null && _verified.Count == 0 && BatchText.Text == "" && !BatchText.CanUndo && !BatchSearch.CanUndo && BatchRows.Items.Count == 0 &&
            BatchReviewUsers.Items.Count == 0 && BatchKeys.SelectedItem == null && BatchSearch.Text == "" &&
            BatchResultStatus.SelectedIndex == 0 && issuedBatch.Rows.All(r => r.GeneratedPin == null) &&
            CreateHandoverDialog(selected) == null, "Another batch clears recipients, keys, filters and session PINs");
        reviewBatch.ClearPins(); _batch = batch; Stage(BatchStage.Results);
        _connectedProvider = null;
        BatchAgain_Click(this, e);
        Assert(_batchStage == BatchStage.Setup && !BatchToProfile.IsEnabled && Equals(BatchTenant.SelectedItem, batch.Tenant),
            "Another batch requires reconnection when the session is unavailable");
        _batch = batch; Stage(BatchStage.Results);
        BatchOpen_Click(this, e);
        Assert(batch.Rows.All(row => row.GeneratedPin == null), "Navigation discards all PINs in the previous batch");
        Assert(_batch == null && _batchStage == BatchStage.Setup && BatchTenant.SelectedIndex == -1 && BatchText.Text == "",
            "Starting from the menu clears the completed batch");
        _registrationJournal.Configure(preferences.Enabled, preferences.Directory, preferences.SaveGeneratedPin, preferences.RetentionDays);
        _connectedProvider = null;
        BatchRows.ItemsSource = null; BatchReviewUsers.ItemsSource = null; BatchText.Clear();
        _localPreferences = previousPreferences;
        ShowPage(OverviewPage); BeginNextKey();
    }
}
