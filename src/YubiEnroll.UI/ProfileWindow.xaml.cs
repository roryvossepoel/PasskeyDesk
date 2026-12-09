using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class ProfileWindow : Window
{
    private readonly ConfigSnapshot _snapshot;
    private readonly string? _editName;
    private readonly DeskPolicy? _policy;
    private bool ReadOnly => _policy?.ManagesProfiles == true;
    public string? SavedProfileName { get; private set; }
    public string? BackupPath { get; private set; }

    private readonly Dictionary<CheckBox, WrapPanel> _missing = new();
    private bool _applying;
    public ProfileWindow(ConfigSnapshot snapshot, string? editName = null, DeskPolicy? policy = null, bool allowHandoverMessages = false)
    {
        _policy = policy;
        _snapshot = snapshot;
        _editName = editName;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var profile = editName == null ? ProfileCompatibility.Basic("") with { ForcePinChange = true } : DeskPolicy.ReadProfile(snapshot.Text ?? "", editName, policy);
        Heading.Text = editName == null ? "New configuration profile" : "Edit configuration profile";
        ProfileName.Text = profile.Name;
        Handover.Visibility = (policy?.AllowHandoverMessages ?? allowHandoverMessages) ? Visibility.Visible : Visibility.Collapsed;
        MessageText.Text = (profile.HandoverMessage ?? "").ReplaceLineEndings(Environment.NewLine);
        MessageText.TextChanged += (_, _) => UpdatePreview();

        UsageText.Text = "Choose this profile during key setup. It can be used with any tenant and a compatible key.";
        if (ReadOnly)
        {
            Title = Heading.Text = "View configuration profile";
            UsageText.Text = "Your organization manages these profile settings.";
            PolicyBadge.Visibility = Visibility.Visible;
            InsertField.Visibility = Visibility.Collapsed;
            foreach (var field in new[] { ProfileName, MinimumPinLength, GeneratedPinLength, MessageText }) field.IsReadOnly = true;
            SaveButton.Visibility = Visibility.Collapsed;
            DismissButton.Content = "Close";
        }
        foreach (var box in new[] { ResetProfile, AlwaysUv, EnterpriseAttestation, ForcePinChange, RandomPin })
        {
            // Imported flags may be absent. Display a deliberate choice instead of a mixed checkbox.
            box.IsEnabled = !ReadOnly;
            var parent = (Panel)box.Parent;
            var options = new WrapPanel { Margin = box.Margin };
            options.Children.Add(new TextBlock { Text = box.Content + " · Not specified", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,0) });
            if (!ReadOnly)
            {
                foreach (var value in new[] { true, false })
                {
                    var choice = new Button { Content = value ? "On" : "Off", Padding = new Thickness(9,3,9,3) };
                    choice.Click += (_, _) => box.IsChecked = value;
                    options.Children.Add(choice);
                }
            }
            parent.Children.Insert(parent.Children.IndexOf(box) + 1, options);
            _missing.Add(box, options);
            box.Checked += (_, _) => UpdateRequirements(); box.Unchecked += (_, _) => UpdateRequirements();
            box.Indeterminate += (_, _) => UpdateRequirements();
        }
        MinimumPinLength.TextChanged += (_, _) => UpdateRequirements();
        GeneratedPinLength.TextChanged += (_, _) => UpdateRequirements();
        ApplySettings(profile);
    }

    private void ApplySettings(ProfileSetup profile)
    {
        _applying = true;
        ResetProfile.IsChecked = profile.Reset;
        MinimumPinLength.Text = profile.MinPinLength?.ToString(CultureInfo.InvariantCulture) ?? "";
        AlwaysUv.IsChecked = profile.RequireAlwaysUv;
        EnterpriseAttestation.IsChecked = profile.RequireEa;
        ForcePinChange.IsChecked = profile.ForcePinChange;
        RandomPin.IsChecked = profile.RandomPin;
        GeneratedPinLength.Text = profile.RandomPinLength?.ToString(CultureInfo.InvariantCulture) ?? "";
        _applying = false; UpdateRequirements();
    }
    private void UpdateRequirements()
    {
        if (_applying) return;
        ValidationText.Text = "";
        foreach (var (box, options) in _missing)
        {
            box.Visibility = box.IsChecked.HasValue ? Visibility.Visible : Visibility.Collapsed;
            options.Visibility = box.IsChecked.HasValue ? Visibility.Collapsed : Visibility.Visible;
        }
        GeneratedLengthFields.Visibility = RandomPin.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PinChangeWarning.Visibility = RandomPin.IsChecked == true && ForcePinChange.IsChecked == false ? Visibility.Visible : Visibility.Collapsed;
        ResetWarning.Visibility = ResetProfile.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        static int? Length(string text) => int.TryParse(text, out var value) ? value : null;
        var p = new ProfileSetup("", ResetProfile.IsChecked, Length(MinimumPinLength.Text), AlwaysUv.IsChecked,
            EnterpriseAttestation.IsChecked, ForcePinChange.IsChecked, RandomPin.IsChecked, Length(GeneratedPinLength.Text));
        RequirementsText.Text = ProfileCompatibility.Requirements(p);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var length = int.TryParse(GeneratedPinLength.Text, out int n) && n is >= 4 and <= 63 ? n : 6;
        var pin = RandomPin.IsChecked == true ? string.Concat(Enumerable.Repeat("0123456789", 7))[..length] : "";
        PreviewText.Text = HandoverMessage.Format(MessageText.Text, "Alex Example", "alex@example.test", "12345678", pin, ForcePinChange.IsChecked == true);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => TrySave();

    private void OpenFields_Click(object sender, RoutedEventArgs e)
    {
        InsertField.ContextMenu.PlacementTarget = InsertField;
        InsertField.ContextMenu.IsOpen = true;
    }

    private void Fields_Opened(object sender, RoutedEventArgs e)
    {
        var space = MessageText.MaxLength - (MessageText.Text.Length - MessageText.SelectionLength);
        foreach (MenuItem item in InsertField.ContextMenu.Items)
            item.IsEnabled = ((string)item.Header).Length <= space;
    }

    private void InsertField_Click(object sender, RoutedEventArgs e)
    {
        if (ReadOnly || !Handover.IsVisible || e.OriginalSource is not MenuItem { Header: string field }) return;
        if (MessageText.Text.Length - MessageText.SelectionLength + field.Length > MessageText.MaxLength) return;
        int start = MessageText.SelectionStart;
        MessageText.SelectedText = field;
        MessageText.Focus();
        MessageText.Select(start + field.Length, 0);
    }

    internal bool TrySave()
    {
        if (ReadOnly) return false;
        try
        {
            static int? Number(string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return null;
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                    throw new ArgumentException("Enter numeric PIN lengths (4–63), or leave empty for CLI defaults.");
                return n;
            }
            var setup = new ProfileSetup(ProfileName.Text, ResetProfile.IsChecked, Number(MinimumPinLength.Text),
                AlwaysUv.IsChecked, EnterpriseAttestation.IsChecked, ForcePinChange.IsChecked,
                RandomPin.IsChecked, Number(GeneratedPinLength.Text), MessageText.Text).Validate();
            _policy?.CheckProfileRenameOrRemoval(_snapshot, _editName, setup.Name);
            BackupPath = ProfileConfigWriter.Save(_snapshot, setup, _editName);
            SavedProfileName = setup.Name;
            DialogResult = true;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
        { ValidationText.Text = ex.Message; }
        catch (UnauthorizedAccessException) { ValidationText.Text = "No write access to the configuration. Check the Windows account and folder permissions."; }
        catch (IOException) { ValidationText.Text = "Could not save. Close other YubiEnroll sessions, check folder access and reopen this window."; }
        return false;
    }
}
