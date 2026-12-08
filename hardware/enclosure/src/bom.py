# SPDX-License-Identifier: CERN-OHL-P-2.0
"""Write the BOM tables from the CSVs: `python bom.py`. The CSVs are the source; the tables in
BOM.md, printed/BOM.md and peli/BOM.md between the GENERATED markers are rewritten from them."""
import csv
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
START, END = "<!-- GENERATED from {} by src/bom.py; edit the CSV -->", "<!-- END GENERATED -->"


def link(row):
    if row["supplier"] == "TME" and row["supplier_part"]:
        return f"[TME {row['supplier_part']}](https://www.tme.eu/dk/en/katalog/?queryPhrase={row['supplier_part'].replace('/', '%2F')})"
    if row["supplier"] == "Berrybase" and row["supplier_part"]:
        return f"Berrybase {row['supplier_part']}"
    if row["supplier"] == "Buerklin" and row["supplier_part"]:
        return f"Bürklin {row['supplier_part']}"
    return row["supplier"] if row["supplier"] != "any" else "any"


def table(csv_path):
    rows = list(csv.DictReader(open(csv_path, encoding="utf-8")))
    out = ["| Ref | Qty | Item | Part | Where | € each | € line | Price basis | Notes |",
           "| --- | ---: | --- | --- | --- | ---: | ---: | --- | --- |"]
    total = est = 0.0
    for r in rows:
        line = float(r["unit_eur"]) * int(r["qty"])
        total += line
        if "est" in r["price_basis"]:
            est += line
        part = r["manufacturer_part"] if r["manufacturer_part"] != "any" else ""
        out.append(f"| {r['ref']} | {r['qty']} | {r['item']} | {part} | {link(r)} | "
                   f"{float(r['unit_eur']):.2f} | {line:.2f} | {r['price_basis']} | {r['notes']} |")
    out.append(f"| | | **Total** | | | | **{total:.2f}** | of which estimated: {est:.2f} | |")
    return "\n".join(out), total


def splice(md_path, csv_name, body):
    text = open(md_path, encoding="utf-8").read()
    head, tail = START.format(csv_name), END
    a = text.index(head)
    b = text.index(tail, a)
    text = text[:a] + head + "\n\n" + body + "\n\n" + text[b:]
    open(md_path, "w", encoding="utf-8", newline="\n").write(text)


def main():
    core, core_total = table(os.path.join(ROOT, "bom-core.csv"))
    printed, printed_total = table(os.path.join(ROOT, "printed", "bom-printed.csv"))
    peli, peli_total = table(os.path.join(ROOT, "peli", "bom-peli.csv"))
    splice(os.path.join(ROOT, "BOM.md"), "bom-core.csv", core)
    splice(os.path.join(ROOT, "printed", "BOM.md"), "bom-printed.csv", printed)
    splice(os.path.join(ROOT, "peli", "BOM.md"), "bom-peli.csv", peli)
    summary = ("| Build | Core | Enclosure | Total |\n| --- | ---: | ---: | ---: |\n"
               f"| Printed | {core_total:.2f} | {printed_total:.2f} | **{core_total + printed_total:.2f}** |\n"
               f"| Peli 1400 | {core_total:.2f} | {peli_total:.2f} | **{core_total + peli_total:.2f}** |")
    splice(os.path.join(ROOT, "BOM.md"), "the three CSVs", summary)
    print(summary)


if __name__ == "__main__":
    main()
