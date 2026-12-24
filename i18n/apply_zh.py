"""Apply the Chinese translation overlay onto the generated docfx API metadata.

Usage: py i18n/apply_zh.py [api-dir] [i18n-dir]

- api-dir   : generated managed-reference YAML directory to patch in place (default "api")
- i18n-dir  : directory of translation files (default "i18n/zh"); every *.yml maps a
              member UID to optional fields:

                  XEngine.Async.XTask:
                    summary: |
                      中文摘要…
                    remarks: |
                      中文备注…
                    params:
                      token: 中文参数说明…

The script walks every item in every YML file and replaces `summary`, `remarks`,
`remarks`-like blocks and per-parameter `description` texts when a translation exists.
Fields without a translation are left as-is (English fallback), so partial coverage is
safe. Requires PyYAML.
"""

import io
import os
import sys

import yaml


# docfx emits `name.vb: =` for operator overloads; the bare `=` resolves to the YAML
# "value" tag which SafeLoader has no constructor for. Treat it as a plain string.
def _value_constructor(loader, node):
    return loader.construct_scalar(node)


yaml.SafeLoader.add_constructor("tag:yaml.org,2002:value", _value_constructor)


def load_maps(i18n_dir):
    maps = {}
    if not os.path.isdir(i18n_dir):
        return maps
    for name in sorted(os.listdir(i18n_dir)):
        if not name.endswith((".yml", ".yaml")):
            continue
        with io.open(os.path.join(i18n_dir, name), encoding="utf-8") as f:
            data = yaml.safe_load(f) or {}
        if isinstance(data, dict):
            maps.update(data)
    return maps


def patch_text_field(item, key, trans):
    if not trans:
        return False
    old = item.get(key)
    if old is not None and str(old).strip() == str(trans).strip():
        item[key] = trans
        return True
    item[key] = trans
    return True


def patch_item(item, trans):
    changed = False
    for key in ("summary", "remarks"):
        if key in trans:
            changed = patch_text_field(item, key, trans[key]) or changed
    params = trans.get("params")
    if isinstance(params, dict):
        syntax = item.get("syntax") or {}
        for p in syntax.get("parameters", []) or []:
            pid = p.get("id")
            if pid in params and params[pid]:
                p["description"] = params[pid]
                changed = True
    return changed


def main():
    api_dir = sys.argv[1] if len(sys.argv) > 1 else "api"
    i18n_dir = sys.argv[2] if len(sys.argv) > 2 else os.path.join(
        os.path.dirname(os.path.abspath(__file__)), "zh")

    maps = load_maps(i18n_dir)
    applied = 0
    files = 0
    for name in sorted(os.listdir(api_dir)):
        if not name.endswith((".yml", ".yaml")):
            continue
        path = os.path.join(api_dir, name)
        with io.open(path, encoding="utf-8") as f:
            doc = yaml.safe_load(f)
        if not isinstance(doc, dict):
            continue
        items = doc.get("items")
        if not isinstance(items, list):
            continue
        file_changed = False
        for item in items:
            uid = item.get("uid")
            trans = maps.get(uid)
            if trans and patch_item(item, trans):
                applied += 1
                file_changed = True
        if file_changed:
            with io.open(path, "w", encoding="utf-8", newline="\n") as f:
                yaml.safe_dump(doc, f, allow_unicode=True, sort_keys=False,
                               width=10 ** 6, default_flow_style=False)
            files += 1
    print(f"apply_zh: {applied} member(s) translated across {files} file(s); "
          f"{len(maps)} uids in overlay")


if __name__ == "__main__":
    main()
