# 08b_AfterApproval – day 2, approval as a trigger (2/2): plan the cascade after planning approval (dry run)

**What the demo shows:** The physician's planning approval is an event, and a cascade of steps follows from it. Eclipse/ESAPI 18 has a real entry point for this: `ApprovalExtension.PostPromote(newStatus, plans, results)`. Eclipse calls it after a successful approval, when the plan is already saved. 08b models the event there, plans the cascade as a job list (target, condition, state, idempotent key) and **logs it as a dry run**. **Nothing is executed:** no writing to ARIA or FHIR, no sending, no export, no dosimetric change. Each step has a switch, all switches are off, and this version contains no code that executes a step.

| | |
|---|---|
| Access | ESAPI **read-only**. The only things written are the dry-run log from `PostPromote` (local, `%LOCALAPPDATA%\ScriptingSummit\after-approval\protocol-YYYYMMDD.csv`) and the job list, if you save it in the window |
| Files | `AfterApproval.cs` (single-file, C# 5, UI kit embedded) · `approved_plans.sql` (watcher without Eclipse, `SELECT` only) |
| Entry points | `ApprovalExtension.PostPromote` (after approval, Eclipse 18) · `Script.Execute` (plug-in window for one patient, with demonstration mode) · `SelfTest` |

## The cascade

| # | Step | Target | Condition |
|---|---|---|---|
| 1 | Create check report | 08a report (HTML/PDF) | always |
| 2 | File report in ARIA | FHIR `DocumentReference` | after step 1 |
| 3 | Long-term archive / electronic patient record | Archive interface of the site | after step 2 |
| 4 | DICOM export for secondary dose | CT, RTSTRUCT, RTPLAN, RTDOSE (as in 05b) | always |
| 5 | BCM comparison | Downtime backup concept | always |
| 6 | Create measurement appointment | FHIR `Appointment` | **Demo rule:** modulated fields (IMRT/VMAT) or ≥ 5 Gy per fraction |
| 7 | Complete CarePath tasks | FHIR `Task` | always, last |

States in the job list: "würde ausgeführt – Schalter aus" ("would run – switch off", blue), "entfällt: …" ("not applicable: …", condition not met), "schon erledigt (Journal)" ("already done (journal)", green). The window has a greyed-out checkbox "Kaskade ausführen" ("Run cascade"), as in 05b.

## What you learn

1. **The right entry point:** `PostPromote` instead of a self-built monitor. For this entry point:
   - It runs after the commit and can no longer block anything. Blocking belongs in `PrePromote` (08a).
   - It receives several plans and the `PlanValidationResult`. The log shows the number of errors, warnings and infos from `PrePromote`.
   - It never throws. An error here must not disturb the approval, which is already valid.
   - The time comes from the approval history. So `PostPromote` produces the same key as the plug-in or the watcher later, and therefore no duplicate job.
2. **Detect approval read-only (plug-in and watcher):** `PlanSetup.ApprovalStatus` only tells you where the plan stands now. The trigger is the time of the planning approval. `PlanSetup.ApprovalHistory` provides it: entries with `ApprovalStatus`, `ApprovalDateTime`, user and comment. 08b takes the most recent `PlanningApproved` entry. If the plan has since been reset, rejected or retired, it triggers nothing.
3. **Plan idempotently:** Key per event = hash of plan UID and approval time. Each job adds `/<step>`. After each completed job, a service writes the key to the journal. If it runs twice, no duplicate jobs result. If a plan is reset and approved again, a new event results. 08b reads the journal (`%LOCALAPPDATA%\ScriptingSummit\after-approval-journal.txt`) and never writes it.
4. **Switches that really switch off:** `CascadeEnabled = false` and `Enabled = false` per step. Unlike a plain `if (false)`, no execution code exists in the program at all (as in 05b with `#if`).
5. **Make conditions visible:** Each step has a rule. If it does not apply, the job list shows the reason ("entfällt: keine modulierten Felder, Einzeldosis 2,00 Gy", meaning "not applicable: no modulated fields, dose per fraction 2.00 Gy").

## Three ways to the trigger

| Way | When | Evidence |
|---|---|---|
| **`PostPromote`** (approval extension) | The normal case in Eclipse 18: runs exactly once per approval in the wizard | Compiled against ESAPI 18; placement and registration are not part of the demo |
| **ESAPI `ApprovalHistory`** (plug-in window) | For demonstration or lookup for one patient | Compiled against ESAPI 18; run as a plug-in on a test patient |
| **ARIA database** (`approved_plans.sql`) | Watcher for systems without v18, or for approvals outside the wizard | Schema read and checked (see below) |

The same steps apply from source code to extension as in [08a](../08a_PreApproval/README.md#from-source-code-to-extension-not-part-of-this-demo): signed library, placement in `System Scripts\Extensions`, approval, registration in RT Administration. The demo does none of them. You decide this with your IT. Test in the wizard only after consulting them.

For the DB way: `dbo.PlanSetup` has `Status`, `StatusDate` and `StatusUserName`. The values are `PlanApproval`, `TreatApproval`, `ExternalApproval`, `Unapproved`, `Reviewed`, `Rejected`, `Retired`, `Completed` and `CompletedEarly`. The history is in `dbo.Approval` with `ApprovalType = 'PlanSetup'` and `TypeSer` = `PlanSetupSer`. The UID is in `dbo.RTPlan.PlanUID`.

Why the approval time belongs in the key: A plan can be reset and approved again. Then the same plan (same UID) has several approval events, and each should trigger the cascade once. The UID alone would swallow the re-approval. UID plus time tells the events apart. Before use, check with a count in your own database: events without a UID and duplicate keys should not occur. The database is not documented, so check the schema in your own version.

## Demonstration mode

A test patient usually has no approved plan. In that case, the open plan (otherwise the first one with dose) counts as "just approved (simulated)". This appears in yellow in the trigger card, in the approvals table and in the CSV column "Simuliert" ("Simulated").

## Limits

- The cascade is a suggestion. Order, targets and conditions are examples, and the measurement rule is a demo rule, not a QA concept.
- No service, no schedule, no polling. The normal case is `PostPromote`. Only the SQL shows a watcher across all patients.
- User names from the approval history are not displayed. The job list contains neither patient name nor ID. For filing and appointments, a real service needs the patient reference, but only inside the protected service.
