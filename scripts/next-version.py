#!/usr/bin/env python3
"""Works out the version number of the next release, so nobody has to bump it by hand.

The base version in the csproj (<Version>, e.g. 0.1.1.0) is the "line" you are on. Releases on that line count up in the
LAST number only:  0.1.1.0 -> 0.1.1.1 -> 0.1.1.2 ...  To start a new line (a bigger step) edit the base version, e.g. to
0.2.0.0; the next release is then exactly 0.2.0.0 and the counting continues from there.

The released versions are read from manifest.json (the single source of truth for what exists).

Usage:  next-version.py [--apply] [manifest.json]
  without --apply: only prints the version.
  with --apply:    also writes it into the csproj (Version/AssemblyVersion/FileVersion) and build.yaml. CI does this
                   in its own checkout; the change is not committed, the repository keeps the base version.
"""
import json
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
CSPROJ = os.path.join(ROOT, "Jellyfin.Plugin.HappyFin", "Jellyfin.Plugin.HappyFin.csproj")
BUILD_YAML = os.path.join(ROOT, "build.yaml")


def parse(version):
    m = re.fullmatch(r"(\d+)\.(\d+)\.(\d+)\.(\d+)", version.strip())
    if not m:
        raise ValueError(f"not a four-part version: {version!r}")
    return tuple(int(x) for x in m.groups())


def next_version(base, released):
    """base: 'a.b.c.d'; released: iterable of version strings. Returns the next version string."""
    b = parse(base)
    same_line, newer_line = [], []
    for text in released:
        try:
            v = parse(text)
        except ValueError:
            continue   # ignore anything that is not a plugin version
        if v[:3] == b[:3]:
            same_line.append(v)
        elif v[:3] > b[:3]:
            newer_line.append(v)
    if newer_line:
        raise ValueError(
            f"base version {base} is lower than the already released {'.'.join(map(str, max(newer_line)))}; "
            "raise <Version> in the csproj (and build.yaml) to the line you are on")
    if same_line:
        top = max(same_line)
        return ".".join(map(str, (*top[:3], top[3] + 1)))
    return ".".join(map(str, b))


def read_base():
    text = open(CSPROJ, encoding="utf-8").read()
    m = re.search(r"<Version>([^<]+)</Version>", text)
    if not m:
        raise ValueError("no <Version> in the csproj")
    return m.group(1).strip()


def released_versions(manifest_path):
    if not os.path.exists(manifest_path):
        return []
    manifest = json.load(open(manifest_path, encoding="utf-8"))
    guid = None
    for line in open(BUILD_YAML, encoding="utf-8"):
        m = re.match(r'^guid:\s*"?([0-9a-fA-F-]+)"?', line)
        if m:
            guid = m.group(1).lower()
    return [v["version"] for p in manifest if p.get("guid", "").lower() == guid for v in p.get("versions", [])]


def apply(version):
    text = open(CSPROJ, encoding="utf-8").read()
    for tag in ("Version", "AssemblyVersion", "FileVersion"):
        text, n = re.subn(rf"<{tag}>[^<]*</{tag}>", f"<{tag}>{version}</{tag}>", text)
        if n != 1:
            raise ValueError(f"expected exactly one <{tag}> in the csproj")
    open(CSPROJ, "w", encoding="utf-8").write(text)
    yaml = open(BUILD_YAML, encoding="utf-8").read()
    yaml, n = re.subn(r'^version:\s*"[^"]*"', f'version: "{version}"', yaml, flags=re.M)
    if n != 1:
        raise ValueError("expected exactly one version: line in build.yaml")
    open(BUILD_YAML, "w", encoding="utf-8").write(yaml)


def main(argv):
    do_apply = "--apply" in argv
    rest = [a for a in argv if not a.startswith("--")]
    manifest = rest[0] if rest else os.path.join(ROOT, "manifest.json")
    try:
        version = next_version(read_base(), released_versions(manifest))
        if do_apply:
            apply(version)
    except ValueError as e:
        print(f"error: {e}", file=sys.stderr)
        return 1
    print(version)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
