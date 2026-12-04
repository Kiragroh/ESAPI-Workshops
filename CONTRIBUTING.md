# Beitragen

Danke, dass Sie etwas teilen möchten. Fragen, Ideen, Fehlerberichte und eigene Skripte sind gleich willkommen.

## Fragen und Ideen

- **Discussions** eignen sich für offene Fragen, Erfahrungsaustausch und Ideen.
- **Issues** eignen sich für einen konkreten Fehler in einem Skript oder für eine klar umrissene Frage zu einer Datei.

Bitte nennen Sie die Eclipse-Version, zum Beispiel 16.1, 17 oder 18. Sagen Sie außerdem, ob das Skript als Single-file, als Binary-Plug-in oder als Standalone-Programm läuft.

## Eigene Skripte und Material

### Mit Git (Pull Request)

1. Repository forken.
2. Einen Ordner `beitraege/<kurzer-name>/` anlegen. Als Vorlage dient [beitraege/_vorlage](beitraege/_vorlage/README.md).
3. Mindestens eine `README.md` und Ihre Dateien hineinlegen.
4. Pull Request öffnen. Die Checkliste im Pull Request hilft beim Prüfen.

### Ohne Git

Öffnen Sie ein [Issue „Beitrag“](https://github.com/Kiragroh/ESAPI-Workshop-Leipzig-2026/issues/new?template=beitrag.yml) und hängen Sie die Dateien als ZIP an. Wir legen sie dann in `beitraege/` ab und nennen Sie als Autorin oder Autor.

### Was in einen Beitrag gehört

- Eine kurze README: Was macht das Skript, für welche Eclipse-Version, liest oder schreibt es, wie startet man es?
- Quelltext statt fertiger DLL oder EXE. Kompilierte Dateien nehmen wir nicht an.
- Bei schreibenden Skripten: Vorschau vor der Änderung, neue Objekte mit erkennbarem Präfix (z. B. `z`), kein automatisches Speichern.

### Was auf keinen Fall hineingehört

- **Patientendaten jeder Art:** Namen, IDs, Geburtsdaten, Bilder mit Patientenbezug, DICOM-Dateien echter Patienten, Screenshots mit Patientenkopf. Erfundene oder anonymisierte Testdaten sind in Ordnung, wenn sie als solche gekennzeichnet sind.
- **Zugangsdaten:** Passwörter, API-Schlüssel, Tokens, Client-Secrets. Verwenden Sie Beispieldateien wie `config.example.env`.
- **Interne Infrastruktur:** Server- und Rechnernamen, interne IP-Adressen, Netzlaufwerkspfade, AE-Titel Ihres Hauses. Nutzen Sie Platzhalter wie `192.0.2.10` oder `<SERVER>`.
- Code, an dem Sie keine Rechte haben, oder Varian-Dateien wie DLLs und Hilfedateien.

## Lizenz der Beiträge

Mit einem Beitrag stimmen Sie zu, dass er unter der [MIT-Lizenz](LICENSE) veröffentlicht wird, es sei denn, Ihre README nennt eine andere Open-Source-Lizenz. Sie bleiben Urheberin oder Urheber. Klären Sie vorher, ob Sie den Code teilen dürfen, zum Beispiel mit Ihrem Arbeitgeber.

## Umgang miteinander

Freundlich, sachlich, hilfsbereit. Hier treffen Einsteiger auf Profis. Jede ernst gemeinte Frage ist willkommen.

## Klinischer Hinweis

Nichts in diesem Repository ist klinisch freigegeben. Wer ein Skript klinisch einsetzt, übernimmt die Prüfung und Freigabe nach den Regeln des eigenen Hauses.
