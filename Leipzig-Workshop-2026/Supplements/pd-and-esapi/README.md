# Plan and portal images for the same field

One call of `PlanUndMessung` combines two queries. Eclipse returns the number of fractions of the plan and the planned monitor units of the field. Portal Dosimetry counts the individual portal images that belong to the field and their saved analyses. The program prints one result line in the console.

## Try it offline

On Windows with .NET Framework 4.8, open PowerShell in the unpacked example folder and run:

```powershell
$programm = .\Build.ps1
& $programm --demo
```

The build places the program and its log in a new folder under the local user profile. The demo needs no vendor installation. In the synthetic plan, the first portal image has no analysis and the second has two. For comparison, a second plan also has a field named B01.

```text
Feld B01 | 30 Fraktionen | 215.4 MU | 2 Portalbilder | 2 gespeicherte Analysen
```

(Output in German: field B01 | 30 fractions | 215.4 MU | 2 portal images | 2 saved analyses.)

## Follow the source code

1. `ReadEclipse` opens the chosen training patient. Through `Courses → ExternalPlanSetups → Beams`, it looks up a plan by DICOM UID and a treatment beam by beam ID. It reads `NumberOfFractions` and `Meterset.Value`. The `BeamNumber` read from the beam completes the key.
2. `RunPhase` waits for the ESAPI process to end. It then passes the confirmed patient ID, plan UID, beam ID and beam number in memory to a second process of the same program. Each process runs exactly one API on its STA main thread and closes the patient on exit. The PD help 18.0 describes one Application instance per program run for `Application.CreateApplication`.
3. `ReadPortalDosimetry` opens the training patient again and finds the plan through `PDPlanSetups → PlanSetup.UID`. On the linked `PDBeam.Beam`, number and ID must match. Missing or ambiguous matches abort the run. Each individual `PortalDoseImage` counts once, even if its `Analyses` collection is empty. Composite images are excluded. The numbers describe how much documentation exists. A gamma evaluation is done in the separate PD Miner from the talk.

## On a prepared training workstation

The native example needs a configured and licensed Eclipse / Portal Dosimetry training environment 18.0, the ESAPI references (Model.API and Model.Types) and the installed PD workspace runtime (DV.PD.Scripting, CA.Scripting and database providers). The package contains the source code. The libraries come from your own installation.

```powershell
$eclipseSdk = Read-Host 'Ordner mit den beiden ESAPI-Referenzen'
$pdWorkspace = Read-Host 'Installationsordner des Portal-Dosimetry-Workspace'
$programm = .\Build.ps1 -EsapiOrdner $eclipseSdk -PdOrdner $pdWorkspace
& $programm --schulung
```

(The prompts ask for the folder with the two ESAPI references and the installation folder of the Portal Dosimetry workspace.)

The build writes the chosen PD workspace into the local configuration as `AssemblyPath`. After the start in training mode, the program asks for the ID of the synthetic training patient, the plan UID and the beam ID. Both API calls only read. The participant exercise uses a training case whose plan and beam already have portal images. The two calls use separate database sessions.

**Verification status, 22 November 2026.** The source code compiled with C# 5 / x64 against ESAPI 18.0.1.261 and Portal Dosimetry 18.0.567.0. The offline build and the SDK build both printed the line shown above in demo mode. A wrong patient, a wrong plan UID, an inconsistent beam number and a duplicate PD beam assignment aborted the run in the synthetic PD step. For the second plan, the same beam ID gave zero images and zero analyses. On 22 November 2026, the combined call in training mode ran through (exit code 0) on a Citrix training case with both vendor APIs. For the same beam, ESAPI read one fraction and 173.02 MU. Portal Dosimetry found one portal image with two saved analyses, both without a primary flag. For these analyses, the separate PD Miner showed 93.12 % (2 %/2 mm) and 97.77 % (3 %/3 mm), each with local dose reference, 9 % threshold and 95 % pass limit.

### Saved and recalculated in the run

For the training beam, the separate PD Miner compared the same measurement with the predicted dose image twice. The local dose reference, the CU mode, the 9 % dose threshold and the 95 % pass limit were the same in both runs.

| Gamma criterion | Saved pass rate | Temporarily calculated pass rate |
| --- | ---: | ---: |
| 3 % / 3 mm | 97.77 % | 97.77 % |
| 2 % / 2 mm | 93.12 % | 93.12 % |

With the tighter criterion, the pass rate falls below 95 %. Both saved values can be reproduced to two decimal places. The temporary analyses are created in memory with `PortalDoseImage.CreateTransientAnalysis`.

To reproduce this in the PD Miner, first use `--all-analyses --transient-gamma --tg-local --tg-dd 3 --tg-dta 3 --tg-threshold 9 --tg-limit 95`. For the second run, change only `--tg-dd 2 --tg-dta 2`.
