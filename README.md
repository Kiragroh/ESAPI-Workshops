# ESAPI Workshops – scripts to read, run and share

Example scripts for the Varian Eclipse Scripting API (ESAPI) from workshops, plus small helpers, older examples, and a place where everyone who works with ESAPI can ask questions and share their own scripts.

> **Demo code, not clinically released.** Limits are example values. Try write-enabled scripts only on a test or research system with a test patient of your own clinic, and treat them under your clinic's release process.

## What is here

| Folder | Content |
|---|---|
| [Leipzig-Workshop-2026](Leipzig-Workshop-2026/README.md) | The full example package of the workshop *Automation and Innovation in Radiotherapy* (Leipzig, 1–2 December 2026): a demo ladder from "read a plan" to "couple ESAPI with Python and SQL", supplements from the talks, a shared UI kit, and a skill for AI assistants |
| [Extra-Helpers](Extra-Helpers/README.md) | Three short, commented single-file plug-ins: insert a couch and measure its position, laser marks of a marker as a structure, HU-threshold structure for Acuros. Plus a note on [same-day treatment lists](Extra-Helpers/AURA-LiveTreatmentLists/README.md) from the AURA German DIN report |
| [Legacy](Legacy/README.md) | Older small ESAPI examples (Eclipse 15/16 era) that used to live in separate repositories: beam naming, margins, dose holes, SRS metrics, DVH export and more |
| [community-contributions](community-contributions/README.md) | **Your scripts**, from workshop participants and the ESAPI community |

New here? Start with [01_HelloPlan](Leipzig-Workshop-2026/01_HelloPlan/README.md) and the [first steps](Leipzig-Workshop-2026/DEMOS.md).

Related repositories:
- [ESAPI-Runner-Hub](https://github.com/Kiragroh/ESAPI-Runner-Hub): start and test scripts outside Eclipse.
- [ESAPI_ThreeViews](https://github.com/Kiragroh/ESAPI_ThreeViews): three slice views with isodoses as an image.
- [ESAPI_ClassLibraryAddons](https://github.com/Kiragroh/ESAPI_ClassLibraryAddons): helper library used by some legacy examples.

## Take part

You do not need to be a programmer to contribute.

| You want to … | How |
|---|---|
| ask a **question** about a workshop, a script or ESAPI in general | [Discussions › Q&A](https://github.com/Kiragroh/ESAPI-Workshops/discussions/categories/q-a) or a [question issue](https://github.com/Kiragroh/ESAPI-Workshops/issues/new?template=question.yml) |
| share an **idea** or ask for an example | [Discussions › Ideas](https://github.com/Kiragroh/ESAPI-Workshops/discussions/categories/ideas) |
| report a **bug** in a script | [Bug issue](https://github.com/Kiragroh/ESAPI-Workshops/issues/new?template=bug.yml) |
| share **your own script** or material | A pull request into [community-contributions](community-contributions/README.md). Without Git: open a [contribution issue](https://github.com/Kiragroh/ESAPI-Workshops/issues/new?template=contribution.yml) and attach your files as a ZIP. |
| show what you built with the examples | [Discussions › Show and tell](https://github.com/Kiragroh/ESAPI-Workshops/discussions/categories/show-and-tell) |

What belongs in a contribution and what never does is described in [CONTRIBUTING.md](CONTRIBUTING.md). In short: **no patient data, no credentials, no internal server or computer names.** Questions and contributions in German are welcome too.

## License

Example scripts © 2026 Maximilian Grohmann, MIT license, see [LICENSE](LICENSE). Contributions in `community-contributions` belong to their authors and are under the MIT license unless the contribution says otherwise. Some legacy files contain third-party code with its own license; see [Legacy](Legacy/README.md#licenses).

Eclipse, ARIA and Portal Dosimetry are products of Varian, a Siemens Healthineers company. This repository was created privately and is not a Varian product.
