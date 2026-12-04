"""Demo 1 - "Hallo ARIA": Token holen und fragen, was der Server kann.

Liest nur Token-Metadaten und das CapabilityStatement. Keine Patientendaten.

    python 01_fhir_hallo_aria.py
    python 01_fhir_hallo_aria.py --scope "system/Appointment.rs system/Patient.rs"
"""
import argparse

from ariafhir import FhirClient, load_config

parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
parser.add_argument("--env-file", help=r"Pfad zur .env (Standard: ARIA_FHIR_ENV_FILE, sonst %%LOCALAPPDATA%%\ScriptingSummit\.env)")
parser.add_argument("--scope", default="system/Organization.rs", help="angefragte Scopes")
args = parser.parse_args()

# 1) Anmelden: Client Credentials -> Token
client = FhirClient(load_config(args.env_file), args.scope)
granted = client.token.get("scope")  # darf laut OAuth 2.0 fehlen, wenn alles wie angefragt gewaehrt wurde
print("Token erhalten")
print(f"  gueltig        : {client.token.get('expires_in')} s")
print(f"  angefragt      : {args.scope}")
print(f"  erhalten       : {granted if granted is not None else '(keine Angabe - wie angefragt)'}")
missing = sorted(set(args.scope.split()) - set(granted.split())) if granted is not None else []
if missing:
    print(f"  NICHT erhalten : {' '.join(missing)}")

# 2) Fragen statt raten: Was bietet diese Installation an?
meta = client.get("metadata")
software = meta.get("software", {})
print(f"\nServer: {software.get('name')} {software.get('version')} - FHIR {meta.get('fhirVersion')}")
print(f"\n{'Ressource':<22}{'lesen':<7}{'suchen':<8}{'anlegen':<9}{'aendern':<9}Suchparameter")
for res in meta["rest"][0]["resource"]:
    ops = {i["code"] for i in res.get("interaction", [])}
    flags = "".join(f"{'x' if op in ops else '-':<{w}}" for op, w in (("read", 7), ("search-type", 8), ("create", 9), ("update", 9)))
    print(f"{res['type']:<22}{flags}{len(res.get('searchParam', []))}")
