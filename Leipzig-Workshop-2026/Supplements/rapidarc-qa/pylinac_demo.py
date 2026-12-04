"""Öffentliche pylinac-Beispieldaten auswerten und Ergebnisse im Terminal zeigen."""

from pylinac import DRGS, DRMLC


def main():
    for testname, verfahren in [("T2", DRGS), ("T3", DRMLC)]:
        print(f"\n{testname} ({verfahren.__name__})", flush=True)
        messung = verfahren.from_demo_images()
        messung.analyze()
        print(messung.results())


if __name__ == "__main__":
    main()
