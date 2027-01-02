using YubiEnroll.Core;

internal static class LegacyConfigMigrationTests
{
    internal static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "passkeydesk-upgrade-" + Guid.NewGuid().ToString("N"));
        var roaming = Path.Combine(root, "roaming");
        var oldDir = Path.Combine(roaming, "Yubico", "yubienroll");
        var original = Path.Combine(oldDir, "yubienroll.toml");
        var target = Path.Combine(root, "ProgramData", "PasskeyDesk", "passkeydesk.toml");
        const string originalConfig = """
            active_provider = "Onlinewerken"

            [providers.Onlinewerken]
            provider = "ENTRA"
            tenant_id = "11111111-2222-3333-4444-555555555555"
            client_id = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"
            redirect_uri = "http://localhost/yubienroll-redirect"
            profile = "Profile1"

            [profiles.Profile1]
            reset = true
            min_pin_length = 6
            random_pin = true
            random_pin_length = 6
            force_pin_change = true
            require_always_uv = false
            require_ea = false

            [passkey_desk_handover.Profile1]
            message = "Issue this key only to the named user."

            [cli_legacy_internal]
            access_token = "DO_NOT_MIGRATE"
            """;
        try
        {
            Directory.CreateDirectory(oldDir);
            File.WriteAllText(original, originalConfig);
            check(LegacyConfigMigration.FindLegacyPath(roaming) == original,
                "Migration finds the original per-user YubiEnroll TOML without scanning other users");

            var plan = LegacyConfigMigration.Inspect(roaming, target);
            check(plan.Status == LegacyConfigMigration.Disposition.ReadyForApproval &&
                  plan.SourcePath == original && plan.TenantCount == 1 && plan.ProfileCount == 1 &&
                  plan.SafeConfiguration?.Contains("access_token") == false &&
                  plan.SafeConfiguration.Contains("Issue this key only") &&
                  plan.SafeConfiguration.Contains("yubienroll-redirect") &&
                  plan.SafeConfiguration.Contains("force_pin_change = true"),
                "Migration proposes supported tenants, profiles and handover text without CLI secrets");

            check(!File.Exists(target) && File.ReadAllText(original) == originalConfig,
                "Inspection does not write or modify either configuration file");

            LegacyConfigMigration.Import(plan);
            var parsed = ConfigReader.Read(target);
            check(parsed.Providers.Count == 1 && parsed.Profiles.Count == 1 &&
                  parsed.ActiveProvider == "Onlinewerken" &&
                  File.ReadAllText(target).Contains("client_id = \"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\"") &&
                  !File.ReadAllText(target).Contains("DO_NOT_MIGRATE"),
                "Approval writes a safe machine configuration without carrying authentication caches");

            var already = LegacyConfigMigration.Inspect(roaming, target);
            check(already.Status == LegacyConfigMigration.Disposition.AlreadyConfigured &&
                  already.SafeConfiguration == null && already.SourcePath == null &&
                  File.ReadAllText(original) == originalConfig,
                "Existing machine configuration wins and source is retained for rollback");

            var raced = Path.Combine(root, "ProgramData", "second.toml");
            var pending = LegacyConfigMigration.Inspect(roaming, raced);
            Directory.CreateDirectory(Path.GetDirectoryName(raced)!);
            File.WriteAllText(raced, "active_provider = \"Different\"");
            bool collisionBlocked = false;
            try { LegacyConfigMigration.Import(pending); }
            catch (InvalidOperationException) { collisionBlocked = true; }
            check(collisionBlocked && File.ReadAllText(raced).Contains("Different"),
                "Migration is create-only and cannot overwrite a concurrently added machine TOML");

            var fullyManaged = DeskPolicy.Read(key => key switch
            {
                @"YubiEnroll\Tenants" => new Dictionary<string, object?> { ["TenantsJson"] = "[]" },
                @"YubiEnroll\Profiles" => new Dictionary<string, object?> { ["ProfilesJson"] = "[]" },
                _ => null
            }, root, root);
            check(LegacyConfigMigration.Inspect(roaming, Path.Combine(root, "fully-managed.toml"), fullyManaged).Status ==
                  LegacyConfigMigration.Disposition.FullyPolicyManaged,
                "Fully managed ADMX tenants and profiles need no per-user migration");

            var tenantsManaged = DeskPolicy.Read(key => key == @"YubiEnroll\Tenants"
                ? new Dictionary<string, object?> { ["TenantsJson"] = "[]" } : null, root, root);
            var localProfiles = LegacyConfigMigration.Inspect(roaming, Path.Combine(root, "tenant-policy.toml"), tenantsManaged);
            check(localProfiles.Status == LegacyConfigMigration.Disposition.ReadyForApproval &&
                  localProfiles.TenantCount == 0 && localProfiles.ProfileCount == 1 &&
                  !localProfiles.SafeConfiguration!.Contains("providers.Onlinewerken") &&
                  localProfiles.SafeConfiguration.Contains("Issue this key only"),
                "Managed tenants never migrate old tenant values; local profiles and handovers are retained");

            var profilesManaged = DeskPolicy.Read(key => key == @"YubiEnroll\Profiles"
                ? new Dictionary<string, object?> { ["ProfilesJson"] = "[]" } : null, root, root);
            var localTenants = LegacyConfigMigration.Inspect(roaming, Path.Combine(root, "profile-policy.toml"), profilesManaged);
            check(localTenants.Status == LegacyConfigMigration.Disposition.ReadyForApproval &&
                  localTenants.TenantCount == 1 && localTenants.ProfileCount == 0 &&
                  localTenants.SafeConfiguration!.Contains("providers.Onlinewerken") &&
                  !localTenants.SafeConfiguration.Contains("[profiles.Profile1]") &&
                  !localTenants.SafeConfiguration.Contains("Issue this key only"),
                "Managed profiles never migrate old profile values or handover messages");

            LegacyConfigMigration.Import(localProfiles);
            var tenantsSync = DeskPolicy.Synchronize(tenantsManaged, () => localProfiles.TargetPath);
            var retainedProfile = ConfigReader.Read(localProfiles.TargetPath);
            check(tenantsSync is PolicySyncResult.TomlUnchanged or PolicySyncResult.TomlUpdated &&
                  retainedProfile.Providers.Count == 0 &&
                  retainedProfile.Profiles.Single().Name == "Profile1" &&
                  File.ReadAllText(localProfiles.TargetPath).Contains("Issue this key only"),
                "Tenant-only ADMX sync retains unmanaged FIDO profile and handover after migration");

            LegacyConfigMigration.Import(localTenants);
            var managedProfileJson = """
                [{"name":"Profile1","reset":true,"minPinLength":6,"randomPin":true,"randomPinLength":6,"forcePinChange":true,"alwaysUv":false,"requireEa":false}]
                """;
            var managedRealProfiles = DeskPolicy.Read(key => key == @"YubiEnroll\Profiles"
                ? new Dictionary<string, object?> { ["ProfilesJson"] = managedProfileJson } : null, root, root);
            var profilesSync = DeskPolicy.Synchronize(managedRealProfiles, () => localTenants.TargetPath);
            var retainedTenant = ConfigReader.Read(localTenants.TargetPath);
            check(profilesSync == PolicySyncResult.TomlUpdated &&
                  retainedTenant.Providers.Single().Name == "Onlinewerken" &&
                  retainedTenant.Providers.Single().Profile == "Profile1" &&
                  retainedTenant.Profiles.Single().Name == "Profile1" &&
                  File.ReadAllText(localTenants.TargetPath).Contains("client_id"),
                "Profile-only ADMX sync retains unmanaged tenant and its valid managed-profile link");

            var prefsOnly = DeskPolicy.Read(key => key == @"AppSettings\Updates"
                ? new Dictionary<string, object?> { ["Enabled"] = 0 } : null, root, root);
            check(LegacyConfigMigration.Inspect(roaming, Path.Combine(root, "app-policy.toml"), prefsOnly).Status ==
                  LegacyConfigMigration.Disposition.ReadyForApproval,
                "An app-settings-only ADMX does not incorrectly suppress the required tenant/profile migration");

            var emptyRoaming = Path.Combine(root, "empty-roaming");
            Directory.CreateDirectory(emptyRoaming);
            check(LegacyConfigMigration.Inspect(emptyRoaming, Path.Combine(root, "none.toml")).Status ==
                  LegacyConfigMigration.Disposition.NoLegacyConfig,
                "A clean device does not fabricate tenants or prompt for migration");

            var invalidRoaming = Path.Combine(root, "invalid-roaming");
            Directory.CreateDirectory(Path.Combine(invalidRoaming, "Yubico", "yubienroll"));
            File.WriteAllText(Path.Combine(invalidRoaming, "Yubico", "yubienroll", "yubienroll.toml"),
                "[providers.secret\naccess_token = 'DO_NOT_LOG'");
            bool invalidRejected = false;
            try { _ = LegacyConfigMigration.Inspect(invalidRoaming, Path.Combine(root, "invalid.toml")); }
            catch (InvalidDataException ex) { invalidRejected = !ex.Message.Contains("DO_NOT_LOG"); }
            check(invalidRejected && !File.Exists(Path.Combine(root, "invalid.toml")),
                "Malformed legacy TOML is rejected before modification without leaking source content");

            var unapproved = new LegacyConfigMigration.Proposal(LegacyConfigMigration.Disposition.NoLegacyConfig, target);
            bool unapprovedRejected = false;
            try { LegacyConfigMigration.Import(unapproved); }
            catch (InvalidOperationException) { unapprovedRejected = true; }
            check(unapprovedRejected, "Migration cannot start without an explicit valid proposal");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
