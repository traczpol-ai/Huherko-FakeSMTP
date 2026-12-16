# Releasing

## CHANGELOG.md is part of every release

`CHANGELOG.md` in the repository root lists every `fork-v*` release, newest first. It is maintained with every release:

1. Before tagging a new version, add a section `## [X.Y.Z] - YYYY-MM-DD` at the top (below the intro), using the subsections **Breaking changes**, **Added**, **Changed**, **Fixed** and **Upgrade notes** (omit the empty ones).
2. Take the content from `git log fork-v<previous>..HEAD` and the ADRs in `docs/customization/ARCHITECTURE-DECISIONS.md`. Call out breaking changes (for example API access rules, uninstall behaviour) and database migrations explicitly.
3. Commit the CHANGELOG together with, or before, the release commit; the release notes of the GitHub release should be the same text.

A release is not ready until its CHANGELOG section exists. Threads or people preparing a release must update `CHANGELOG.md`.
