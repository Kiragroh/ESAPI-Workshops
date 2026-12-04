# 07_BeyondEclipse – demos for stage 7 "Connect"

Small examples for the block "Workflows beyond Eclipse: ARIA API/FHIR, DICOM and Gateway"
(Eclipse Scripting API workshop, 2 December 2026). They run **outside Eclipse** with Python, so there is no
Runner application ID. On day 2, demo 7b appears on the slides `demo-7b` and `recap-7b`. The slide `x-dicom-uids` explains the DICOM references from demo 7c.

The runs against an ARIA installation listed here date from November 2026. The HTTPS checks of the participant version were run separately, with simulated responses and without network access. Demo code, not cleared for clinical use.

- **7a and 7b read** through the ARIA API (FHIR) – no write access, no uploads, no patient data in the output.
- **7c writes locally:** It creates invented DICOM objects, sends them to its own receiver on this computer
  and stores them in a temporary folder that is deleted at the end. No clinical system is involved.
  On the slides, 7c therefore carries the label "schreibend" ("writing") with the addition "nur lokal · erfundene Daten" ("local only · invented data").

## Files

| File | Purpose |
|---|---|
| `ariafhir.py` | Requests an OAuth token from the token service with a POST. The client reads and searches FHIR resources with GET. |
| `01_fhir_hallo_aria.py` | Demo 7a |
| `02_termin_zu_auftrag.py` | Demo 7b |
| `03_dicom_kette.py` | Demo 7c |
| `config.example.env` | Template for the access configuration (placeholders only) |
| `requirements.txt` | Package versions the demos were run with |

Requirements: Python 3.10+ and the packages from `requirements.txt` (`pip install -r requirements.txt`).
Run with Python 3.13, pydicom 2.4.5, pynetdicom 2.1.0. On clinic computers, Python, packages and a
listening port (demo 7c, 11112) often need a request to IT. Follow their rules.

## Demo 7a – Hello ARIA (`01_fhir_hallo_aria.py`)

- **What the demo shows:** Get a token with OAuth 2.0 client credentials and ask the server what it can do (CapabilityStatement).
- **Access:** read-only, no patient reference (only token metadata and `metadata`).
- **What to look for:** (1) no patient is read; (2) requested and received scopes are listed one below the other;
  (3) the server itself says which resources it lets you read, search and create.
- **Core code:** `ariafhir.get_token`, `FhirClient.get("metadata")`.
- **Call:** `python 01_fhir_hallo_aria.py --scope "<your own scopes>"` (without `--scope`: `system/Organization.rs`).
- **Status:** run on 11 and 13 November 2026 against an ARIA API installation (FHIR 4.0.1).

## Demo 7b – From appointment to script job (`02_termin_zu_auftrag.py`)

- **What the demo shows:** Read appointments (`Appointment`), apply a rule "activity + status → script job", and print suggestions.
  Here, a "job" (`Auftrag`) is a suggestion of which script should run next. It is not an ARIA task (`Task`).
- **Access:** read-only, dry run – nothing is created, started or saved.
- **Status:** Appointments with `entered-in-error` (recorded by mistake) are not counted. Their number appears in the first line.
  Cancelled (`cancelled`) and no-show (`noshow`) appointments stay visible. The rules react only to
  `booked` (planned) and `fulfilled` (done).
- **What to look for:** (1) appointments are resources with an activity and a status; (2) a rule is one line;
  (3) the result is a suggestion, not a start.
- **Core code:** `REGELN` (rules), `auftrag_fuer` (job for), `FhirClient.search`.
- **Call:** `python 02_termin_zu_auftrag.py --tag 2026-12-02` (invented appointments; `--tag` = day) ·
  `python 02_termin_zu_auftrag.py --live` (today's appointments, **totals only** per status and per suggested job).
  The live output does not show activity names, because they can contain names of staff members.
- **Status:** run synthetically and with `--live` on 11 and 13 November 2026 (paging through `Bundle.link next`, output as totals only).
- **Rules:** The activity names in `REGELN` are examples. Each clinic enters its own.

## Demo 7c – DICOM without a clinic (`03_dicom_kette.py`)

- **What the demo shows:** Send an invented data set (3 CT slices, RTSTRUCT, RTPLAN, RTDOSE) to its own receiver
  (C-ECHO, C-STORE), then check the reference chain RTDOSE → RTPLAN → RTSTRUCT → CT and the shared
  frame of reference.
- **Access:** writing, local only – everything runs on `127.0.0.1:11112` with invented objects (patient "SYNTHETISCH^Summit", meaning "SYNTHETIC^Summit");
  received files go to a temporary folder that is deleted at the end.
- **What to look for:** (1) sender and receiver are two roles; (2) each object reports its status;
  (3) with `--fehler` (`--fehler` = "error") a broken reference is found.
- **Core code:** handler `empfangen` (received), `kette_pruefen` (check chain). As in real exports, the RTSTRUCT names the frame of reference
  only in its reference sequence. The check accounts for this.
- **Call:** `python 03_dicom_kette.py` · `python 03_dicom_kette.py --fehler`. Exit code 1 if an object is missing or a
  reference is broken.
- **Status:** both variants run on 13 November 2026 (6 of 6 objects with status 0x0000; without the switch, exit code 0;
  with `--fehler`, broken reference and exit code 1).
- **Not included:** A query to an ARIA DICOM DB Daemon (C-FIND/C-MOVE). That requires the AE title and destination to be
  registered at the daemon. This is not part of these demos.

## Configuration for 7a and 7b (`--live`)

The scripts read `ARIA_FHIR_*` from the environment and additionally from an `.env` file: `--env-file`, otherwise
`ARIA_FHIR_ENV_FILE`, otherwise `%LOCALAPPDATA%\ScriptingSummit\.env`. So the real `.env` is **not** in the script folder.
Values are never printed.

| Variable | Meaning |
|---|---|
| `ARIA_FHIR_TOKEN_URL`, `ARIA_FHIR_BASE_URL` | HTTPS endpoint addresses of the token service and the FHIR base, without embedded credentials |
| `ARIA_FHIR_CLIENT_ID`, `ARIA_FHIR_CLIENT_SECRET` | Client access – only in a protected file or the environment |
| `ARIA_FHIR_CA_BUNDLE` | Optional: PEM file with the checked server certificate |

**Certificate.** TLS verification always stays on. If the server certificate comes from an internal authority that the
computer does not know, store the checked certificate as a PEM file via `ARIA_FHIR_CA_BUNDLE`, or use the optional
package `truststore`, which uses the Windows certificate store. The address must use the name in the certificate
(the fully qualified computer name). `verify=False` is not a solution and is not provided for in the scripts.

In the workshop, 7a and 7b run in a prepared remote session in which configuration, certificate and packages
are set up.

**Target addresses and errors.** The token service and the FHIR base may be on different servers. The client sends the client secret to the configured token address. FHIR calls with a token, and follow-up pages, stay on the HTTPS scheme, host and port of the configured FHIR base. HTTP redirects end the call. If the service has moved, ask the administration for the new endpoint address and set it in the configuration. Error messages name the service and, if available, the HTTP status. Response bodies, diagnostic details and full request addresses do not appear in the message.

## Before you share

- Does the folder contain only the files listed above? No `.env`, no PEM file, no output files, no `__pycache__`.
- The scripts contain no computer names, identifiers or patient data. `config.example.env` contains only placeholders.
- Sharing externally is a separate step.
