# Plan und Portalbilder für dasselbe Feld

Ein Aufruf von `PlanUndMessung` verbindet zwei Abfragen. Eclipse liefert die Fraktionszahl des Plans und die geplanten Monitoreinheiten des Felds. Portal Dosimetry zählt die zugehörigen einzelnen Portalbilder und deren gespeicherte Analysen. Das Programm zeigt eine Ergebniszeile in der Konsole.

## Offline ausprobieren

Unter Windows mit .NET Framework 4.8 im entpackten Beispielordner PowerShell öffnen und ausführen.

```powershell
$programm = .\Build.ps1
& $programm --demo
```

Der Build legt das Programm und sein Protokoll in einem neuen Ordner unter dem lokalen Benutzerprofil ab. Die Demo braucht keine Herstellerinstallation. Im synthetischen Plan enthält das erste Portalbild keine Analyse, das zweite enthält zwei. Zum Vergleich gibt es einen zweiten Plan, dessen Feld ebenfalls B01 heißt.

```text
Feld B01 | 30 Fraktionen | 215.4 MU | 2 Portalbilder | 2 gespeicherte Analysen
```

## Im Quelltext nachvollziehen

1. `ReadEclipse` öffnet den gewählten Schulungspatienten. Über `Courses → ExternalPlanSetups → Beams` sucht es einen Plan per DICOM-UID und ein Bestrahlungsfeld per Feld-ID. Es liest `NumberOfFractions` und `Meterset.Value`. Die vom Feld gelesene `BeamNumber` ergänzt den Schlüssel.
2. `RunPhase` wartet auf das Ende des ESAPI-Prozesses. Anschließend übergibt es die bestätigte Patientenkennung, Plan-UID, Feld-ID und Feldnummer im Speicher an einen zweiten Prozess desselben Programms. Jeder Prozess betreibt genau eine API auf seinem STA-Hauptthread und schließt den Patienten beim Verlassen. Die PD-Hilfe 18.0 beschreibt für `Application.CreateApplication` eine Application-Instanz je Programmlauf.
3. `ReadPortalDosimetry` öffnet den Schulungspatienten erneut und sucht über `PDPlanSetups → PlanSetup.UID` den Plan. Am verbundenen `PDBeam.Beam` müssen Nummer und ID übereinstimmen. Fehlende oder mehrdeutige Treffer brechen den Lauf ab. Jedes einzelne `PortalDoseImage` zählt einmal, auch bei leerer `Analyses`-Sammlung. Zusammengesetzte Bilder sind ausgeschlossen. Die Zahlen beschreiben den Umfang der Dokumentation. Eine Gamma-Bewertung erfolgt im separaten PD-Miner aus dem Vortrag.

## Auf einer eingerichteten Schulungsstation

Für das native Beispiel werden eine konfigurierte und lizenzierte Eclipse-/Portal-Dosimetry-Schulungsumgebung 18.0, ESAPI-Referenzen (Model.API und Model.Types) sowie die installierte PD-Workspace-Laufzeit (DV.PD.Scripting, CA.Scripting und Datenbank-Provider) benötigt. Das Paket enthält den Quelltext. Die Bibliotheken stammen aus der eigenen Installation.

```powershell
$eclipseSdk = Read-Host 'Ordner mit den beiden ESAPI-Referenzen'
$pdWorkspace = Read-Host 'Installationsordner des Portal-Dosimetry-Workspace'
$programm = .\Build.ps1 -EsapiOrdner $eclipseSdk -PdOrdner $pdWorkspace
& $programm --schulung
```

Der Build trägt den gewählten PD-Workspace als `AssemblyPath` in die lokale Konfiguration ein. Nach dem Start im Schulungsmodus werden Kennung des synthetischen Schulungspatienten, Plan-UID und Feld-ID abgefragt. Beide API-Aufrufe lesen nur. Die Teilnehmerübung verwendet einen Schulungsfall, für dessen Plan und Feld bereits Portalbilder vorliegen. Zwischen den beiden Aufrufen liegen getrennte Datenbanksitzungen.

**Prüfstand, 22. November 2026.** Der Quelltext ließ sich mit C# 5/x64 gegen ESAPI 18.0.1.261 und Portal Dosimetry 18.0.567.0 kompilieren. Offline- und SDK-Build lieferten im Demomodus die oben gezeigte Zeile. Falscher Patient, falsche Plan-UID, inkonsistente Feldnummer und eine doppelte PD-Feldzuordnung führten im synthetischen PD-Schritt zum Abbruch. Beim zweiten Plan ergaben sich für die gleiche Feld-ID null Bilder und null Analysen. Der kombinierte Aufruf im Schulungsmodus lief am 22. November 2026 auf einem Citrix-Schulungsfall mit beiden Hersteller-APIs durch (Exitcode 0). Für dasselbe Feld las ESAPI eine Fraktion und 173,02 MU. Portal Dosimetry fand ein einzelnes Portalbild mit zwei gespeicherten Analysen, beide ohne Primärmarkierung. Der separate PD-Miner zeigte für diese Analysen 93,12 % (2 %/2 mm) und 97,77 % (3 %/3 mm), jeweils mit lokaler Dosisreferenz, 9 % Schwelle und 95 % Bestehensgrenze.

### Gespeichert und im Lauf nachgerechnet

Für das Schulungsfeld hat der separate PD-Miner dieselbe Messung zweimal mit dem vorhergesagten Dosisbild verglichen. Die lokale Dosisreferenz, der Modus CU, die Dosisschwelle von 9 % und die Bestehensgrenze von 95 % waren in beiden Rechenläufen gleich.

| Gamma-Kriterium | Gespeicherte Bestehensrate | Temporär berechnete Bestehensrate |
| --- | ---: | ---: |
| 3 % / 3 mm | 97,77 % | 97,77 % |
| 2 % / 2 mm | 93,12 % | 93,12 % |

Mit dem engeren Kriterium fällt die Bestehensrate unter 95 %. Beide gespeicherten Werte lassen sich auf zwei Nachkommastellen reproduzieren. Die temporären Analysen entstehen mit `PortalDoseImage.CreateTransientAnalysis` im Arbeitsspeicher.

Zum Nachvollziehen im PD-Miner zuerst `--all-analyses --transient-gamma --tg-local --tg-dd 3 --tg-dta 3 --tg-threshold 9 --tg-limit 95` verwenden. Für den zweiten Lauf nur `--tg-dd 2 --tg-dta 2` ändern.
