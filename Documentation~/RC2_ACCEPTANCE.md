# RC2 acceptance — not yet executed in Unity

Run in a disposable project only, on both Unity 2022.3 and the intended Unity 6 version. Install this branch as a Git UPM package. Save and close target scenes, start clean, retain an independent backup and Git baseline. Run all RC1 scenarios from [RELEASE_ACCEPTANCE.md](RELEASE_ACCEPTANCE.md) too.

Generate test packages outside Assets using Python 3:
```sh
python Documentation~/Tests/generate_rc2_fixtures.py /path/to/disposable/project /tmp/rc2-fixtures
```
The generator reads actual settings hashes, never writes the project. Reset the baseline (including settings bytes, metadata and local migration history as appropriate) between independent scenarios. Do not edit the project after generating hashes.

| Fixture | Expected editor behavior |
|---|---|
| 01-success | Dry Run passes; Apply completes; Bootstrap exists, Camera is orthographic, scene list is exactly Bootstrap enabled, both IDs match, portrait and standard reload set, empty folder exists. Inspect receipts. Manual rollback restores starting file bytes, GUID metadata, global build scene order/flags, live settings and removes newly created folders. Restart Unity, verify compile and Git baseline. |
| 02-final-failure-auto | Dry Run passes shape; deliberately wrong camera assertion fails after mutation. Original failed report plus separate rollback report; same restoration as 01. |
| 03-compile-failure-auto | Dry Run passes; installed invalid C# fails compilation; automatic rollback removes file/meta and newly created folder, compilation recovers. Verify original diagnostics and rollback report. |
| 04-missing-hashes | Dry Run and Apply preflight reject; no mutation or new pending transaction. |
| 05-invalid-setting | Unsupported property rejected before mutation. |
| 06-empty-list-without-optin | Reject accidental clear. Repeat with explicit allowEmptyBuildScenes=true and exact expected empty list; rollback restores initial list. |
| 07-legacy-v1 | No RC2 fields; Dry Run, Apply, manual rollback work as in v1. |
| 08-invalid-reference-auto | Dry Run checks shape; Apply fails declared assertion; auto rollback runs. |

## Additional editor-only tests
1. Wrong real SHA: modify any covered setting after generation, save, then Dry Run; reject. Raw install to ProjectSettings, path traversal, invalid ID, duplicate scenes, missing parent, existing folder or orphan meta: reject.
2. On fixture 01, make a manual untracked file in the newly created Empty folder after Apply and before rollback. Rollback must retain the file and folder meta, report incomplete, allow manual retry after moving the untracked file outside project.
3. On a real URP asset, use a known renderer reference and its actual GUID/local ID captured via Unity API. Assert correct property path and reference; separately test wrong GUID, wrong fileId, wrong property name/type, and true null versus missing reference. Test asset, prefab component and closed scene component. Ensure real property resolution is verified after compilation.
4. Create two real scenes, register one disabled, replace list with opposite order, remove one, verify exact array; rollback restores order/flags. Delete a registered template scene only after removing it; rollback restores the scene and original .meta. Check open deletion target rejection.
5. Interrupt install, operations, deletion, and rollback on a disposable project. Restart and confirm journal/backup preserved, recovery never blindly repeats mutation; an automatic rollback attempt is one-shot. Test automatic rollback disabled and manual retry. Recompile after rollback and restart to check persisted settings.
6. Force read-only settings or locked file; expect failure, no false success, retain archive for retry. Check dry run no project changes and confirm settings-file SHA/bytes restored after rollback, not only live values.
7. Test actual Unity 6 Build Profiles: global list changes only; profile overrides are intentionally not handled. Test package update, clean package install, no old exported instruction mismatch.

## Gate
No RC2 release tag/merge until Unity compilation and these editor acceptance tests are reviewed. Static source checks and ZIP generation do not prove Unity API availability, actual script compilation, import behavior, serialization, or rollback after Editor crash. The tracked-path journal is not globally atomic and cannot undo arbitrary import callbacks, package-manager side effects, external edits or loss of Library. Restore any unrelated data from independent backups.
