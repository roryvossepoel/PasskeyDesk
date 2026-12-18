using System.Globalization;

namespace YubiEnroll.Core;

public sealed record RegistrationDates(DateTimeOffset? Registered, DateTimeOffset? LastUsed);

// Keep optional display metadata out of the identity used to confirm and delete a registration.
public sealed record RegistrationCard(RegisteredCredential Credential, RegistrationDates? Dates)
{
    public string? MatchedSerial { get; init; }
    public string MatchLabel => MatchedSerial is { Length: > 0 } serial && !Name.Contains(serial, StringComparison.Ordinal)
        ? $"On connected YubiKey · {serial}" : "On connected YubiKey";
    public bool Matches(LocalPasskey local)
    {
        if (!Credential.IsYubicoHardware ||
            !(string.Equals(local.Service, "login.microsoft.com", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(local.Service, NativeEnrollmentGraph.EntraRelyingParty, StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrEmpty(local.Id)) return false;
        // Graph fido2Methods uses base64url and a final digit for the omitted padding.
        string base64;
        try { base64 = Convert.ToBase64String(Convert.FromHexString(local.Id)); }
        catch (FormatException) { return false; }
        var body = base64.TrimEnd('=');
        var expected = body.Replace('+', '-').Replace('/', '_') + (char)('0' + base64.Length - body.Length);
        return string.Equals(Id, expected, StringComparison.Ordinal);
    }
    public string Name => Credential.Name;
    public string Model => Credential.Model;
    public string Id => Credential.Id;
    private static string LocalDate(DateTimeOffset? date) =>
        date?.ToLocalTime().ToString("G", CultureInfo.CurrentCulture) ?? "Unknown";
    public string DateLine => $"Registered: {LocalDate(Dates?.Registered)}   ·   Last used: {LocalDate(Dates?.LastUsed)}";
}
