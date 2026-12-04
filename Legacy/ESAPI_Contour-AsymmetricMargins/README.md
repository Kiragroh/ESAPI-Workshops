# ESAPI_Contour-AsymmetricMargins

> **Archived legacy example.** Moved here from the former repository [Kiragroh/ESAPI_Contour-AsymmetricMargins](https://github.com/Kiragroh/ESAPI_Contour-AsymmetricMargins), which is now archived. Source only; compiled files were left out. Written for older Eclipse versions (mostly 15.x/16.x). For cleaner, current examples see the [Leipzig Workshop 2026](../../Leipzig-Workshop-2026/README.md) package.

## General ESAPI Guidance

For current build/runtime notes, clinical-safety reminders, stand-alone threading rules, write-enabled script governance, and ESAPI 18.x considerations, see [`ESAPI_GENERAL_NOTES.md`](../ESAPI_GENERAL_NOTES.md).

(BinaryPlugin)
AutoContour specifc structures with asymmetric or symmetric margins

First-Compile tips:
- add your own ESAPI-DLL-Files (VMS.TPS.Common.Model.API.dll + VMS.TPS.Common.Model.Types). Usually found in C:\Program Files\Varian\RTM\15.1\esapi\API
- For clinical Mode: Approve the produced .dll in External Treatment Planning if 'Is Writeable = true'

Note:
- script is optimized to work with Eclipse 15.1
- absolute ESAPI-beginner should first look at my GettingStartedMaterial (collection of many helpful stuff from me or others and even includes a PDF version of some ESAPI-OnlineHelps)
https://drive.google.com/drive/folders/1-aYUOIfyvAUKtBg9TgEETiz4SYPonDOO

