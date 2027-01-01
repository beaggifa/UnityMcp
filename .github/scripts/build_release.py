#!/usr/bin/env python3
"""Build the two offline install packages attached to a GitHub Release.

Outputs (in --out):
  UnityMcp-<version>-Packages.zip
      Extract into <project>/Packages/ -> Packages/com.beaggifa.unity-mcp/
  UnityMcp-<version>-AssetsPlugins.unitypackage
      Import via Assets -> Import Package -> Custom Package...
      -> Assets/Plugins/com.beaggifa.unity-mcp/Editor/

Unity's .unitypackage importer only extracts under Assets/, so the
Packages/com.beaggifa.unity-mcp install is shipped as a zip archive.
"""

import argparse
import hashlib
import io
import json
import re
import struct
import sys
import tarfile
import time
import zipfile
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PACKAGE_NAME = "com.beaggifa.unity-mcp"
ASSETS_PREFIX = "Assets/Plugins/com.beaggifa.unity-mcp"
ZIP_TIMESTAMP = (1980, 1, 1, 0, 0, 0)

FOLDER_META = (
    "fileFormatVersion: 2\n"
    "guid: {guid}\n"
    "folderAsset: yes\n"
    "DefaultImporter:\n"
    "  externalObjects: {{}}\n"
    "  userData: \n"
    "  assetBundleName: \n"
    "  assetBundleVariant: \n"
)


def fail(message):
    print("error: " + message, file=sys.stderr)
    raise SystemExit(1)


def read_guid(meta_text, label):
    match = re.search(r"^guid:\s*([0-9a-fA-F]{32})\s*$", meta_text, re.M)
    if not match:
        fail("missing guid in " + label)
    return match.group(1).lower()


def collect_used_guids():
    used = set()
    for meta in ROOT.rglob("*.meta"):
        if ".git" in meta.parts:
            continue
        try:
            text = meta.read_text(encoding="utf-8", errors="ignore")
        except OSError:
            continue
        match = re.search(r"^guid:\s*([0-9a-fA-F]{32})\s*$", text, re.M)
        if match:
            used.add(match.group(1).lower())
    return used


def generated_guid(key, used):
    salt = 0
    while True:
        value = hashlib.md5(("UnityMcp-release:" + key + ":" + str(salt)).encode("utf-8")).hexdigest()
        if value not in used:
            used.add(value)
            return value
        salt += 1


def folder_meta(guid):
    return FOLDER_META.format(guid=guid).encode("utf-8")


def collect_assets_entries(used):
    """Returns entries as (pathname, guid, meta_bytes, asset_bytes_or_None)."""
    entries = []
    for folder in ["Assets/Plugins", ASSETS_PREFIX]:
        guid = generated_guid(folder, used)
        entries.append((folder, guid, folder_meta(guid), None))

    editor_root = ROOT / "Editor"
    editor_meta = editor_root.parent / (editor_root.name + ".meta")
    if not editor_meta.is_file():
        fail("missing " + editor_meta.relative_to(ROOT).as_posix())

    # Walk Editor/ in a stable order; emit folder entries for every directory
    # (including Editor/ itself) and file entries for every non-.meta file.
    directories = [editor_root]
    for path in sorted(editor_root.rglob("*")):
        if path.is_dir():
            directories.append(path)
    for directory in directories:
        rel = directory.relative_to(ROOT).as_posix()
        meta_path = ROOT / (rel + ".meta")
        if not meta_path.is_file():
            fail("missing " + (rel + ".meta"))
        meta_bytes = meta_path.read_bytes()
        guid = read_guid(meta_bytes.decode("utf-8"), rel + ".meta")
        entries.append((ASSETS_PREFIX + "/" + rel, guid, meta_bytes, None))

    for path in sorted(editor_root.rglob("*")):
        if not path.is_file() or path.name.endswith(".meta"):
            continue
        rel = path.relative_to(ROOT).as_posix()
        meta_path = ROOT / (rel + ".meta")
        if not meta_path.is_file():
            fail("missing " + (rel + ".meta"))
        meta_bytes = meta_path.read_bytes()
        guid = read_guid(meta_bytes.decode("utf-8"), rel + ".meta")
        entries.append((ASSETS_PREFIX + "/" + rel, guid, meta_bytes, path.read_bytes()))
    return entries


def build_unitypackage(out_path, entries):
    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w", format=tarfile.GNU_FORMAT) as tar:
        for pathname, guid, meta, asset in entries:
            dir_info = tarfile.TarInfo(guid)
            dir_info.type = tarfile.DIRTYPE
            dir_info.mode = 0o777
            dir_info.mtime = 0
            dir_info.uid = 0
            dir_info.gid = 0
            dir_info.uname = ""
            dir_info.gname = ""
            tar.addfile(dir_info)

            def add(name, data):
                info = tarfile.TarInfo(name)
                info.size = len(data)
                info.mode = 0o644
                info.mtime = 0
                info.uid = 0
                info.gid = 0
                info.uname = ""
                info.gname = ""
                tar.addfile(info, io.BytesIO(data))

            if asset is not None:
                add(guid + "/asset", asset)
            add(guid + "/asset.meta", meta)
            add(guid + "/pathname", pathname.encode("utf-8"))

    # Unity's .unitypackage reader expects the gzip member to be named
    # "archtemp.tar" (the name Unity itself writes); Python's gzip module
    # derives the name from the output file, which Unity silently rejects.
    raw = buffer.getvalue()
    header = bytes([0x1F, 0x8B, 0x08, 0x08]) + struct.pack("<I", int(time.time())) + bytes([4, 0]) + b"archtemp.tar\x00"
    compressor = zlib.compressobj(9, zlib.DEFLATED, -15)
    body = compressor.compress(raw) + compressor.flush()
    trailer = struct.pack("<II", zlib.crc32(raw) & 0xFFFFFFFF, len(raw) & 0xFFFFFFFF)
    out_path.write_bytes(header + body + trailer)


def package_payload_files():
    names = ["package.json", "README.md", "CHANGELOG.md"]
    for optional in ["LICENSE", "LICENSE.md"]:
        if (ROOT / optional).is_file():
            names.append(optional)
    files = []
    for name in names:
        path = ROOT / name
        if path.is_file():
            files.append(path)
            meta = ROOT / (name + ".meta")
            if meta.is_file():
                files.append(meta)
    editor_root = ROOT / "Editor"
    for path in sorted(editor_root.rglob("*")):
        if path.is_file():
            files.append(path)
    return files


def build_packages_zip(out_path):
    files = package_payload_files()
    with zipfile.ZipFile(out_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for path in files:
            rel = path.relative_to(ROOT).as_posix()
            info = zipfile.ZipInfo(PACKAGE_NAME + "/" + rel, date_time=ZIP_TIMESTAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            info.create_system = 3
            archive.writestr(info, path.read_bytes())
    return files


def verify_outputs(version, unitypackage_path, packages_zip_path):
    with tarfile.open(unitypackage_path, "r:gz") as tar:
        members = tar.getnames()
        pathnames = []
        for name in members:
            if name.endswith("/pathname"):
                pathnames.append(tar.extractfile(name).read().decode("utf-8"))
        if not pathnames:
            fail("unitypackage has no pathname entries")
        for pathname in pathnames:
            if pathname not in ("Assets/Plugins", ASSETS_PREFIX) and not pathname.startswith(ASSETS_PREFIX + "/"):
                fail("unexpected unitypackage pathname: " + pathname)
        required = [
            ASSETS_PREFIX + "/Editor",
            ASSETS_PREFIX + "/Editor/UnityMcp.Editor.asmdef",
            ASSETS_PREFIX + "/Editor/Core/McpServerHost.cs",
            ASSETS_PREFIX + "/Editor/UI/McpWindow.cs",
        ]
        for pathname in required:
            if pathname not in pathnames:
                fail("unitypackage missing " + pathname)
        if len(set(pathnames)) != len(pathnames):
            fail("duplicate pathnames in unitypackage")

    with zipfile.ZipFile(packages_zip_path, "r") as archive:
        names = set(archive.namelist())
        for required in [
            PACKAGE_NAME + "/package.json",
            PACKAGE_NAME + "/Editor/UnityMcp.Editor.asmdef",
            PACKAGE_NAME + "/Editor/Core/McpServerHost.cs",
            PACKAGE_NAME + "/README.md",
        ]:
            if required not in names:
                fail("packages zip missing " + required)
        manifest = json.loads(archive.read(PACKAGE_NAME + "/package.json").decode("utf-8"))
        if manifest.get("version") != version:
            fail("packages zip package.json version does not match " + version)
        if manifest.get("name") != PACKAGE_NAME:
            fail("packages zip package.json name is not " + PACKAGE_NAME)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tag", required=True, help="release tag, e.g. v0.1.1")
    parser.add_argument("--out", default="dist", help="output directory (default: dist)")
    args = parser.parse_args()

    package = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
    version = package.get("version", "")
    if package.get("name") != PACKAGE_NAME:
        fail("package.json name must be " + PACKAGE_NAME)
    if args.tag != "v" + version:
        fail("tag " + args.tag + " does not match package.json version " + version)

    compat = (ROOT / "Editor" / "Compat" / "McpCompat.cs").read_text(encoding="utf-8")
    match = re.search(r'PackageVersion\s*\{\s*get\s*\{\s*return\s*"([^"]+)"', compat)
    if not match or match.group(1) != version:
        fail("McpCompat.PackageVersion does not match package.json version " + version)

    out_dir = Path(args.out)
    if not out_dir.is_absolute():
        out_dir = Path.cwd() / out_dir
    out_dir.mkdir(parents=True, exist_ok=True)

    packages_zip = out_dir / ("UnityMcp-" + version + "-Packages.zip")
    unitypackage = out_dir / ("UnityMcp-" + version + "-AssetsPlugins.unitypackage")

    used = collect_used_guids()
    entries = collect_assets_entries(used)
    build_unitypackage(unitypackage, entries)
    files = build_packages_zip(packages_zip)

    verify_outputs(version, unitypackage, packages_zip)

    print("Built release packages for v" + version)
    print("  " + packages_zip.name + "  (" + str(packages_zip.stat().st_size) + " bytes, " + str(len(files)) + " files, extract to Packages/)")
    print("  " + unitypackage.name + "  (" + str(unitypackage.stat().st_size) + " bytes, " + str(len(entries)) + " entries, import into Assets/Plugins)")


if __name__ == "__main__":
    main()
