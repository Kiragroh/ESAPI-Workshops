# RapidArc QA in the workshop

## Two averages over four pixels

In the unpacked workshop ZIP, open the folder `Supplements/rapidarc-qa` in a terminal. Python 3 is enough:

```text
python bandvergleich.py
```

Four invented pixel pairs from a measured field and an open field show two ways to calculate the same band. In the first way, the script divides the mean of the measured patch by the mean of the open-field patch. In the second way, it divides pixel by pixel and averages the four quotients. Change one open-field value and watch how the two outputs react. The example runs offline with the Python standard library. It illustrates one calculation step that comes before normalisation across several bands.

## Try T2 and T3 with pylinac

For this second exercise you need your own Python interpreter and pylinac 3.44.0. Example for Windows with Python 3.13:

```powershell
py -3.13 -m venv .venv
.\.venv\Scripts\python.exe -m pip install pylinac==3.44.0
.\.venv\Scripts\python.exe pylinac_demo.py
```

The script downloads the public image pairs from pylinac. It needs internet access on the first run. For test T2 it calls `DRGS` (dose rate and gantry speed). For T3 it calls `DRMLC` (dose rate and leaf speed). Both tests use the library defaults and print the result in the terminal. [VMAT examples and analysis parameters in the pylinac 3.44 documentation](https://pylinac.readthedocs.io/en/release-v3.44/vmat_docs.html)

In the workshop test with pylinac 3.44.0, the public image pairs gave a maximum deviation of 1.78 % for T2 (FAIL) and 0.818 % for T3 (PASS), at the default tolerance of ±1.5 %. Both analyses ran to completion. pylinac reported divisions by zero while creating the quotient image. These results apply to the public examples only. The analysis in the Leipzig plug-in uses its own parameters.

## How the Leipzig plug-in brings its own Python

In the Leipzig plug-in 0.8.0, Eclipse starts the file `RapidArcQA.esapi.dll`. The folder `runtime` sits next to the DLL. From there, the plug-in starts `RapidArcQA.Worker.exe`, a process bundled with PyInstaller that performs the analysis. Its folder `_internal` contains CPython 3.13.13 (`python313.dll`) and the Python libraries, including pylinac 3.44.0. On this workstation, no separate Python installation is needed.

The workshop ZIP contains the two teaching scripts above. The Leipzig plug-in with its runtime folder belongs to the internal installation. In the plug-in, images are assigned to the measurement pair and analysed with project-specific segment positions, segment sizes and tolerances. The public examples show the library with its own reference images.
