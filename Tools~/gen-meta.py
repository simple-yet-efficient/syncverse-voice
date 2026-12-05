#!/usr/bin/env python3
"""Creates the missing .meta files of this UPM package (git packages are read-only in Library/PackageCache, so Unity
ignores any asset without a committed .meta). Existing .meta files are never touched, so GUIDs stay stable.

    python3 "Tools~/gen-meta.py"          # from the package root

Skips dotfiles and folders ending in "~" (Unity ignores them).
"""
import os
import sys
import uuid

ROOT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), ".."))

MONO = """fileFormatVersion: 2
guid: {guid}
MonoImporter:
  externalObjects: {{}}
  serializedVersion: 2
  defaultReferences: []
  executionOrder: 0
  icon: {{instanceID: 0}}
  userData:
  assetBundleName:
  assetBundleVariant:
"""
FOLDER = """fileFormatVersion: 2
guid: {guid}
folderAsset: yes
DefaultImporter:
  externalObjects: {{}}
  userData:
  assetBundleName:
  assetBundleVariant:
"""
TEXT = """fileFormatVersion: 2
guid: {guid}
TextScriptImporter:
  externalObjects: {{}}
  userData:
  assetBundleName:
  assetBundleVariant:
"""
ASMDEF = """fileFormatVersion: 2
guid: {guid}
AssemblyDefinitionImporter:
  externalObjects: {{}}
  userData:
  assetBundleName:
  assetBundleVariant:
"""
USS = """fileFormatVersion: 2
guid: {guid}
ScriptedImporter:
  internalIDToNameTable: []
  externalObjects: {{}}
  serializedVersion: 2
  userData:
  assetBundleName:
  assetBundleVariant:
  script: {{fileID: 12385, guid: 0000000000000000e000000000000000, type: 0}}
  disableValidation: 0
"""
DEFAULT = """fileFormatVersion: 2
guid: {guid}
DefaultImporter:
  externalObjects: {{}}
  userData:
  assetBundleName:
  assetBundleVariant:
"""
# WebGL-only browser plugin.
JSLIB = """fileFormatVersion: 2
guid: {guid}
PluginImporter:
  externalObjects: {{}}
  serializedVersion: 2
  iconMap: {{}}
  executionOrder: {{}}
  defineConstraints: []
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: 0
  validateReferences: 1
  platformData:
  - first:
      Any:
    second:
      enabled: 0
      settings: {{}}
  - first:
      Editor: Editor
    second:
      enabled: 0
      settings:
        DefaultValueInitialized: true
  - first:
      WebGL: WebGL
    second:
      enabled: 1
      settings: {{}}
  userData:
  assetBundleName:
  assetBundleVariant:
"""
# Managed DLL for every platform; `defineConstraints` lets users opt out when they bring their own copy.
DLL = """fileFormatVersion: 2
guid: {guid}
PluginImporter:
  externalObjects: {{}}
  serializedVersion: 2
  iconMap: {{}}
  executionOrder: {{}}
  defineConstraints:{constraints}
  isPreloaded: 0
  isOverridable: 0
  isExplicitlyReferenced: 0
  validateReferences: 1
  platformData:
  - first:
      Any:
    second:
      enabled: 1
      settings: {{}}
  - first:
      Editor: Editor
    second:
      enabled: 0
      settings:
        DefaultValueInitialized: true
  userData:
  assetBundleName:
  assetBundleVariant:
"""

# Optional per-repo define constraints for DLLs: {"relative/path.dll": ["!SOME_DEFINE"]}
DLL_CONSTRAINTS = {"Runtime/Plugins/Concentus/Concentus.dll": ["!SYNCVERSE_VOICE_NO_CONCENTUS"]}


def template(path):
    ext = os.path.splitext(path)[1].lower()
    if ext == ".cs":
        return MONO
    if ext in (".asmdef", ".asmref"):
        return ASMDEF
    if ext in (".md", ".txt", ".json", ".xml", ".bytes", ".html", ".csv", ".yaml", ".yml"):
        return TEXT
    if ext == ".uss":
        return USS
    if ext == ".jslib":
        return JSLIB
    if ext == ".dll":
        rel = os.path.relpath(path, ROOT).replace(os.sep, "/")
        c = DLL_CONSTRAINTS.get(rel, [])
        return DLL.replace("{constraints}", (" []" if not c else "\n" + "".join(f"  - {x}\n" for x in c).rstrip("\n")))
    return DEFAULT


def skip(name):
    return name.startswith(".") or name.endswith("~") or name.endswith(".meta")


created = 0
for dirpath, dirnames, filenames in os.walk(ROOT):
    dirnames[:] = [d for d in dirnames if not skip(d)]
    entries = [(d, True) for d in dirnames] + [(f, False) for f in filenames if not skip(f)]
    for name, is_dir in entries:
        path = os.path.join(dirpath, name)
        meta = path + ".meta"
        if os.path.exists(meta):
            continue
        text = (FOLDER if is_dir else template(path)).format(guid=uuid.uuid4().hex)
        with open(meta, "w", newline="\n") as f:
            f.write(text)
        created += 1
        print("meta:", os.path.relpath(meta, ROOT))

# Orphans: a .meta without its asset makes Unity warn on import.
for dirpath, dirnames, filenames in os.walk(ROOT):
    dirnames[:] = [d for d in dirnames if not skip(d)]
    for f in filenames:
        if f.endswith(".meta") and not os.path.exists(os.path.join(dirpath, f[:-5])):
            print("orphan meta (delete it):", os.path.relpath(os.path.join(dirpath, f), ROOT))
print(f"{created} created")
