using System.Text.Json;
using System.Text.RegularExpressions;

namespace YubiEnroll.Core;

public sealed record ActivityPreferences(bool Enabled, string Directory, int RetentionDays);
public sealed record ActivityEvent(DateTimeOffset Time, string Level, string Message, string Detail);

public sealed class ActivityJournal
{
    private readonly string _settingsPath;
    private const string Filename = "activity.db";
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS activity (stamp INTEGER NOT NULL, level TEXT NOT NULL, message TEXT NOT NULL, detail TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS activity_time ON activity(stamp);
        """;
    private DateOnly? _lastPrune;
    private bool _canWrite = true;
    public ActivityPreferences Preferences { get; private set; }
    public string DefaultDirectory { get; }
    public string? Error { get; private set; }
    public event Action? Changed;

    public bool IsManaged { get; }

    public ActivityJournal(string? settingsPath = null, string? localAppData = null, ActivityPreferences? policy = null)
    {
        _settingsPath = settingsPath ?? Path.Combine(Path.GetDirectoryName(RegistrationJournal.DefaultSettingsPath)!, "activity-settings.json");
        DefaultDirectory = RegistrationJournal.LogDirectory("ActivityLog", localAppData);
        IsManaged = policy != null;
        if (policy != null) { Validate(policy); Preferences = policy; return; }
        Preferences = new(true, DefaultDirectory, 30);
        try
        {
            var p = JsonSerializer.Deserialize<ActivityPreferences>(File.ReadAllText(_settingsPath)) ?? throw new InvalidDataException();
            Validate(p); Preferences = p;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex) || ex is InvalidDataException)
        { _canWrite = false; Error = "Could not read activity settings. Save a log location under App settings."; }
    }

    private static void Validate(ActivityPreferences p)
    {
        if (string.IsNullOrWhiteSpace(p.Directory) || !Path.IsPathFullyQualified(p.Directory) || p.RetentionDays is < 1 or > 3650)
            throw new ArgumentException("Choose an absolute folder and a retention period of 1–3650 days.");
    }

    public void ApplySettings(ActivityPreferences preferences)
    {
        Preferences = preferences;
        _lastPrune = null;
        _canWrite = true; Error = null;
        Changed?.Invoke();
    }

    public void Configure(bool enabled, string folder, int days)
    {
        if (IsManaged) throw new InvalidOperationException("Activity logging is managed by your organization.");
        var p = new ActivityPreferences(enabled, folder.Trim(), days); Validate(p);
        p = p with { Directory = Path.GetFullPath(p.Directory) };
        if (enabled)
        {
            AppPreferences.EnsureLogDirectory(p.Directory);
            using var probe = new FileStream(Path.Combine(p.Directory, ".write-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        RegistrationJournal.AtomicWrite(_settingsPath, JsonSerializer.Serialize(p));
        Preferences = p; _lastPrune = null; Error = null; _canWrite = true; Changed?.Invoke();
    }

    public IReadOnlyList<ActivityEvent> Read()
    {
        var result = ReadRows(Preferences, _canWrite, default);
        if (result.Error != null) Error = result.Error;
        return result.Events;
    }

    public Task<(IReadOnlyList<ActivityEvent> Events, string? Error)> ReadAsync(CancellationToken ct)
    {
        var preferences = Preferences;
        var readable = _canWrite;
        return Task.Run(() => ReadRows(preferences, readable, ct), ct);
    }

    private static (IReadOnlyList<ActivityEvent> Events, string? Error) ReadRows(ActivityPreferences preferences, bool readable, CancellationToken ct)
    {
        var rows = new List<ActivityEvent>();
        try
        {
            if (!readable || !LogDatabase.Exists(preferences.Directory, Filename)) return (rows, null);
            using var db = LogDatabase.Open(preferences.Directory, Filename, Schema, false);
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT stamp, level, message, detail FROM activity WHERE stamp >= $cutoff ORDER BY stamp DESC, rowid DESC";
            cmd.Parameters.AddWithValue("$cutoff", LogDatabase.FirstRetainedTick(preferences.RetentionDays));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                rows.Add(new(new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
            }
            return (rows, null);
        }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        { return ([], "Could not read the activity database. Check folder access."); }
    }

    public bool Append(ActivityEvent entry)
    {
        if (!Preferences.Enabled || !_canWrite) return false;
        try
        {
            Validate(Preferences);
            using var db = LogDatabase.Open(Preferences.Directory, Filename, Schema, true);
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            if (_lastPrune != today)
            {
                using var prune = db.CreateCommand();
                prune.CommandText = "DELETE FROM activity WHERE stamp < $cutoff";
                prune.Parameters.AddWithValue("$cutoff", LogDatabase.FirstRetainedTick(Preferences.RetentionDays));
                prune.ExecuteNonQuery();
                _lastPrune = today;
            }
            // Only persist known diagnostic fields. Native transcripts, verbose exceptions, paths and PINs stay out.
            var detail = string.Join("\n", entry.Detail.Split('\n').Select(x => x.Trim()).Where(x =>
                Regex.IsMatch(x, @"^(?:HTTP status: [45]\d{2}|HRESULT: 0x[A-Fa-f0-9]{8}|(?:Native error|YubiEnroll exit code): -?\d+|Exception: [\w.]+)$")));
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO activity(stamp, level, message, detail) VALUES ($stamp, $level, $message, $detail)";
            cmd.Parameters.AddWithValue("$stamp", entry.Time.UtcTicks);
            cmd.Parameters.AddWithValue("$level", entry.Level);
            cmd.Parameters.AddWithValue("$message", entry.Message);
            cmd.Parameters.AddWithValue("$detail", detail);
            cmd.ExecuteNonQuery();
            return true;
        }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        { Error = "Activity could not be saved. Export this session before closing and check the folder in App settings."; return false; }
    }
}
