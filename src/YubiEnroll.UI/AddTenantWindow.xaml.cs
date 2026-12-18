using System.IO;
using System.Windows;
using System.Windows.Controls;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class AddTenantWindow : Window
{
    private readonly ConfigSnapshot _snapshot;
    private readonly string? _editName;
    private readonly bool _readOnly;
    public string? SavedTenantName { get; private set; }
    public string? BackupPath { get; private set; }

    public AddTenantWindow(ConfigSnapshot snapshot, string? editName = null, bool readOnly = false)
    {
        _snapshot = snapshot;
        _editName = editName;
        _readOnly = readOnly;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);

        if (editName != null)
        {
            var tenant = TenantConfigWriter.Read(snapshot.Text ?? "", editName);
            Heading.Text = "Edit Microsoft Entra tenant";
            Title = Heading.Text;
            TenantName.Text = tenant.Name;
            TenantId.Text = tenant.TenantId;
            ClientId.Text = tenant.ClientId;
            RedirectUri.Text = tenant.RedirectUri;
        }
        if (_readOnly)
        {
            Title = Heading.Text = "View Microsoft Entra tenant";
            Introduction.Text = "Your organization manages these tenant settings.";
            PolicyBadge.Visibility = Visibility.Visible;
            foreach (var field in new[] { TenantName, TenantId, ClientId, RedirectUri }) field.IsReadOnly = true;
            SaveButton.Visibility = SaveHelp.Visibility = Visibility.Collapsed;
            DismissButton.Content = "Close";
        }
    }

    private void OpenSetupGuide(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { ValidationText.Text = "Open in your browser: " + e.Uri.AbsoluteUri; }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => TrySave();

    internal bool TrySave()
    {
        if (_readOnly) return false;
        try
        {
            var setup = new TenantSetup(TenantName.Text, TenantId.Text, ClientId.Text, RedirectUri.Text, "", false).Validate();
            BackupPath = TenantConfigWriter.Save(_snapshot, setup, _editName);
            SavedTenantName = setup.Name;
            DialogResult = true;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            ValidationText.Text = ex.Message;
        }
        catch (UnauthorizedAccessException) { ValidationText.Text = "No write access to the configuration. Check the Windows account and folder permissions."; }
        catch (IOException) { ValidationText.Text = "Could not save the configuration. Check folder access and close other apps using the configuration file, then reopen this window."; }
        return false;
    }
}
