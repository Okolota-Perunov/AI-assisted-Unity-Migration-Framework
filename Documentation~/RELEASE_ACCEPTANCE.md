# Release acceptance — 1.0.0-rc.1

Test in a disposable Unity project or clean Git worktree. Save all open scenes/assets, close target scenes and resolve pending migration in the old version before upgrading. Do not run fixture packages on production. Back up the project independently; Library reports are local and can disappear if Library is removed. RC has not been compiled in Unity by its authoring environment.

## Install
Replace package contents in repository root (preserve existing .meta files, do not nest the package). Check package.json version. Update the Git package in Package Manager. Do not remove Library/RefactorMigration while a transaction is pending. Provisional minimum Unity 2022.3, primary test Unity 6000.6.12f1.

## Fixtures
1. Extract `Migration-Release-Tests.zip` separately, not into Assets. Run `01-success.zip`: Dry Run, Apply, wait for completed (three compilation boundaries). Inspect `Assets/RefactorMigrationRCFixture`: prefab has child `Moved` under `Parent`, SO Values contains 9, scene has root FixtureRoot and is registered globally. Check report and history, including captured file hashes.
2. Dry Run `01-success.zip` again: should reject already completed version. Dry Run `02-dependency.zip`: should succeed; do not Apply unless testing dependency history. Rollback success fixture; inspect file and meta removal, global EditorBuildSettings restored, history rolled_back. Dry Run dependency again: should fail. Do not rerun rollback after success without a new transaction.
3. `03-broken-compile.zip`: intentional C# syntax error. Dry Run should pass shape, Apply should fail, report should include compiler message. `legacy.txt` must remain untouched if present. Export report before rollback; verify no premature delete and rollback cleans installed files and metas.
4. `04-csharp-handler-failure.zip`: manually create Assets/RefactorMigrationRCFixture/HandlerFixture.cs with `public class RcHandlerFixture { public int GetValue() { return 1; } }`, and legacy.txt with any contents, then handler creates invalid syntax; verify compiler failure in *operations* phase and legacy target remains. Rollback. Remove the manually created files after rollback.
5. `05-final-validation-failure.zip`: missing required path; should fail at final validation, rollback cleans installed file.
6. `06-unsafe-zip.zip`: Dry Run fails before writes.
7. `07-sha-mismatch.zip`: requires non-existent fixture file with zero hash; Dry Run fails. For a genuine mismatch, create that file first and repeat.
8. Re-run success after rollback; should pass. Compare git status and original Build Settings bytes after rollback.
9. On disposable project, terminate Unity during each mutation phase and during compilation. Reopen: interrupted mutation must require rollback, compilation phases may request compilation again. Verify journal/report/backup retained. If no compiler completion event arrives, Retry Compile / Resume. No claim of power-loss-proof atomicity; validate filesystem behavior on each supported OS.
10. Repeat on Unity 2022.3 and 6000.6, on target OS. Check project with custom asmdefs and missing defines/packages. Test low free disk space in disposable volume; checks are estimates, not guarantees. Verify actual rollback with dirty files excluded from test. Review package manager and global asset side effects independently.

## Release gates
- Compilation succeeds in supported Unity versions.
- All fixtures and recovery scenarios pass; no changed assets outside declared paths.
- Old v1 RUNNER packages pass dry run/apply on matching baseline, not already migrated production.
- Git package update and clean install both work. Document limitations and license before tag/release.

## Limits
Dry Run checks extended shapes/order and selected existing paths, not a sandbox or a full serialized simulation. Build Settings are global, not per Build Profile. No folder deletion, no arbitrary project settings or undeclared writes. Custom handler must already exist and declare affected paths; cannot guarantee arbitrary callbacks, importers, package resolution, external tools or ExecuteAlways effects are reversible. Backup is local; no protection against external edits, concurrent writers, deleting Library, or disk loss. Compiler preflight is heuristic; full C# type and asmdef graph resolution is left to Unity. Report source excerpts are read at export time. History may contain old reports without file receipts. Dependency enforcement uses local history, not Git. Rollback only last backup, not arbitrary historical transaction. Existing v1 manifests remain supported with these stricter safety rules. Full support for new script types in extended operations requires the install compilation to finish first. Legacy asset/prefab preview still expects existing targets. Review secrets before sharing reports.

RC2 adds [separate acceptance tests and fixture generator](RC2_ACCEPTANCE.md); run both suites before release.
