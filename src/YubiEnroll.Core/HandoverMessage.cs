using System.Text.RegularExpressions;

namespace YubiEnroll.Core;

public static class HandoverMessage
{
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
        }).ReplaceLineEndings(Environment.NewLine).Trim();
}
