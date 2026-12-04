# UI Contract of the Summit Demos

Applies to all scripts in this package (including `06_AutoPlan` and `07_BeyondEclipse`). Source: `_shared\SummitUi.cs`, kit version 1.0.
The model for structure and operating logic was publicly shown ESAPI interfaces (cards with a header band, step list, traffic-light tables). Code, colors and texts are our own.

## Window Layout (Always the Same)

```text
┌──────────────────────────── blue surface ────────────────────────────┐
│               TITLE IN CAPITALS (22, bold, white)                    │
│     Context line (12, white): plan / structure set, without names    │
│                        ── violet accent ──                           │
│  ┌ Card header (dark, 13 semibold, white) ─────────────────────────┐ │
│  │ Card content on a light surface: fields, table, step list       │ │
│  └─────────────────────────────────────────────────────────────────┘ │
│  … more cards, scrolling together …                                  │
│  Status line (12, white)                [Secondary action] [Main action] │
└──────────────────────────────────────────────────────────────────────┘
```

Card order: **input → preview/steps → result**. Exactly one violet main action. „Schließen“ (Close) is always at the far right, or the only action in display-only windows.

## Colors and Type

| Role | Value | Use |
|---|---|---|
| `Ui.Blue` | `#008AC9` | Window surface, traffic light "info/running" |
| `Ui.Violet` | `#7B4C9D` | Accent line, main action, progress bar |
| `Ui.Ink` | `#243357` | Card header, text |
| `Ui.Muted` | `#607181` | Secondary text, open steps |
| `Ui.Panel` / `Ui.Line` | `#EEF3F7` / `#DBE3E9` | Card surface / lines |
| `Ui.Ok` / `Ui.Warn` / `Ui.Fail` | `#2E9E5B` / `#E6A100` / `#D0393E` | Traffic light |

Font: Segoe UI. Sizes: title 22, selection title 14, text and card header 13, table 12.5, notes and status 12.

**3D view (so far only 03b, `SpotScene` in the demo file, not in the kit):** dark stage `#162032`. The target is light blue `#A0C8F5` at 16 % opacity (front faces only). Cold spots (holes) are strong green `#00C846`, hot spots are strong magenta `#E600C8`, both opaque with slight self-illumination. Below the view are a legend with color, name and volume, and the button „Ansicht zurücksetzen“ (Reset view). The camera looks from the front, up is cranial. Dragging with the left mouse button rotates, the mouse wheel zooms. Hot spots are deliberately magenta, as in the slice view of 06. Cold spots are light blue there and green here, because light blue disappears in the transparent target.

## Building Blocks

| Building block | Call | Purpose |
|---|---|---|
| Window | `new SummitWindow(title, context, width, height)` | Frame; `AddCard`, `AddButton`, `SetStatus`, `Pump` |
| Card | `window.AddCard("Header", content)` | One topic per card |
| Value list | `Ui.KeyValues(pairs)` | Label – value |
| Table | `Ui.Table(headers, rows, lights)` | List with a traffic-light dot per row (`lights` may be `null`) |
| Notice | `Ui.Notice(Light.Warn, text)` | One statement, colored bar on the left |
| Step list | `new StepList("…", "…")`, `Set(i, Light.Info/Ok/Fail, detail)` | ○ open · ► running · ✓ done · ✗ error |
| Choice card | `Ui.Box(Ui.Option(group, title, explanation, selected))` | Decision between paths |
| Form | `Ui.Field(label, Ui.Combo/Input/Check)` | Inputs; read numbers with `Ui.Number(box, fallback)` |
| Progress | `Ui.Progress()` | Bar 0–100 |
| Findings without a window | `new Report("01_HelloPlan")`, `Add`, `Save` | Headless self-test |

## Traffic Light (`Light`)

`Ok` met · `Warn` check · `Fail` not met/error · `Info` neutral or currently running · `None` open. Never color alone: every traffic-light row has a text.

## Rules

1. Context line and findings contain no patient name, number or date of birth.
2. Writing scripts show a preview **before** the change (planned names, target) and afterwards what was actually created. The person decides on saving.
3. ESAPI stays on the window thread. For longer runs, call `window.SetStatus(...)` or `window.Pump()` between the steps instead of using background threads.
4. Texts are German, with technical terms as in the TPS (Plan, Course, Structure Set, MU).
5. Kit types are `internal`. Only the entry classes `VMS.TPS.Script` (window) and `VMS.TPS.SelfTest` (without a window) are public.
6. A WPF element has exactly one parent. If content is rebuilt (for example `holder.Child = Ui.Stack(…, button)`) and an element is reused, `Ui.Stack`, `Ui.Field` and `Ui.Card` detach it from its old parent themselves (`Ui.Detach`), since 19 November 2026. Before that, WPF threw "already the logical child of another element" (crash in 04b after „Auswerteplan anlegen“ (Create evaluation plan)). If you fill your own panels, call `Ui.Detach` yourself or build new elements.
7. `Ui.Table`: The leading columns are sized "Auto", but at most `Ui.TableCellMaxWidth` (360 px), then the text wraps. Otherwise a very long value can squeeze the last column to almost zero (08a, 19 November 2026: window 6611 px high).
8. `Report.Fail` also writes `exception_at`: class and method names of the top four call levels, no values.

## Usage in 20 Lines

```csharp
using System.Collections.Generic;
using Summit;
using VMS.TPS.Common.Model.API;

namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            var window = new SummitWindow("Hello Plan", "Plan " + context.PlanSetup.Id, 640, 420);
            window.AddCard("Plan", Ui.KeyValues(new[]
            {
                new KeyValuePair<string, string>("Fraktionen", context.PlanSetup.NumberOfFractions.ToString()),
                new KeyValuePair<string, string>("Felder", "siehe Tabelle")
            }));
            window.AddCard("Hinweis", Ui.Notice(Light.Info, "Nur gelesen, nichts geändert."));
            window.AddButton("Schließen", true, window.Close);
            window.ShowDialog();
        }
    }
}
// <SummitUi-Embed>  … filled by _shared\Sync-SummitUi.ps1 …
// </SummitUi-Embed>
```

(The strings in the example are the German window texts: "Fraktionen" = fractions, "Felder" = beams, "siehe Tabelle" = see table, "Hinweis" = note, "Nur gelesen, nichts geändert." = read only, nothing changed.)

## Embedding

- **Single-file script:** Put the two marker lines `// <SummitUi-Embed>` and `// </SummitUi-Embed>` at the end of the file, then run `powershell -File _shared\Sync-SummitUi.ps1`. The script copies the kit block in and saves as UTF-8 with BOM (needed for umlauts in the single-file compiler). Never change the embedded block by hand.
- **Binary project:** Add `_shared\SummitUi.cs` as a linked file. References: `PresentationFramework`, `PresentationCore`, `WindowsBase`, `System.Xaml`.
- **Language level C# 5** in single-file scripts (no `$"…"`, `?.`, `nameof`, `=>` members), otherwise the built-in compiler does not compile.
