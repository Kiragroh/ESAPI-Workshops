# ESAPI-Workshop Leipzig 2026 – Skriptsammlung zum Mitmachen

Beispielskripte aus dem Eclipse Scripting API Workshop *Automatisierung und Innovation in der Strahlentherapie* (1. und 2. Dezember 2026, Leipzig). Dazu kommt ein Platz für Fragen, Ideen und eigene Skripte aller, die dabei waren, und aller, die mit ESAPI arbeiten.

> **Demo-Code, keine klinische Freigabe.** Grenzwerte sind Beispielwerte. Probieren Sie schreibende Skripte nur auf einem Test- oder Forschungssystem mit einem Testpatienten Ihrer Klinik aus. Behandeln Sie sie nach Ihrem hausinternen Freigabeprozess.

## Was hier liegt

| Ordner | Inhalt |
|---|---|
| [01_HelloPlan](01_HelloPlan/README.md) bis [12_SqlInEsapi](12_SqlInEsapi/README.md) | Die Demo-Leiter aus dem Workshop, von „Plan lesen“ bis „ESAPI mit Python und SQL koppeln“. Übersicht, Reihenfolge und Aufbau stehen in [DEMOS.md](DEMOS.md). |
| [Paket_Ergaenzungen](Paket_Ergaenzungen) | Zusatzbeispiele aus den Vorträgen: Parameteransicht, DICOM seriell und parallel, ESAPI-Hilfe als Markdown, Portal Dosimetry zusammen mit ESAPI, RapidArc-QA. |
| [Paket_Ergaenzungen/kleine-helfer](Paket_Ergaenzungen/kleine-helfer/README.md) | **Neu nach dem Workshop:** drei kurze, kommentierte Skripte: Tisch einfügen, Lasermarkierungen eines Markers als Struktur, HU-Schwelle für Acuros |
| [skill/esapi-workshop](skill/esapi-workshop) | Anleitung für KI-Assistenten, die mit diesen Beispielen arbeiten |
| [_shared](_shared) | Gemeinsames UI-Kit und Bauskripte |
| [beitraege](beitraege/README.md) | **Ihre Skripte**, eingereicht von Teilnehmenden und der Community |

Verwandte Repos:
- [ESAPI-Runner-Hub](https://github.com/Kiragroh/ESAPI-Runner-Hub): Skripte außerhalb von Eclipse starten und testen.
- [ESAPI_ThreeViews](https://github.com/Kiragroh/ESAPI_ThreeViews): drei Schnittebenen mit Isodosen als Bild.

## Mitmachen

Sie müssen nicht programmieren können, um hier etwas beizutragen.

| Sie möchten … | So geht's |
|---|---|
| eine **Frage** stellen, zum Workshop, zu einem Skript oder zu ESAPI allgemein | [Discussions › Fragen](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/discussions/categories/q-a) oder ein [Issue „Frage“](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/issues/new?template=frage.yml) |
| eine **Idee** oder einen Wunsch nach einem Beispiel teilen | [Discussions › Ideen](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/discussions/categories/ideas) |
| einen **Fehler** in einem Skript melden | [Issue „Fehler“](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/issues/new?template=fehler.yml) |
| ein **eigenes Skript** oder Material teilen | Pull Request in den Ordner [beitraege](beitraege/README.md). Ohne Git geht es auch: [Issue „Beitrag“](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/issues/new?template=beitrag.yml) öffnen und die Dateien als ZIP anhängen. |
| zeigen, was Sie mit den Beispielen gebaut haben | [Discussions › Show and tell](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/discussions/categories/show-and-tell) |

Was in einen Beitrag gehört und was auf keinen Fall, steht in [CONTRIBUTING.md](CONTRIBUTING.md). Kurz: **keine Patientendaten, keine Zugangsdaten, keine internen Server- oder Rechnernamen.**

## Lizenz

Beispielskripte © 2026 Maximilian Grohmann, MIT-Lizenz, siehe [LICENSE](LICENSE). Beiträge im Ordner `beitraege` gehören ihren Autorinnen und Autoren. Sie stehen unter der MIT-Lizenz, wenn der Beitrag nichts anderes angibt.

Eclipse, ARIA und Portal Dosimetry sind Produkte von Varian, a Siemens Healthineers company. Dieses Repository ist privat entstanden und gehört nicht zu Varian.
