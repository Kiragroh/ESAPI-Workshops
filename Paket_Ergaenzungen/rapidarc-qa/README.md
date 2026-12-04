# RapidArc QA im Workshop

## Zwei Mittelwerte an vier Pixeln

Öffnen Sie im entpackten Workshop-ZIP den Ordner `Paket_Ergaenzungen/rapidarc-qa` in einem Terminal. Mit Python 3 genügt:

```text
python bandvergleich.py
```

Vier erfundene Pixelpaare aus Mess- und Offenfeld zeigen zwei Rechenwege für dasselbe Band. Einmal teilt das Skript die Mittelwerte der beiden Ausschnitte durcheinander. Beim zweiten Mal teilt es Pixel für Pixel und mittelt die vier Quotienten. Ändern Sie einen Offenfeldwert und beobachten Sie die beiden Ausgaben. Das Beispiel läuft offline mit der Python-Standardbibliothek. Es veranschaulicht einen Rechenschritt vor der Normierung über mehrere Bänder.

## T2 und T3 mit pylinac ausprobieren

Für diesen zweiten Versuch brauchen Sie einen eigenen Python-Interpreter und pylinac 3.44.0. Beispiel für Windows mit Python 3.13:

```powershell
py -3.13 -m venv .venv
.\.venv\Scripts\python.exe -m pip install pylinac==3.44.0
.\.venv\Scripts\python.exe pylinac_demo.py
```

Das Skript lädt die öffentlichen Bildpaare von pylinac. Beim ersten Aufruf benötigt es dafür Internetzugang. Für den Test T2 ruft es `DRGS` auf (Dosisrate und Gantrygeschwindigkeit), für T3 `DRMLC` (Dosisrate und Lamellengeschwindigkeit). Beide Tests verwenden die Standardeinstellungen der Bibliothek und drucken das Ergebnis im Terminal. [VMAT-Beispiele und Auswertungsparameter in der Dokumentation zu pylinac 3.44](https://pylinac.readthedocs.io/en/release-v3.44/vmat_docs.html)

Beim Workshop-Test mit pylinac 3.44.0 ergaben die öffentlichen Bildpaare bei der Standardtoleranz von ±1,5 % für T2 eine maximale Abweichung von 1,78 % (FAIL) und für T3 von 0,818 % (PASS). Beide Auswertungen liefen durch. pylinac meldete beim Erzeugen des Quotientenbilds Divisionen durch null. Die Bewertung bezieht sich auf die öffentlichen Beispiele. Die Auswertung des Leipziger Plug-ins verwendet eigene Parameter.

## Wie das Leipziger Plug-in Python mitbringt

Beim Leipziger Plug-in 0.8.0 startet Eclipse die Datei `RapidArcQA.esapi.dll`. Neben der DLL liegt der Ordner `runtime`. Darin startet das Plug-in `RapidArcQA.Worker.exe`, einen mit PyInstaller gebündelten Prozess für die Auswertung. Dessen Ordner `_internal` enthält CPython 3.13.13 (`python313.dll`) und die Python-Bibliotheken einschließlich pylinac 3.44.0. Auf diesem Arbeitsplatz entfällt die separate Python-Installation.

Das Workshop-ZIP enthält die zwei obigen Lehrskripte. Das Leipziger Plug-in mit seinem Laufzeitordner gehört zur internen Installation. Im Plug-in werden Bilder dem Messpaar zugeordnet und mit projektspezifischen Segmentpositionen, Segmentgrößen und Toleranzen ausgewertet. Die öffentlichen Beispiele zeigen die Bibliothek anhand ihrer eigenen Referenzbilder.
