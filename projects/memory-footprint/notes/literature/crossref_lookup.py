"""Look up candidate papers in Crossref and confirm each DOI resolves at doi.org.

Usage: python3 -I crossref_lookup.py candidates.tsv > results.tsv
Input lines: key<TAB>query (title plus first author surname), or key<TAB>doi:<DOI>.
Output lines: key, doi, http status from doi.org, year, venue, authors, title.
"""
import json
import sys
import time
import urllib.parse
import urllib.error
import urllib.request

UA = "lit-survey-client/1.0"


def get_json(url):
    for attempt in range(6):
        req = urllib.request.Request(url, headers={"User-Agent": UA})
        try:
            with urllib.request.urlopen(req, timeout=30) as r:
                return json.load(r)
        except urllib.error.HTTPError as e:
            if e.code != 429:
                raise
            time.sleep(3 * (attempt + 1))
    raise RuntimeError("rate limited")


def doi_status(doi):
    req = urllib.request.Request(
        "https://doi.org/api/handles/" + urllib.parse.quote(doi), headers={"User-Agent": UA}
    )
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            body = json.load(r)
            return "resolves" if body.get("responseCode") == 1 else "code%s" % body.get("responseCode")
    except Exception as e:
        return "err:%s" % e


def describe(m):
    year = (m.get("issued", {}).get("date-parts") or [[None]])[0][0]
    venue = (m.get("container-title") or m.get("event", {}).get("name") or [""])
    venue = venue[0] if isinstance(venue, list) and venue else venue
    authors = "; ".join(
        ("%s %s" % (a.get("given", ""), a.get("family", ""))).strip() for a in m.get("author", [])
    )
    title = " ".join((m.get("title") or [""])[0].split())
    sub = " ".join((m.get("subtitle") or [""])[0].split())
    if sub and sub.lower() not in title.lower():
        title = "%s: %s" % (title, sub)
    return year, venue, authors, title


def main(path):
    for line in open(path, encoding="utf-8"):
        line = line.rstrip("\n")
        if not line or line.startswith("#"):
            continue
        key, query = line.split("\t", 1)
        try:
            if query.startswith("doi:"):
                doi = query[4:]
                m = get_json("https://api.crossref.org/works/" + urllib.parse.quote(doi))["message"]
            else:
                url = "https://api.crossref.org/works?rows=1&query.bibliographic=" + urllib.parse.quote(query)
                items = get_json(url)["message"]["items"]
                if not items:
                    print("\t".join([key, "NOMATCH"]))
                    continue
                m = items[0]
            doi = m["DOI"]
            year, venue, authors, title = describe(m)
            print("\t".join(str(x) for x in [key, doi, doi_status(doi), year, venue, authors, title]))
        except Exception as e:
            print("\t".join([key, "ERROR", str(e)]))
        sys.stdout.flush()
        time.sleep(1.5)


if __name__ == "__main__":
    main(sys.argv[1])
