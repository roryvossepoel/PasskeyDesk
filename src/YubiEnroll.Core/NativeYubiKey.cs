using System.Diagnostics;
using System.Formats.Cbor;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Yubico.Core.Devices.SmartCard;
using Yubico.Core.Iso7816;
using Yubico.YubiKey;
using Yubico.YubiKey.Fido2;
using Yubico.YubiKey.Fido2.Commands;
using Yubico.YubiKey.Fido2.Cose;
using Yubico.YubiKey.Management.Commands;

namespace YubiEnroll.Core;

public enum NativePinRequest { Existing, New }

public sealed record NativeRegistrationResult(NativeEnrollmentCredential Credential, string? GeneratedPin);

public static class NativeYubiKey
{
    private static readonly TimeSpan KeyReinsertionTimeout = TimeSpan.FromSeconds(45);

    public static Task<KeyInventory> DiscoverAsync(CancellationToken ct = default) =>
        Task.Run(() => Discover(ct), ct);

    public static Task<KeyStatus> ReadStatusAsync(ResetKey key, CancellationToken ct = default) =>
        Task.Run(() => WithKey(key, selected => selected.Status(), ct), ct);

    public static async Task<FidoCapabilities> ReadCapabilitiesAsync(ResetKey key, CancellationToken ct = default) =>
        (await ReadStatusAsync(key, ct).ConfigureAwait(false)).Capabilities
            ?? throw new InvalidOperationException("The selected YubiKey's FIDO2 capabilities could not be verified.");

    public static Task<IReadOnlyList<LocalPasskey>> ListAsync(ResetKey key, string pin, CancellationToken ct = default) =>
        OperatePasskeysAsync(key, pin, null, ct);

    public static Task<IReadOnlyList<LocalPasskey>> RemoveAsync(ResetKey key, string pin, LocalPasskey confirmed, CancellationToken ct = default) =>
        OperatePasskeysAsync(key, pin, confirmed ?? throw new ArgumentNullException(nameof(confirmed)), ct);

    public static Task ResetAsync(ResetKey key, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => SafeRun(() => { Reset(key, progress, ct); return true; }, ct), ct);

    public static Task<NativeRegistrationResult> RegisterAsync(ResetKey key, ProfileSetup profile, NativeEnrollmentOptions options,
        bool addPasskey, Func<NativePinRequest, string?> requestPin, IProgress<string>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => SafeRun(() => Register(key, profile, options, addPasskey, requestPin, progress, ct), ct), ct);

    // Opens a verified key only to read getInfo. No FIDO reset, PIN or credential writes.
    public static Task<NativeCredentialPreflight> CheckCredentialRequestAsync(
        ResetKey key, NativeEnrollmentOptions options, ProfileSetup profile, bool addPasskey, CancellationToken ct = default) =>
        Task.Run(() => WithKey(key,
            selected => NativeCredentialPreflight.Inspect(options, selected.Session.AuthenticatorInfo, profile, addPasskey), ct), ct);

    private static KeyInventory Discover(CancellationToken ct)
    {
        var keys = new List<ResetKey>();
        var readers = new List<NfcReaderStatus>();
        int unavailable = 0, nfcUnavailable = 0;
        try
        {
            foreach (var device in YubiKeyDevice.FindByTransport(Transport.HidFido))
            {
                ct.ThrowIfCancellationRequested();
                if (device.SerialNumber is > 0 && device.EnabledUsbCapabilities.HasFlag(YubiKeyCapabilities.Fido2))
                    keys.Add(Identify(device, null));
                else
                    unavailable++;
            }
        }
        catch (UnauthorizedAccessException) { unavailable++; }
        catch (Exception ex) when (IsHardwareError(ex)) { unavailable++; }

        try
        {
            foreach (var reader in PhysicalReaders())
            {
                ct.ThrowIfCancellationRequested();
                var knownNfc = IsKnownNfcReader(reader);
                if (reader.Atr is null)
                {
                    readers.Add(new(reader.Path, knownNfc, "empty"));
                    continue;
                }

                try
                {
                    using var card = new BoundCard(reader);
                    var info = ReadCardInfo(card);
                    if (info.SerialNumber is > 0 && info.EnabledNfcCapabilities.HasFlag(YubiKeyCapabilities.Fido2))
                    {
                        keys.Add(Identify(info, reader.Path));
                        readers.Add(new(reader.Path, true, "ready"));
                    }
                    else
                    {
                        // An unrelated contact reader is not evidence of an NFC key.
                        var verifiedNfc = knownNfc || info.EnabledNfcCapabilities != YubiKeyCapabilities.None;
                        readers.Add(new(reader.Path, verifiedNfc, verifiedNfc ? "unsupported" : "contact"));
                        if (verifiedNfc) nfcUnavailable++;
                    }
                }
                catch (Exception ex) when (IsHardwareError(ex) || ex is NativeKeyException)
                {
                    readers.Add(new(reader.Path, knownNfc, "unavailable"));
                    if (knownNfc) nfcUnavailable++;
                }
            }
        }
        catch (Exception ex) when (IsHardwareError(ex)) { nfcUnavailable++; }

        var valid = keys.GroupBy(k => (k.Serial, k.Reader)).Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        unavailable += keys.Count(k => !k.IsNfc) - valid.Count(k => !k.IsNfc);
        nfcUnavailable += keys.Count(k => k.IsNfc) - valid.Count(k => k.IsNfc);
        var verifiedReaders = readers.Select(r => r.State == "ready" && valid.Count(k => k.Reader == r.Name) != 1
            ? r with { State = "ambiguous" } : r).ToArray();
        return new(valid, unavailable, nfcUnavailable, verifiedReaders.Length, verifiedReaders);
    }

    private static IEnumerable<ISmartCardDevice> PhysicalReaders() => SmartCardDevice.GetSmartCardDevices()
        .Where(r => r.Kind != SmartCardConnectionKind.Usb && !string.IsNullOrWhiteSpace(r.Path) &&
            !r.Path.Contains("YubiKey", StringComparison.OrdinalIgnoreCase) &&
            !Regex.IsMatch(r.Path, @"\b(?:Windows Hello|Microsoft Passport|virtual|TPM)\b", RegexOptions.IgnoreCase));

    private static bool IsKnownNfcReader(ISmartCardDevice reader) => reader.Kind == SmartCardConnectionKind.Nfc ||
        Regex.IsMatch(reader.Path, @"\b(?:NFC|contactless|PICC)\b|\bOMNIKEY\s*5022\b", RegexOptions.IgnoreCase);

    private static string Firmware(IYubiKeyDeviceInfo info) =>
        $"{info.FirmwareVersion.Major}.{info.FirmwareVersion.Minor}.{info.FirmwareVersion.Patch}";

    private static ResetKey Identify(IYubiKeyDeviceInfo info, string? reader)
    {
        var serial = info.SerialNumber is > 0 ? info.SerialNumber.Value.ToString(CultureInfo.InvariantCulture)
            : throw MissingKey();
        var nfc = reader != null || info.AvailableNfcCapabilities != YubiKeyCapabilities.None;
        var model = info.IsSkySeries ? (nfc ? "Security Key NFC" : "Security Key") : info.FormFactor switch
        {
            FormFactor.UsbAKeychain when info.FirmwareVersion.Major == 5 => nfc ? "YubiKey 5 NFC" : "YubiKey 5",
            FormFactor.UsbCKeychain when info.FirmwareVersion.Major == 5 => nfc ? "YubiKey 5C NFC" : "YubiKey 5C",
            FormFactor.UsbANano when info.FirmwareVersion.Major == 5 => "YubiKey 5 Nano",
            FormFactor.UsbCNano when info.FirmwareVersion.Major == 5 => "YubiKey 5C Nano",
            FormFactor.UsbCLightning when info.FirmwareVersion.Major == 5 => "YubiKey 5Ci",
            FormFactor.UsbABiometricKeychain => "YubiKey Bio",
            FormFactor.UsbCBiometricKeychain => "YubiKey C Bio",
            _ => "YubiKey"
        };
        if (info.IsFipsSeries) model += " FIPS";
        return new(serial, $"{model} ({Firmware(info)})", reader);
    }

    private static bool Matches(ResetKey key, IYubiKeyDeviceInfo info) =>
        info.SerialNumber is > 0 && info.SerialNumber.Value.ToString(CultureInfo.InvariantCulture) == key.Serial &&
        key.Model.EndsWith($"({Firmware(info)})", StringComparison.Ordinal);

    private static NativeKeyException MissingKey() =>
        new("The selected YubiKey is missing, ambiguous or changed. Select the key again.");

    private static T WithKey<T>(ResetKey key, Func<SelectedKey, T> operation, CancellationToken ct) =>
        SafeRun(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var selected = Open(key);
            ct.ThrowIfCancellationRequested();
            return operation(selected);
        }, ct);

    private static SelectedKey Open(ResetKey key)
    {
        _ = KeyResetService.Selector(key);
        if (!key.IsNfc)
        {
            var devices = YubiKeyDevice.FindByTransport(Transport.HidFido).Where(d => Matches(key, d)).Take(2).ToArray();
            if (devices.Length != 1) throw MissingKey();
            var session = new Fido2Session(devices[0]);
            try
            {
                // Check identity on the same HID handle used to read or change FIDO2.
                var info = ReadDeviceInfo(session.Connection, hid: true);
                if (!Matches(key, info) || !info.EnabledUsbCapabilities.HasFlag(YubiKeyCapabilities.Fido2))
                    throw MissingKey();
                return new(key, info, session, null);
            }
            catch { session.Dispose(); throw; }
        }

        var readers = PhysicalReaders().Where(r => string.Equals(r.Path, key.Reader, StringComparison.Ordinal)).Take(2).ToArray();
        if (readers.Length != 1 || readers[0].Atr is null) throw MissingKey();
        var card = new BoundCard(readers[0]);
        try
        {
            var info = ReadCardInfo(card);
            if (!Matches(key, info) || !info.EnabledNfcCapabilities.HasFlag(YubiKeyCapabilities.Fido2))
                throw MissingKey();
            // The management and FIDO2 connections share one already-open PC/SC handle.
            return new(key, info, new Fido2Session(new YubiKeyDevice(card, info)), card);
        }
        catch { card.Dispose(); throw; }
    }

    private static YubiKeyDeviceInfo ReadCardInfo(BoundCard card)
    {
        using var management = new YubiKeyDevice(card, new YubiKeyDeviceInfo()).Connect(YubiKeyApplication.Management);
        return ReadDeviceInfo(management, hid: false);
    }

    // The SDK exposes parsed management pages but keeps its aggregate device-info helper internal.
    private static YubiKeyDeviceInfo ReadDeviceInfo(IYubiKeyConnection connection, bool hid)
    {
        const int SerialTag = 0x02, UsbAvailableTag = 0x01, UsbEnabledTag = 0x03, FormFactorTag = 0x04, FirmwareTag = 0x05;
        const int NfcAvailableTag = 0x0d, NfcEnabledTag = 0x0e, MorePagesTag = 0x10, FipsCapableTag = 0x14, ResetBlockedTag = 0x18;
        var tags = new Dictionary<int, ReadOnlyMemory<byte>>();
        for (byte page = 0; page < 16; page++)
        {
            IYubiKeyResponseWithData<Dictionary<int, ReadOnlyMemory<byte>>> response = hid
                ? connection.SendCommand(new Yubico.YubiKey.U2f.Commands.GetPagedDeviceInfoCommand { Page = page })
                : connection.SendCommand(new GetPagedDeviceInfoCommand { Page = page });
            if (response.Status != ResponseStatus.Success)
                throw new NativeKeyException("Could not verify the selected YubiKey's identity.");
            var data = response.GetData();
            foreach (var pair in data)
                if (pair.Key != MorePagesTag && !tags.TryAdd(pair.Key, pair.Value) &&
                    !tags[pair.Key].Span.SequenceEqual(pair.Value.Span))
                    throw MissingKey();
            if (!data.TryGetValue(MorePagesTag, out var remaining) || remaining.IsEmpty || remaining.Span[^1] == 0)
            {
                int Number(int tag)
                {
                    if (!tags.TryGetValue(tag, out var bytes) || bytes.Length > 4) return 0;
                    uint value = 0;
                    foreach (var octet in bytes.Span) value = (value << 8) | octet;
                    return value <= int.MaxValue ? (int)value : 0;
                }
                if (!tags.TryGetValue(FirmwareTag, out var firmware) || firmware.Length != 3 || Number(SerialTag) == 0)
                    throw MissingKey();
                var factor = Number(FormFactorTag);
                return new YubiKeyDeviceInfo
                {
                    SerialNumber = Number(SerialTag),
                    FirmwareVersion = new FirmwareVersion(firmware.Span[0], firmware.Span[1], firmware.Span[2]),
                    FormFactor = (FormFactor)(factor & 0x0f),
                    IsFipsSeries = (factor & 0x80) != 0,
                    IsSkySeries = (factor & 0x40) != 0,
                    AvailableUsbCapabilities = (YubiKeyCapabilities)Number(UsbAvailableTag),
                    EnabledUsbCapabilities = (YubiKeyCapabilities)Number(UsbEnabledTag),
                    AvailableNfcCapabilities = (YubiKeyCapabilities)Number(NfcAvailableTag),
                    EnabledNfcCapabilities = (YubiKeyCapabilities)Number(NfcEnabledTag),
                    FipsCapable = (YubiKeyCapabilities)Number(FipsCapableTag),
                    ResetBlocked = (YubiKeyCapabilities)Number(ResetBlockedTag)
                };
            }
        }

        throw new NativeKeyException("Could not verify all pages of the selected YubiKey's device information.");
    }

    private sealed class BoundCard(ISmartCardDevice device) : ISmartCardDevice, IDisposable
    {
        private readonly ISmartCardConnection connection = device.Connect();
        public string Path => device.Path;
        public string? ParentDeviceId => device.ParentDeviceId;
        public DateTime LastAccessed => device.LastAccessed;
        public AnswerToReset? Atr => device.Atr;
        public SmartCardConnectionKind Kind => device.Kind;
        public ISmartCardConnection Connect() => new CardLease(connection);
        public void Dispose() => connection.Dispose();

        private sealed class CardLease(ISmartCardConnection connection) : ISmartCardConnection
        {
            public IDisposable BeginTransaction(out bool cardWasReset)
            {
                var transaction = connection.BeginTransaction(out cardWasReset);
                if (!cardWasReset) return transaction;
                transaction.Dispose();
                throw MissingKey();
            }
            public ResponseApdu Transmit(CommandApdu command) => connection.Transmit(command);
            // The owning BoundCard outlives each SDK session on this single PC/SC handle.
            public void Dispose() { }
        }
    }

    private sealed class SelectedKey(ResetKey key, IYubiKeyDeviceInfo device, Fido2Session session, BoundCard? card) : IDisposable
    {
        internal Fido2Session Session => session;

        internal KeyStatus Status()
        {
            var info = session.AuthenticatorInfo;
            bool Has(string option) => info.Options?.ContainsKey(option) == true;
            bool Enabled(string option) => info.GetOptionValue(option) == OptionValue.True;
            var resetTransports = info.TransportsForReset;
            var pin = Has("clientPin") ? Enabled("clientPin") : (bool?)null;
            var pinState = pin switch { true => FidoPinState.Set, false => FidoPinState.NotSet, _ => FidoPinState.Unsupported };
            if (pin == true)
            {
                var retries = session.Connection.SendCommand(new GetPinRetriesCommand());
                if (retries.Status == ResponseStatus.Success && retries.GetData().retriesRemaining == 0)
                    pinState = FidoPinState.Blocked;
            }

            var maximum = device.FormFactor is FormFactor.UsbCBiometricKeychain or FormFactor.UsbABiometricKeychain &&
                device.EnabledUsbCapabilities.HasFlag(YubiKeyCapabilities.Piv) ? Math.Min(info.MaximumPinLength, 8) : info.MaximumPinLength;
            var minimum = info.MinimumPinLength ?? 4;
            if (minimum is < 4 or > 63 || maximum < minimum || maximum > 63)
                throw new NativeKeyException("The selected YubiKey reported unsupported FIDO2 PIN limits.");

            var capabilities = new FidoCapabilities(key.Serial, Firmware(device), Has("clientPin"), Enabled("rk"),
                Enabled("authnrCfg") && Enabled("setMinPINLength"), Has("alwaysUv"), Enabled("alwaysUv"), Has("ep"),
                minimum, maximum, device.ResetBlocked.HasFlag(YubiKeyCapabilities.Fido2),
                resetTransports.Count == 0 || resetTransports.Contains("usb"),
                device.FipsCapable.HasFlag(YubiKeyCapabilities.Fido2), info.ForcePinChange == true, key.IsNfc,
                resetTransports.Count == 0 || resetTransports.Contains("nfc"),
                Enabled("credMgmt") || Enabled("credentialMgmtPreview"), pin);
            return new(key, pinState, capabilities);
        }

        public void Dispose()
        {
            try { session.Dispose(); }
            finally { card?.Dispose(); }
        }
    }

    private static Task<IReadOnlyList<LocalPasskey>> OperatePasskeysAsync(ResetKey key, string pin, LocalPasskey? confirmed, CancellationToken ct) =>
        Task.Run(() => WithKey<IReadOnlyList<LocalPasskey>>(key, selected =>
        {
            var status = selected.Status();
            if (status.ListingUnsupported) throw new NativeKeyException("This YubiKey does not support listing stored passkeys.");
            if (status.Pin != FidoPinState.Set) throw new NativeKeyException(status.PinLabel);
            if (status.Capabilities?.ForcePinChange == true)
                throw new NativeKeyException("Change this YubiKey's FIDO PIN before managing its passkeys.");

            var bytes = EncodePin(pin, 1, 63);
            try
            {
                var session = selected.Session;
                session.KeyCollector = PinCollector(bytes, null, ct);
                VerifyPin(session, bytes, PinUvAuthTokenPermissions.CredentialManagement, null);
                var rows = ReadPasskeys(session, ct);
                if (confirmed is null) return rows;
                if (rows.Count(row => row == confirmed) != 1)
                    throw new NativeKeyException("The selected passkey changed. Unlock the list and review it again.");
                ct.ThrowIfCancellationRequested();
                try
                {
                    session.DeleteCredential(new CredentialId { Id = Convert.FromHexString(confirmed.Id) });
                    var remaining = ReadPasskeys(session, ct);
                    if (!remaining.Any(row => row.Id == confirmed.Id)) return remaining;
                }
                catch (Exception ex) when (IsHardwareError(ex) || ex is OperationCanceledException or NativeKeyException)
                {
                    // The write may have happened. Check without retrying the delete.
                }

                throw new NativeKeyException("Removal could not be verified. Unlock the list to check again.");
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }, ct), ct);

    private static IReadOnlyList<LocalPasskey> ReadPasskeys(Fido2Session session, CancellationToken ct)
    {
        if (session.GetCredentialMetadata().discoverableCredentialCount == 0) return [];
        var result = new List<LocalPasskey>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rp in session.EnumerateRelyingParties())
        {
            ct.ThrowIfCancellationRequested();
            foreach (var credential in session.EnumerateCredentialsForRelyingParty(rp))
            {
                var id = Convert.ToHexStringLower(credential.CredentialId.Id.Span);
                var row = new LocalPasskey(id, rp.Id, Convert.ToHexStringLower(credential.User.Id.Span),
                    credential.User.Name ?? "", credential.User.DisplayName ?? "");
                if (id.Length == 0 || !ids.Add(id) || string.IsNullOrWhiteSpace(row.Service) ||
                    new[] { row.Service, row.Username, row.DisplayName }.Any(value => value.Any(c =>
                        char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)))
                    throw new NativeKeyException("The YubiKey returned a passkey list that could not be verified.");
                result.Add(row);
            }
        }
        return result;
    }

    private static void Reset(ResetKey key, IProgress<string>? progress, CancellationToken ct, Action? checkBeforeReset = null)
    {
        // The UI performs explicit destructive confirmation. Verify the supported operation
        // before asking for a reconnect, then require removal and reinsertion of the same key.
        progress?.Report("Checking the selected YubiKey's FIDO reset capabilities...");
        using (var before = AtStage("opening the YubiKey for FIDO reset preflight", () => Open(key)))
            if (AtStage("reading FIDO reset capabilities", before.Status).Capabilities?.ResetAllowed != true)
                throw new NativeKeyException("This YubiKey cannot reset FIDO2 over the selected connection.");
        // Use the reader's live PC/SC state instead of the SDK's potentially cached ATR.
        NfcCardPresence? observer = null;
        try
        {
            Func<bool> present;
            if (key.IsNfc) { observer = new NfcCardPresence(key.Reader!); present = observer.IsPresent; }
            else present = () => YubiKeyDevice.FindByTransport(Transport.HidFido).Any(d => Matches(key, d));
            ObserveReinsertion(present, key.IsNfc, message => progress?.Report(message), ct);
        }
        finally { observer?.Dispose(); }

        ct.ThrowIfCancellationRequested();
        // Open verifies serial, firmware and FIDO capability before sending ResetCommand.
        progress?.Report("Reopening the selected YubiKey and verifying its identity...");
        using var after = AtStage("reopening the NFC/USB YubiKey after reinsertion",
            () => NfcReadOnlyReopen.TryOpen(key.IsNfc, () => Open(key), ct));
        checkBeforeReset?.Invoke();
        ct.ThrowIfCancellationRequested();
        // ResetCommand blocks while the authenticator waits for physical presence.
        // Unlike MakeCredential, direct SendCommand does NOT invoke KeyCollector.
        // Show the physical touch instruction before entering the blocking call.
        // Never introduce a modal prompt or delay inside the short reset window.
        progress?.Report(ResetTouchPrompt(key.IsNfc, after.Session.AuthenticatorInfo.LongTouchForReset));
        // No destructive retry, fallback to another transport or device reset.
        var response = AtStage("sending the FIDO reset command and awaiting physical touch",
            () => after.Session.Connection.SendCommand(new ResetCommand()));
        if (response.Status != ResponseStatus.Success)
            throw new NativeKeyException(DescribeFidoResetFailure(response));
        progress?.Report("FIDO reset confirmed by the YubiKey. Preparing to configure the new passkey.");
    }

    // This is a physical action prompt, not an extra confirmation click.
    // Yubico's direct ResetCommand does not invoke Fido2Session.KeyCollector.
    public static string ResetTouchPrompt(bool isNfc, bool longTouchForReset) =>
        isNfc
            ? "KEEP THE YUBIKEY ON THE NFC READER — hold it steady while the FIDO reset is processed."
            : longTouchForReset
                ? "TOUCH AND HOLD THE YUBIKEY NOW — keep a finger on the flashing gold contact until confirmation. Do not unplug."
                : "TOUCH THE YUBIKEY NOW — touch the flashing gold contact to confirm FIDO reset. Do not unplug.";

    // The creation touch is distinct from the earlier destructive FIDO reset
    // touch. Add-passkey and profiles without reset have only this touch.
    public static string MakeCredentialTouchPrompt(bool isNfc, bool afterConfirmedReset) =>
        isNfc
            ? afterConfirmedReset
                ? "KEEP THE YUBIKEY ON THE NFC READER — SECOND TOUCH: hold it steadily against the reader to create the passkey."
                : "KEEP THE YUBIKEY ON THE NFC READER — keep it steady to create the passkey."
            : afterConfirmedReset
                ? "TOUCH THE YUBIKEY NOW — SECOND TOUCH: touch the flashing gold contact AGAIN to create the passkey. Do not unplug."
                : "TOUCH THE YUBIKEY NOW — touch the flashing gold contact to create the passkey. Do not unplug.";

    // ResetResponse exposes both the original CTAP status and ISO status word.
    // Never echo raw APDU payloads, FIDO credentials, PINs or access tokens.
    public static string DescribeFidoResetFailure(ResetResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var status = response.CtapStatus;
        var word = unchecked((ushort)response.StatusWord);
        var reason = status switch
        {
            CtapStatus.ActionTimeout or CtapStatus.UserActionTimeout =>
                "FIDO reset timed out while awaiting physical confirmation.",
            CtapStatus.NotAllowed =>
                "FIDO reset was refused. The post-reconnection reset window may have expired or reset may be prohibited.",
            CtapStatus.OperationDenied =>
                "FIDO reset was denied by the YubiKey.",
            CtapStatus.KeepAliveCancel =>
                "FIDO reset was cancelled before confirmation.",
            _ => "FIDO reset was not confirmed by the YubiKey."
        };
        return $"{reason} CTAP status: {status} (0x{(byte)status:X2}); status word: 0x{word:X4}; SDK result: {response.Status}. " +
            "Check the current FIDO PIN and credentials before any retry.";
    }

    // Read-only, testable transition observer. No key is opened or reset here.
    public static void ObserveReinsertion(Func<bool> present, bool nfc,
        Action<string> announce, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(present);
        ArgumentNullException.ThrowIfNull(announce);
        if (!present()) throw new NativeKeyException("The selected YubiKey is already absent. Verify it first. No reset was sent.");
        announce(nfc ? "Remove the YubiKey from the NFC reader. Keep it away until removal is confirmed."
                     : "Unplug the selected YubiKey and keep it disconnected until asked.");
        WaitForStable(() => !present(), ct, nfc
            ? "The NFC reader did not confirm removal within 45 seconds. No FIDO reset was sent."
            : "USB removal was not confirmed within 45 seconds. No FIDO reset was sent.");
        announce(nfc ? "Removal confirmed. Now put the same YubiKey back on the NFC reader and keep it there."
                     : "Removal confirmed. Reinsert the same YubiKey and touch it.");
        WaitForStable(present, ct, nfc
            ? "The NFC reader did not confirm reinsertion within 45 seconds. No FIDO reset was sent."
            : "USB reinsertion was not confirmed within 45 seconds. No FIDO reset was sent.");
        announce("Reinsertion detected. Verifying the same YubiKey before reset.");
    }

    private static void WaitForStable(Func<bool> condition, CancellationToken ct, string failureMessage)
    {
        var wait = Stopwatch.StartNew();
        var stable = 0;
        while (wait.Elapsed < KeyReinsertionTimeout)
        {
            ct.ThrowIfCancellationRequested();
            if (condition())
            {
                if (++stable == 2) return; // Filter brief reader state flickers
            }
            else stable = 0;
            ct.WaitHandle.WaitOne(75);
        }
        throw new NativeKeyException(failureMessage);
    }

    private static NativeRegistrationResult Register(ResetKey key, ProfileSetup profile, NativeEnrollmentOptions options,
        bool addPasskey, Func<NativePinRequest, string?> requestPin, IProgress<string>? progress, CancellationToken ct)
    {
        if (options.ClientDataHash.Length != 32 || options.UserHandle.Length is < 1 or > 64 || options.Algorithms.Count == 0 ||
            string.IsNullOrWhiteSpace(options.RelyingPartyId) || options.ExcludedCredentialIds.Any(id => id.Length == 0))
            throw new NativeKeyException("Microsoft Entra returned incomplete passkey registration options.");
        if (options.Attestation is not ("none" or "indirect" or "direct" or "enterprise"))
            throw new NativeKeyException("Microsoft Entra requested an unsupported attestation mode.");
        var mayEnableEnterprise = !addPasskey && profile.RequireEa == true;
        var requiresEnterprise = options.Attestation == "enterprise" || mayEnableEnterprise;
        if (requiresEnterprise && options.Attestation == "none")
            throw new NativeKeyException("The profile requires enterprise attestation and Entra requested no attestation.");

        void CheckChallenge()
        {
            try { options.ThrowIfUnavailable(); }
            catch (InvalidOperationException ex) { throw new NativeKeyException(ex.Message); }
        }

        CheckChallenge();
        if (!addPasskey) EnrollmentTargetGuard.Require(key, Discover(ct));
        KeyStatus preflight;
        using (var selected = AtStage("opening the YubiKey for enrollment preflight", () => Open(key)))
        {
            preflight = AtStage("reading FIDO2 status before enrollment", selected.Status);
            if (!addPasskey)
            {
                var compatibility = ProfileCompatibility.Evaluate(profile, preflight.Capabilities, preflight.Pin);
                if (!compatibility.Compatible)
                    throw new NativeKeyException(string.Join(" ", compatibility.Issues));
                if (!EnrollmentBatch.AllowsPin(profile.Reset, preflight.Pin))
                    throw new NativeKeyException("The selected setup profile requires an unset PIN or an explicitly approved FIDO reset.");
            }
            else
            {
                var compatibility = PasskeyAddition.Evaluate(preflight.Capabilities, preflight.Pin);
                if (!compatibility.Compatible) throw new NativeKeyException(string.Join(" ", compatibility.Issues));
            }

            CheckRegistrationSupport(selected.Session.AuthenticatorInfo, options, requiresEnterprise, mayEnableEnterprise);
        }

        var generated = !addPasskey && profile.RandomPin == true
            ? CreatePin(profile.RandomPinLength ?? throw new NativeKeyException("The generated PIN length is missing."))
            : null;
        var enteredPin = generated ?? requestPin(addPasskey && preflight.Pin == FidoPinState.Set ? NativePinRequest.Existing : NativePinRequest.New)
            ?? throw new OperationCanceledException("PIN entry cancelled.");
        var floor = addPasskey && preflight.Pin == FidoPinState.Set ? 1 :
            Math.Max(preflight.Capabilities!.MinimumPinLength, addPasskey ? 0 : profile.MinPinLength ?? 0);
        var pin = EncodePin(enteredPin, floor, preflight.Capabilities!.MaximumPinLength);
        try
        {
            ct.ThrowIfCancellationRequested();
            CheckChallenge();
            // The exclusion list may only be compacted after a verified FIDO reset.
            // A reset clears all previously created credentials on this exact key.
            var resetConfirmed = false;
            if (!addPasskey && profile.Reset == true)
            {
                Reset(key, progress, ct, CheckChallenge);
                resetConfirmed = true; // Reset throws unless its CTAP response succeeded.
            }
            ct.ThrowIfCancellationRequested();

            progress?.Report("Opening the YubiKey to apply the FIDO profile...");
            using var selected = AtStage("opening the YubiKey after FIDO reset", () => Open(key));
            var status = AtStage("reading FIDO2 status after FIDO reset", selected.Status);
            var session = selected.Session;
            CheckRegistrationSupport(session.AuthenticatorInfo, options, requiresEnterprise, mayEnableEnterprise);
            var newPin = preflight.Pin == FidoPinState.NotSet || (!addPasskey && profile.Reset == true);
            if (status.Pin != (newPin ? FidoPinState.NotSet : FidoPinState.Set) || status.Capabilities?.ForcePinChange == true)
                throw new NativeKeyException("The selected YubiKey's PIN state changed. Review the key again.");
            // Reevaluate the actual request using the current key's capabilities.
            // Do this before setting the new PIN or changing any profile settings.
            var requestPlan = NativeCredentialPreflight.Inspect(options, session.AuthenticatorInfo, profile, addPasskey);
            if (!requestPlan.IsWithinLimits || (requestPlan.RequiresConfirmedReset && !resetConfirmed))
                throw new NativeKeyException("Credential request exceeds the selected YubiKey's limits. " + requestPlan.Summary);
            if (requestPlan.RequiresConfirmedReset)
                progress?.Report("FIDO reset confirmed. Omitting exclusions that cannot exist on the freshly reset key.");
            session.KeyCollector = PinCollector(pin, progress, ct);
            ct.ThrowIfCancellationRequested();
            CheckChallenge();
            if (newPin)
            {
                progress?.Report("Setting the new FIDO2 PIN on the YubiKey...");
                if (!AtStage("setting the new FIDO2 PIN", () => session.TrySetPin(pin)))
                    throw new NativeKeyException("Could not set the FIDO2 PIN on the selected YubiKey.");
            }
            if (!addPasskey)
            {
                CheckChallenge();
                progress?.Report("Applying the selected FIDO2 configuration profile...");
                AtStage("applying the selected FIDO2 profile", () =>
                {
                    ApplyBeforeCredential(session, profile, pin, ct);
                    return true;
                });
            }

            // Preserve all Entra exclusions unless a FIDO reset was confirmed and
            // the post-reset request was revalidated against this same key.
            var parameters = BuildCredentialParameters(options, includeExclusions: !requestPlan.RequiresConfirmedReset);
            var rp = parameters.RelyingParty;
            if (requiresEnterprise) parameters.EnterpriseAttestation = EnterpriseAttestation.VendorFacilitated;
            AtStage("preparing WebAuthn extensions", () =>
            {
                options.Extensions.ApplyToSdk(parameters, session.AuthenticatorInfo);
                return true;
            });
            AtStage("verifying the FIDO2 PIN for credential creation", () =>
            {
                VerifyPin(session, pin, PinUvAuthTokenPermissions.MakeCredential, rp.Id);
                return true;
            });
            // MakeCredential is synchronous and the SDK KeyCollector's touch callback
            // may arrive only after a device keep-alive. Show the actionable prompt
            // BEFORE the blocking call, not only after the SDK's async callback.
            // A confirmed reset has already required the first touch.
            var credentialTouch = MakeCredentialTouchPrompt(key.IsNfc, resetConfirmed);
            session.KeyCollector = PinCollector(pin, progress, ct, credentialTouch);
            progress?.Report(credentialTouch);
            CheckChallenge();
            ct.ThrowIfCancellationRequested();
            var made = AtStage("creating the FIDO2 passkey on the YubiKey", () => session.MakeCredential(parameters));
            if (requiresEnterprise && made.EnterpriseAttestation != true)
                throw new NativeKeyException("The key did not return the required enterprise attestation. Check the selected key before retrying.");
            if (!made.AuthenticatorData.UserPresence || !made.AuthenticatorData.UserVerification ||
                !rp.IsMatchingRelyingPartyId(made.AuthenticatorData.RelyingPartyIdHash))
                throw new NativeKeyException("The YubiKey's passkey response could not be verified. Check the key before retrying.");
            var credentialId = made.AuthenticatorData.CredentialId?.Id.ToArray();
            if (credentialId is not { Length: > 0 } || options.IsExcluded(credentialId))
                throw new NativeKeyException("The YubiKey did not return a new passkey ID. Check the key before retrying.");
            NativeEnrollmentExtensionResults extensionResults;
            try
            {
                extensionResults = options.Extensions.ReadResults(made.AuthenticatorData.Extensions);
            }
            catch (InvalidDataException ex)
            {
                throw new NativeKeyException(ex.Message + " A passkey may already exist on the key; check before retrying.");
            }
            var attestation = EncodeWebAuthnAttestation(made);
            ct.ThrowIfCancellationRequested();
            if (!addPasskey && profile.ForcePinChange == true)
            {
                // Forcing a change invalidates ordinary PIN verification, so do this after MakeCredential.
                VerifyPin(session, pin, PinUvAuthTokenPermissions.AuthenticatorConfiguration, null);
                if (!session.TrySetPinConfig(forceChangePin: true) || session.AuthenticatorInfo.ForcePinChange != true)
                    throw new NativeKeyException("The passkey was created locally but the required PIN change could not be verified.");
            }

            return new(new(credentialId, attestation, extensionResults), generated);
        }
        finally { CryptographicOperations.ZeroMemory(pin); }
    }

    private static void CheckRegistrationSupport(AuthenticatorInfo info, NativeEnrollmentOptions options,
        bool requiresEnterprise, bool mayEnableEnterprise)
    {
        if (info.Algorithms is { Count: > 0 } algorithms &&
            !algorithms.Any(algorithm => algorithm.Item1 == "public-key" && options.Algorithms.Contains((int)algorithm.Item2)))
            throw new NativeKeyException("The selected YubiKey does not support any algorithm requested by Microsoft Entra.");
        try
        {
            _ = options.Extensions.Resolve(info.IsExtensionSupported(Extensions.HmacSecret),
                info.IsExtensionSupported(Extensions.CredProtect));
        }
        catch (InvalidDataException ex)
        {
            throw new NativeKeyException(ex.Message);
        }
        var enterprise = info.GetOptionValue("ep");
        if (requiresEnterprise && enterprise != OptionValue.True && (!mayEnableEnterprise || enterprise != OptionValue.False))
            throw new NativeKeyException("Enterprise attestation is unavailable on the selected YubiKey.");
    }

    private static void ApplyBeforeCredential(Fido2Session session, ProfileSetup profile, byte[] pin, CancellationToken ct)
    {
        if (profile.RequireEa == true && session.AuthenticatorInfo.GetOptionValue("ep") != OptionValue.True)
        {
            ct.ThrowIfCancellationRequested();
            VerifyPin(session, pin, PinUvAuthTokenPermissions.AuthenticatorConfiguration, null);
            if (!session.TryEnableEnterpriseAttestation() || session.AuthenticatorInfo.GetOptionValue("ep") != OptionValue.True)
                throw new NativeKeyException("Enterprise attestation could not be enabled on the selected YubiKey.");
        }

        if (profile.MinPinLength is int minimum && (session.AuthenticatorInfo.MinimumPinLength ?? 4) != minimum)
        {
            ct.ThrowIfCancellationRequested();
            VerifyPin(session, pin, PinUvAuthTokenPermissions.AuthenticatorConfiguration, null);
            if (!session.TrySetPinConfig(newMinPinLength: minimum) || session.AuthenticatorInfo.MinimumPinLength != minimum)
                throw new NativeKeyException("The key's minimum FIDO PIN length could not be verified.");
        }

        var alwaysUv = session.AuthenticatorInfo.GetOptionValue("alwaysUv");
        var expectedUv = profile.RequireAlwaysUv == true ? OptionValue.True : OptionValue.False;
        if (session.AuthenticatorInfo.Options?.ContainsKey("alwaysUv") == true && alwaysUv != expectedUv)
        {
            ct.ThrowIfCancellationRequested();
            VerifyPin(session, pin, PinUvAuthTokenPermissions.AuthenticatorConfiguration, null);
            if (!session.TryToggleAlwaysUv() || session.AuthenticatorInfo.GetOptionValue("alwaysUv") != expectedUv)
                throw new NativeKeyException("The key's Always UV setting could not be verified.");
        }
    }

    public static byte[] EncodeWebAuthnAttestation(MakeCredentialData data)
    {
        // Graph expects WebAuthn's string-keyed attestation object, not the CTAP response map.
        // The released YubiEnroll 1.2.0 native client preserves these original
        // fields even when creationOptions says attestation=none. This is an
        // administrator provisioning flow, not a browser's privacy transformation.
        ArgumentNullException.ThrowIfNull(data);
        // WebAuthn requires CTAP2 canonical CBOR. Order the string keys by
        // their encoded length, as in python-fido2: fmt, attStmt, authData.
        // The signed authenticator data and attestation statement stay intact.
        var writer = new CborWriter(CborConformanceMode.Ctap2Canonical);
        writer.WriteStartMap(3);
        writer.WriteTextString("fmt");
        writer.WriteTextString(data.Format);
        writer.WriteTextString("attStmt");
        writer.WriteEncodedValue(data.EncodedAttestationStatement.Span);
        writer.WriteTextString("authData");
        writer.WriteByteString(data.AuthenticatorData.EncodedAuthenticatorData.Span);
        writer.WriteEndMap();
        return writer.Encode();
    }

    // Called on a Yubico SDK worker thread. Must remain non-blocking: no modal
    // windows, explicit clicks or delays while the authenticator expects touch.
    private static Func<KeyEntryData, bool> PinCollector(byte[] pin, IProgress<string>? progress,
        CancellationToken ct, string? touchPrompt = null) => entry =>
    {
        if (entry.Request == KeyEntryRequest.Release) return true;
        if (ct.IsCancellationRequested || entry.IsRetry) return false;
        if (entry.Request == KeyEntryRequest.TouchRequest)
        {
            progress?.Report(touchPrompt ?? "TOUCH THE YUBIKEY NOW — touch the flashing gold contact.");
            return true;
        }
        if (entry.Request != KeyEntryRequest.VerifyFido2Pin) return false;
        entry.SubmitValue(pin);
        return true;
    };

    private static void VerifyPin(Fido2Session session, byte[] pin, PinUvAuthTokenPermissions permission, string? rp)
    {
        // CTAP 2.0 authenticators only issue an unscoped PIN token.
        var scoped = session.AuthenticatorInfo.GetOptionValue("pinUvAuthToken") == OptionValue.True;
        if (session.TryVerifyPin(pin, scoped ? permission : null, scoped ? rp : null, out int? retries, out bool? reboot)) return;
        throw new NativeKeyException(retries == 0 ? "The FIDO2 PIN is blocked." :
            reboot == true ? "FIDO2 PIN attempts are temporarily blocked. Reconnect the same key." :
            "Incorrect FIDO2 PIN. No retry was attempted.");
    }

    private static byte[] EncodePin(string value, int minimum, int maximum)
    {
        var normalized = value.Normalize(NormalizationForm.FormC);
        var length = normalized.EnumerateRunes().Count();
        if (length < minimum || length > maximum || Encoding.UTF8.GetByteCount(normalized) > 63 || normalized.Any(char.IsControl))
            throw new NativeKeyException($"Enter a FIDO2 PIN between {minimum} and {maximum} characters, using at most 63 UTF-8 bytes.");
        return Encoding.UTF8.GetBytes(normalized);
    }

    private static string CreatePin(int count)
    {
        if (count is < 4 or > 63) throw new NativeKeyException("The profile has an invalid generated PIN length.");
        return string.Create(count, 0, (buffer, _) =>
        {
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] = (char)('0' + RandomNumberGenerator.GetInt32(10));
        });
    }

    // Construct exactly the algorithms offered by Microsoft Entra. The default SDK
    // constructor silently adds ES256; adding Entra algorithms afterwards duplicated
    // ES256 and could inject it even when the server did not offer it.
    // Public to permit hardware-free tests using the actual production builder.
    public static MakeCredentialParameters BuildCredentialParameters(NativeEnrollmentOptions options) =>
        BuildCredentialParameters(options, includeExclusions: true);

    // Private to the core assembly. Call with false only after a verified reset
    // of the same key, or in a read-only request-size projection.
    internal static MakeCredentialParameters BuildCredentialParameters(
        NativeEnrollmentOptions options, bool includeExclusions)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Algorithms.Count == 0)
            throw new ArgumentException("Microsoft Entra did not offer a FIDO2 credential algorithm.", nameof(options));
        var rp = new RelyingParty(options.RelyingPartyId) { Name = options.RelyingPartyName };
        var user = new UserEntity(options.UserHandle) { Name = options.UserName, DisplayName = options.UserDisplayName };
        var parameters = new MakeCredentialParameters(rp, user, "public-key", (CoseAlgorithmIdentifier)options.Algorithms[0])
        {
            ClientDataHash = options.ClientDataHash
        };
        parameters.AddOption("rk", true);
        foreach (var algorithm in options.Algorithms.Skip(1))
            parameters.AddAlgorithm("public-key", (CoseAlgorithmIdentifier)algorithm);
        if (includeExclusions)
            foreach (var excludedId in options.ExcludedCredentialIds)
                parameters.ExcludeCredential(new CredentialId { Id = excludedId });
        return parameters;
    }

    // Internal diagnostics contain only hard-coded operation labels, SDK exception types,
    // HRESULTs and protocol status codes. Never copy raw SDK exception messages, PINs,
    // challenges, authenticator responses or Graph payloads into a registration record.
    public static string DescribeHardwareFailure(string operation, Exception ex)
    {
        var code = ex switch
        {
            Fido2Exception fido => $"CTAP status {fido.Status}",
            Yubico.Core.Iso7816.ApduException apdu => $"APDU status 0x{apdu.SW:X4}",
            System.ComponentModel.Win32Exception win32 => $"Windows native error {win32.NativeErrorCode}",
            _ => $"{ex.GetType().Name}, HRESULT 0x{ex.HResult:X8}"
        };
        var origin = GetSafeSdkOrigin(ex);
        var hidStatus = DescribeKnownHidResponseError(ex, origin);
        return $"The YubiKey operation failed while {operation} ({code}; SDK origin: {origin}{hidStatus}). Check its FIDO state before retrying.";
    }

    // Only fixed assembly and method identifiers are shown, never exception.Message,
    // serialized parameters, file paths or captured authentication data.
    private static string GetSafeSdkOrigin(Exception exception)
    {
        var frames = new StackTrace(exception, false).GetFrames();
        if (frames is null) return "unavailable";
        var origins = frames.Select(frame => frame.GetMethod())
            .Where(method => method?.DeclaringType?.FullName is string name &&
                (name.StartsWith("Yubico.", StringComparison.Ordinal) ||
                 name.StartsWith("System.Formats.Cbor.", StringComparison.Ordinal) ||
                 name.StartsWith("System.Security.Cryptography.", StringComparison.Ordinal)))
            .Take(3)
            .Select(method => method!.DeclaringType!.FullName + "." + method.Name);
        var text = string.Join(" > ", origins);
        return text.Length == 0 ? "unavailable" : text.Length > 240 ? text[..240] : text;
    }

    // Yubico SDK 1.18.2 may treat a CTAPHID_ERROR mapped to ISO 0x6700,
    // 0x6A00, 0x6900 or 0x6F00 as CTAP status Ok (only checks the low byte),
    // then throw from MakeCredentialResponse.GetData because Status != Success.
    // These fixed English StatusMessage values are sourced from the SDK's own
    // ResponseStatusMessages resources. Never echo an arbitrary exception.Message.
    private static string DescribeKnownHidResponseError(Exception ex, string origin)
    {
        if (ex is not InvalidOperationException ||
            !origin.Contains("Yubico.YubiKey.Fido2.Commands.MakeCredentialResponse.GetData", StringComparison.Ordinal))
            return "";
        return ex.Message switch
        {
            "Wrong length." => "; HID response: invalid length (status class 0x6700)",
            "Invalid parameters." => "; HID response: invalid parameter (status class 0x6A00)",
            "Command not allowed." => "; HID response: command rejected (status class 0x6900)",
            "The command failed to complete." => "; HID response: unspecified failure (status class 0x6F00)",
            _ => "; HID response: rejected; exact status unavailable"
        };
    }

    private static T AtStage<T>(string operation, Func<T> action)
    {
        try { return action(); }
        catch (TimeoutException) when (operation == "creating the FIDO2 passkey on the YubiKey")
        {
            throw new NativeKeyException(
                "FIDO2 passkey creation timed out while waiting for physical touch. " +
                "Touch the flashing gold contact during the passkey creation step. " +
                "Check the current local credentials before retrying.");
        }
        catch (Exception ex) when (IsHardwareError(ex) && ex is not NativeKeyException)
        { throw new NativeKeyException(DescribeHardwareFailure(operation, ex)); }
    }

    private static T SafeRun<T>(Func<T> action, CancellationToken ct)
    {
        try { return action(); }
        catch (NativeKeyException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Fido2Exception ex) when (ex.Status == CtapStatus.PinBlocked)
        {
            throw new NativeKeyException("The selected YubiKey's FIDO2 PIN is blocked.");
        }
        catch (Fido2Exception ex) when (ex.Status == CtapStatus.PowerCycleRequired)
        {
            throw new NativeKeyException("FIDO2 PIN attempts are temporarily blocked. Reconnect the same key.");
        }
        catch (Yubico.Core.Iso7816.ApduException ex) when (ex.SW == 0x6d00)
        {
            throw new NativeKeyException("The key returned APDU 0x6D00. Reconnect it or use USB and verify its current status before retrying.");
        }
        catch (Fido2Exception ex)
        {
            // CTAP status is a defined numeric/enum code, not user data. Keep it when
            // mapping the SDK error so hardware failures can be distinguished safely.
            throw new NativeKeyException($"The YubiKey rejected the FIDO2 operation (CTAP status: {ex.Status}). Check the key and its PIN policy before retrying.");
        }
        catch (Yubico.Core.Iso7816.ApduException ex)
        {
            throw new NativeKeyException($"The YubiKey rejected the operation (APDU status: 0x{ex.SW:X4}). Check the NFC reader and key before retrying.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new NativeKeyException("Windows denied direct access to the selected YubiKey. Run Passkey Desk as administrator.");
        }
        catch (TimeoutException)
        {
            throw new NativeKeyException("The selected YubiKey did not respond in time. Check its current status before retrying.");
        }
        catch (Exception ex) when (IsHardwareError(ex))
        {
            ct.ThrowIfCancellationRequested();
            throw new NativeKeyException(DescribeHardwareFailure("running an unclassified SDK step", ex));
        }
    }

    private static bool IsHardwareError(Exception ex) => ex is IOException or InvalidOperationException or ArgumentException or
        NotSupportedException or UnauthorizedAccessException or TimeoutException or Fido2Exception or
        Yubico.Core.Iso7816.ApduException or System.Security.SecurityException ||
        ex.GetType().Assembly == typeof(YubiKeyDevice).Assembly || ex.GetType().Assembly == typeof(SmartCardDevice).Assembly;

    // Messages are fixed by Passkey Desk and safe to show in the UI; raw SDK errors are never copied.
    public sealed class NativeKeyException(string message) : InvalidOperationException(message);
}
