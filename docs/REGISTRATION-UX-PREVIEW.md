# Passkey Desk SDK Preview 0.13.24 — registration UI pilot

**Scope:** presentation-only improvement to the proven 0.13.20 native-SDK registration path. This pilot is based on `validation/native-msi` and remains on a separate `feature/registration-ux` branch. No merge or release has been performed.

## New YubiKey setup

The existing selection wizard (Key → Profile → Tenant → User → Review), explicit destructive-reset confirmation, registration summary, PIN protection, registration logging, Entra sign-in and native SDK/Graph commands remain unchanged.

After Start enrollment the operation overlay uses the existing Passkey Desk colors and shows one actionable instruction at a time:

1. Check account, key and FIDO capability.
2. **Remove the YubiKey** (USB) / remove from NFC reader. Wait for observed removal.
3. **Reconnect the same YubiKey** / return it to the reader. Wait for verified reinsertion.
4. **Touch the YubiKey** to confirm the FIDO reset; the direct reset call is already blocking and cannot be cancelled reliably. Some models require a long touch.
5. Apply the selected PIN and profile. PIN input continues in its existing secure dialog where required.
6. **Touch the YubiKey again** to create the passkey; on NFC keep the key on the reader. The SDK's blocking MakeCredential call retains its pre-call prompt.
7. **Registering with Microsoft Entra…** appears *after* successful local credential creation, with a small indeterminate progress indicator. No success is claimed before the single Graph POST succeeds.
8. The overlay closes automatically and the original **Registration summary** appears when Entra confirms the registration. Errors use the existing failed / unconfirmed receipt.

For **Add a passkey**, steps 2–5 concerning reset/reinsertion are omitted. The existing FIDO PIN is verified and the new credential is added without deleting other passkeys.

## Technical implementation

- `RegistrationOperationPresentation.cs` maps the existing SDK progress strings to short on-screen instructions. Unknown messages remain readable; no additional hardware actions are inferred.
- `NativeOperationView.cs` renders a single icon, heading, explanation and subtle indeterminate progress bar. No second wizard, long checklist or extra approval click is introduced.
- Cancellation is disabled while physical touch or an in-flight Entra POST is pending, because these operations cannot guarantee rollback. All existing timeout and non-retry safeguards remain.
- Windows UI smoke tests cover the opaque overlay, NFC removal/reinsertion, FIDO reset touch, second MakeCredential touch, and the Entra confirmation state before showing the receipt. Tests are synthetic and do not replace real USB/NFC acceptance testing.

## Microsoft Entra sign-in polish (0.13.22)

- The sign-in operation displays "Complete the sign-in" instead of the misleading "Preparing your YubiKey" instruction.
- The MSAL browser success and error landing pages use the same actual Passkey Desk SVG mark as the WPF app, with matching spacing and colors.
- The static callback HTML contains no scripts or external resources; token handling, redirect URI and authentication behavior remain unchanged.

## Integrated wizard layout (0.13.23)

- The approved design reuses the established **Registration summary** composition: existing Key / Profile / Tenant / User / Review stepper at the top, aligned title and subtitle, one compact action card, and the same fixed WizardActionBar at the bottom.
- A single 70px illustration appears **to the left** of the instruction, never floating alone in the center of the page.
- Each card has one contextual heading, one short instruction and a restrained waiting indicator in the card footer. No new wizard or manual confirmation button is added.
- Cancellation is available before blocking operations; once a physical touch or Graph submission begins, the footer shows a status label **instead of a disabled button**.
- NativeOperationView uses the same top-aligned WPF resources as the receipt. Registration completion still dismisses the overlay automatically and shows the existing registration receipt.
- UI smoke tests cover the WPF top-aligned layout, fixed footer, USB/NFC prompts and the Entra confirmation stage. Live device validation remains required.

## Approved vector icon set and cleaned registration card (0.13.24)

- The action icons reproduce the approved Passkey Desk menu-inspired SVG drawings using **native, scalable WPF geometry** (not emoji, raster assets or WebView).
- USB removal/reconnection, NFC removal/reinsertion/keep-on-reader, the first touch, the distinct second touch, PIN configuration and the full-color Microsoft Entra mark have dedicated icons. All share the same 88px pale-green tile except Entra, which uses a pale blue tile.
- Device/recipient details appear **once**, below the page title. The duplicate device label in the action card has been removed.
- The card shows the current instruction and **one full-width 6px indeterminate progress bar** with one status line. The automatic-continuation explanation and secondary/footer progress label have been removed.
- The footer contains only Cancel where cancellation is still possible. During blocking touch/Graph submission the button is hidden, not disabled. Existing cancellation and outcome safeguards remain unchanged.
- Entra browser callback success/error pages now use the approved **vertically centered card**, with the status icon next to the heading. This changes presentation only, not MSAL redirect/token behavior.
- Graph/FIDO/CBOR/PIN/reset implementation is unchanged. Current Windows CI uses synthetic events; confirm real USB, NFC and Add a passkey after visual approval.

## Validation before merging

- GitHub Actions must build the self-contained 0.13.21 Windows MSI and pass the existing regression suite.
- Run a disposable test-key **USB** registration with a permitted AAGUID and verify Entra method, first-use PIN change, user sign-in, and summary/log.
- Review live copy and transitions on the actual device; then separately test NFC and Add a passkey.
- The MSAL browser landing page, further PIN-dialog polish, policy precheck and batch UX are deliberately **out of scope** for this focused pilot.
