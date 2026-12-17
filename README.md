# Refactor Migration

Editor-only framework for AI-assisted Unity migrations using ZIP packages and JSON manifests.

## Installation

In Unity, open Window > Package Manager > + > Add package from git URL. Enter the Git URL of this repository. Git must be installed. For reproducible installs, append a release tag such as `#v0.1.0` after it has been published.

Open Tools > Refactor Migration > Open. Remove any previous Assets-based installation first.

## Documentation

See [AI package protocol](Documentation~/AI_PACKAGE_PROTOCOL.md).

## Compatibility and security

Unity 2022.3 is the provisional minimum; editor compilation and runtime tests are pending. Review migration packages before applying them. Custom C# handlers execute with editor privileges; dry run is not a sandbox.

Custom handlers in separate assembly definitions must reference `RefactorMigration.Editor` and target Editor.

Git dependencies are locked to a resolved commit; use Package Manager Update when available or remove and re-add the Git dependency to refresh a branch.

## Release candidate
See [release acceptance](Documentation~/RELEASE_ACCEPTANCE.md). This is a test candidate, not a verified stable release. Export AI Report and Migration History are available from the editor window.

RC2 adds typed ProjectSettings, folder/build-list operations, explicit property assertions and opt-in automatic rollback. See [RC2 acceptance scenarios](Documentation~/RC2_ACCEPTANCE.md). No Unity Editor verification is claimed.
