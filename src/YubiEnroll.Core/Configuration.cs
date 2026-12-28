using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Runtime.Versioning;
using System.Text;
using Tomlyn;
using Tomlyn.Model;

namespace YubiEnroll.Core;

public sealed record Provider(string Name, string Type, string TenantId, string Profile, string Fingerprint)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string NameWithTenantId => string.IsNullOrWhiteSpace(TenantId) ? Name : $"{Name} ({TenantId})";
}
public sealed record EnrollmentProfile(string Name, string Summary, string Fingerprint);
public sealed record Configuration(string Path, string ActiveProvider, IReadOnlyList<Provider> Providers,
    IReadOnlyList<EnrollmentProfile> Profiles);

public static class ConfigReader
{
    // Never use YubiEnroll's per-user TOML. An explicit override provides an isolated
    // test root without touching the actual Windows machine configuration.
    private const string PreviewFolder = "PasskeyDesk-SDK-Preview";
    public static string SharedDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), PreviewFolder);
    public static string FindPath(string? appDataOverride = null) =>
        Path.Combine(appDataOverride == null ? SharedDirectory : Path.Combine(appDataOverride, PreviewFolder),
            "passkeydesk.toml");

    // EPM virtual administrator accounts must not resolve a different Windows profile.
    // Preview TOML is writable only by administrators/SYSTEM and readable by local users.
    public static void EnsureWritableDirectory(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new InvalidOperationException("Invalid configuration path.");
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(Path.TrimEndingDirectorySeparator(directory),
                Path.TrimEndingDirectorySeparator(SharedDirectory), StringComparison.OrdinalIgnoreCase))
        {
            Directory.CreateDirectory(directory);
            return;
        }
        EnsureSharedDirectory(directory);
    }

    [SupportedOSPlatform("windows")]
    private static void EnsureSharedDirectory(string directory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Run Passkey Desk SDK Preview elevated to edit shared configuration.");
        var info = new DirectoryInfo(directory);
        if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The shared configuration directory cannot be a symbolic link.");
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(true, false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] {
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                inheritance, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.ReadAndExecute, inheritance, PropagationFlags.None, AccessControlType.Allow));
        if (info.Exists) info.SetAccessControl(acl);
        else info.Create(acl);
    }

    public static Configuration Read(string path) => Parse(File.ReadAllText(path), path);

    public static Configuration Parse(string text, string path = "")
    {
        // Never include parser diagnostics: a config can contain sensitive values.
        TomlTable model;
        try { model = Toml.ToModel(text); }
        catch { throw new InvalidDataException("Cannot parse YubiEnroll TOML configuration."); }
        return Parse(model, path);
    }

    public static Configuration Parse(TomlTable model, string path)
    {
        var providers = new List<Provider>();
        var profiles = new List<EnrollmentProfile>();
        if (model.TryGetValue("providers", out var p) && p is TomlTable pt)
            foreach (var entry in pt)
                if (entry.Value is TomlTable table)
                {
                    var type = Value(table, "provider");
                    if (type.Equals("ENTRA", StringComparison.OrdinalIgnoreCase))
                    {
                        var tenant = Value(table, "tenant_id");
                        if (!Guid.TryParse(tenant, out _))
                            throw new InvalidDataException("An Entra provider has an invalid tenant_id.");
                        providers.Add(new(entry.Key, type, tenant, Value(table, "profile"), Hash(table)));
                    }
                }
        var handovers = ProfileConfigWriter.Table(model, ProfileConfigWriter.HandoverSection);
        if (model.TryGetValue("profiles", out var q) && q is TomlTable qt)
            foreach (var entry in qt)
                if (entry.Value is TomlTable table)
                {
                    string[] keys = ["min_pin_length", "require_always_uv", "require_ea",
                        "force_pin_change", "random_pin", "random_pin_length", "reset"];
                    var summary = string.Join(Environment.NewLine,
                        keys.Select(key => $"{key}: {Value(table, key, "CLI default")}"));
                    var fingerprint = handovers.TryGetValue(entry.Key, out var handover)
                        ? Hash(new TomlTable { ["profile"] = table, ["handover"] = handover })
                        : Hash(table);
                    profiles.Add(new(entry.Key, summary, fingerprint));
                }
        return new(path, Value(model, "active_provider"), providers, profiles);
    }

    private static string Value(TomlTable table, string key, string fallback = "") =>
        table.TryGetValue(key, out var value) ? Convert.ToString(value,
            System.Globalization.CultureInfo.InvariantCulture) ?? fallback : fallback;

    private static string Hash(TomlTable table) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Toml.FromModel((TomlTable)Canonical(table)))));

    internal static bool SameSettings(string original, string updated)
    {
        if (original == updated) return true;
        if (Toml.Parse(original).HasErrors) return false; // An import can replace a damaged file.
        return Hash(Toml.ToModel(original)) == Hash(Toml.ToModel(updated));
    }

    // YubiEnroll rewrites TOML during provider activation. Compare typed values; table order,
    // comments, quote style and inline vs. expanded notation are not configuration changes.
    private static object Canonical(object value)
    {
        if (value is TomlTable t)
        {
            var sorted = new TomlTable();
            foreach (var key in t.Keys.Order(StringComparer.Ordinal)) sorted.Add(key, Canonical(t[key]));
            return sorted;
        }
        if (value is TomlTableArray tables)
        {
            var result = new TomlTableArray();
            foreach (var item in tables) result.Add((TomlTable)Canonical(item));
            return result;
        }
        if (value is TomlArray array)
        {
            var result = new TomlArray();
            foreach (var item in array) result.Add(Canonical(item!));
            return result;
        }
        return value;
    }

    public static void EnsureUnchanged(Configuration current, Provider provider, EnrollmentProfile? profile)
    {
        if (!current.Providers.Any(x => x.Name == provider.Name && x.Fingerprint == provider.Fingerprint) ||
            (profile != null && !current.Profiles.Any(x => x.Name == profile.Name && x.Fingerprint == profile.Fingerprint)))
            throw new InvalidOperationException("Configuration changed. Reload and select the tenant, profile and user again.");
    }
}
