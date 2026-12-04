"""Zwei Rechenwege am selben fiktiven Ausschnitt eines Messbands."""

from statistics import mean


def main():
    messbild = [90, 110, 112, 88]
    offenfeld = [100, 100, 110, 90]

    quotienten = [test / offen for test, offen in zip(messbild, offenfeld)]
    print(f"Messbildpixel: {messbild}")
    print(f"Offenfeldpixel: {offenfeld}")
    print(f"Quotient der Mittelwerte: {100 * mean(messbild) / mean(offenfeld):.3f} %")
    print(f"Mittelwert der pixelweisen Quotienten: {100 * mean(quotienten):.3f} %")


if __name__ == "__main__":
    main()
