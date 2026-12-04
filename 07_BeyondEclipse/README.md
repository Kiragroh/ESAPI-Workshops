# 07_BeyondEclipse – Demos zu Stufe 7 „Verbinden“

Kleine Beispiele für den Block „Workflows über Eclipse hinaus: ARIA API/FHIR, DICOM und Gateway“
(Eclipse Scripting API Workshop, 2.12.2026). Sie laufen **außerhalb von Eclipse** mit Python; es gibt deshalb keine
Runner-Application-ID. Tag 2 zeigt Demo 7b auf den Folien `demo-7b` und `recap-7b`. Die DICOM-Verweise aus Demo 7c erklärt die Folie `x-dicom-uids`.

Die angegebenen Läufe an einer ARIA-Installation stammen vom November 2026. Die HTTPS-Prüfungen der Teilnehmerfassung wurden separat mit simulierten Antworten ohne Netzwerkzugriff geprüft. Demo-Code, keine klinische Freigabe.

- **7a und 7b lesen** über die ARIA API (FHIR) – keine Schreibzugriffe, keine Uploads, keine Patientendaten in den Ausgaben.
- **7c schreibt lokal:** Es erzeugt erfundene DICOM-Objekte, sendet sie an einen eigenen Empfänger auf diesem Rechner
  und speichert sie in einem temporären Ordner, der am Ende gelöscht wird. Kein klinisches System ist beteiligt.
  Auf den Folien trägt 7c deshalb die Marke „schreibend“ mit dem Zusatz „nur lokal · erfundene Daten“.

## Dateien

| Datei | Zweck |
|---|---|
| `ariafhir.py` | Fordert ein OAuth-Token per POST beim Token-Dienst an. FHIR-Ressourcen liest und durchsucht der Client per GET. |
| `01_fhir_hallo_aria.py` | Demo 7a |
| `02_termin_zu_auftrag.py` | Demo 7b |
| `03_dicom_kette.py` | Demo 7c |
| `config.example.env` | Vorlage für die Zugangskonfiguration (nur Platzhalter) |
| `requirements.txt` | geprüfte Paketversionen |

Voraussetzungen: Python 3.10+ und die Pakete aus `requirements.txt` (`pip install -r requirements.txt`).
Geprüft mit Python 3.13, pydicom 2.4.5, pynetdicom 2.1.0. Auf Klinikrechnern brauchen Python, Pakete und ein
lauschender Port (Demo 7c, 11112) oft einen Antrag bei der IT – deren Regeln gelten.

## Demo 7a – Hallo ARIA (`01_fhir_hallo_aria.py`)

- **Was die Demo zeigt:** Token per OAuth 2.0 Client Credentials holen und den Server fragen, was er kann (CapabilityStatement).
- **Zugriff:** lesend, ohne Patientenbezug (nur Token-Metadaten und `metadata`).
- **Darauf achten:** (1) kein Patient wird gelesen; (2) angefragte und erhaltene Scopes stehen untereinander;
  (3) der Server nennt selbst, welche Ressourcen er lesen, suchen, anlegen lässt.
- **Kerncode:** `ariafhir.get_token`, `FhirClient.get("metadata")`.
- **Aufruf:** `python 01_fhir_hallo_aria.py --scope "<eigene Scopes>"` (ohne `--scope`: `system/Organization.rs`).
- **Stand:** gelaufen am 11.11. und 13.11.2026 gegen eine ARIA-API-Installation (FHIR 4.0.1).

## Demo 7b – Vom Termin zum Skriptauftrag (`02_termin_zu_auftrag.py`)

- **Was die Demo zeigt:** Termine (`Appointment`) lesen, eine Regel „Aktivität + Status → Skriptauftrag“ anwenden, Vorschläge ausgeben.
  Ein „Auftrag“ ist hier ein Vorschlag, welches Skript als Nächstes laufen soll – keine ARIA-Aufgabe (`Task`).
- **Zugriff:** lesend, Trockenlauf – es wird nichts angelegt, gestartet oder gespeichert.
- **Status:** Termine mit `entered-in-error` (fehlerhaft erfasst) werden nicht mitgezählt; ihre Anzahl steht in der ersten Zeile.
  Stornierte (`cancelled`) und nicht wahrgenommene (`noshow`) Termine bleiben sichtbar. Die Regeln reagieren nur auf
  `booked` (geplant) und `fulfilled` (erledigt).
- **Darauf achten:** (1) Termine sind Ressourcen mit Aktivität und Status; (2) eine Regel ist eine Zeile;
  (3) es entsteht ein Vorschlag, kein Start.
- **Kerncode:** `REGELN`, `auftrag_fuer`, `FhirClient.search`.
- **Aufruf:** `python 02_termin_zu_auftrag.py --tag 2026-12-02` (erfundene Termine) ·
  `python 02_termin_zu_auftrag.py --live` (heutige Termine, **nur Summen** je Status und je vorgeschlagenem Auftrag).
  Die Live-Ausgabe nennt keine Aktivitätsnamen, weil sie Personennamen von Mitarbeitenden enthalten können.
- **Stand:** synthetisch und mit `--live` gelaufen am 11.11. und 13.11.2026 (Blättern über `Bundle.link next`, Ausgabe nur als Summen).
- **Regeln:** Die Aktivitätsnamen in `REGELN` sind Beispiele; jede Klinik trägt ihre eigenen ein.

## Demo 7c – DICOM ohne Klinik (`03_dicom_kette.py`)

- **Was die Demo zeigt:** Einen erfundenen Datensatz (3 CT-Schichten, RTSTRUCT, RTPLAN, RTDOSE) an einen eigenen Empfänger
  senden (C-ECHO, C-STORE) und danach die Verweiskette RTDOSE → RTPLAN → RTSTRUCT → CT sowie die gemeinsame
  Frame of Reference prüfen.
- **Zugriff:** schreibend, nur lokal – alles läuft auf `127.0.0.1:11112` mit erfundenen Objekten (Patient „SYNTHETISCH^Summit“);
  empfangene Dateien liegen in einem temporären Ordner, der am Ende gelöscht wird.
- **Darauf achten:** (1) Sender und Empfänger sind zwei Rollen; (2) jedes Objekt meldet seinen Status;
  (3) mit `--fehler` wird ein gebrochener Verweis gefunden.
- **Kerncode:** Handler `empfangen`, `kette_pruefen`. Das RTSTRUCT nennt die Frame of Reference wie in echten Exporten
  nur in seiner Verweissequenz; die Prüfung berücksichtigt das.
- **Aufruf:** `python 03_dicom_kette.py` · `python 03_dicom_kette.py --fehler`. Exit-Code 1, wenn ein Objekt fehlt oder ein
  Verweis gebrochen ist.
- **Stand:** beide Varianten gelaufen am 13.11.2026 (6 von 6 Objekten Status 0x0000; ohne Schalter Exit-Code 0,
  mit `--fehler` gebrochener Verweis und Exit-Code 1).
- **Nicht enthalten:** Abfrage eines ARIA DICOM DB Daemon (C-FIND/C-MOVE). Dafür müssen AE-Title und Ziel am Daemon
  eingetragen sein; das ist nicht Teil dieser Demos.

## Konfiguration für 7a und 7b (`--live`)

Die Skripte lesen `ARIA_FHIR_*` aus der Umgebung und ergänzend aus einer `.env`-Datei: `--env-file`, sonst
`ARIA_FHIR_ENV_FILE`, sonst `%LOCALAPPDATA%\ScriptingSummit\.env`. Die echte `.env` liegt also **nicht** im Skriptordner.
Werte werden nie ausgegeben.

| Variable | Bedeutung |
|---|---|
| `ARIA_FHIR_TOKEN_URL`, `ARIA_FHIR_BASE_URL` | HTTPS-Endadressen von Token-Dienst und FHIR-Basis, ohne eingebettete Zugangsdaten |
| `ARIA_FHIR_CLIENT_ID`, `ARIA_FHIR_CLIENT_SECRET` | Zugang des Clients – nur in einer geschützten Datei oder der Umgebung |
| `ARIA_FHIR_CA_BUNDLE` | optional: PEM-Datei mit dem geprüften Serverzertifikat |

**Zertifikat.** Die TLS-Prüfung bleibt immer eingeschaltet. Stammt das Serverzertifikat von einer internen Stelle, die der
Rechner nicht kennt, wird das geprüfte Zertifikat als PEM-Datei über `ARIA_FHIR_CA_BUNDLE` hinterlegt, oder das optionale
Paket `truststore` nutzt den Windows-Zertifikatsspeicher. Die Adresse muss den Namen aus dem Zertifikat verwenden
(vollständiger Rechnername). `verify=False` ist keine Lösung und in den Skripten nicht vorgesehen.

Im Workshop laufen 7a und 7b in einer vorbereiteten Remote-Session, in der Konfiguration, Zertifikat und Pakete
eingerichtet sind.

**Zieladressen und Fehler.** Der Token-Dienst und die FHIR-Basis dürfen auf verschiedenen Servern liegen. Der Client sendet das Client-Geheimnis an die konfigurierte Token-Adresse. FHIR-Aufrufe mit Token und Folgeseiten bleiben bei HTTPS, Host und Port der konfigurierten FHIR-Basis. HTTP-Weiterleitungen beenden den Aufruf. Wenn der Dienst umgezogen ist, die neue Endadresse bei der Administration erfragen und in der Konfiguration setzen. Fehlermeldungen nennen den Dienst und, wenn vorhanden, den HTTP-Status. Antworttexte, Diagnosedetails und vollständige Anforderungsadressen erscheinen nicht in der Meldung.

## Vor dem Teilen

- Enthält der Ordner nur die oben genannten Dateien? Keine `.env`, keine PEM-Datei, keine Ausgabedateien, kein `__pycache__`.
- Die Skripte enthalten keine Rechnernamen, Kennungen oder Patientendaten; `config.example.env` enthält nur Platzhalter.
- Externe Weitergabe ist ein eigener Schritt.
