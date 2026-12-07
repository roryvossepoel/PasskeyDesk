using Tomlyn;
using Tomlyn.Model;
using YubiEnroll.Core;

internal static class HandoverTests
{
    internal static void Run(Action<bool, string> check)
    {
        var nl = new ProfileSetup("NL", ForcePinChange: true, HandoverSubject: "Sleutel voor {DisplayName}",
            HandoverMessage: "Beste {DisplayName},\nAccount: {UserPrincipalName}\nSleutel: {SerialNumber}\nEigen instructie. PIN: {Pin}");
        var en = nl with { Name = "EN", HandoverSubject = "Your key", HandoverMessage = "Hello {DisplayName}. Use {Pin}." };
        var local = new AppPreferences(new(Path.GetTempPath(), 30), true, true, false, HandoverTemplate: "Local default");
        (string Subject, string Message) Render(ProfileSetup profile, DeskPolicy? policy = null, AppPreferences? prefs = null) =>
            HandoverMessage.Render(profile, policy, prefs, "Alex", "alex@example.test", "123", "001234");
        var text = ProfileConfigWriter.Build(ProfileConfigWriter.Build(null, nl), en);
        check(ProfileConfigWriter.Read(text, "NL") == nl && ProfileConfigWriter.Read(text, "EN") == en,
            "Two languages have independent handover text with identical key settings");
        var profiles = (TomlTable)Toml.ToModel(text)["profiles"];
        check(((TomlTable)profiles["NL"]).Keys.Order().SequenceEqual(((TomlTable)profiles["EN"]).Keys.Order())
            && ((TomlTable)profiles["NL"]).Count == 7, "Native CLI profiles contain only key settings");
        var dutch = Render(nl);
        check(dutch.Subject == "Sleutel voor Alex" && dutch.Message.ReplaceLineEndings("\n") ==
            "Beste Alex,\nAccount: alex@example.test\nSleutel: 123\nEigen instructie. PIN: 001234",
            "Render the registration data and preserve leading zeros in the PIN");
        check(Render(en) == ("Your key", "Hello Alex. Use 001234.") && Render(en with { ForcePinChange = false }) == Render(en),
            "Free text stays as entered for both first-use PIN settings");
        var legacy = nl with { HandoverMessage = "{PinLabel}: {InitialPin} {PinChangeInstruction}" };
        check(Render(legacy).Message == "Temporary PIN: 001234 Change your PIN on first use." &&
            Render(legacy with { ForcePinChange = false }).Message == "PIN: 001234", "Existing templates still render both PIN cases");
        var policyValues = new Dictionary<string, object?> { ["Template"] = "Managed global" };
        var profileJson = System.Text.Json.JsonSerializer.Serialize(new[] { new {
            name = "NL", reset = false, minPinLength = 6, alwaysUv = false, requireEa = false, forcePinChange = true,
            randomPin = true, randomPinLength = 6, handoverSubject = nl.HandoverSubject, handoverMessage = nl.HandoverMessage } });
        DeskPolicy? Managed(bool profilesManaged) => DeskPolicy.Read(key => key switch
        {
            @"AppSettings\Handover" => policyValues,
            @"YubiEnroll\Profiles" when profilesManaged => new Dictionary<string, object?> { ["ProfilesJson"] = profileJson },
            _ => null
        }, "", "");
        var old = new ProfileSetup("Old");
        check(Render(nl, Managed(false), local).Message == "Managed global" && Render(nl, Managed(true), local) == dutch &&
            Render(old, Managed(true), local).Message == "Managed global", "Managed profile, global policy and local profile precedence");
        check(Render(old, null, local).Message == "Local default" && Render(old).Subject == HandoverMessage.DefaultSubject &&
            Render(old).Message.EndsWith("PIN: 001234"), "Old profiles use the global or built-in defaults");
        var draft = HandoverMessage.EmailDraft("alex@example.test", "Key & PIN", "First\r\n#123 + 4");
        check(draft == "mailto:alex@example.test?subject=Key%20%26%20PIN&body=First%0D%0A%23123%20%2B%204", "Email draft encodes the reviewed subject and message");
        var transfer = ConfigTransfer.Export(text);
        check(ProfileConfigWriter.Read(ConfigTransfer.PrepareImport(null, transfer, null), "NL") == nl, "Handover follows profile export and import");
        var renamed = ProfileConfigWriter.Build(text, nl with { Name = "Balie" }, "NL");
        check(ProfileConfigWriter.Read(renamed, "Balie") == nl with { Name = "Balie" } && !renamed.Contains(".NL]"),
            "Renaming a profile moves its handover text");
        var removed = ProfileConfigWriter.Remove(renamed, "Balie");
        check(!removed.Contains("Eigen instructie") && ProfileConfigWriter.Read(removed, "EN") == en, "Removing a profile removes only its handover");
        var cleared = ProfileConfigWriter.Build(removed, en with { HandoverSubject = " ", HandoverMessage = "" }, "EN");
        check(!cleared.Contains("passkey_desk_handover") && ProfileConfigWriter.Read(cleared, "EN").HandoverSubject == null,
            "Clearing both fields restores inheritance and removes empty metadata");
    }
}
