using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YubiEnroll.Core;

public enum RegistrationOutcome { Unknown, Succeeded, FailedOrInterrupted }

// Explicit fields only. Generated PINs require the per-attempt opt-in; no tokens or transcripts.
public sealed record RegistrationRecord(
    int SchemaVersion, Guid AttemptId, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    string TenantName, string TenantId, string UserId, string DisplayName, string UserPrincipalName,
    string Email, string KeyModel, string TargetSerial, string ProfileName, string RegistrationName,
    bool ResetBeforeEnrollment, bool ForcePinChangeOnFirstUse, RegistrationOutcome Outcome, int? NativeExitCode)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? GeneratedPin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? GeneratePinConfigured { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PinRemoval { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? PinInitiallyMissing { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? IntegratedRegistration { get; init; }
    [JsonIgnore] public string PinUnavailableLabel => PinRemoval switch
    {
        "retention" => "PIN removed (retention)",
        "manual" => "PIN removed (manual)",
        _ => PinSourceLabel
    };
    [JsonIgnore] public string PinHelp => PinRemoval == "retention"
        ? "The stored PIN was removed after the retention period. The registration is still in the log." : PinUnavailableLabel;
    private string PinSourceLabel => GeneratePinConfigured switch
    {
        true => "PIN not logged",
        false when ProfileName == PasskeyAddition.OperationName && !ResetBeforeEnrollment && !ForcePinChangeOnFirstUse => "Existing PIN",
        false when Outcome == RegistrationOutcome.Succeeded && (ResetBeforeEnrollment || PinInitiallyMissing == true) => "Set during setup",
        _ => "Unknown"
    };
    // Size the numeric field without putting the PIN into the masked visual tree.
    [JsonIgnore] public string PinLayoutSample => new('0', Math.Max(6, GeneratedPin?.Length ?? 0));
    [JsonIgnore] public DateTimeOffset RecordedAt => CompletedAt ?? StartedAt;
    [JsonIgnore] public string ListTimeLabel => RecordedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    [JsonIgnore] public string TimeLabel => RecordedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
    [JsonIgnore] public string UserLabel => !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim()
        : !string.IsNullOrWhiteSpace(Email) ? Email.Trim() : !string.IsNullOrWhiteSpace(UserPrincipalName) ? UserPrincipalName.Trim() : UserId;
    [JsonIgnore] public string UserAddressLabel
    {
        get
        {
            var hasMail = !string.IsNullOrWhiteSpace(Email);
            var address = (hasMail ? Email : UserPrincipalName).Trim();
            if (address.Length == 0 || address.Equals(UserLabel, StringComparison.OrdinalIgnoreCase)) return "";
            return hasMail ? address : $"Sign-in name (UPN): {address}";
        }
    }
    [JsonIgnore] public bool ShowChangeHint => ForcePinChangeOnFirstUse && string.IsNullOrEmpty(PinRemoval);
    [JsonIgnore] public string OutcomeBadge => Outcome == RegistrationOutcome.Succeeded ? "Succeeded" : OutcomeLabel;
    [JsonIgnore] public string OutcomeLabel => Outcome switch
    {
        RegistrationOutcome.Succeeded when IntegratedRegistration == true => "Succeeded (Microsoft Entra)",
        RegistrationOutcome.Succeeded => "Succeeded (YubiEnroll)",
        RegistrationOutcome.FailedOrInterrupted => "Failed / interrupted",
        _ => "Unknown — check Entra"
    };
    public static RegistrationRecord Start(Provider tenant, UserCandidate user, ResetKey key, ProfileSetup profile, string registrationName, bool addingPasskey = false) =>
        new(1, Guid.NewGuid(), DateTimeOffset.Now, null, tenant.Name, tenant.TenantId, user.Id,
            user.DisplayName, user.UserPrincipalName, user.Email, key.Model, key.Serial,
            // v1 logs store the action in ProfileName for additions. Disambiguate a user profile with the same name.
            !addingPasskey && profile.Name == PasskeyAddition.OperationName ? "Setup profile: " + profile.Name : profile.Name, registrationName.Trim(),
            profile.Reset ?? throw new InvalidOperationException("Choose an explicit reset setting."),
            profile.ForcePinChange ?? throw new InvalidOperationException("Choose an explicit first-use PIN setting."), RegistrationOutcome.Unknown, null) { GeneratePinConfigured = profile.RandomPin };

    public RegistrationRecord Complete(int? code) => this with
    {
        CompletedAt = DateTimeOffset.Now, NativeExitCode = code,
        Outcome = code switch { 0 => RegistrationOutcome.Succeeded, null or -1 or 125 => RegistrationOutcome.Unknown, _ => RegistrationOutcome.FailedOrInterrupted }
    };
}

public sealed record RegistrationLogPreferences(bool Enabled, string Directory, bool SaveGeneratedPin = false, int RetentionDays = RegistrationJournal.DefaultRetentionDays, int? PinRetentionDays = null)
{
    [JsonIgnore] public int EffectivePinDays => Math.Min(RetentionDays, PinRetentionDays ?? 7);
}
public sealed record RegistrationAttempt(string Directory, RegistrationRecord Record, bool SaveGeneratedPin = false);

public sealed class RegistrationJournal
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter<RegistrationOutcome>(allowIntegerValues: false) }
    };
    public const int DefaultRetentionDays = 30;
    public const int MaxRetentionDays = 3650;
    private DateOnly? _lastPrune;
    public string? RetentionError { get; private set; }
    private readonly string _settingsPath;
    private readonly Dictionary<Guid, RegistrationAttempt> _pending = new();
    public RegistrationLogPreferences Preferences { get; private set; }
    public string DefaultLogDirectory { get; }
    public string? SettingsError { get; private set; }
    public int PendingCount => _pending.Count;
    public event Action? Changed;
    public static string DefaultSettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Passkey Desk SDK Preview", "Settings", "registration-log-settings.json");

    public bool IsManaged { get; }
    public static string LogDirectory(string leaf, string? localAppData = null)
    {
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return Path.IsPathFullyQualified(localAppData) ? Path.Combine(localAppData, "Passkey Desk SDK Preview", "Logs", leaf) : "";
    }

    public RegistrationJournal(string settingsPath, string? localAppDataFolder = null, RegistrationLogPreferences? policy = null)
    {
        _settingsPath = Path.GetFullPath(settingsPath);
        DefaultLogDirectory = LogDirectory("RegistrationLog", localAppDataFolder);
        IsManaged = policy != null;
        if (policy != null) { ValidateDirectory(policy.Directory); ValidateDays(policy.RetentionDays); ValidateDays(policy.EffectivePinDays); Preferences = policy; PruneExpired(); return; }
        Preferences = new(false, DefaultLogDirectory);
        try
        {
            var preferences = JsonSerializer.Deserialize<RegistrationLogPreferences>(File.ReadAllText(_settingsPath), Json)
                ?? throw new InvalidDataException();
            ValidateDirectory(preferences.Directory); ValidateDays(preferences.RetentionDays); ValidateDays(preferences.EffectivePinDays);
            Preferences = preferences;
            PruneExpired();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (IsStorageError(ex))
        {
            SettingsError = "Registration log preferences could not be read. Open Settings → App settings and save your choice before enrollment.";
        }
    }

    public static bool IsStorageError(Exception ex) => ex is SqliteException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException or System.Security.SecurityException;
    private static void ValidateDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory)) throw new ArgumentException("Choose an absolute log folder path.");
    }
    private static void ValidateDays(int days)
    {
        if (days is < 1 or > MaxRetentionDays) throw new ArgumentOutOfRangeException(nameof(days), "Choose a retention period of 1–3650 days.");
    }

    private const string Filename = "registrations.db";
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS registrations (
            id TEXT PRIMARY KEY, stamp INTEGER NOT NULL, record TEXT NOT NULL, initial_pin TEXT
        );
        CREATE INDEX IF NOT EXISTS registrations_time ON registrations(stamp);
        """;

    private void PruneExpired()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (!Preferences.Enabled || _lastPrune == today || PendingCount > 0) return;
        try
        {
            if (!LogDatabase.Exists(Preferences.Directory, Filename)) return;
            using var db = LogDatabase.Open(Preferences.Directory, Filename, Schema, true);
            using var prune = db.CreateCommand();
            prune.CommandText = """
                DELETE FROM registrations WHERE stamp < $cutoff;
                UPDATE registrations SET initial_pin=NULL, record=json_set(record, '$.PinRemoval', 'retention')
                WHERE initial_pin IS NOT NULL AND stamp < $pinCutoff;
                """;
            prune.Parameters.AddWithValue("$pinCutoff", LogDatabase.FirstRetainedTick(Preferences.EffectivePinDays));
            prune.Parameters.AddWithValue("$cutoff", LogDatabase.FirstRetainedTick(Preferences.RetentionDays));
            prune.ExecuteNonQuery();
            RetentionError = null;
            _lastPrune = today;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            RetentionError = "Registration log cleanup could not finish. Check folder access; cleanup will be retried.";
        }
    }

    public void ApplySettings(RegistrationLogPreferences preferences)
    {
        Preferences = preferences;
        _lastPrune = null;
        SettingsError = null; RetentionError = null; PruneExpired();
        Changed?.Invoke();
    }

    public void Configure(bool enabled, string directory, bool saveGeneratedPin = false, int retentionDays = DefaultRetentionDays)
    {
        if (IsManaged) throw new InvalidOperationException("Registration logging is managed by your organization.");
        ValidateDirectory(directory); ValidateDays(retentionDays);
        directory = Path.GetFullPath(directory);
        if (PendingCount > 0 && !directory.Equals(Preferences.Directory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Save the pending results before changing the log folder.");
        if (enabled)
        {
            AppPreferences.EnsureLogDirectory(directory);
            var probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N"));
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) stream.Flush(true);
        }
        var preferences = new RegistrationLogPreferences(enabled, directory, saveGeneratedPin, retentionDays);
        AtomicWrite(_settingsPath, JsonSerializer.Serialize(preferences, Json));
        Preferences = preferences;
        SettingsError = null; RetentionError = null; _lastPrune = null;
        PruneExpired();
        Changed?.Invoke();
    }

    // Persist the unknown outcome BEFORE invoking native enrollment. A crash never turns into success.
    public RegistrationAttempt? Begin(RegistrationRecord record)
    {
        if (SettingsError != null) throw new InvalidOperationException(SettingsError);
        if (!Preferences.Enabled) return null;
        PruneExpired();
        var attempt = new RegistrationAttempt(Preferences.Directory, record with { GeneratedPin = null }, Preferences.SaveGeneratedPin);
        SaveRecord(attempt);
        Changed?.Invoke();
        return attempt;
    }

    // This method never repeats enrollment, even when saving the native result fails.
    public bool Complete(RegistrationAttempt? attempt, int? exitCode, string? generatedPin = null)
    {
        if (attempt == null) return true;
        var completed = attempt with { Record = attempt.Record.Complete(exitCode) with { GeneratedPin = exitCode == 0 && attempt.SaveGeneratedPin && GeneratedPinSummary.IsValid(generatedPin) ? generatedPin : null } };
        _pending[completed.Record.AttemptId] = completed;
        try { SaveRecord(completed); _pending.Remove(completed.Record.AttemptId); }
        catch (Exception ex) when (IsStorageError(ex)) { }
        Changed?.Invoke();
        return !_pending.ContainsKey(completed.Record.AttemptId);
    }

    public void RetryPending()
    {
        foreach (var pending in _pending.Values.ToArray())
        {
            try { SaveRecord(pending); _pending.Remove(pending.Record.AttemptId); }
            catch (Exception ex) when (IsStorageError(ex)) { }
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<RegistrationRecord> Read()
    {
        if (SettingsError != null) throw new InvalidOperationException(SettingsError);
        PruneExpired();
        return ReadRecords(Preferences.Directory, _pending.Values.Select(p => p.Record).ToArray(), default);
    }

    public Task<IReadOnlyList<RegistrationRecord>> ReadAsync(CancellationToken ct)
    {
        if (SettingsError != null) throw new InvalidOperationException(SettingsError);
        PruneExpired();
        var directory = Preferences.Directory;
        var pending = _pending.Values.Select(p => p.Record).ToArray();
        return Task.Run(() => ReadRecords(directory, pending, ct), ct);
    }

    private static IReadOnlyList<RegistrationRecord> ReadRecords(string directory, RegistrationRecord[] pending, CancellationToken ct)
    {
        var records = new Dictionary<Guid, RegistrationRecord>();
        if (LogDatabase.Exists(directory, Filename))
        {
            using var db = LogDatabase.Open(directory, Filename, Schema, false);
            using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT id, record, initial_pin FROM registrations ORDER BY stamp DESC";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var record = Decode(reader);
                records.Add(record.AttemptId, record);
            }
        }
        foreach (var record in pending) records[record.AttemptId] = record;
        return records.Values.OrderByDescending(r => r.RecordedAt).ToArray();
    }

    private static RegistrationRecord Decode(SqliteDataReader reader)
    {
        var record = JsonSerializer.Deserialize<RegistrationRecord>(reader.GetString(1), Json)
            ?? throw new InvalidDataException("Unreadable registration record.");
        record = record with { GeneratedPin = reader.IsDBNull(2) ? null : reader.GetString(2) };
        Validate(record);
        if (record.AttemptId.ToString("N") != reader.GetString(0))
            throw new InvalidDataException("Registration record identity mismatch.");
        return record;
    }
    private static void Validate(RegistrationRecord record)
    {
        if (record.GeneratedPin != null && !GeneratedPinSummary.IsValid(record.GeneratedPin) || record.SchemaVersion != 1 || record.AttemptId == Guid.Empty || record.StartedAt == default ||
            !Guid.TryParse(record.TenantId, out var tenant) || tenant == Guid.Empty || !Guid.TryParse(record.UserId, out var user) || user == Guid.Empty ||
            string.IsNullOrWhiteSpace(record.TargetSerial) || !record.TargetSerial.All(char.IsAsciiDigit) ||
            new[] { record.TenantName, record.DisplayName, record.UserPrincipalName, record.Email, record.KeyModel, record.ProfileName, record.RegistrationName }.Any(s => s == null) ||
            !Enum.IsDefined(record.Outcome) || record.Outcome == RegistrationOutcome.Succeeded && (record.NativeExitCode != 0 || record.CompletedAt == null) ||
            record.CompletedAt == null && (record.Outcome != RegistrationOutcome.Unknown || record.NativeExitCode != null))
            throw new InvalidDataException("Invalid registration record.");
    }
    private static void SaveRecord(RegistrationAttempt attempt)
    {
        Validate(attempt.Record);
        ValidateDirectory(attempt.Directory);
        using var db = LogDatabase.Open(attempt.Directory, Filename, Schema, true);
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.Parameters.AddWithValue("$id", attempt.Record.AttemptId.ToString("N"));
        cmd.CommandText = "SELECT id, record, initial_pin FROM registrations WHERE id = $id";
        RegistrationRecord? existing;
        using (var reader = cmd.ExecuteReader()) existing = reader.Read() ? Decode(reader) : null;
        if (existing == attempt.Record) return;
        if (existing != null && (existing.CompletedAt != null || existing != (attempt.Record with
            { CompletedAt = null, NativeExitCode = null, Outcome = RegistrationOutcome.Unknown, GeneratedPin = null })))
            throw new InvalidOperationException("The registration record changed; it was not overwritten.");

        cmd.CommandText = existing == null
            ? "INSERT INTO registrations(id, stamp, record, initial_pin) VALUES ($id, $stamp, $record, $pin)"
            : "UPDATE registrations SET stamp=$stamp, record=$record, initial_pin=$pin WHERE id=$id";
        cmd.Parameters.AddWithValue("$stamp", attempt.Record.RecordedAt.UtcTicks);
        cmd.Parameters.AddWithValue("$record", JsonSerializer.Serialize(attempt.Record with { GeneratedPin = null }, Json));
        cmd.Parameters.AddWithValue("$pin", (object?)attempt.Record.GeneratedPin ?? DBNull.Value);
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    public int ClearInitialPins(IReadOnlyCollection<Guid> attemptIds)
    {
        if (attemptIds.Count == 0) return 0;
        if (PendingCount > 0) throw new InvalidOperationException("Retry saving pending results before removing PINs.");
        using var db = LogDatabase.Open(Preferences.Directory, Filename, Schema, true);
        using var transaction = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "UPDATE registrations SET initial_pin=NULL, record=json_set(record, '$.PinRemoval', 'manual') WHERE id=$id AND initial_pin IS NOT NULL";
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        var cleared = 0;
        foreach (var attemptId in attemptIds.Distinct())
        {
            id.Value = attemptId.ToString("N");
            cleared += cmd.ExecuteNonQuery();
        }
        transaction.Commit();
        Changed?.Invoke();
        return cleared;
    }

    internal static void AtomicWrite(string path, string content)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static IReadOnlyList<RegistrationRecord> Filter(IEnumerable<RegistrationRecord> records, string? tenantId, DateTime? from, DateTime? through, bool successfulOnly = false) =>
        records.Where(r => (tenantId == null || r.TenantId.Equals(tenantId, StringComparison.OrdinalIgnoreCase)) &&
            (from == null || r.RecordedAt.LocalDateTime.Date >= from.Value.Date) &&
            (through == null || r.RecordedAt.LocalDateTime.Date <= through.Value.Date) &&
            (!successfulOnly || r.Outcome == RegistrationOutcome.Succeeded)).ToArray();

    public static string Csv(IEnumerable<RegistrationRecord> records, string separator = ";", bool includeHeader = true, bool includePins = false)
    {
        if (separator is not (";" or ",")) throw new ArgumentException("Use a comma or semicolon separator.");
        static string Cell(string value, bool text = false)
        {
            // Quoting alone does not protect Excel from formula injection. Serial numbers stay text.
            if (text || value.TrimStart().StartsWith('=') || value.TrimStart().StartsWith('+') || value.TrimStart().StartsWith('-') || value.TrimStart().StartsWith('@') ||
                value.StartsWith('\t') || value.StartsWith('\r') || value.StartsWith('\n')) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        string Row(IEnumerable<string> cells) => string.Join(separator, cells.Take(includePins ? 18 : 17).Select(c => Cell(c))) + "\r\n";
        var csv = new StringBuilder();
        if (includeHeader) csv.Append(Row(["Attempt ID", "Started at", "Completed at", "Tenant", "Tenant ID", "Display name", "UPN", "Email", "User ID", "Key model", "Target serial", "Profile", "Registration name", "Reset before enrollment (configured)", "PIN change on first use (configured)", "Result", "Native exit code", "Generated PIN"]));
        foreach (var r in records.DistinctBy(r => r.AttemptId))
        {
            string[] cells = [r.AttemptId.ToString(), r.StartedAt.ToString("o"), r.CompletedAt?.ToString("o") ?? "", r.TenantName, r.TenantId, r.DisplayName, r.UserPrincipalName, r.Email, r.UserId,
                r.KeyModel, r.TargetSerial, r.ProfileName, r.RegistrationName, r.ResetBeforeEnrollment ? "Yes" : "No", r.ForcePinChangeOnFirstUse ? "Yes" : "No", r.OutcomeLabel, r.IntegratedRegistration == true ? "" : r.NativeExitCode?.ToString(CultureInfo.InvariantCulture) ?? "", r.GeneratedPin ?? ""];
            csv.Append(string.Join(separator, cells.Take(includePins ? 18 : 17).Select((v, i) => Cell(v, i == 10 || i == 17 && v.Length > 0)))).Append("\r\n");
        }
        return csv.ToString();
    }
}
