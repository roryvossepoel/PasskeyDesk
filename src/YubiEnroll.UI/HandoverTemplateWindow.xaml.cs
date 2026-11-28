using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class HandoverTemplateWindow : Window
{
    internal string MessageText => Editor.Text;

    private readonly Action<string> _saveTemplate;

    internal HandoverTemplateWindow(string template, Action<string> saveTemplate)
    {
        _saveTemplate = saveTemplate;
        InitializeComponent();
        Editor.Text = template;
        var fields = new ContextMenu { PlacementTarget = InsertField, Placement = PlacementMode.Bottom, FontSize = 15 };
        foreach (var (label, token) in new[] {
            ("Display name", "{DisplayName}"), ("Sign-in name (UPN)", "{UserPrincipalName}"),
            ("Serial number", "{SerialNumber}"), ("PIN label", "{PinLabel}"),
            ("PIN", "{Pin}"), ("PIN change instruction", "{PinChangeInstruction}") })
        {
            var item = new MenuItem { Header = label, ToolTip = token };
            item.Click += (_, _) => InsertToken(token);
            fields.Items.Add(item);
        }
        InsertField.ContextMenu = fields;
        ExampleProfile.SelectionChanged += (_, _) => RefreshPreview();
        Editor.TextChanged += (_, _) => RefreshPreview();
        RefreshPreview();
    }

    private void InsertToken(string token)
    {
        if (Editor.Text.Length - Editor.SelectionLength + token.Length > Editor.MaxLength) return;
        var start = Editor.SelectionStart;
        Editor.SelectedText = token;
        Editor.Focus();
        Editor.Select(start + token.Length, 0);
    }

    private void RefreshPreview()
    {
        Preview.Text = HandoverMessage.Format(MessageText, "Alex Example", "alex@example.test", "12345678", "012345", ExampleProfile.SelectedIndex == 0);
        Save.IsEnabled = !string.IsNullOrWhiteSpace(MessageText);
    }

    private void Insert_Click(object sender, RoutedEventArgs e) => InsertField.ContextMenu.IsOpen = true;
    private void Restore_Click(object sender, RoutedEventArgs e) => Editor.Text = HandoverMessage.Default;
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try { _saveTemplate(MessageText); DialogResult = true; }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        { MessageBox.Show(this, "Could not save your template.", Title); }
    }
}
