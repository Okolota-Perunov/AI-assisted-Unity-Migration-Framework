#!/usr/bin/env python3
"""Generate v1 fixture ZIPs from a disposable Unity project's real settings bytes."""
import argparse
import copy
import hashlib
import json
from pathlib import Path
import zipfile

ROOT = "Assets/RC2Fixture"
PLAYER = "ProjectSettings/ProjectSettings.asset"
EDITOR = "ProjectSettings/EditorSettings.asset"
BUILD = "ProjectSettings/EditorBuildSettings.asset"
SCENE = ROOT + "/Bootstrap.unity"


def manifest(stage):
    return {"formatVersion": 1, "stageId": "RC2_" + stage,
            "stageVersion": "1.0.0", "description": "Disposable release acceptance fixture"}


def setting(path, key, kind, value):
    return {"operation": "set_project_setting", "targetPath": path,
            "propertyPath": key, "value": {"kind": kind, kind + "Value": value}}


def generate(project, output):
    if not (project / "Assets").is_dir():
        raise ValueError("Expected disposable Unity project")
    if (project / ROOT).exists() or (project / (ROOT + ".meta")).exists():
        raise ValueError("Fixture path already exists; restore clean baseline first")
    hashes = [{"path": p, "sha256": hashlib.sha256((project / p).read_bytes()).hexdigest()}
              for p in (PLAYER, EDITOR, BUILD) if (project / p).is_file()]
    if {PLAYER, EDITOR} - {x["path"] for x in hashes}:
        raise ValueError("Missing Unity settings")
    output.mkdir(parents=True, exist_ok=True)

    def write(name, m, payloads=None):
        with zipfile.ZipFile(output / (name + ".zip"), "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr("manifest.json", json.dumps(m, indent=2))
            for path, data in (payloads or {}).items():
                z.writestr(path, data)

    operations = [
        {"operation": "create_folder", "targetPath": ROOT},
        {"operation": "create_folder", "targetPath": ROOT + "/Empty"},
        {"operation": "create_scene", "targetPath": SCENE},
        {"operation": "create_game_object", "targetPath": SCENE, "name": "Bootstrap"},
        {"operation": "add_component", "targetPath": SCENE, "childPath": "Bootstrap",
         "componentType": "UnityEngine.Camera"},
        {"operation": "set_property", "targetPath": SCENE, "childPath": "Bootstrap",
         "componentType": "UnityEngine.Camera", "propertyPath": "orthographic",
         "value": {"kind": "bool", "boolValue": True}},
        {"operation": "set_build_scenes", "targetPath": BUILD,
         "scenes": [{"path": SCENE, "enabled": False}]},
        {"operation": "remove_build_scene", "targetPath": SCENE},
        {"operation": "add_build_scene", "targetPath": SCENE},
        setting(PLAYER, "orientation", "int", 1),
        setting(PLAYER, "androidApplicationIdentifier", "string", "com.example.rc2fixture"),
        setting(PLAYER, "iosApplicationIdentifier", "string", "com.example.rc2fixture"),
        setting(EDITOR, "enterPlayModeOptionsEnabled", "bool", False),
        setting(EDITOR, "enterPlayModeOptions", "int", 0),
    ]
    success = manifest("success")
    success.update(requiredFiles=hashes, autoRollbackOnFailure=False, extendedOperations=operations,
                   finalValidation={"requiredPaths": [SCENE], "requiredFolders": [ROOT, ROOT + "/Empty"],
                                    "missingScriptCheckScenes": [SCENE], "validateBuildScenes": True,
                                    "expectedBuildScenes": [{"path": SCENE, "enabled": True}],
                                    "expectedProperties": [operations[5]] + operations[-5:]})
    write("01-success", success)
    failure = copy.deepcopy(success)
    failure.update(stageId="RC2_final_failure", autoRollbackOnFailure=True)
    failure["finalValidation"]["expectedProperties"][0]["value"]["boolValue"] = False
    write("02-final-failure-auto", failure)
    broken = manifest("compile_failure")
    broken.update(autoRollbackOnFailure=True, installFiles=[{"sourcePath": "Files/Broken.cs",
                  "destinationPath": ROOT + "/Broken.cs"}])
    write("03-compile-failure-auto", broken, {"Files/Broken.cs": "public class RC2Broken { ??? }"})
    missing = copy.deepcopy(success)
    missing.update(stageId="RC2_no_hash", requiredFiles=[])
    write("04-missing-hashes", missing)
    invalid = copy.deepcopy(success)
    invalid.update(stageId="RC2_invalid_setting")
    invalid["extendedOperations"][-1]["propertyPath"] = "arbitraryYamlField"
    write("05-invalid-setting", invalid)
    clear = manifest("accidental_clear")
    clear.update(requiredFiles=hashes, extendedOperations=[
        {"operation": "set_build_scenes", "targetPath": BUILD, "scenes": []}])
    write("06-empty-list-without-optin", clear)
    legacy = manifest("legacy_v1")
    legacy.update(installFiles=[{"sourcePath": "Files/Legacy.txt", "destinationPath": ROOT + "/Legacy.txt"}],
                  finalValidation={"requiredPaths": [ROOT + "/Legacy.txt"]})
    write("07-legacy-v1", legacy, {"Files/Legacy.txt": "legacy v1 fixture\n"})
    ref = manifest("bad_reference")
    ref.update(autoRollbackOnFailure=True, finalValidation={"expectedProperties": [
        {"targetPath": "Assets/DoesNotExist.asset", "propertyPath": "m_Script",
         "value": {"kind": "object_reference", "objectReference": {"path": "Assets/DoesNotExist.asset", "fileId": 123}}}]})
    write("08-invalid-reference-auto", ref)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    generate(args.project.resolve(), args.output.resolve())
