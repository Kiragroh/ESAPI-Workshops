"""Trainiert das kleine wissensbasierte Modell der AutoPlan-Demo (ohne RapidPlan).

Das Prinzip in vier Schritten (für Einsteiger):
  1. Geometrie zählen:  Für jedes Risikoorgan (OAR) eines früheren Plans wird gezählt, wie viele seiner Voxel
                        wie weit vom Zielvolumen (PTV) entfernt liegen - "Lageklassen" (im PTV, 0-3 mm, 3-6 mm ...).
                        Das ist die Idee des Overlap-Volume-Histogramms (OVH): nahe Voxel bekommen viel Dosis.
  2. Dosis dazu zählen: Für dieselben Voxel wird notiert, welche Dosis sie im früheren Plan erhalten haben
                        (Dosisklassen in 2,5-%-Schritten der Verschreibung). Ergebnis je Fall und OAR: eine
                        Zählmatrix [Lageklasse][Dosisklasse]. Diese Zählung macht das C#-Skript (Kbp.Sample) nur lesend.
  3. Lernen (hier):     Je Lageklasse wird über alle Fälle gemittelt, wie sich die Dosis verteilt
                        ("Voxel 6-9 mm vom PTV erhielten im Mittel zu 30 % etwa 80-85 % der Verschreibung ..." - Beispielzahlen).
                        Das ist das ganze Modell: eine Tabelle, gespeichert als JSON.
  4. Vorhersagen (C#):  Für einen neuen Fall zählt das Skript nur die Lageklassen (Schritt 1), gewichtet sie mit
                        der Tabelle und erhält ein vorhergesagtes DVH (Kbp.Predict). Punkte dieses DVH werden zu
                        oberen Optimierungszielen (SetObjectives, "kbp.volumes" und "kbp.doseFactor" im Protokoll).

Eingabe:  Befunddateien "summit-kbp-*.txt" des Einstiegs VMS.TPS.KbpExtract. Jede enthält für einen früheren Plan
          je Risikoorgan eine Zählmatrix [Lageklasse][Dosisklasse] - keine Kennung, keine Koordinaten.
Modell:   je Risikoorgan und Lageklasse die mittlere Dosisverteilung über alle Trainingsfälle.
          Lageklassen: 0 = im Hochdosis-PTV, 1 = im PTV, danach Abstand zur PTV-Oberfläche in 3-mm-Schritten,
          jeweils getrennt nach "in den PTV-Schichten" / "kranial oder kaudal davon".
Prüfung:  Leave-one-out - jeder Fall wird mit einem Modell aus den übrigen vorhergesagt und mit dem verglichen,
          was sein Plan tatsächlich erreicht hat.

    python train_kbp.py --cases <Ordner mit summit-kbp-*.txt> [--out model_prostata_sib_58_68.json]

Demo- und Lehrcode. Eine Leave-one-out-Tabelle ist keine klinische Validierung.
"""
import argparse
import csv
import datetime
import glob
import json
import os

import numpy as np

DISTANCE_BINS, DOSE_BINS = 30, 48          # muss zu Kbp in AutoPlan.cs passen
DOSE_BIN_PERCENT = 2.5
CLASSES = 2 + (DISTANCE_BINS + 1) * 2
METRICS = ["Dmean", "V30Gy", "V40Gy", "V50Gy", "V60Gy", "D2%"]


def load_cases(folder):
    cases = []
    for path in sorted(glob.glob(os.path.join(folder, "summit-kbp-*.txt"))):
        with open(path, encoding="utf-8-sig") as handle:
            line = next((l for l in handle if l.startswith("json = ")), None)
        if line:
            case = json.loads(line[len("json = "):])
            cases.append({"rxGy": case["rxGy"], "roles": {r: np.array(h, dtype=float) for r, h in case["roles"].items()}})
    return cases


def fit(histograms):
    """Mittlere Dosisverteilung je Lageklasse; Klassen ohne Daten erben vom nächsten Abstand gleicher Schichtlage."""
    model = np.zeros((CLASSES, DOSE_BINS))     # Zeile = Lageklasse, Spalte = Dosisklasse, Werte = Anteil der Voxel
    support = np.zeros(CLASSES, dtype=int)     # in wie vielen Fällen die Lageklasse überhaupt vorkam
    for h in histograms:                       # h: Zählmatrix eines Falls [Lageklasse][Dosisklasse]
        n = h.sum(axis=1)                      # Voxel je Lageklasse in diesem Fall
        used = n > 0
        model[used] += h[used] / n[used, None] # Zählungen -> Anteile, damit große und kleine Organe gleich zählen
        support += used
    model[support > 0] /= support[support > 0, None]
    for c in np.where(support == 0)[0]:
        same = [k for k in np.where(support > 0)[0] if k >= 2 and (c < 2 or k % 2 == c % 2)] or list(np.where(support > 0)[0])
        if same:
            model[c] = model[min(same, key=lambda k: abs(k - c))]
    return model, support


def share(counts, model):
    """Volumenanteil je Dosisklasse: Lageanteile x gelernte Verteilung (wie Kbp.Predict).

    Beispiel: liegen 20 % des Rektums 0-3 mm vom PTV und 80 % weiter weg, ist das vorhergesagte
    differentielle DVH 0,2 x (Verteilung der Klasse 0-3 mm) + 0,8 x (Verteilungen der übrigen Klassen).
    """
    return (counts / max(1.0, counts.sum())) @ model


def cumulative(s):
    """Volumen in %, das mindestens die Dosis der Stufe b erhält, für b = 0 .. DOSE_BINS (wie die DVH-Ansicht)."""
    return 100 * np.append(np.cumsum(s[::-1])[::-1], 0.0)


def volume_at_dose(s, dose_percent):
    position = dose_percent / DOSE_BIN_PERCENT
    k = int(position)
    volume = s[k + 1:].sum()
    if k < DOSE_BINS:
        volume += s[k] * (1 - (position - k))
    return 100 * volume


def dose_at_volume(s, volume_percent):
    above = 0.0
    for b in range(DOSE_BINS - 1, -1, -1):
        if s[b] > 0 and above + s[b] >= volume_percent / 100:
            return (b + 1 - (volume_percent / 100 - above) / s[b]) * DOSE_BIN_PERCENT
        above += s[b]
    return 0.0


def metric(s, name, rx):
    if name == "Dmean":
        return float(((np.arange(DOSE_BINS) + 0.5) * DOSE_BIN_PERCENT * s).sum() * rx / 100)
    number = float(name[1:].rstrip("%Gy"))
    return dose_at_volume(s, number) * rx / 100 if name.startswith("D") else volume_at_dose(s, 100 * number / rx)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--cases", required=True)
    parser.add_argument("--out", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "model_prostata_sib_58_68.json"))
    parser.add_argument("--name", default="Prostata SIB 58/68 Gy - Abstand-Dosis-Modell (Demo)")
    args = parser.parse_args()

    cases = load_cases(args.cases)
    if len(cases) < 5:
        raise SystemExit("Zu wenige Trainingsfälle: %d (mindestens 5)." % len(cases))
    rx = cases[0]["rxGy"]
    roles = sorted({r for c in cases for r in c["roles"]})
    model = {"name": args.name, "created": datetime.date.today().isoformat(), "cases": len(cases), "rxGy": rx,
             "distanceBinMm": 3, "distanceBins": DISTANCE_BINS, "doseBinPercent": DOSE_BIN_PERCENT, "doseBins": DOSE_BINS,
             "hinweis": "Demo-Modell aus anonymen Zählungen, keine klinische Validierung.", "roles": {}, "leaveOneOut": []}
    points = []                                   # (Rolle, Kennzahl, vorhergesagt, erreicht) für das Bild
    for role in roles:
        data = [c["roles"][role] for c in cases if role in c["roles"] and c["roles"][role].sum() > 0]
        if len(data) < 5:
            continue
        table, support = fit(data)
        model["roles"][role] = {"cases": len(data), "classes": [[round(float(v), 4) for v in row] for row in table]}
        errors = {m: [] for m in METRICS}
        residuals = []                            # erreichtes minus vorhergesagtes DVH (Volumen-%-Punkte je Dosisstufe)
        # Leave-one-out: jeden Fall einmal weglassen, aus den übrigen lernen, den weggelassenen vorhersagen und
        # mit seinem tatsächlich erreichten DVH vergleichen. So misst man, wie gut das Modell bei NEUEN Fällen ist.
        for i, held_out in enumerate(data):
            rest, _ = fit(data[:i] + data[i + 1:])
            counts = held_out.sum(axis=1)
            predicted, actual = share(counts, rest), held_out.sum(axis=0) / held_out.sum()
            residuals.append(cumulative(actual) - cumulative(predicted))
            for m in METRICS:
                p, a = metric(predicted, m, rx), metric(actual, m, rx)
                errors[m].append(p - a)
                points.append((role, m, p, a))
        # Vorhersagebereich: zwischen diesen Abweichungen lagen 70 % der Trainingsfälle (15. bis 85. Perzentil).
        model["roles"][role]["bandLow"] = [round(float(v), 2) for v in np.percentile(residuals, 15, axis=0)]
        model["roles"][role]["bandHigh"] = [round(float(v), 2) for v in np.percentile(residuals, 85, axis=0)]
        for m in METRICS:
            e = np.array(errors[m])
            model["leaveOneOut"].append({"role": role, "metric": m, "cases": len(data), "unit": "Gy" if m.startswith("D") else "%",
                                         "meanError": round(float(e.mean()), 2), "meanAbsError": round(float(np.abs(e).mean()), 2),
                                         "p90AbsError": round(float(np.percentile(np.abs(e), 90)), 2)})

    with open(args.out, "w", encoding="utf-8") as handle:
        json.dump(model, handle, ensure_ascii=False, separators=(",", ":"))
    base = os.path.splitext(args.out)[0]
    with open(base + "_loo.csv", "w", newline="", encoding="utf-8") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(model["leaveOneOut"][0].keys()), delimiter=";")
        writer.writeheader()
        writer.writerows(model["leaveOneOut"])
    print("Fälle: %d | Rollen im Modell: %s" % (len(cases), ", ".join("%s (%d)" % (r, v["cases"]) for r, v in model["roles"].items())))
    print("Leave-one-out (vorhergesagt - erreicht):")
    for row in model["leaveOneOut"]:
        print("  %-8s %-6s mittl. Fehler %+6.2f  mittl. Betrag %5.2f  90%%-Betrag %5.2f %s" % (
            row["role"], row["metric"], row["meanError"], row["meanAbsError"], row["p90AbsError"], row["unit"]))

    try:                                          # Bild für die Folien: vorhergesagt gegen erreicht
        import matplotlib
        matplotlib.use("Agg")
        import matplotlib.pyplot as plt
        shown = [("rectum", "V40Gy"), ("rectum", "V60Gy"), ("bladder", "V40Gy"), ("bladder", "V60Gy")]
        figure, axes = plt.subplots(1, len(shown), figsize=(4 * len(shown), 4))
        for axis, (role, m) in zip(axes, shown):
            xy = np.array([(a, p) for r, k, p, a in points if r == role and k == m])
            if len(xy):
                top = max(5.0, float(xy.max()) * 1.1)
                axis.plot([0, top], [0, top], color="#607181", linewidth=1)
                axis.scatter(xy[:, 0], xy[:, 1], s=22, color="#008AC9", edgecolor="#243357", linewidth=0.5)
                axis.set_xlim(0, top)
                axis.set_ylim(0, top)
            axis.set_title("%s %s" % (role, m), color="#243357")
            axis.set_xlabel("im Plan erreicht (%)")
            axis.set_ylabel("vorhergesagt (%)")
        figure.suptitle("Leave-one-out, %d frühere Pläne - Demo, keine klinische Validierung" % len(cases), color="#243357")
        figure.tight_layout()
        figure.savefig(base + "_loo.png", dpi=150)
    except ImportError:
        print("matplotlib fehlt - kein Bild geschrieben.")


if __name__ == "__main__":
    main()
