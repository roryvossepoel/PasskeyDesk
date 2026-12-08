using Tomlyn;
using Tomlyn.Model;
using YubiEnroll.Core;

internal static class HandoverTests
{
    internal static void Run(Action<bool, string> check)
    {
        var nl = new ProfileSetup("NL", ForcePinChange: true,
            HandoverMessage: "Beste {DisplayName},\nAccount: {UserPrincipalName}\nSleutel: {SerialNumber}\nEigen instructie. PIN: {Pin}");
        var en = nl with { Name = "EN", HandoverMessage = "Hello {DisplayName}. Use {Pin}." };
        string Render(ProfileSetup profile) => HandoverMessage.Format(profile.HandoverMessage ?? "", "Alex",
            "alex@example.test", "123", "001234", profile.ForcePinChange == true);
        var text = ProfileConfigWriter.Build(ProfileConfigWriter.Build(null, nl), en);
        check(ProfileConfigWriter.Read(text, "NL") == nl && ProfileConfigWriter.Read(text, "EN") == en,
            "Two languages have independent handover text with identical key settings");
        var profiles = (TomlTable)Toml.ToModel(text)["profiles"];
        check(((TomlTable)profiles["NL"]).Keys.Order().SequenceEqual(((TomlTable)profiles["EN"]).Keys.Order())
            && ((TomlTable)profiles["NL"]).Count == 7, "Native CLI profiles contain only key settings");
        var dutch = Render(nl);
        check(dutch.ReplaceLineEndings("\n") ==
            "Beste Alex,\nAccount: alex@example.test\nSleutel: 123\nEigen instructie. PIN: 001234",
            "Render the registration data and preserve leading zeros in the PIN");
        check(Render(en) == "Hello Alex. Use 001234." && Render(en with { ForcePinChange = false }) == Render(en),
            "Free text stays as entered for both first-use PIN settings");
        var legacy = nl with { HandoverMessage = "{PinLabel}: {InitialPin} {PinChangeInstruction}" };
        check(Render(legacy) == "Temporary PIN: 001234 Change your PIN on first use." &&
            Render(legacy with { ForcePinChange = false }) == "PIN: 001234", "Existing templates still render both PIN cases");
        var defaults = AppPreferences.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "settings.json"));
        var oldPolicy = DeskPolicy.Read(k => k == @"AppSettings\Handover"
            ? new Dictionary<string, object?> { ["Template"] = "Obsolete" } : null, "", "");
        check(!defaults.AllowHandoverMessages && oldPolicy == null && Render(new("Empty")) == "",
            "Messages default to off and old templates do not supply a message");
        var transfer = ConfigTransfer.Export(text);
        check(ProfileConfigWriter.Read(ConfigTransfer.PrepareImport(null, transfer, null), "NL") == nl, "Handover follows profile export and import");
        var renamed = ProfileConfigWriter.Build(text, nl with { Name = "Balie" }, "NL");
        check(ProfileConfigWriter.Read(renamed, "Balie") == nl with { Name = "Balie" } && !renamed.Contains(".NL]"),
            "Renaming a profile moves its handover text");
        var removed = ProfileConfigWriter.Remove(renamed, "Balie");
        check(!removed.Contains("Eigen instructie") && ProfileConfigWriter.Read(removed, "EN") == en, "Removing a profile removes only its handover");
        var cleared = ProfileConfigWriter.Build(removed, en with { HandoverMessage = "  " }, "EN");
        check(!cleared.Contains("passkey_desk_handover") && ProfileConfigWriter.Read(cleared, "EN").HandoverMessage == null,
            "Clearing the message removes empty metadata");
    }
}
