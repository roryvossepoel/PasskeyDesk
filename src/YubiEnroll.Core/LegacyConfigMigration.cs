using Tomlyn;
using Tomlyn.Model;

namespace YubiEnroll.Core;

/// <summary>
/// One-time, operator-approved migration of a legacy per-user YubiEnroll TOML
/// to the new shared Passkey Desk configuration. No FIDO/Graph actions occur.
/// The caller is responsible for showing the actual legacy source path and
/// obtaining explicit approval before calling Import.
/// </summary>
public static class LegacyConfigMigration
{
    public enum Disposition
    {
        ReadyForApproval,
        AlreadyConfigured,
        FullyPolicyManaged,
        NoLegacyConfig
    }

    public sealed record Proposal(
        Disposition Status, string TargetPath, string? SourcePath = null,
        string? SafeConfiguration = null, int TenantCount = 0, int ProfileCount = 0);

    // Probe only the CURRENT Windows identity's roaming AppData. Never walk
    // C:\Users or guess which user's settings should win in an EPM session.
    public static string? FindLegacyPath(string roamingAppData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roamingAppData);
        foreach (var candidate in new[]
        {
            Path.Combine(roamingAppData, "Yubico", "yubienroll", "yubienroll.toml"),
            Path.Combine(roamingAppData, "yubienroll", "yubienroll.toml")
        })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public static Proposal Inspect(string roamingAppData, string targetPath, DeskPolicy? policy = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        var target = Path.GetFullPath(targetPath);
        // Existing machine configuration always wins. Invalid existing files
        // must be diagnosed, not silently replaced by the old user's copy.
        if (File.Exists(target))
        {
            ConfigReader.Read(target);
            return new(Disposition.AlreadyConfigured, target);
        }
        // All managed tenants and profiles are restored by DeskPolicy.Synchronize.
        // No per-user access, confirmation or migration should be necessary.
        if (policy?.ManagesTenants == true && policy.ManagesProfiles)
            return new(Disposition.FullyPolicyManaged, target);

        var source = FindLegacyPath(roamingAppData);
        if (source is null) return new(Disposition.NoLegacyConfig, target);

        // ConfigTransfer accepts only the supported public tenant/profile
        // fields, never CLI credentials, authentication caches or unknown fields.
        var sanitized = ConfigTransfer.Export(File.ReadAllText(source), policy);
        var root = Toml.ToModel(sanitized);
        if (policy?.ManagesTenants == true)
        {
            root.Remove("providers");
            root.Remove("active_provider");
        }
        if (policy?.ManagesProfiles == true)
        {
            root.Remove("profiles");
            root.Remove(ProfileConfigWriter.HandoverSection);
        }
        var proposed = Toml.FromModel(root);
        var effective = ConfigReader.Parse(proposed);
        if (effective.Providers.Count == 0 && effective.Profiles.Count == 0)
            return new(Disposition.NoLegacyConfig, target);
        return new(Disposition.ReadyForApproval, target, source, proposed,
            effective.Providers.Count, effective.Profiles.Count);
    }

    public static void Import(Proposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (proposal.Status != Disposition.ReadyForApproval ||
            string.IsNullOrEmpty(proposal.SourcePath) ||
            string.IsNullOrEmpty(proposal.SafeConfiguration))
            throw new InvalidOperationException("There is no approved legacy configuration to migrate.");

        // The source is not touched. Snapshot.Text=null enforces create-only
        // writes: a file introduced after Inspect cannot be overwritten.
        // ConfigFileWriter verifies content and commits via atomic file move.
        ConfigFileWriter.Save(new ConfigSnapshot(proposal.TargetPath, null), proposal.SafeConfiguration);
    }
}
