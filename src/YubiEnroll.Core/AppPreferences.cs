using System.Text.Json;
using System.Security.AccessControl;
using System.Security.Principal;

namespace YubiEnroll.Core;

public sealed record LogStorage(string BaseFolder, int RetentionDays)
{
    public string Directory => Path.Combine(BaseFolder, "Logs");
}

public sealed record AppPreferences(LogStorage Storage, bool SaveActivity, bool SaveRegistrations, bool SavePins,
    bool EmbeddedTerminal = true, bool AllowHandoverMessages = false, bool AutomaticUpdateChecks = true, int? PinRetentionDays = null)
{
    public static string SettingsFile => Path.Combine(Path.GetDirectoryName(RegistrationJournal.DefaultSettingsPath)!, "settings.json");
    public static string DefaultBase => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Passkey Desk SDK Preview");
    public static void EnsureLogDirectory(string directory)
    {
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
                Path.Combine(DefaultBase, "Logs"), StringComparison.OrdinalIgnoreCase))
        {
            System.IO.Directory.CreateDirectory(directory);
            return;
        }

        // Isolate local preview logs, which may contain generated PINs, from production logs.
        var info = new DirectoryInfo(directory);
        if (info.Exists) return;
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { identity.User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                     new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit,
                PropagationFlags.None, AccessControlType.Allow));
        info.Parent!.Create();
        info.Create(acl);
    }

    public static AppPreferences Load(string? path = null)
    {
        try
        {
            var settings = JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(path ?? SettingsFile)) ?? throw new InvalidDataException("Empty logging settings.");
            settings.Validate();
            return settings;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return new(new(DefaultBase, 30), true, true, false); }
    }

    public AppPreferences Effective(DeskPolicy? policy) => new(policy?.Storage ?? Storage,
        policy?.Activity?.Enabled ?? SaveActivity, policy?.Registration?.Enabled ?? SaveRegistrations,
        policy?.Registration?.SaveGeneratedPin ?? SavePins, policy?.EmbeddedTerminal ?? EmbeddedTerminal,
        policy?.AllowHandoverMessages ?? AllowHandoverMessages, policy?.AutomaticUpdateChecks ?? AutomaticUpdateChecks,
        policy?.Registration == null ? PinRetentionDays : policy.Registration.PinRetentionDays);

    private void Validate()
    {
        if (PinRetentionDays is < 1 or > 3650 || Storage == null || !Path.IsPathFullyQualified(Storage.BaseFolder) || Storage.RetentionDays is < 1 or > 3650)
            throw new InvalidDataException("Invalid logging location or retention period.");
    }

    public void Save(string? path = null)
    {
        Validate();
        RegistrationJournal.AtomicWrite(path ?? SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { IgnoreReadOnlyProperties = true }));
    }

    public ActivityPreferences Activity => new(SaveActivity, Storage.Directory, Storage.RetentionDays);
    public RegistrationLogPreferences Registration => new(SaveRegistrations, Storage.Directory, SavePins, Storage.RetentionDays, PinRetentionDays);
}
