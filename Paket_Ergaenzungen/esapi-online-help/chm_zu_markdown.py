"""ESAPI Online Help (CHM) in Markdown und ein PDF mit verlinktem Inhaltsverzeichnis umwandeln.

Aufruf (Windows, Python mit reportlab):
    python chm_zu_markdown.py "C:\\VMSOS\\Docu\\Scripting\\VMS_Eclipse_Scripting_API.chm" ausgabe

Schritte:
1. hh.exe -decompile entpackt die CHM (hh.exe gehört zu Windows).
2. Das Inhaltsverzeichnis (.hhc) liefert Titel und Gliederung.
3. Jede HTML-Seite wird zu einer Markdown-Datei; dazu ein Index und eine Gesamtdatei für Volltextsuche.

Die Hilfe enthält dieselben Texte wie die XML-Dateien neben VMS.TPS.Common.Model.API.dll und
VMS.TPS.Common.Model.Types.dll – daraus zeigt Visual Studio seine IntelliSense-Vorschläge.
Die Inhalte sind Varian-Dokumentation: Ergebnis nur für den eigenen Gebrauch, Weitergabe nach den Bedingungen der eigenen Lizenz.
"""
import html
import os
import pathlib
import re
import subprocess
import sys
from html.parser import HTMLParser


class MD(HTMLParser):
    """Sehr einfacher HTML→Markdown-Wandler für die Sandcastle-Seiten der Online Help."""

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.out, self.skip, self.pre, self.href = [], 0, False, None

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag in ('script', 'style', 'head'):
            self.skip += 1
        elif tag in ('h1', 'h2', 'h3', 'h4'):
            self.out.append('\n\n' + '#' * int(tag[1]) + ' ')
        elif tag in ('p', 'div', 'tr', 'br'):
            self.out.append('\n')
        elif tag in ('td', 'th'):
            self.out.append(' | ')
        elif tag == 'li':
            self.out.append('\n- ')
        elif tag == 'pre':
            self.pre = True
            self.out.append('\n```csharp\n')
        elif tag == 'a' and a.get('href', '').endswith('.htm'):
            self.href = a['href']
            self.out.append('[')

    def handle_endtag(self, tag):
        if tag in ('script', 'style', 'head'):
            self.skip = max(0, self.skip - 1)
        elif tag == 'pre':
            self.pre = False
            self.out.append('\n```\n')
        elif tag == 'a' and self.href:
            self.out.append('](' + pathlib.Path(self.href).stem + '.md)')
            self.href = None

    def handle_data(self, data):
        if self.skip:
            return
        self.out.append(data if self.pre else re.sub(r'\s+', ' ', data))

    def text(self):
        t = ''.join(self.out)
        return re.sub(r'\n{3,}', '\n\n', t).strip() + '\n'


def toc(hhc):
    """Titel und Datei aus dem Inhaltsverzeichnis (.hhc) lesen, mit Einrücktiefe."""
    items, depth = [], 0
    for line in hhc.read_text(encoding='utf-8', errors='replace').splitlines():
        depth += line.lower().count('<ul>') - line.lower().count('</ul>')
        name = re.search(r'name="Name" value="([^"]*)"', line, re.I)
        if name:
            items.append([depth, html.unescape(name.group(1)), None])
        local = re.search(r'name="Local" value="([^"]*)"', line, re.I)
        if local and items:
            items[-1][2] = local.group(1)
    return items


def write_pdf(out, articles):
    """Inhalt voranstellen, Seitenzahlen berechnen und Einträge mit dem Text verknüpfen."""
    import textwrap
    from reportlab.lib.pagesizes import A4
    from reportlab.pdfgen.canvas import Canvas

    pdf = Canvas(str(out / "ESAPI_Online_Help.pdf"), pagesize=A4, pageCompression=1)
    pdf.setTitle("ESAPI Online Help")
    width, height = A4
    cols, lines_per_page, entries_per_page = 104, 57, 38
    prepared = []
    page_nr = (len(articles) + entries_per_page - 1) // entries_per_page + 1
    for title, text, depth in articles:
        lines = [line for para in text.splitlines() for line in (textwrap.wrap(para, width=cols, replace_whitespace=False) or [" "])] or [" "]
        prepared.append((title, lines, depth, page_nr))
        page_nr += (len(lines) + lines_per_page - 1) // lines_per_page

    def footer():
        pdf.setFont("Helvetica", 9)
        pdf.drawRightString(width - 38, 24, str(pdf.getPageNumber()))
        pdf.showPage()

    for index, (title, _, depth, first_page) in enumerate(prepared):
        row = index % entries_per_page
        if row == 0:
            pdf.setFont("Helvetica-Bold", 17)
            pdf.drawString(38, height - 40, "ESAPI Online Help – Inhalt")
        y = height - 74 - 19 * row
        x = 38 + min(depth, 5) * 9
        pdf.setFont("Helvetica", 10)
        label = title
        while label and pdf.stringWidth(label, "Helvetica", 10) > width - x - 88:
            label = label[:-1]
        pdf.drawString(x, y, label if label == title else label + "…")
        pdf.drawRightString(width - 38, y, str(first_page))
        pdf.linkRect("", "topic%d" % index, (x, y - 3, width - 38, y + 10), relative=0, thickness=0)
        if row == entries_per_page - 1 or index == len(prepared) - 1:
            footer()
    for index, (title, lines, _, _) in enumerate(prepared):
        pdf.bookmarkPage("topic%d" % index)
        for start in range(0, len(lines), lines_per_page):
            heading = pdf.beginText(38, height - 36)
            heading.setFont("Helvetica-Bold", 11)
            for line in textwrap.wrap(title, width=82)[:2]:
                heading.textLine(line)
            pdf.drawText(heading)
            body = pdf.beginText(38, height - 80)
            body.setFont("Courier", 8)
            body.setLeading(12)
            for line in lines[start:start + lines_per_page]:
                body.textLine(line)
            pdf.drawText(body)
            footer()
    pdf.save()


def main(chm, out):
    chm, out = pathlib.Path(chm), pathlib.Path(out)
    roh = out / 'roh'
    roh.mkdir(parents=True, exist_ok=True)
    # hh.exe verträgt keine Pfade mit Leerzeichen: CHM neben die Ausgabe kopieren und mit relativen Namen aufrufen
    import shutil
    shutil.copyfile(chm, out / 'hilfe.chm')
    subprocess.run(['hh.exe', '-decompile', 'roh', 'hilfe.chm'], cwd=out, check=False)   # meldet keinen Exitcode
    # hh.exe entpackt im Hintergrund weiter: warten, bis die Dateizahl stabil ist
    import time
    last = -1
    for _ in range(120):
        time.sleep(1)
        n = sum(1 for _ in roh.rglob('*'))
        if n == last and n > 0:
            break
        last = n
    pages = out / 'seiten'
    pages.mkdir(exist_ok=True)
    alle = []
    texts = {}
    for f in sorted(roh.rglob('*.htm')):
        p = MD()
        p.feed(f.read_text(encoding='utf-8', errors='replace'))
        t = p.text()
        (pages / (f.stem + '.md')).write_text(t, encoding='utf-8')
        alle.append(t)
        texts[f.stem.casefold()] = (f.stem, t)
    if not texts:
        raise RuntimeError("Keine Hilfeseiten entpackt. CHM-Pfad und hh.exe prüfen.")
    hhc = next(roh.rglob('*.hhc'), None)
    articles = []
    seen = set()
    index = ['# ESAPI Online Help – Inhalt\n', f'Quelle: {chm.name}\n']
    if hhc:
        for depth, name, local in toc(hhc):
            link = f'[{name}](seiten/{pathlib.Path(local).stem}.md)' if local else name
            index.append('  ' * max(0, depth - 1) + '- ' + link)
            key = pathlib.Path(local.replace('\\', '/')).stem.casefold() if local else None
            if key in texts and key not in seen:
                articles.append((name, texts[key][1], max(0, depth - 1)))
                seen.add(key)
    for key, (stem, text) in texts.items():
        if key not in seen:
            title = next((line.strip('# ') for line in text.splitlines() if line.startswith('#')), stem)
            articles.append((title, text, 0))
    (out / 'INHALT.md').write_text('\n'.join(index) + '\n', encoding='utf-8')
    (out / 'ALLES.md').write_text('\n\n---\n\n'.join(alle), encoding='utf-8')
    write_pdf(out, articles)
    print(f'{len(alle)} Seiten -> {out}')


if __name__ == '__main__':
    if len(sys.argv) != 3 or os.name != 'nt':
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
