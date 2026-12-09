"""Generate the English Administrative Templates for tenant and profile slots and their JSON overrides."""
from pathlib import Path
import xml.etree.ElementTree as ET

OUT = Path(__file__).resolve().parents[1] / "policy"
NS = "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions"
KEY = r"Software\Policies\PasskeyDesk"
sub = ET.SubElement
def root(name):
    return ET.Element(name, revision="1.0", schemaVersion="1.0", xmlns=NS)

admx = root("policyDefinitions")
sub(sub(admx, "policyNamespaces"), "target", prefix="pdesk", namespace="PasskeyDesk.Policies")
sub(admx, "resources", minRequiredRevision="1.0")
support = sub(sub(admx, "supportedOn"), "definitions")
cats = sub(admx, "categories")
policies = sub(admx, "policies")
adml = root("policyDefinitionResources")
sub(adml, "displayName").text = "Passkey Desk for YubiKeys"
sub(adml, "description").text = "Machine policy for the independent Passkey Desk application."
resources = sub(adml, "resources")
strings = sub(resources, "stringTable")
presentations = sub(resources, "presentationTable")
def string(id_, value):
    sub(strings, "string", id=id_).text = value
    return "$(string." + id_ + ")"
sub(support, "definition", name="PolicyPreview", displayName=string("SupportedVersion", "Passkey Desk 0.11.7 or later"))
sub(cats, "category", name="PasskeyDesk", displayName=string("CategoryName", "Passkey Desk for YubiKeys"))
for name, label, parent in [
    ("CliConfig", "Enrollment & handover", "PasskeyDesk"),
    ("TenantsCategory", "Tenants", "CliConfig"),
    ("Profiles", "YubiKey profiles", "CliConfig"),
    ("AppSettings", "Passkey Desk app settings", "PasskeyDesk"),
]:
    category = sub(cats, "category", name=name, displayName=string(name + "LabelCategory", label))
    sub(category, "parentCategory", ref=parent)
for i in ("Off", "On", "Internal", "External"):
    string(i, {"Internal":"In-app terminal", "External":"External console"}.get(i, i))

def policy(name, label, explain, fields, category, subkey, supported_on="PolicyPreview"):
    p = sub(policies, "policy", name=name, **{"class": "Machine"}, key=KEY + "\\" + subkey,
            displayName=string(name + "Label", label), explainText=string(name + "Help", explain),
            presentation="$(presentation." + name + ")")
    sub(p, "parentCategory", ref=category)
    sub(p, "supportedOn", ref=supported_on)
    els = sub(p, "elements")
    form = sub(presentations, "presentation", id=name)
    for field, caption, kind, opts in fields:
        section, _, field = field.rpartition("/")
        field_id = name + section + field  # ADMX controls have unique IDs; registry names are scoped by subkey.
        attrs = dict(id=field_id, valueName=field)
        if section:
            attrs["key"] = p.get("key") + "\\" + section
        attrs["required"] = "false" if kind in ("folder", "optional_text") else "true"
        if kind in ("text", "folder", "optional_text"):
            sub(els, "text", **attrs, maxLength=str(opts))
            box = sub(form, "textBox", refId=field_id)
            sub(box, "label").text = caption
            if kind == "folder":
                sub(box, "defaultValue").text = r"%ProgramData%\Passkey Desk"
        elif kind == "number":
            lo, hi, default = opts
            sub(els, "decimal", **attrs, minValue=str(lo), maxValue=str(hi))
            sub(form, "decimalTextBox", refId=field_id, defaultValue=str(default)).text = caption
        else:
            e = sub(els, "enum", **attrs)
            for i, option in enumerate(("External", "Internal") if kind == "terminal" else ("Off", "On")):
                sub(sub(sub(e, "item", displayName="$(string." + option + ")"), "value"), "decimal", value=str(i))
            sub(form, "dropdownList", refId=field_id, defaultItem=str(opts)).text = caption

policy("Tenants", "Entra tenants (JSON)",
       "Replaces the Entra tenants in the current user's yubienroll.toml when Passkey Desk starts. Profiles are managed separately. Supply a JSON array with name, tenantId, clientId and redirectUri for each tenant. An explicit [] clears the Entra list. This JSON replaces all ten tenant slots, including when empty. Remove the JSON policy to use the configured slots. Do not enter credentials.",
       [("TenantsJson", "Tenant list (single-line JSON)", "text", 1048576)], "TenantsCategory", r"YubiEnroll\Tenants")
for i in range(1, 11):
    name = f"Tenant{i}"
    policy(name, f"Entra tenant {i}",
           "Configure an Entra tenant. Slots can be used in any order. Entra tenants (JSON) overrides all tenant slots.",
           [("Name", "Tenant name", "text", 80), ("TenantId", "Tenant ID", "text", 36),
            ("ClientId", "Client ID", "text", 36), ("RedirectUri", "Redirect URI", "text", 2048)],
           "TenantsCategory", rf"YubiEnroll\Tenants\{name}")
policy("ProfileList", "Configuration profiles (JSON)",
       "Supply a JSON array with name, reset, minPinLength, alwaysUv, requireEa, forcePinChange, randomPin and randomPinLength. Use the optional handoverMessage string for the profile text when handover messages are allowed. Use JSON newline escapes in the message. Flags are booleans. Use 0 for a default PIN length. JSON replaces all profile slots. An explicit [] clears profiles. Remove the JSON policy to use the configured slots.",
       [("ProfilesJson", "Profile list (single-line JSON)", "text", 1048576)], "Profiles", r"YubiEnroll\Profiles")
policy("LogSettings", "Log settings",
       "Manage both logs using one base folder and retention period. A blank folder uses %ProgramData%\\Passkey Desk. Saving generated PINs is off by default. When enabled with registration logging, PINs are kept for seven days by default and never longer than their records.",
       [("Storage/Folder", "Base folder", "folder", 32767),
        ("Storage/RetentionDays", "Keep records for (days)", "number", (1, 3650, 30)),
        ("Activity/Enabled", "Log app activity", "flag", 1),
        ("Registration/Enabled", "Save registration records", "flag", 1),
        ("Registration/SaveGeneratedPin", "Save generated PINs", "flag", 0),
        ("Registration/PinRetentionDays", "Keep generated PINs for (days, up to record retention)", "number", (1, 3650, 7))], "AppSettings", r"AppSettings\Logging")
handover = sub(policies, "policy", name="AllowHandoverMessages", **{"class": "Machine"},
               key=KEY + r"\AppSettings\Handover", valueName="Enabled",
               displayName=string("AllowHandoverLabel", "Enable handover messages"),
               explainText=string("AllowHandoverHelp", "Allow profile messages to be viewed and copied after a successful YubiKey setup. Disabled hides profile message editors and handover actions. When not configured, the local app setting applies and defaults to off."))
sub(handover, "parentCategory", ref="AppSettings")
sub(support, "definition", name="ProfileHandoverVersion", displayName=string("ProfileHandoverVersionLabel", "Passkey Desk 0.11.22 or later"))
sub(handover, "supportedOn", ref="ProfileHandoverVersion")
sub(sub(handover, "enabledValue"), "decimal", value="1")
sub(sub(handover, "disabledValue"), "decimal", value="0")
policy("Terminal", "Terminal preference",
       "App setting only; does not change yubienroll.toml. Choose the preferred terminal. Enrollment with generated PIN capture still uses the in-app terminal. Only the terminal preference becomes read-only. Other settings, tenants and profiles remain editable unless managed separately.",
       [("EmbeddedTerminal", "Terminal", "terminal", 1)], "AppSettings", r"AppSettings\Terminal")
updates = sub(policies, "policy", name="AutomaticUpdateChecks", **{"class": "Machine"},
              key=KEY + r"\AppSettings\Updates", valueName="Enabled",
              displayName=string("AutomaticUpdatesLabel", "Automatically check for updates"),
              explainText=string("AutomaticUpdatesHelp", "When enabled, opening Help & About checks GitHub for a newer release. When disabled, the app skips the check. When not configured, users can choose in Help & About. Checks are on by default."))
sub(updates, "parentCategory", ref="AppSettings")
sub(support, "definition", name="UpdatePolicyVersion", displayName=string("UpdatePolicyVersionLabel", "Passkey Desk 0.11.16 or later"))
sub(updates, "supportedOn", ref="UpdatePolicyVersion")
sub(sub(updates, "enabledValue"), "decimal", value="1")
sub(sub(updates, "disabledValue"), "decimal", value="0")
sub(support, "definition", name="ExtendedProfileSlots", displayName=string("ExtendedProfileSlotsVersion", "Passkey Desk 0.11.17 or later"))
for i in range(1, 11):
    name = "Profile" + str(i)
    fields = [("Name", "Profile name", "text", 80), ("Reset", "Reset FIDO before setup", "flag", 0),
              ("RandomPin", "Generate a random PIN", "flag", 1),
              ("RandomPinLength", "Generated PIN length (0 = CLI default, otherwise 4–63)", "number", (0, 63, 6)),
              ("MinPinLength", "Minimum PIN length (0 = no override, otherwise 4–63)", "number", (0, 63, 0)),
              ("ForcePinChange", "Require PIN change at first use", "flag", 1),
              ("AlwaysUv", "Always require user verification", "flag", 0), ("RequireEa", "Require enterprise attestation", "flag", 0),
              ("HandoverMessage", r"Handover message (optional, use \n for line breaks)", "optional_text", 8192)]
    policy(name, "Configuration profile " + str(i),
           "Configure one reusable profile in the current user's yubienroll.toml. PIN generation and change on first use control key setup. Recording a generated PIN is a separate app setting under Logging. If any profile slot is configured, the configured slots together replace all profiles. Slots need not be consecutive. Configuration profiles (JSON) overrides all profile slots. Reset is applied only during an operator-initiated key setup, not when this policy is loaded. An empty message disables the handover action for this profile. Use {DisplayName}, {UserPrincipalName}, {SerialNumber} and {Pin} in your text. Write any first-use PIN instructions for this profile.",
           fields, "Profiles", rf"YubiEnroll\Profiles\{name}",
           supported_on="ExtendedProfileSlots" if i > 5 else "PolicyPreview")

for doc, target in [(admx, OUT / "PasskeyDesk.admx"), (adml, OUT / "en-US" / "PasskeyDesk.adml")]:
    target.parent.mkdir(parents=True, exist_ok=True)
    ET.indent(doc, space="  ")
    target.write_bytes(ET.tostring(doc, encoding="utf-8", xml_declaration=True) + b"\n")
