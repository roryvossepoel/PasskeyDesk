using YubiEnroll.Core;

internal static class RegistrationJournalTests
{
    internal static void Run(Action<bool, string> check)
    {
        const string tenantId = "11111111-2222-3333-4444-555555555555";
        const string userId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
        var root = Path.Combine(Path.GetTempPath(), "YubiEnroll-journal-test-" + Guid.NewGuid().ToString("N"));
        var preferences = Path.Combine(root, "preferences.json");
        var folder = Path.Combine(root, "records");
        var tenant = new Provider("Demo tenant", "ENTRA", tenantId, "Basic", "fingerprint");
        var user = UserSearch.Parse($"ID: {userId}\nDisplay Name: Alex Example\nUsername: alex@example.test\nEmail: different@example.test").Single();
        var key = new ResetKey("00123456", "YubiKey 5 NFC (5.7.1)");
        var record = RegistrationRecord.Start(tenant, user, key, new ProfileSetup("Basic", Reset: false, ForcePinChange: true), "Desk key");
        var guest = record with { Email = "", UserPrincipalName = "alex_example.test#EXT#@tenant.example" };
        var mailOnly = record with { DisplayName = "", UserPrincipalName = "" };
        check(guest.UserAddressLabel == "Sign-in name (UPN): " + guest.UserPrincipalName &&
            (guest with { UserPrincipalName = "" }).UserAddressLabel == "", "Only a known sign-in name is labeled as a fallback UPN");
        check(mailOnly.UserLabel == user.Email && mailOnly.UserAddressLabel == "" &&
            (record with { DisplayName = user.Email.ToUpperInvariant() }).UserAddressLabel == "", "An address displayed as the primary user label is not repeated");
        try
        {
            MeasureLogVolume(root + "-volume", record, check);
            var localAppData = Path.Combine(root, "LocalAppData");
            var journal = new RegistrationJournal(preferences, localAppData);
            check(journal.Preferences.Directory == Path.Combine(localAppData, "Passkey Desk SDK Preview", "Logs", "RegistrationLog") && !journal.Preferences.SaveGeneratedPin,
                "A fresh account uses its local app data folder without opting into PIN storage");
            check(!journal.Preferences.Enabled && journal.Begin(record) == null && !Directory.Exists(root), "Logging is opt-in and writes no user data when disabled");
            var retainFolder = Path.Combine(root, "retention");
            var retainSettings = Path.Combine(root, "retention-settings.json");
            var retain = new RegistrationJournal(retainSettings, localAppData);
            retain.Configure(true, retainFolder, retentionDays: 30);
            var utc = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero);
            Guid WriteDated(int age, int? completionAge = null)
            {
                var old = record with { AttemptId = Guid.NewGuid(), StartedAt = utc.AddDays(-age),
                    CompletedAt = completionAge is int offset ? utc.AddDays(-offset) : null };
                retain.Begin(old);
                return old.AttemptId;
            }
            var expired = WriteDated(40, 30);
            var kept = WriteDated(40, 29);
            var recent = WriteDated(2);
            var export = Path.Combine(retainFolder, "export.csv");
            var unrelated = Path.Combine(retainFolder, "settings.json");
            var invalidFile = Path.Combine(retainFolder, Guid.NewGuid().ToString("N") + ".json");
            foreach (var other in new[] { export, unrelated, invalidFile }) File.WriteAllText(other, "unrelated");
            retain = new RegistrationJournal(retainSettings, localAppData);
            check(!retain.Read().Any(r => r.AttemptId == expired) && retain.Read().Any(r => r.AttemptId == kept) && retain.Read().Any(r => r.AttemptId == recent) && File.Exists(unrelated) && File.Exists(export) && File.Exists(invalidFile),
                "Startup prunes validated records at the UTC retention boundary using the completion date and leaves unrelated files intact");
            retain.Configure(false, retainFolder, retentionDays: 1);
            check(retain.Read().Any(r => r.AttemptId == kept) && retain.Read().Any(r => r.AttemptId == recent), "Disabling registration logging does not erase existing history");
            retain.Configure(true, retainFolder, retentionDays: 14);
            check(!retain.Read().Any(r => r.AttemptId == kept) && retain.Read().Any(r => r.AttemptId == recent) && new RegistrationJournal(retainSettings, localAppData).Preferences.RetentionDays == 14,
                "Saving a shorter retention period takes effect immediately and persists");
            journal.Configure(true, folder);
            check(new RegistrationJournal(preferences).Preferences == journal.Preferences, "Logging preference and chosen folder persist across restarts");
            var attempt = journal.Begin(record)!;
            var recovered = new RegistrationJournal(preferences).Read().Single();
            check(recovered.Outcome == RegistrationOutcome.Unknown && recovered.CompletedAt == null, "A crash after starting leaves an unknown attempt, never a successful registration");
            check(recovered.TargetSerial == "00123456" && recovered.DisplayName == "Alex Example" && recovered.UserPrincipalName == "alex@example.test" && recovered.Email == "different@example.test", "Journal preserves confirmed key and separately labelled user identity");
            check(!recovered.ResetBeforeEnrollment && recovered.ForcePinChangeOnFirstUse, "Reset and forced first-use PIN change remain independent columns");
            using (var lockDb = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(folder, "registrations.db")};Pooling=False"))
            {
                lockDb.Open();
                using var lease = lockDb.BeginTransaction();
                check(!journal.Complete(attempt, 0) && journal.PendingCount == 1, "A result-write failure retains CLI success in memory without repeating enrollment");
                check(journal.Read().Single().Outcome == RegistrationOutcome.Succeeded, "In-memory result supersedes the unresolved disk record in the list and export");
                check(new RegistrationJournal(preferences).Read().Single().Outcome == RegistrationOutcome.Unknown, "Unwritten success is never presented as persisted success after restart");
                var rejected = false;
                try { journal.Configure(true, Path.Combine(root, "other")); } catch (InvalidOperationException) { rejected = true; }
                check(rejected, "Folder cannot change while final outcomes await saving");
            }
            journal.RetryPending(); journal.RetryPending();
            check(journal.PendingCount == 0 && Directory.GetFiles(folder, "*.db").Length == 1 && new RegistrationJournal(preferences).Read().Single().Outcome == RegistrationOutcome.Succeeded, "Saving retry preserves attempt ID and writes exactly one completed record");
            var previous = journal.Read().Single();
            check(!journal.Complete(attempt, 7) && new RegistrationJournal(preferences).Read().Single() == previous, "Conflicting completion preserves the saved outcome");
            // Use a fresh service after deliberately testing an irreconcilable pending conflict.
            journal = new RegistrationJournal(preferences);
            var failed = journal.Begin(record with { AttemptId = Guid.NewGuid() });
            journal.Complete(failed, 7);
            var unknown = journal.Begin(record with { AttemptId = Guid.NewGuid() });
            journal.Complete(unknown, null);
            var all = journal.Read();
            check(all.Count == 3 && all.Count(r => r.Outcome == RegistrationOutcome.Succeeded) == 1 && all.Count(r => r.Outcome == RegistrationOutcome.FailedOrInterrupted) == 1 && all.Count(r => r.Outcome == RegistrationOutcome.Unknown) == 1, "Success, failure/interruption and unknown outcomes stay distinct");
            check(RegistrationJournal.Filter(all, tenantId, DateTime.Today, DateTime.Today, true).Count == 1 && RegistrationJournal.Filter(all, Guid.NewGuid().ToString(), null, null).Count == 0, "Date, tenant and success filters select the intended export rows");
            var csv = RegistrationJournal.Csv(all.Concat(all));
            check(csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == 4 && csv.Contains("\"'00123456\""), "CSV deduplicates attempts and preserves leading-zero serials as text");
            var hostile = record with { DisplayName = "=HYPERLINK(\"bad\")", Email = "+command@example.test", RegistrationName = "a;\"b\nline" };
            var escaped = RegistrationJournal.Csv([hostile]);
            check(escaped.Contains("\"'=HYPERLINK(\"\"bad\"\")\"") && escaped.Contains("\"'+command@example.test\"") && escaped.Contains("\"a;\"\"b\nline\""), "CSV quotes delimiters/newlines and neutralizes spreadsheet formulas");
            journal.Configure(false, folder);
            check(journal.Begin(record with { AttemptId = Guid.NewGuid() }) == null && journal.Read().Count == 3, "Disabling logging preserves history and stops future records");
            File.WriteAllText(Path.Combine(folder, "registrations.db"), "broken");
            var unreadable = false;
            try { journal.Read(); } catch (Microsoft.Data.Sqlite.SqliteException) { unreadable = true; }
            check(unreadable, "Corrupt history blocks a deceptively incomplete export");
            File.WriteAllText(preferences, "{broken");
            var invalid = new RegistrationJournal(preferences);
            check(invalid.SettingsError != null, "Corrupt preferences are surfaced instead of silently disabling enabled logging");
            var blocked = false;
            try { invalid.Begin(record); } catch (InvalidOperationException) { blocked = true; }
            check(blocked, "Enrollment cannot proceed with unreadable logging preference until explicitly resolved");

            var parsed = UserSearch.Parse($"ID  Display Name  Username  Email\n{userId}  Alex Example  upn@example.test  mail@example.test").Single();
            check(parsed.DisplayName == "Alex Example" && parsed.UserPrincipalName == "upn@example.test" && parsed.Email == "mail@example.test", "Named table columns preserve display name, UPN and a different email");
            var unnamed = UserSearch.Parse($"{userId}  Alex Example  upn@example.test  mail@example.test").Single();
            check(unnamed.DisplayName == "" && unnamed.Email == "" && unnamed.UserPrincipalName == "", "Unlabelled user output never guesses export identity fields");
            var absentEmail = UserSearch.Parse($"ID: {userId}\nUsername: upn@example.test\nEmail: None").Single();
            check(absentEmail.Email == "" && absentEmail.UserPrincipalName == "upn@example.test", "Missing email is not replaced with UPN");
            var fixedHeader = "ID".PadRight(38) + "Display name".PadRight(24) + "Username".PadRight(28) + "Email\n";
            var aligned = UserSearch.Parse(fixedHeader + userId.PadRight(38) + "Alex  Example".PadRight(24) + "upn@example.test".PadRight(28) + "\n").Single();
            check(aligned.DisplayName == "Alex  Example" && aligned.UserPrincipalName == "upn@example.test" && aligned.Email == "", "Fixed-width user columns preserve double spaces and a blank trailing email");
            var blankName = UserSearch.Parse(fixedHeader + userId.PadRight(38) + new string(' ', 24) + "upn@example.test".PadRight(28) + "mail@example.test\n").Single();
            check(blankName.DisplayName == "" && blankName.UserPrincipalName == "upn@example.test" && blankName.Email == "mail@example.test", "Empty display-name column cannot shift UPN into the name field");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
    private static void MeasureLogVolume(string root, RegistrationRecord sample, Action<bool, string> check)
    {
        Directory.CreateDirectory(root);
        try
        {
            var registrations = Path.Combine(root, "registrations");
            Directory.CreateDirectory(registrations);
            var history = new RegistrationJournal(Path.Combine(root, "settings.json"), root, null);
            var activity = new ActivityJournal(Path.Combine(root, "activity.json"), root, null);
            var now = DateTimeOffset.UtcNow;
            // Seed through SQLite in batches so fixture creation is outside the measurement.
            history.Configure(true, registrations);
            history.Begin(sample);
            activity.Configure(true, root, 30);
            activity.Append(new(now, "Info", "seed", ""));
            using var seed = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(registrations, "registrations.db")};Pooling=False");
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = "ATTACH DATABASE $activity AS events";
            cmd.Parameters.AddWithValue("$activity", Path.Combine(root, "activity.db"));
            cmd.ExecuteNonQuery();
            cmd.Parameters.Clear();
            cmd.CommandText = "DELETE FROM registrations; DELETE FROM events.activity";
            cmd.ExecuteNonQuery();
            for (var i = 1; i <= 10_000; i++)
            {
                if (cmd.Transaction == null) cmd.Transaction = seed.BeginTransaction();
                var stamp = now.AddSeconds(-i);
                var record = sample with { AttemptId = Guid.NewGuid(), StartedAt = stamp, DisplayName = i % 2 == 0 ? "Even" : "Odd" };
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO registrations VALUES ($id,$time,$record,NULL); INSERT INTO events.activity VALUES ($time,'Info',$label,'')";
                cmd.Parameters.AddWithValue("$id", record.AttemptId.ToString("N"));
                cmd.Parameters.AddWithValue("$time", stamp.UtcTicks);
                cmd.Parameters.AddWithValue("$record", System.Text.Json.JsonSerializer.Serialize(record, new System.Text.Json.JsonSerializerOptions
                    { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
                cmd.Parameters.AddWithValue("$label", record.DisplayName);
                cmd.ExecuteNonQuery();
                if (i is not (1000 or 10000)) continue;
                cmd.Transaction!.Commit();
                cmd.Transaction.Dispose();
                cmd.Transaction = null;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var activities = activity.ReadAsync(default).GetAwaiter().GetResult().Events;
                var activityMs = watch.ElapsedMilliseconds;
                watch.Restart();
                var rows = history.ReadAsync(default).GetAwaiter().GetResult();
                var readMs = watch.ElapsedMilliseconds;
                watch.Restart();
                var filtered = rows.Where(r => r.UserLabel == "Even").ToArray();
                var csv = RegistrationJournal.Csv(filtered);
                check(rows.Count == i && activities.Count == i && activities.Count(e => e.Message == "Even") == i / 2 &&
                    filtered[^1].AttemptId == record.AttemptId && csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1 + i / 2,
                    $"Both logs read {i} rows and a filtered CSV includes the oldest match");
                Console.WriteLine($"Volume {i}: activity read {activityMs} ms, registration read {readMs} ms, filter and CSV {watch.ElapsedMilliseconds} ms");
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
