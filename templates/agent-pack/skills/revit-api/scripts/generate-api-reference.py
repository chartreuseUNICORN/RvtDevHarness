# SPDX-License-Identifier: MIT
# Copyright (c) 2026 chartreuseUNICORN. Full notice: the agent pack's LICENSES/MIT-notices.md.
"""Generate greppable markdown API references from Revit's XML doc files.

Parses RevitAPI.xml and RevitAPIUI.xml from a Revit install directory and emits
one dense markdown file per namespace (type heading -> members with doc-ID
signature + one-line summary). The files are meant for grepping, not reading
end-to-end. Files exceeding MAX_LINES are split alphabetically by type name.

Usage (from the skill folder, <repo>/.claude/skills/revit-api):
    python scripts/generate-api-reference.py --revit-version 2024
    python scripts/generate-api-reference.py --revit-version 2025 --revit-dir "D:/Apps/Revit 2025" --out references/2025

Defaults: --revit-dir is Autodesk's standard install folder for that year; --out is
references/<version> next to this scripts folder.
"""

import argparse
import re
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path

MAX_LINES = 5000

SEE_CREF = re.compile(r"<see\s+cref=\"[A-Z]:([^\"]+)\"\s*/?>")
WS = re.compile(r"\s+")


def summary_text(member_el):
    """Flatten <summary> to one line, replacing <see cref> with the short member name."""
    s = member_el.find("summary")
    if s is None:
        return ""
    raw = ET.tostring(s, encoding="unicode", method="xml")
    raw = raw.replace("<summary>", "").replace("</summary>", "")
    raw = SEE_CREF.sub(lambda m: m.group(1).split("(")[0].split(".")[-1], raw)
    raw = re.sub(r"</?\w[^>]*>", "", raw)  # strip any remaining tags (para, c, ...)
    return WS.sub(" ", raw).strip()


def parse_xml(path):
    """Yield (kind, doc_id, summary) for every <member> entry."""
    tree = ET.parse(path)
    for member in tree.getroot().iter("member"):
        name = member.get("name", "")
        if len(name) < 3 or name[1] != ":":
            continue
        yield name[0], name[2:], summary_text(member)


def split_member(doc_id, type_names):
    """Return (declaring_type, member_display) for a member doc ID."""
    bare = doc_id.split("(")[0]
    parent, _, member = bare.rpartition(".")
    # Walk up past nested types so members group under a real type
    while parent and parent not in type_names and "." in parent:
        nxt, _, tail = parent.rpartition(".")
        if nxt in type_names:
            parent = nxt
            break
        # parent isn't a known type and neither is its parent: keep original split
        break
    return parent, doc_id[len(parent) + 1:] if doc_id.startswith(parent + ".") else member


def outermost_type(type_name, type_names):
    """For nested types (dotted doc IDs), find the outermost enclosing type."""
    parent = type_name.rpartition(".")[0]
    while parent in type_names:
        type_name = parent
        parent = type_name.rpartition(".")[0]
    return type_name


def generate(xml_paths, out_dir, revit_version):
    types = {}      # type doc-id -> summary
    members = defaultdict(list)  # declaring type -> [(kind, member_display, summary)]

    entries = []
    for p in xml_paths:
        entries.extend(parse_xml(p))

    type_names = {doc_id for kind, doc_id, _ in entries if kind == "T"}
    for kind, doc_id, summary in entries:
        if kind == "T":
            types[doc_id] = summary
        else:
            declaring, display = split_member(doc_id, type_names)
            members[declaring].append((kind, display, summary))

    # namespace -> {type -> lines}
    namespaces = defaultdict(dict)
    for t in sorted(type_names):
        outer = outermost_type(t, type_names)
        ns = outer.rpartition(".")[0] or "(global)"
        lines = [f"## {t}", f"T: {t} — {types.get(t, '')}".rstrip(" —")]
        for kind, display, summary in sorted(members.get(t, [])):
            line = f"- {kind}: {t}.{display}"
            if summary:
                line += f" — {summary}"
            lines.append(line)
        lines.append("")
        namespaces[ns][t] = lines

    # Orphan members whose declaring type has no T: entry. Entries with no declaring
    # type at all are undocumented native exports (e.g. "M:castToUVArr") — skip them.
    skipped = 0
    for declaring in sorted(set(members) - type_names):
        if not declaring:
            skipped += len(members[declaring])
            continue
        ns = declaring.rpartition(".")[0] or "(global)"
        lines = [f"## {declaring} (no type entry)"]
        for kind, display, summary in sorted(members[declaring]):
            line = f"- {kind}: {declaring}.{display}"
            if summary:
                line += f" — {summary}"
            lines.append(line)
        lines.append("")
        namespaces[ns][declaring] = lines
    if skipped:
        print(f"Skipped {skipped} undocumented global native exports (no declaring type)")

    out_dir.mkdir(parents=True, exist_ok=True)
    index = [f"# Revit {revit_version} API reference — namespace index",
             "", "Generated from RevitAPI.xml / RevitAPIUI.xml. Grep these files for exact",
             "member signatures (doc-ID format: T:=type M:=method P:=property F:=field E:=event).", ""]

    for ns in sorted(namespaces):
        type_blocks = namespaces[ns]
        all_lines = [l for t in sorted(type_blocks) for l in type_blocks[t]]
        header = [f"# {ns} (Revit {revit_version})", ""]
        if len(all_lines) <= MAX_LINES:
            path = out_dir / f"{ns}.md"
            path.write_text("\n".join(header + all_lines), encoding="utf-8")
            index.append(f"- `{path.name}` — {ns} ({len(type_blocks)} types)")
        else:
            # split alphabetically into parts under MAX_LINES
            part, part_lines, part_no, first, last = [], 0, 1, None, None
            sorted_types = sorted(type_blocks)

            def rel_initial(t):
                rel = t[len(ns) + 1:] if t.startswith(ns + ".") else t
                return rel[:1]

            def flush(part, part_no, first, last):
                short_f = rel_initial(first)
                short_l = rel_initial(last)
                path = out_dir / f"{ns}.{part_no}.{short_f}-{short_l}.md"
                path.write_text("\n".join(header + part), encoding="utf-8")
                index.append(f"- `{path.name}` — {ns}, types {short_f}–{short_l} (part {part_no})")

            for t in sorted_types:
                block = type_blocks[t]
                if part and part_lines + len(block) > MAX_LINES:
                    flush(part, part_no, first, last)
                    part, part_lines, part_no, first = [], 0, part_no + 1, None
                if first is None:
                    first = t
                last = t
                part.extend(block)
                part_lines += len(block)
            if part:
                flush(part, part_no, first, last)

    (out_dir / "_index.md").write_text("\n".join(index) + "\n", encoding="utf-8")
    n_members = sum(len(v) for v in members.values())
    print(f"Wrote {len(list(out_dir.glob('*.md')))} files to {out_dir} "
          f"({len(type_names)} types, {n_members} members, {len(namespaces)} namespaces)")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--revit-version", required=True, help="Revit year, e.g. 2024")
    ap.add_argument("--revit-dir", default=None,
                    help="Revit install dir (default: Autodesk's standard Program Files folder for that year)")
    ap.add_argument("--out", default=None,
                    help="Output dir (default: <skill folder>/references/<version>)")
    args = ap.parse_args()

    revit_dir = Path(args.revit_dir or f"C:/Program Files/Autodesk/Revit {args.revit_version}")
    xml_paths = [revit_dir / "RevitAPI.xml", revit_dir / "RevitAPIUI.xml"]
    missing = [p for p in xml_paths if not p.exists()]
    if missing:
        sys.exit(f"Missing XML doc files: {missing}")

    out_dir = Path(args.out) if args.out else \
        Path(__file__).resolve().parent.parent / "references" / args.revit_version
    generate(xml_paths, out_dir, args.revit_version)


if __name__ == "__main__":
    main()
