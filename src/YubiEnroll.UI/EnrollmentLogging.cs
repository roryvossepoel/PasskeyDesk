using System.Windows;
using YubiEnroll.Core;

namespace YubiEnroll.UI;

public partial class MainWindow
{
    private readonly RegistrationJournal _registrationJournal;
    private string _registrationResultMessage = "";

    private RegistrationAttempt? BeginRegistrationRecord(Provider tenant, UserCandidate user, ResetKey target, ProfileSetup profile, string name, FidoPinState initial = FidoPinState.Unknown, bool integrated = false)
    {
        if (!_registrationJournal.Preferences.Enabled && _registrationJournal.SettingsError == null) return null;
        try { return _registrationJournal.Begin(RegistrationRecord.Start(tenant, user, target, profile, name, addingPasskey: _addPasskey) with
            { PinInitiallyMissing = initial == FidoPinState.Unknown ? null : initial == FidoPinState.NotSet, IntegratedRegistration = integrated ? true : null }); }
        catch (Exception ex) when (RegistrationJournal.IsStorageError(ex))
        {
            throw new InvalidOperationException("Enrollment has not started: the registration log could not be initialized. Check Settings → App settings, restore folder access or explicitly turn logging off.");
        }
    }

    private bool CompleteRegistrationRecord(RegistrationAttempt? attempt, int? code, string? generatedPin = null)
    {
        var saved = _registrationJournal.Complete(attempt, code, generatedPin);
        _registrationResultMessage = attempt == null ? "Registration logging was off for this enrollment." : saved ? (code == 0 ? "Enrollment record saved." : "Attempt saved to the registration log.") :
            code == 0 ? "Enrollment succeeded, but its registration record was not saved. Keep the app open and retry saving." :
            "The enrollment outcome could not be saved. Keep the app open and retry saving; do not repeat enrollment without checking Entra.";
        if (saved && attempt?.SaveGeneratedPin == true && !_addPasskey)
            _registrationResultMessage += generatedPin != null ? " Generated PIN saved." : " No PIN was saved for this attempt.";
        RenderRegistrationLogStatus();
        return saved;
    }

    private void RenderRegistrationLogStatus()
    {
        if (RegistrationLogStatus == null) return;
        RegistrationLogStatus.Text = _registrationResultMessage + (_registrationJournal.PendingCount > 0 ? $"\n{_registrationJournal.PendingCount} result(s) still need to be saved." : "");
        RetryRegistrationLog.Visibility = Visible(_registrationJournal.PendingCount > 0);
        RegistrationReviewNote.Text = _registrationJournal.SettingsError ?? (_registrationJournal.Preferences.Enabled
            ? (_registrationJournal.Preferences.SaveGeneratedPin && !_addPasskey ? "Registration logging enabled · generated PIN included when available." : "Registration logging enabled.")
            : "Registration logging disabled.");
        if (!_addPasskey && (Profiles.SelectedItem as ProfileChoice)?.Setup?.RandomPin == true && !InitialPinLogging)
            RegistrationReviewNote.Text = PinNotSavedWarning;
    }

    private void RetryRegistrationLog_Click(object sender, RoutedEventArgs e)
    {
        _registrationJournal.RetryPending();
        if (_registrationJournal.PendingCount == 0) _registrationResultMessage = "All pending enrollment records have been saved. Enrollment was not repeated.";
        RenderRegistrationLogStatus();
    }
}
