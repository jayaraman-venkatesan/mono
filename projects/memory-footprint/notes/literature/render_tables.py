"""Render the survey tables from confirmed metadata plus annotations.
Usage: python3 -I render_tables.py final_crossref.tsv extras.tsv annotations.tsv > tables.md"""
import sys

meta = {}
for line in open(sys.argv[1], encoding="utf-8"):
    f = line.rstrip("\n").split("\t")
    key, doi, status, year, venue, authors, title = f
    assert status == "resolves", key
    meta[key] = (title, authors, year, "https://doi.org/" + doi)
for line in open(sys.argv[2], encoding="utf-8"):
    key, title, authors, year, url = line.rstrip("\n").split("\t")
    meta[key] = (title, authors, year, url)

def short_authors(a):
    names = [n.strip() for n in a.split(";") if n.strip()]
    return ", ".join(names) if len(names) <= 4 else ", ".join(names[:3]) + ", et al."

headings = {
    "1": "## 1. Detecting memory bloat, inefficiency and leaks",
    "2": "## 2. Automatic and tool-assisted fixes",
    "3": "## 3. Measurement methodology",
    "4": "## 4. Messaging clients, database drivers, serializers and event stores",
}
rows = {k: [] for k in headings}
years = []
for line in open(sys.argv[3], encoding="utf-8"):
    key, sec, venue, runtime, applicable, method = line.rstrip("\n").split("\t")
    title, authors, year, url = meta[key]
    t = title if title[-1] in "?!" else title.rstrip(".") + "."
    paper = "%s %s. %s %s" % (t, short_authors(authors).rstrip("."), venue, year)
    years.append(int(year))
    rows[sec].append("| %s | %s | %s | %s | %s |" % (paper, url, method, runtime, applicable))

total = 0
for sec, h in headings.items():
    print(h + "\n")
    print("| Paper (title, authors, venue, year) | Confirmed URL | Method in one sentence | Runtime | Applicable to our targets |")
    print("| --- | --- | --- | --- | --- |")
    print("\n".join(rows[sec]))
    print("\n<!-- section %s: %d papers -->\n" % (sec, len(rows[sec])))
    total += len(rows[sec])
print("<!-- total: %d papers, %d from 2018 to 2026 -->" % (total, sum(y >= 2018 for y in years)))
