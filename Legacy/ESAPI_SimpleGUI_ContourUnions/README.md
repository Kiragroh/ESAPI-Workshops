# SimpleGUI_ContourUnions

> **Archived legacy example.** Moved here from the former repository [Kiragroh/ESAPI_SimpleGUI_ContourUnions](https://github.com/Kiragroh/ESAPI_SimpleGUI_ContourUnions), which is now archived. Source only; compiled files were left out. Written for older Eclipse versions (mostly 15.x/16.x). For cleaner, current examples see the [Leipzig Workshop 2026](../../Leipzig-Workshop-2026/README.md) package.

## General ESAPI Guidance

For current build/runtime notes, clinical-safety reminders, stand-alone threading rules, write-enabled script governance, and ESAPI 18.x considerations, see [`ESAPI_GENERAL_NOTES.md`](../ESAPI_GENERAL_NOTES.md).

ESAPI-Script to generate Unions of Target structures with simple WPF-GUI

The GUI structure is based on a GitHub version from mtparagon5 from 20200227 (https://github.com/mtparagon5/ESAPI-Projects/tree/master/Projects/v15/OptiAssistant) but highly manipulated and other/more features were added.

![Test Image 6](UnionContouring-GUI.PNG)

First-Compile tips:
- add your own ESAPI-DLL-Files (VMS.TPS.Common.Model.API.dll + VMS.TPS.Common.Model.Types). Usually found in C:\Program Files\Varian\RTM\15.1\esapi\API
- download and compile (https://github.com/Kiragroh/ESAPI_ClassLibraryAddons). Reference the produced EsapiAdoons-v15.dll file
- For clinical Mode: Approve the produced .dll in External Treatment Planning if 'Is Writeable = true'

Note:
- script is optimized to work with Eclipse 15.1
- absolute ESAPI-beginner should first look at my GettingStartedMaterial (collection of many helpful stuff from me or others and even includes a PDF version of some ESAPI-OnlineHelps)
https://drive.google.com/drive/folders/1-aYUOIfyvAUKtBg9TgEETiz4SYPonDOO

