# Demo 00 · Welche Daten hat der geöffnete Testpatient?

Öffnen Sie einen Testpatienten in Eclipse und starten Sie über **Tools › Scripts** die Datei `PatientDataDiscovery.cs`. Ein geöffneter Plan ist für dieses Beispiel optional.

Das Fenster **Patient Data Discovery** zählt die gefundenen Objekte. Die farbigen Tabellenzeilen zeigen unter anderem Bildserien, Struktursätze, Kurse, Pläne und Felder. Das Fenster zeigt bis zu 500 Zeilen und kürzt lange UIDs. Die CSV enthält alle erfassten Zeilen und vollständige UIDs. Bei Serien mit mehr als fünf Bildobjekten fasst das Skript die weiteren Bildobjekte schon beim Einlesen zusammen. Über die Schaltfläche unter der Tabelle kopieren Sie den Dateipfad.

Die Workshop-Fassung speichert die CSV mit dem Namen `PatientDiscovery_<ID>_<Zeitstempel>.csv` im temporären Ordner des aktuellen Benutzers. Sie kann Namen, Geburtsdatum, IDs und Kommentare enthalten. Verwenden Sie für den Workshop einen fiktiven Testfall. Für geeignete Objekte steht in der Spalte `ExportBefehl` eine movescu-Vorlage. Das Skript führt diese Befehle nicht aus. Die Workshop-Kopie verwendet fiktive DICOM-Adressen und AE-Titel.

Auf Folie 15 können Sie zwischen drei Ausschnitten einer fiktiven Ausgabe wechseln. Demo 01 im Ordner `01_HelloPlan` zeigt anschließend, wie gezielt ausgewählte Werte eines geöffneten Plans dargestellt werden.
