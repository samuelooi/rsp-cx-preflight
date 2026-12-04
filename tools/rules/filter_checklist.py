"""
Copies the ARC checklist into an edition's rules folder without the parameters that
edition dropped (cx_ifc_config.json metadata "dropped_parameters", e.g. Litre in COP 4).

    python filter_checklist.py <cx_arc_requirements_rules.json> <cx_ifc_config.json> <output json>

The parameter goes from every component representation, and its rule id from every
requirement item. Prints what was removed.
"""
import json
import sys


def _key(name):
    # COP 3.1 spells some names with "ç" (DoubleBayFaçade); compare without it.
    return (name or "").strip().replace("ç", "c").lower()


def filter_checklist(checklist_path, cfg_path, out_path):
    cfg = json.load(open(cfg_path, encoding="utf-8"))
    dropped = {_key(n) for n in cfg.get("metadata", {}).get("dropped_parameters", [])}
    data = json.load(open(checklist_path, encoding="utf-8"))

    removed, rule_ids = [], set()
    for comp in data.get("components", []):
        for rep in comp.get("representations", []):
            keep = []
            for p in rep.get("params", []):
                if _key(p.get("name")) in dropped:
                    removed.append(f'{comp.get("name")}: {p.get("name")}')
                    rule_ids.add(p.get("rule_id"))
                else:
                    keep.append(p)
            rep["params"] = keep

    for req in data.get("requirements", []):
        for item in req.get("items", []):
            for rep in item.get("representations", []):
                if "param_rule_ids" in rep:
                    rep["param_rule_ids"] = [r for r in rep["param_rule_ids"] if r not in rule_ids]

    meta = data.setdefault("meta", {})
    if removed:
        meta["dropped_parameters"] = sorted({r.split(": ", 1)[1] for r in removed})
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
    return removed


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    for r in filter_checklist(*sys.argv[1:]):
        print("removed", r)
