using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

internal static class LogColumns
{
    // Keep view preferences local even when the journal is shared by several engineers.
    internal static void Attach(DataGrid table, Button reset, string log)
    {
        var path = Path.Combine(Path.GetDirectoryName(AppPreferences.SettingsFile)!, log + "-columns.json");
        var defaults = table.Columns.Select(c => c.Width).ToArray();
        table.CanUserResizeColumns = true;
        var converter = new DataGridLengthConverter();
        void Apply(DataGridLength[] widths)
        {
            for (var i = 0; i < widths.Length; i++) table.Columns[i].Width = widths[i];
        }
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<string[]>(File.ReadAllText(path)) is { } saved &&
                saved.Length == defaults.Length)
            {
                var widths = saved.Select(value => (DataGridLength)converter.ConvertFromInvariantString(value)!).ToArray();
                if (widths.All(w => w.Value > 0 && w.Value <= 10000)) Apply(widths);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or FormatException or InvalidOperationException or NotSupportedException or OverflowException) { Apply(defaults); }
        reset.Click += (_, _) =>
        {
            Apply(defaults);
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { reset.ToolTip = "Could not reset saved widths."; }
        };
        table.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, args) =>
        {
            if (args.Canceled || args.OriginalSource is not Thumb { TemplatedParent: DataGridColumnHeader }) return;
            try
            {
                var values = table.Columns.Select(c => converter.ConvertToInvariantString(c.Width)).ToArray();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(values));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { reset.ToolTip = "Could not save column widths."; }
        }), true);
    }
}
