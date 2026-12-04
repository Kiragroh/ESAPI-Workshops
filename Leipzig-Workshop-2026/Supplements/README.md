# Supplements

Extra material for the Leipzig workshop 2026. The demo folders `01_HelloPlan` to `12_SqlInEsapi` are siblings of this folder. Small helper scripts are in [Extra-Helpers](../../Extra-Helpers/README.md).

| Folder | What it shows | Main language / technology |
| --- | --- | --- |
| [`00_ParameterView`](00_ParameterView/README.md) | Which data an opened test patient has: counts objects and writes a CSV | C# ESAPI script (`PatientDataDiscovery.cs`) |
| [`dicom-serial-parallel`](dicom-serial-parallel/README.md) | Retrieving DICOM series from the Varian DICOM daemon by C-MOVE, serial versus parallel, with timing | Python, pynetdicom (`dicom_abholen.py`) |
| [`esapi-online-help`](esapi-online-help/README.md) | Converting the ESAPI online help (CHM) into Markdown and PDF | Python, ReportLab (`chm_zu_markdown.py`) |
| [`pd-and-esapi`](pd-and-esapi/README.md) | Combining plan data from ESAPI with portal image counts from Portal Dosimetry for one field | C#, ESAPI and the Portal Dosimetry API (`PlanUndMessung.cs`, `Build.ps1`) |
| [`rapidarc-qa`](rapidarc-qa/README.md) | Two ways to average a band, and trying VMAT tests T2 and T3 with pylinac | Python, pylinac (`bandvergleich.py`, `pylinac_demo.py`) |
