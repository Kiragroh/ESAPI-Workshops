# 08b_AfterApproval – Tag 2, Freigabe als Auslöser (2/2): nach der Planungsfreigabe die Kaskade planen (Trockenlauf)

**Was die Demo zeigt:** Die ärztliche Planungsfreigabe ist ein Ereignis, und daraus folgt eine Kaskade von Schritten. Eclipse/ESAPI 18 hat dafür einen echten Einstieg: `ApprovalExtension.PostPromote(newStatus, plans, results)`. Eclipse ruft ihn nach der erfolgreichen Freigabe auf, wenn der Plan schon gespeichert ist. 08b bildet dort das Ereignis, plant die Kaskade als Jobliste (Ziel, Bedingung, Zustand, idempotenter Schlüssel) und **protokolliert sie als Trockenlauf**. **Ausgeführt wird nichts:** kein Schreiben nach ARIA oder FHIR, kein Versand, kein Export, keine dosimetrische Änderung. Jeder Schritt hat einen Schalter, alle stehen auf aus, und Code, der einen Schritt ausführt, gibt es in dieser Fassung nicht.

| | |
|---|---|
| Zugriff | ESAPI **nur lesend**. Geschrieben werden nur das Trockenlauf-Protokoll aus `PostPromote` (lokal, `%LOCALAPPDATA%\ScriptingSummit\after-approval\protocol-JJJJMMTT.csv`) und die Jobliste, wenn man sie im Fenster speichert |
| Dateien | `AfterApproval.cs` (Single-file, C# 5, UI-Kit eingebettet) · `approved_plans.sql` (Watcher ohne Eclipse, nur `SELECT`) |
| Einstiege | `ApprovalExtension.PostPromote` (nach der Freigabe, Eclipse 18) · `Script.Execute` (Plug-in-Fenster für einen Patienten, mit Vorführmodus) · `SelfTest` |

## Die Kaskade

| # | Schritt | Ziel | Bedingung |
|---|---|---|---|
| 1 | Prüfbericht erzeugen | 08a-Bericht (HTML/PDF) | immer |
| 2 | Bericht in ARIA ablegen | FHIR `DocumentReference` | nach Schritt 1 |
| 3 | Langzeitarchiv / ePA | Archiv-Schnittstelle des Hauses | nach Schritt 2 |
| 4 | DICOM-Export für Secondary Dose | CT, RTSTRUCT, RTPLAN, RTDOSE (wie 05b) | immer |
| 5 | BCM-Abgleich | Ausfallkonzept | immer |
| 6 | Messtermin anlegen | FHIR `Appointment` | **Demo-Regel:** modulierte Felder (IMRT/VMAT) oder ≥ 5 Gy je Fraktion |
| 7 | CarePath-Aufgaben abschließen | FHIR `Task` | immer, zuletzt |

Zustände in der Jobliste: „würde ausgeführt – Schalter aus“ (blau), „entfällt: …“ (Bedingung nicht erfüllt), „schon erledigt (Journal)“ (grün). Im Fenster steht eine ausgegraute Checkbox „Kaskade ausführen“, wie in 05b.

## Was man lernt

1. **Der richtige Einstieg:** `PostPromote` statt einer selbstgebauten Überwachung. Für diesen Einstieg gilt:
   - Er läuft nach dem Commit und kann nichts mehr blockieren; das gehört in `PrePromote` (08a).
   - Er bekommt mehrere Pläne und das `PlanValidationResult`. Die Zahl der Fehler, Warnungen und Infos aus `PrePromote` steht im Protokoll.
   - Er wirft nie: Ein Fehler hier darf die schon gültige Freigabe nicht stören.
   - Der Zeitpunkt kommt aus dem Freigabeverlauf. So ergibt `PostPromote` denselben Schlüssel wie später das Plug-in oder der Watcher, also keinen Doppelauftrag.
2. **Freigabe lesend erkennen (Plug-in und Watcher):** `PlanSetup.ApprovalStatus` sagt nur, wo der Plan jetzt steht. Der Auslöser ist der Zeitpunkt der Planungsfreigabe. Den liefert `PlanSetup.ApprovalHistory`: Einträge mit `ApprovalStatus`, `ApprovalDateTime`, Benutzer und Kommentar. 08b nimmt den jüngsten Eintrag `PlanningApproved`. Ist der Plan inzwischen zurückgesetzt, abgelehnt oder ausgemustert, löst er nichts aus.
3. **Idempotent planen:** Schlüssel je Ereignis = Hash aus Plan-UID und Freigabezeitpunkt; je Job kommt `/<Schritt>` dazu. Ein Dienst schreibt nach jedem erledigten Job den Schlüssel ins Journal. Läuft er zweimal, entstehen keine Doppelaufträge. Wird ein Plan zurückgesetzt und neu freigegeben, entsteht ein neues Ereignis. 08b liest das Journal (`%LOCALAPPDATA%\ScriptingSummit\after-approval-journal.txt`) und schreibt es nie.
4. **Schalter, die wirklich abschalten:** `CascadeEnabled = false` und je Schritt `Enabled = false`. Anders als ein bloßes `if (false)` steht hier gar kein Ausführungscode im Programm (wie bei 05b mit `#if`).
5. **Bedingungen sichtbar machen:** Jeder Schritt hat eine Regel. Gilt sie nicht, steht in der Jobliste der Grund („entfällt: keine modulierten Felder, Einzeldosis 2,00 Gy“).

## Drei Wege zum Auslöser

| Weg | Wann | Belegt |
|---|---|---|
| **`PostPromote`** (Approval Extension) | der Normalfall in Eclipse 18: läuft genau einmal je Freigabe im Assistenten | gegen ESAPI 18 kompiliert; Ablage und Registrierung nicht Teil der Demo |
| **ESAPI `ApprovalHistory`** (Plug-in-Fenster) | zum Vorführen oder Nachsehen für einen Patienten | kompiliert gegen ESAPI 18; als Plug-in auf einem Testpatienten gelaufen |
| **ARIA-Datenbank** (`approved_plans.sql`) | Watcher für Systeme ohne v18 oder für Freigaben außerhalb des Assistenten | Schema lesend geprüft (siehe unten) |

Vom Quelltext zur Erweiterung gelten dieselben Schritte wie in [08a](../08a_PreApproval/README.md#vom-quelltext-zur-erweiterung-nicht-teil-dieser-demo): signierte Bibliothek, Ablage in `System Scripts\Extensions`, Freigabe, Registrierung in RT Administration. Die Demo macht keinen davon. Das entscheidet ihr mit eurer IT, ein Test im Assistenten erst nach Rücksprache.

Für den DB-Weg: `dbo.PlanSetup` hat `Status`, `StatusDate` und `StatusUserName`. Die Werte heißen `PlanApproval`, `TreatApproval`, `ExternalApproval`, `Unapproved`, `Reviewed`, `Rejected`, `Retired`, `Completed` und `CompletedEarly`. Den Verlauf führt `dbo.Approval` mit `ApprovalType = 'PlanSetup'` und `TypeSer` = `PlanSetupSer`; die UID steht in `dbo.RTPlan.PlanUID`.

Warum der Freigabezeitpunkt in den Schlüssel gehört: Ein Plan kann zurückgesetzt und erneut freigegeben werden. Dann hat derselbe Plan (dieselbe UID) mehrere Freigabe-Ereignisse, und jedes soll die Kaskade einmal auslösen. Die UID allein würde die Neufreigabe verschlucken; UID plus Zeitpunkt unterscheidet die Ereignisse. Vor dem Einsatz mit einer Zählung in der eigenen Datenbank prüfen: Ereignisse ohne UID und doppelte Schlüssel sollten nicht vorkommen. Die Datenbank ist nicht dokumentiert, deshalb das Schema in der eigenen Version prüfen.

## Vorführmodus

Auf einem Testpatienten ist meist kein Plan freigegeben. Dann gilt der geöffnete Plan (sonst der erste mit Dosis) als „eben freigegeben (simuliert)“. Das steht in der Auslöser-Karte gelb, in der Freigaben-Tabelle und in der CSV-Spalte „Simuliert“.

## Grenzen

- Die Kaskade ist ein Vorschlag. Reihenfolge, Ziele und Bedingungen sind Beispiele, und die Messregel ist eine Demo-Regel, kein QA-Konzept.
- Kein Dienst, kein Zeitplan, kein Polling. Der Normalfall ist `PostPromote`; einen Watcher über alle Patienten zeigt nur das SQL.
- Benutzernamen aus dem Freigabeverlauf werden nicht angezeigt. Die Jobliste enthält weder Patientenname noch -ID. Für Ablage und Termin braucht ein echter Dienst den Patientenbezug, dann aber nur im geschützten Dienst.
