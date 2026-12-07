using Tomlyn;
using Tomlyn.Model;

namespace YubiEnroll.Core;

public sealed record ProfileSetup(string Name, bool? Reset = false, int? MinPinLength = 6,
    bool? RequireAlwaysUv = false, bool? RequireEa = false, bool? ForcePinChange = false,
    bool? RandomPin = true, int? RandomPinLength = 6, string? HandoverSubject = null, string? HandoverMessage = null)
{
    public ProfileSetup Validate()
    {
        var name = Name.Trim();
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
            throw new ArgumentException("Profile name must contain 1–80 characters without control characters.");
        if (MinPinLength is < 4 or > 63 || RandomPinLength is < 4 or > 63)
            throw new ArgumentException("PIN lengths must be between 4 and 63, or empty for the CLI default.");
        if (RandomPin == true && MinPinLength.HasValue && RandomPinLength.HasValue && RandomPinLength < MinPinLength)
            throw new ArgumentException("Generated PIN length cannot be shorter than the minimum PIN length.");
        var subject = string.IsNullOrWhiteSpace(HandoverSubject) ? null : HandoverSubject.Trim();
        var message = string.IsNullOrWhiteSpace(HandoverMessage) ? null : HandoverMessage.ReplaceLineEndings("\n");
        if (subject is { Length: > 255 } || subject?.Any(char.IsControl) == true)
            throw new ArgumentException("The handover subject must fit on one line of up to 255 characters.");
        if (message is { Length: > 8192 })
            throw new ArgumentException("The handover message must contain at most 8192 characters.");
        return this with { Name = name, HandoverSubject = subject, HandoverMessage = message };
    }
}

public static class ProfileConfigWriter
{
    private static TomlTable Model(string? text)
    {
        ConfigReader.Parse(text ?? "");
        return Toml.ToModel(text ?? "");
    }

    // App text lives alongside the CLI configuration, outside the native enrollment profiles.
    internal const string HandoverSection = "passkey_desk_handover";

    internal static TomlTable Table(TomlTable model, string key)
    {
        if (!model.TryGetValue(key, out var value)) return new();
        return value as TomlTable ?? throw new InvalidDataException($"{key} must be a TOML table.");
    }

    internal static TomlTable HandoverFields(ProfileSetup setup)
    {
        var fields = new TomlTable();
        if (setup.HandoverSubject != null) fields["subject"] = setup.HandoverSubject;
        if (setup.HandoverMessage != null) fields["message"] = setup.HandoverMessage;
        return fields;
    }

    private static void SaveHandovers(TomlTable model, TomlTable handovers)
    {
        if (handovers.Count == 0) model.Remove(HandoverSection);
        else model[HandoverSection] = handovers;
    }

    public static ProfileSetup Read(string text, string name)
        => Read(Toml.ToModel(text), name);

    internal static ProfileSetup Read(TomlTable model, string name)
    {
        var profiles = Table(model, "profiles");
        if (!profiles.TryGetValue(name, out var value) || value is not TomlTable table)
            throw new InvalidOperationException("The selected profile no longer exists. Reload the configuration.");
        bool? Flag(string key) => !table.TryGetValue(key, out var v) ? null :
            v is bool b ? b : throw new InvalidDataException($"Profile setting {key} must be true or false.");
        int? Number(string key) => !table.TryGetValue(key, out var v) ? null :
            v is long n && n is >= 4 and <= 63 ? (int)n : throw new InvalidDataException($"Profile setting {key} must be an integer between 4 and 63.");
        var handover = Table(Table(model, HandoverSection), name);
        string? Text(string key) => !handover.TryGetValue(key, out var v) ? null :
            v as string ?? throw new InvalidDataException($"Handover {key} must be text.");
        return new(name, Flag("reset"), Number("min_pin_length"), Flag("require_always_uv"), Flag("require_ea"),
            Flag("force_pin_change"), Flag("random_pin"), Number("random_pin_length"), Text("subject"), Text("message")?.ReplaceLineEndings("\n"));
    }

    public static string Build(string? existing, ProfileSetup request, string? editName = null)
    {
        var setup = request.Validate();
        var model = Model(existing);
        var profiles = Table(model, "profiles");
        TomlTable profile;
        if (editName == null)
        {
            if (profiles.Keys.Any(x => x.Equals(setup.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A profile with this name already exists. Choose another name or edit that profile.");
            profile = new();
        }
        else
        {
            if (!profiles.TryGetValue(editName, out var value) || value is not TomlTable table)
                throw new InvalidOperationException("The selected profile no longer exists. Reload the configuration.");
            if (profiles.Keys.Any(x => x != editName && x.Equals(setup.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A profile with this name already exists.");
            if (setup.Name != editName)
            {
                profiles.Remove(editName);
                if (model.TryGetValue("providers", out var providers) && providers is TomlTable tenants)
                    foreach (var tenant in tenants.Values.OfType<TomlTable>())
                        if (tenant.TryGetValue("profile", out var reference) && reference is string name && name == editName)
                            tenant["profile"] = setup.Name;
            }
            profile = table; // Preserve unknown fields on the edited profile.
        }
        void Set(string key, object? value)
        {
            if (value == null) profile.Remove(key);
            else profile[key] = value;
        }
        Set("reset", setup.Reset);
        Set("min_pin_length", setup.MinPinLength.HasValue ? (long)setup.MinPinLength.Value : null);
        Set("require_always_uv", setup.RequireAlwaysUv);
        Set("require_ea", setup.RequireEa);
        Set("force_pin_change", setup.ForcePinChange);
        Set("random_pin", setup.RandomPin);
        Set("random_pin_length", setup.RandomPinLength.HasValue ? (long)setup.RandomPinLength.Value : null);
        profiles[setup.Name] = profile;
        model["profiles"] = profiles;
        var handovers = Table(model, HandoverSection);
        if (editName != null) handovers.Remove(editName);
        var fields = HandoverFields(setup);
        if (fields.Count > 0) handovers[setup.Name] = fields;
        else handovers.Remove(setup.Name);
        SaveHandovers(model, handovers);
        // Serialize all values, including unknown provider endpoints and unrelated profile settings.
        // Formatting/comments can change; ConfigFileWriter keeps the original file as a backup.
        var result = Toml.FromModel(model);
        if (Read(result, setup.Name) != setup)
            throw new InvalidDataException("Saved profile settings did not match the requested values.");
        return result;
    }

    public static string? Save(ConfigSnapshot expected, ProfileSetup setup, string? editName = null) =>
        ConfigFileWriter.Save(expected, Build(expected.Text, setup, editName));

    public static string Remove(string text, string name)
    {
        Read(text, name);
        var model = Model(text);
        Table(model, "profiles").Remove(name);
        var handovers = Table(model, HandoverSection);
        handovers.Remove(name);
        SaveHandovers(model, handovers);
        if (model.TryGetValue("providers", out var value) && value is TomlTable tenants)
            foreach (var tenant in tenants.Values.OfType<TomlTable>())
                if (tenant.TryGetValue("profile", out var reference) && reference is string p && p == name) tenant.Remove("profile");
        return Toml.FromModel(model);
    }
}
