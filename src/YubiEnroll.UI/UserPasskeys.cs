using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Identity.Client;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private sealed record RegistrationList(Provider Tenant, UserCandidate User, IReadOnlyList<RegistrationCard> Rows);
    private sealed record ManagementConnection(Provider Tenant, ManagementGraph Graph);
    private int _manageStep;
    private RegistrationList? _managedList;
    private ManagementConnection? _management;
    private CancellationTokenSource? _managementLogin;

    private void Manage_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || ManagePage.IsVisible) return;
        ShowPage(ManagePage); ManageTenants.SelectedIndex = -1; ResetManagement();
    }

    private void ManageTenant_Changed(object sender, SelectionChangedEventArgs e) => ResetManagement();

    private void EndManagementSession()
    {
        var pending = _managementLogin; _managementLogin = null; pending?.Cancel();
        _management = null;
    }

    private void ResetManagement()
    {
        if (ManageBack == null) return;
        EndManagementSession();
        _manageStep = 0;
        ManageQuery.Clear(); ManageUsers.ItemsSource = null; ManageSearchHint.Text = "";
        ClearManagedList(); RenderManagement();
    }

    private void ClearManagedList()
    {
        _managedMatch = null; ManageSuccess.Text = ""; CheckManagedKey.IsEnabled = false;
        _managedList = null; ManageRows.ItemsSource = null; ManageFeedback.Text = "";
    }

    private void RenderManagement()
    {
        if (ManageBack == null || ManagePage.Visibility != Visibility.Visible) return;
        var connected = _management != null && Equals(_management.Tenant, ManageTenants.SelectedItem);
        RenderProgress(ManageProgress, ["Tenant", "User", "Passkeys"], _manageStep);
        ManageTenantStep.Visibility = Visible(_manageStep == 0);
        ManageUserStep.Visibility = Visible(_manageStep == 1); ManageScroll.Visibility = Visible(_manageStep != 1);
        ManageListStep.Visibility = Visible(_manageStep == 2);
        ManageContext.Text = _batchReviewRow != null && _manageStep == 0
            ? $"Connect to {_batch?.Tenant.Name} to review registrations for {_batchReviewRow.User.UserPrincipalName}."
            : _manageStep == 0 ? "View or remove a user’s YubiKey registrations in Microsoft Entra. No connected key is required." :
            _manageStep == 1 ? $"Tenant · {_management?.Tenant.Name}" :
            $"{_management?.Tenant.Name}  ·  {(ManageUsers.SelectedItem as UserCandidate)?.Label}";
        ManageTenantHint.Text = ManageTenants.Items.Count == 0 ? EmptyTenantGuidance :
            _managementLogin != null ? "Complete sign-in in your browser." :
            connected ? $"Connected to {_management!.Tenant.Name}" : "";
        ManageTenants.IsEnabled = _batchReviewRow == null;
        ManageConnect.Visibility = Visible(_manageStep == 0);
        ManageContinue.Visibility = Visible(_manageStep == 0 && _batchReviewRow == null);
        ManageContinue.IsEnabled = connected && _managementLogin == null;
        ManageConnect.IsEnabled = ManageTenants.SelectedItem is Provider && !connected;
        ManageConnect.Content = _managementLogin != null ? "Cancel sign-in" : connected ? "Connected" : "Connect";
        ManageTitle.Text = _manageStep switch { 0 => "Choose a tenant", 1 => "Choose a user", _ => "Review YubiKey registrations" };
        ManageView.Visibility = Visible(_manageStep == 1);
        ManageView.IsEnabled = connected && ManageUsers.SelectedItem is UserCandidate;
        SetBackAction(ManageBack, _batchReviewRow != null ? "Back to batch" : _manageStep switch { 2 => "Choose another user", 1 => "Choose tenant", _ => null });
    }

    private void ManageContinue_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _manageStep != 0 || _managementLogin != null || _management == null || !Equals(_management.Tenant, ManageTenants.SelectedItem)) return;
        _manageStep = 1; RenderManagement(); ManageQuery.Focus();
    }

    private async void ManageConnect_Click(object sender, RoutedEventArgs e) => await ConnectManagementAsync(ManagementSignIn.ConnectAsync);

    private async Task ConnectManagementAsync(Func<TenantSetup, CancellationToken, Task<ManagementGraph>> signIn)
    {
        if (_busy || !ManagePage.IsVisible || _manageStep != 0 || ManageTenants.SelectedItem is not Provider provider) return;
        if (_managementLogin is { } pending) { pending.Cancel(); return; }
        using var request = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        _managementLogin = request; RenderManagement();
        string? failure = null;
        try
        {
            var snapshot = File.ReadAllText(_configPath);
            ConfigReader.EnsureUnchanged(ConfigReader.Parse(snapshot), provider, null);
            if (_management?.Tenant != provider)
            {
                var graph = await signIn(TenantConfigWriter.Read(snapshot, provider.Name, requirePublicCloud: true).Validate(), request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(request, _managementLogin) || !ManagePage.IsVisible || !Equals(ManageTenants.SelectedItem, provider)) return;
                ConfigReader.EnsureUnchanged(ConfigReader.Read(_configPath), provider, null);
                _management = new(provider, graph);
                Record($"Connected to Entra for passkey management · tenant {provider.Name}.");
            }
        }
        catch (Exception ex) { failure = ManagementError(ex); Record($"Management sign-in did not complete · tenant {provider.Name}.", "Warning"); }
        finally
        {
            if (ReferenceEquals(request, _managementLogin))
            {
                _managementLogin = null;
                if (failure != null) _management = null;
                RenderManagement();
                if (failure != null) ManageTenantHint.Text = failure;
                else ManageContinue.Focus();
            }
        }
        if (failure == null && _batchReviewRow is { } row && _batch?.Tenant == provider &&
            _management is { } session && Current(session) && _manageStep == 0)
        {
            _manageStep = 1;
            ManageUsers.ItemsSource = new[] { row.User };
            ManageUsers.SelectedItem = row.User;
            await ReadManagedListAsync();
        }
    }

    private void ManageBack_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_batchReviewRow != null) { ShowPage(BatchPage); return; }
        if (_manageStep == 0) { ShowPage(OverviewPage); return; }
        if (_manageStep == 1) { ManageQuery.Clear(); ManageUsers.ItemsSource = null; ManageSearchHint.Text = ""; }
        ClearManagedList(); ManageUsers.SelectedItem = null;
        --_manageStep; RenderManagement();
    }

    private void ManageQuery_Changed(object sender, TextChangedEventArgs e)
    {
        if (ManageBack == null) return;
        ManageUsers.ItemsSource = null; ManageSearchHint.Text = ""; ClearManagedList();
    }
    private void ManageUser_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ManageBack == null) return;
        ClearManagedList(); RenderManagement();
    }
    private async void ManageSearch_Click(object sender, RoutedEventArgs e) => await SearchManagedUsersAsync();
    private async void ManageQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await SearchManagedUsersAsync(); }
    }

    private async Task SearchManagedUsersAsync()
    {
        if (_busy || !ManagePage.IsVisible || _manageStep != 1 || _management is not { } session) return;
        ManageUsers.ItemsSource = null; ManageSearchHint.Text = "Searching…";
        var query = ManageQuery.Text.Trim();
        await ManagementOperationAsync(session, "Search tenant users", ManageSearchHint, async ct =>
        {
            var users = await session.Graph.SearchAsync(query, ct);
            if (!Current(session) || _manageStep != 1 || query != ManageQuery.Text.Trim()) return;
            ManageUsers.ItemsSource = users;
            Record($"Management user search completed · tenant {session.Tenant.Name} · {users.Count} result(s).");
            ManageSearchHint.Text = users.Count == 0 ? "No matching users found." : users.Count == ManagementGraph.SearchLimit ?
                $"Showing the first {users.Count} users. Refine your search if needed." : $"{users.Count} found. Select a user to view their passkeys.";
        });
    }

    private async void ManageView_Click(object sender, RoutedEventArgs e) => await ReadManagedListAsync();
    private async Task ReadManagedListAsync()
    {
        if (_busy || _manageStep is not (1 or 2) || _management is not { } session || !Current(session) ||
            ManageUsers.SelectedItem is not UserCandidate user) return;
        _manageStep = 2; ClearManagedList(); RenderManagement(); ManageFeedback.Text = "Loading registrations…";
        await ManagementOperationAsync(session, "Read passkey registrations", ManageFeedback, async ct =>
        {
            var cards = await session.Graph.ListAsync(Guid.Parse(user.Id), ct);
            SetManagedList(session, user, cards);
            Record($"YubiKey registrations read from Entra · tenant {session.Tenant.Name} · user {user.Id}.");
        });
    }

    private bool Current(ManagementConnection session) => ReferenceEquals(_management, session) &&
        Equals(ManageTenants.SelectedItem, session.Tenant) && ManagePage.IsVisible;
    private bool Current(ManagementConnection session, UserCandidate user) => Current(session) &&
        _manageStep == 2 && ManageUsers.SelectedItem is UserCandidate selected && selected.Id == user.Id;

    private void SetManagedList(ManagementConnection session, UserCandidate user, IReadOnlyList<RegistrationCard> cards)
    {
        if (!Current(session, user)) return;
        var hardware = cards.Where(c => c.Credential.IsYubicoHardware).ToArray();
        _managedList = new(session.Tenant, user, hardware);
        _managedMatch = null;
        CheckManagedKey.IsEnabled = hardware.Length > 0;
        ManageRows.ItemsSource = hardware;
        ManageFeedback.Text = hardware.Length == 0 ? "No recognized YubiKey registrations found for this user." :
            $"{hardware.Length} YubiKey {(hardware.Length == 1 ? "registration" : "registrations")} in Entra.";
    }

    private async Task ManagementOperationAsync(ManagementConnection session, string operation, TextBlock feedback, Func<CancellationToken, Task> action)
    {
        string? failure = null;
        bool reconnect = false;
        var ok = await RunWithResultAsync(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            try
            {
                if (!Current(session)) throw new InvalidOperationException("The selected tenant changed. Connect again.");
                ConfigReader.EnsureUnchanged(ConfigReader.Read(_configPath), session.Tenant, null);
                await action(timeout.Token);
            }
            catch (Exception ex)
            {
                reconnect = ex is MsalUiRequiredException or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
                failure = ManagementError(ex);

                throw new InvalidOperationException(failure);
            }
        }, operation, false);
        if (!ok && Current(session))
        {
            if (reconnect) { ResetManagement(); ManageTenantHint.Text = failure; }
            else { ClearManagedList(); feedback.Text = failure ?? "Refresh and try again."; }
        }
    }

    private static string ManagementError(Exception ex) => ex switch
    {
        MsalUiRequiredException or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "Your session requires a new sign-in. Connect again.",
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "Access denied. Check the delegated Graph permissions and your active Entra role.",
        MsalException { ErrorCode: "authentication_canceled" } => "Sign-in cancelled. Select Connect to try again.",
        OperationCanceledException => "The request was cancelled or timed out.",
        MsalException auth => $"Microsoft sign-in did not complete ({auth.ErrorCode}). Check the sign-in result in your browser.",
        InvalidOperationException or InvalidDataException or ArgumentException => ex.Message,
        _ => "Could not read the selected configuration or reach Microsoft Graph. Check your connection and try again."
    };

    private sealed record KeyMatch(RegistrationList List, ResetKey Key, int Generation, Dictionary<string, LocalPasskey> Matches);
    private KeyMatch? _managedMatch;

    private void ClearManagedMatches()
    {
        if (_managedMatch == null) return;
        _managedMatch = null;
        ManageRows.ItemsSource = _managedList?.Rows;
        ManageFeedback.Text = "The key connection changed. Check the connected YubiKey again to see matches.";
    }

    internal static void CopyRegistrationId(Window owner, string id)
    {
        try { Clipboard.SetText(id); }
        catch (System.Runtime.InteropServices.ExternalException) { MessageBox.Show(owner, "Clipboard busy. Try again.", "Copy ID"); }
    }
    private void CopyRegistrationId_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id }) CopyRegistrationId(this, id);
    }

    private async void CheckManagedKey_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _managedList is not { } list || _management is not { } session || !Current(session, list.User)) return;
        ManageSuccess.Text = "";
        await RefreshOverviewAsync();
        if (!ReferenceEquals(list, _managedList) || !Current(session, list.User)) return;
        var generation = _deviceGeneration;
        var candidates = _knownKeys.Where(CanReadLocal).ToArray();
        if (candidates.Length == 0)
        {
            ManageFeedback.Text = "Connect a YubiKey with a FIDO PIN by USB or NFC, then check again.";
            return;
        }
        var dialog = ReviewWindow("Check connected YubiKey", 520);
        dialog.MinHeight = 0;
        dialog.SizeToContent = SizeToContent.Height;
        dialog.ResizeMode = ResizeMode.NoResize;
        var body = new StackPanel { Margin = new Thickness(24) };
        dialog.Content = body;
        body.Children.Add(ReviewText("Choose a YubiKey to compare with this user’s registrations.", 16));
        var keys = new ComboBox { ItemsSource = candidates, DisplayMemberPath = "Label", SelectedIndex = candidates.Length == 1 ? 0 : -1 };
        body.Children.Add(keys);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,16,0,0) };
        body.Children.Add(actions);
        actions.Children.Add(new Button { IsCancel = true, Content = "Cancel" });
        var next = new Button { Content = "Continue", IsEnabled = keys.SelectedIndex >= 0, Style = (Style)FindResource("PrimaryButton") };
        keys.SelectionChanged += (_, _) => next.IsEnabled = keys.SelectedIndex >= 0;
        next.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(next);
        bool Valid() => generation == _deviceGeneration && !_inventoryDirty && ReferenceEquals(list, _managedList) && Current(session, list.User);
        if (dialog.ShowDialog() != true || keys.SelectedItem is not KeyStatus choice || !Valid()) return;
        var pin = RequestLocalPin(choice.Key, null);
        if (pin == null || !Valid()) return;
        ManageFeedback.Text = "Checking the connected YubiKey…";
        await RunWithResultAsync(async () =>
        {
            IReadOnlyList<LocalPasskey> rows;
            try { rows = await RunLocalTool(choice.Key, pin, null); }
            catch (Exception ex)
            {
                ManageFeedback.Text = ex is InvalidOperationException or ArgumentException ? ex.Message : "Could not check the connected YubiKey.";
                return;
            }
            if (!Valid()) { ManageFeedback.Text = "The key changed. Check the connected YubiKey again."; return; }
            var matches = new Dictionary<string, LocalPasskey>(StringComparer.Ordinal);
            foreach (var card in list.Rows)
                if (rows.FirstOrDefault(card.Matches) is { } local) matches[card.Id] = local;
            _managedMatch = new(list, choice.Key, generation, matches);
            ManageRows.ItemsSource = list.Rows.Select(card => matches.ContainsKey(card.Id) ? card with { MatchedSerial = choice.Key.Serial } : card).ToArray();
            ManageFeedback.Text = matches.Count == 0 ? $"No exact match found on YubiKey {choice.Key.Serial}." :
                $"{matches.Count} matching registration(s) on YubiKey {choice.Key.Serial}.";
            Record($"Connected YubiKey checked · serial {choice.Key.Serial} · {matches.Count} match(es).");
        }, "Check connected YubiKey", false);
    }

    private async void ManageRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { DataContext: RegistrationCard card } || _management is not { } session ||
            _managedList is not { } list || !list.Rows.Any(r => r.Credential == card.Credential) || !Current(session, list.User)) return;
        ManageSuccess.Text = "";
        var match = _managedMatch;
        bool KeyCurrent() => match != null && ReferenceEquals(list, match.List) && match.Generation == _deviceGeneration &&
            !_inventoryDirty && _knownKeys.Any(k => k.Key == match.Key) && Current(session, list.User);
        var local = KeyCurrent() ? match!.Matches.GetValueOrDefault(card.Id) : null;
        var dialog = new RemoveRegistrationWindow(this, list.Tenant, list.User, card.Credential, card.DateLine, local == null ? null : match!.Key);
        string? pin = null;
        try
        {
            if (dialog.ShowDialog() != true)
            { Record($"Entra registration removal cancelled · tenant {list.Tenant.Name} · user {list.User.Id}."); return; }
            if (dialog.RemoveLocal.IsChecked == true)
            {
                if (local == null || !KeyCurrent() || !ReferenceEquals(match, _managedMatch) || !card.Matches(local))
                { ManageFeedback.Text = "The key changed. Nothing was removed."; return; }
                pin = dialog.ConfirmPin.Password;
            }
        }
        finally { dialog.ConfirmPin.Clear(); }
        if (_busy || !ReferenceEquals(_managedList, list) || !Current(session, list.User)) return;
        ClearManagedList();
        ManageFeedback.Text = pin == null ? "Removing the selected registration…" : "Verifying the connected YubiKey…";
        ManageRefreshProgress.Visibility = Visibility.Visible;
        try
        {
            await ManagementOperationAsync(session, "Remove passkey registration", ManageFeedback, async ct =>
            {
                if (pin != null)
                {
                    if (!KeyCurrent() || !(await RunLocalTool(match!.Key, pin, null)).Contains(local!) || !KeyCurrent())
                        throw new InvalidOperationException("The key or passkey changed. Nothing was removed.");
                    ManageFeedback.Text = "Removing the selected registration…";
                }
                IReadOnlyList<RegistrationCard> updated;
                try
                {
                    updated = await session.Graph.RemoveAsync(Guid.Parse(list.User.Id), card.Credential, ct,
                        () => ManageFeedback.Text = "Refreshing registrations from Entra…",
                        () => Current(session, list.User) && (pin == null || KeyCurrent()));
                }
                catch
                {
                    Record($"Entra removal could not be verified · tenant {list.Tenant.Name} · user {list.User.Id}. Refresh to check.", "Warning");
                    throw;
                }
                Record($"Passkey registration removed from Entra · tenant {list.Tenant.Name} · user {list.User.Id}.");
                string result = $"Removed “{card.Name}” from Entra for {list.User.Label}.";
                string warning = "";
                if (pin != null)
                {
                    try
                    {
                        ManageFeedback.Text = "Removing the matched passkey from the YubiKey…";
                        if (!KeyCurrent() || (await RunLocalTool(match!.Key, pin, local!)).Any(card.Matches) || !KeyCurrent())
                            throw new InvalidOperationException();
                        result += $" Also removed the passkey from YubiKey {match.Key.Serial}.";
                        Record($"Passkey removed from YubiKey · serial {match.Key.Serial}.");
                    }
                    catch
                    {
                        warning = $" Local removal could not be verified. Check YubiKey {match!.Key.Serial} before retrying.";
                        Record($"On-key removal unverified after Entra removal · serial {match.Key.Serial}.", "Warning");
                    }
                }
                else result += " The YubiKey is unchanged.";
                if (!Current(session, list.User)) return;
                SetManagedList(session, list.User, updated);
                ManageSuccess.Text = result;
                ManageFeedback.Text += warning;
            });
        }
        finally { pin = null; ManageRefreshProgress.Visibility = Visibility.Collapsed; }
    }
}
