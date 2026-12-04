"""
Writes an RSP version of a CORENET X Shared Parameters Tool configuration: the official
IFC+SG SPT file with each parameter's categories brought in line with RSP CX Mapping.xlsx.

    python rsp_spt.py <official SPT xml> <cx_ifc_config.json> <output xml>

cx_ifc_config.json is the edition's rules file from parse_mapping.py (RSP mode): each
parameter row carries the Excel's "Suggested Revit Representation" as revit_categories.

- Categories the Excel names that the SPT file doesn't bind are added (union: the official
  categories stay, so the file still loads everything the official tool would).
- GUIDs, types, groups and instance/type stay as published: a GUID decides which edition
  a parameter belongs to, so it must not change.
- Names the Excel uses that aren't Revit categories ("Void") are skipped and reported.
- Shared parameters in the Excel that the SPT file doesn't have are reported: they need a
  GUID from CORENET X before they can be added.

Prints a JSON summary of what changed to stdout.
"""
import json
import sys
import xml.etree.ElementTree as ET

# Revit categories the Excel uses that the official SPT files never bind, with their
# BuiltInCategory ids (the SPT format keys categories by id).
EXTRA_CATEGORY_IDS = {
    "Model Groups": "-2000095",
}


def _rows_by_name(cfg):
    by_name = {}
    for p in cfg.get("parameters", []):
        name = (p.get("property_name") or "").strip()
        if not name:
            continue
        e = by_name.setdefault(name, {"cats": [], "kinds": set()})
        for c in p.get("revit_categories") or []:
            c = c.strip()
            if c and c not in e["cats"]:
                e["cats"].append(c)
        for r in p.get("rsp_rows") or []:
            e["kinds"].add((r.get("kind") or "").strip())
    return by_name


def build(spt_path, cfg_path, out_path):
    cfg = json.load(open(cfg_path, encoding="utf-8"))
    tree = ET.parse(spt_path)
    root = tree.getroot()

    ids = dict(EXTRA_CATEGORY_IDS)
    for c in root.iter("Category"):
        ids.setdefault(c.get("Name"), c.get("ID"))

    excel = _rows_by_name(cfg)
    added, unknown, in_spt = {}, set(), set()
    for p in root.find("Parameters").findall("Parameter"):
        raw = p.get("Name") or ""
        name = raw.strip()
        if raw != name:
            p.set("Name", name)          # Revit binds the trimmed name
        in_spt.add(name)
        e = excel.get(name)
        if not e:
            continue
        cats = p.find("Categories")
        if cats is None:
            cats = ET.SubElement(p, "Categories")
        have = {c.get("Name") for c in cats.findall("Category")}
        for c in e["cats"]:
            if c in have:
                continue
            if c not in ids:
                unknown.add(c)
                continue
            ET.SubElement(cats, "Category", {"ID": ids[c], "Name": c})
            have.add(c)
            added.setdefault(name, []).append(c)

    not_in_spt = sorted(n for n, e in excel.items()
                        if n not in in_spt and e["kinds"] != {"Built In"} and n != "Mark")

    meta = cfg.get("metadata", {})
    desc = root.get("Description") or ""
    root.set("Description", desc + " | RSP: categories from RSP CX Mapping.xlsx ("
             + str(meta.get("latest_mapping_date") or "") + ")")

    ET.indent(tree, space="  ")
    tree.write(out_path, encoding="UTF-8", xml_declaration=True)

    return {
        "parameters_changed": len(added),
        "categories_added": sum(len(v) for v in added.values()),
        "added": added,
        "unknown_categories": sorted(unknown),
        "excel_parameters_not_in_spt": not_in_spt,
    }


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    print(json.dumps(build(*sys.argv[1:]), ensure_ascii=False, indent=1))
