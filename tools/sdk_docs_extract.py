#!/usr/bin/env python3
"""
Extracts machine-readable data from the HTML documentation shipped with the official Renga SDK
(folder <RengaSDK>/Docs, Doxygen output, API v2.50):

  * group___entity_type_by_quantities.html  -> entity type  -> documented quantities
  * group___entity_type_by_parameters.html  -> entity type  -> documented built-in parameters
  * deprecated.html                         -> deprecated interfaces / members / enums

Output: tools/api/renga-sdk-docs-<version>.json (consumed by gen_renga_api.py).

Usage:  python3 -I tools/sdk_docs_extract.py "<RengaSDK>/Docs" 2.50
The script only reads the given files; it never executes anything from the SDK folder.
"""
import html
import json
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def text(fragment):
    return re.sub(r"\s+", " ", html.unescape(re.sub(r"<[^>]+>", "", fragment))).strip()


def entity_table(path):
    """Two-column table: entity type | names separated by <br>."""
    source = open(path, encoding="utf-8", errors="replace").read()
    result = {}
    for row in re.findall(r"<tr[^>]*>(.*?)</tr>", source, re.S):
        cells = re.findall(r"<td[^>]*>(.*?)</td>", row, re.S)
        if len(cells) != 2:
            continue
        name = text(cells[0])
        items = [text(x) for x in re.split(r"<br\s*/?>", cells[1])]
        items = [i for i in items if i]
        if re.fullmatch(r"\w+", name) and items:
            result[name] = items
    if not result:
        raise SystemExit("no rows found in " + path)
    return result


def deprecated(path):
    source = open(path, encoding="utf-8", errors="replace").read()
    members, interfaces, enums = {}, {}, {}
    for dt, dd in re.findall(r"<dt>(.*?)</dt>\s*<dd>(.*?)</dd>", source, re.S):
        kind = text(dt).split(" ", 1)[0]
        target = text(re.search(r"<a [^>]*>(.*?)</a>", dt, re.S).group(1))
        reason = text(dd)
        if "::" in target:
            members[target.replace("::", ".")] = reason
        elif kind == "Interface":
            interfaces[target] = reason
        else:
            # "Member ReinforcementUnitType" without a scope is an enumeration in Doxygen output.
            enums[target] = reason
    if not members:
        raise SystemExit("no deprecated members found in " + path)
    return {"members": members, "interfaces": interfaces, "enums": enums}


def main():
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    docs, version = sys.argv[1], sys.argv[2]
    data = {
        "source": "Renga SDK documentation v%s (Docs/*.html)" % version,
        "entity_quantities": entity_table(os.path.join(docs, "group___entity_type_by_quantities.html")),
        "entity_parameters": entity_table(os.path.join(docs, "group___entity_type_by_parameters.html")),
        "deprecated": deprecated(os.path.join(docs, "deprecated.html")),
    }
    out = os.path.join(ROOT, "tools", "api", "renga-sdk-docs-%s.json" % version)
    with open(out, "w", encoding="utf-8") as fh:
        json.dump(data, fh, indent=1, sort_keys=True, ensure_ascii=False)
        fh.write("\n")
    print("%s: %d types with quantities, %d types with parameters, %d deprecated members"
          % (out, len(data["entity_quantities"]), len(data["entity_parameters"]), len(data["deprecated"]["members"])))


if __name__ == "__main__":
    sys.exit(main())
