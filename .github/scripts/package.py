#!/usr/bin/env python3
# -*- coding: utf-8 -*-
# Function: 组装单个目标（COM3D2 / COM3D25）的发布 zip / Assemble the release zip for one target
"""组装发布 zip。

解压到游戏根目录后，直接放入 BepInEx 5 插件目录：

    BepInEx/plugins/COM3D2.ShortMenuLoader.Plugin.dll    (或 COM3D25.ShortMenuLoader.Plugin.dll)
    BepInEx/plugins/System.Threading.dll                 (仅 COM3D2 / net35，见下)
    README.md
    LICENSE   (若仓库根目录存在)

COM3D2（Unity 5.6.4 / net35）没有 System.Threading.Tasks，插件用 Task 做后台菜单扫描，
而游戏 Managed 目录和 BepInEx 都不带 System.Threading.dll，所以必须随包分发；
COM3D2.5（net48）的 Task 在 mscorlib 里，不需要。

The zip mirrors the layout the plugin expects after extracting into the game root.
The two builds have different dll names (COM3D25 prefix), so the zip name follows the dll name.
COM3D2 (net35) has no System.Threading.Tasks, and neither the game nor BepInEx ships
System.Threading.dll, so it has to travel with the plugin. COM3D2.5 (net48) does not need it.
"""

import argparse
import os
import sys
import time
import zipfile

PLUGIN_SUBDIR = "BepInEx/plugins"

# 目标定义 / Target definitions
TARGETS = {
    "COM3D2": {
        "plugin_dll": "COM3D2.ShortMenuLoader.Plugin.dll",
        "build_dir": "COM3D2",
        "tfm": "net35",
        "zip_name": "COM3D2.ShortMenuLoader.Plugin",
        "extra_dlls": ["System.Threading.dll"],
    },
    "COM3D25": {
        "plugin_dll": "COM3D25.ShortMenuLoader.Plugin.dll",
        "build_dir": "COM3D25",
        "tfm": "net48",
        "zip_name": "COM3D25.ShortMenuLoader.Plugin",
        "extra_dlls": [],
    },
}


def zip_date_time(path=None):
    """zip 条目时间戳：文件用自己的修改时间，目录用打包时刻。
    Timestamp for a zip entry: a file keeps its own modification time, a directory gets
    the packaging time."""
    stamp = os.path.getmtime(path) if path else time.time()
    local = time.localtime(stamp)
    # zip 的时间字段最早只能表示 1980 年 / the zip timestamp cannot represent years before 1980
    if local.tm_year < 1980:
        return (1980, 1, 1, 0, 0, 0)
    return local[:6]


def add_dir(zf, name):
    info = zipfile.ZipInfo(name.rstrip("/") + "/", date_time=zip_date_time())
    info.external_attr = (0o40755 << 16) | 0x10
    info.compress_type = zipfile.ZIP_STORED
    zf.writestr(info, b"")


def add_file(zf, src, arcname):
    info = zipfile.ZipInfo(arcname, date_time=zip_date_time(src))
    info.external_attr = 0o100644 << 16
    info.compress_type = zipfile.ZIP_DEFLATED
    with open(src, "rb") as f:
        zf.writestr(info, f.read(), compresslevel=9)


def find_plugin_dll(build_root, target):
    """同时查找 <build_root>/<sub_dir>/<tfm> 与 <build_root>/<sub_dir>，
    兼容 AppendTargetFrameworkToOutputPath 为 true 或 false 的情况。
    Search both <build_root>/<sub_dir>/<tfm> and <build_root>/<sub_dir> so packaging works
    regardless of AppendTargetFrameworkToOutputPath."""
    dll_name = target["plugin_dll"]
    candidates = [
        os.path.join(build_root, target["build_dir"], target["tfm"], dll_name),
        os.path.join(build_root, target["build_dir"], dll_name),
    ]
    for path in candidates:
        if os.path.isfile(path):
            return path
    searched = ", ".join(candidates)
    sys.exit(f"::error::{dll_name} not found (searched: {searched})")


def main():
    parser = argparse.ArgumentParser(description="Assemble a release zip")
    parser.add_argument("--target", required=True, choices=sorted(TARGETS))
    parser.add_argument("--version", required=True, help="例如 1.8.0 / e.g. 1.8.0")
    parser.add_argument(
        "--build-root",
        required=True,
        help="dotnet build 的输出根目录（COM3D2.ShortMenuLoader.Plugin/bin/Release）"
        " / dotnet build output root",
    )
    parser.add_argument("--repo-root", default=".", help="仓库根目录 / repository root")
    parser.add_argument("--output-dir", default="dist", help="zip 输出目录 / output directory")
    args = parser.parse_args()

    target = TARGETS[args.target]
    repo_root = os.path.abspath(args.repo_root)
    build_root = os.path.abspath(args.build_root)

    if not os.path.isdir(build_root):
        sys.exit(f"::error::build root not found: {build_root}")

    plugin_dll_path = find_plugin_dll(build_root, target)
    dll_dir = os.path.dirname(plugin_dll_path)

    extra_dlls = []
    for name in target["extra_dlls"]:
        path = os.path.join(dll_dir, name)
        if not os.path.isfile(path):
            sys.exit(f"::error::{name} not found next to {plugin_dll_path}")
        extra_dlls.append((path, name))

    readme_md = os.path.join(repo_root, "README.md")
    if not os.path.isfile(readme_md):
        sys.exit(f"::error::missing file: {readme_md}")

    out_dir = os.path.join(repo_root, args.output_dir)
    os.makedirs(out_dir, exist_ok=True)
    zip_path = os.path.join(out_dir, f"{target['zip_name']}-{args.version}.zip")

    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        add_dir(zf, "BepInEx")
        add_dir(zf, PLUGIN_SUBDIR)
        add_file(zf, plugin_dll_path, f"{PLUGIN_SUBDIR}/{target['plugin_dll']}")
        for path, name in extra_dlls:
            add_file(zf, path, f"{PLUGIN_SUBDIR}/{name}")
        add_file(zf, readme_md, "README.md")

        license_file = os.path.join(repo_root, "LICENSE")
        if os.path.isfile(license_file):
            add_file(zf, license_file, "LICENSE")

    # 自检：不允许出现 pdb 或误打包 xml / Sanity check: no pdb or xml
    with zipfile.ZipFile(zip_path) as zf:
        names = zf.namelist()
    bad = [n for n in names if n.lower().endswith((".pdb", ".xml"))]
    if bad:
        sys.exit(f"::error::unexpected entries in {zip_path}: {bad}")
    expected_plugin = f"{PLUGIN_SUBDIR}/{target['plugin_dll']}"
    if expected_plugin not in names:
        sys.exit(f"::error::{expected_plugin} missing from {zip_path}")

    size = os.path.getsize(zip_path)
    print(f"built {zip_path} ({len(names)} entries, {size} bytes)")
    print(f"  plugin dll: {plugin_dll_path}")
    for path, name in extra_dlls:
        print(f"  extra dll:  {path}")


if __name__ == "__main__":
    main()
