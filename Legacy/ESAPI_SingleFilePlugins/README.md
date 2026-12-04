# ESAPI_SingleFilePlugins

> **Archived legacy example.** Moved here from the former repository [Kiragroh/ESAPI_SingleFilePlugins](https://github.com/Kiragroh/ESAPI_SingleFilePlugins), which is now archived. Source only; compiled files were left out. Written for older Eclipse versions (mostly 15.x/16.x). For cleaner, current examples see the [Leipzig Workshop 2026](../../Leipzig-Workshop-2026/README.md) package.

## General ESAPI Guidance

For current build/runtime notes, clinical-safety reminders, stand-alone threading rules, write-enabled script governance, and ESAPI 18.x considerations, see [`ESAPI_GENERAL_NOTES.md`](../ESAPI_GENERAL_NOTES.md).

Little selection of ready-to-go SingleFilePlugins for Eclipse that you have to try.

This examples contain helpful classes for ESAPI-beginner. In addition, some of them are really useful.

For instance: DVH-Export (universal) - all Plans

-> export all structures from all plans of a patient to .txt-file. This files can be much better processed for studies than the standard Eclipse-DVH-Export. Furthermore, you can maniupulate the DVH-Resolution with a script with is not possible for the Eclipse-Export.

Note:
- script is optimized to work with Eclipse 15.1
- absolute ESAPI-beginner should first look at my GettingStartedMaterial (collection of many helpful stuff from me or others and even includes a PDF version of some ESAPI-OnlineHelps)
https://drive.google.com/drive/folders/1-aYUOIfyvAUKtBg9TgEETiz4SYPonDOO
