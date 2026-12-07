using System.Text.RegularExpressions;

namespace YubiEnroll.Core;

public static class HandoverMessage
{
    public const string DefaultSubject = "Your YubiKey is ready to use";
    public const string Default = "Hello {DisplayName},\r\n\r\nYour YubiKey (serial {SerialNumber}) has been registered for {UserPrincipalName}.\r\nPIN: {Pin}";
    public static string Template(DeskPolicy? policy, AppPreferences? local) =>
        policy?.HandoverTemplate ?? local?.HandoverTemplate ?? Default;

    public static (string Subject, string Message) Render(ProfileSetup profile, DeskPolicy? policy, AppPreferences? local,
        string name, string upn, string serial, string pin)
    {
        var managed = policy?.ManagedProfile(profile.Name);
        var template = managed?.HandoverMessage ?? policy?.HandoverTemplate ?? profile.HandoverMessage ?? Template(null, local);
        string Expand(string text) => Format(text, name, upn, serial, pin, profile.ForcePinChange == true);
        return (Expand(managed?.HandoverSubject ?? profile.HandoverSubject ?? DefaultSubject).ReplaceLineEndings(" "),
            Expand(template).ReplaceLineEndings(Environment.NewLine));
    }

    public static string EmailDraft(string recipient, string subject, string message)
    {
        var to = Uri.EscapeDataString(recipient.Trim()).Replace("%40", "@");
        return $"mailto:{to}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(message)}";
    }

    public static string PinLabel(bool change) => change ? "Temporary PIN" : "PIN";

    public static string Format(string template, string name, string upn, string serial, string pin, bool change) =>
        Regex.Replace(template, @"\{(?:DisplayName|UserPrincipalName|SerialNumber|PinLabel|Pin|InitialPin|PinChangeInstruction)\}", m => m.Value switch
        {
            "{DisplayName}" => string.IsNullOrWhiteSpace(name) ? upn : name,
            "{UserPrincipalName}" => upn,
            "{SerialNumber}" => serial,
            "{Pin}" or "{InitialPin}" => pin,
            "{PinLabel}" => PinLabel(change),
            _ => change ? "Change your PIN on first use." : ""
        }).Trim();
}
