---
title: Continuous integration
summary: What GitHub Actions checks, when, and how a release is made.
order: 70
admin: true
keywords: github actions, workflow, ci, release, automatyzacja, wydanie
related: testing, build, write-wiki
---
| Workflow | When | What |
| --- | --- | --- |
| `fork - Windows package` | every push and pull request | unit tests, tests of the panel and the Wiki, zip, MSI, installation on Windows |
| `QA - functional tests` | every pull request, every night | black-box and browser tests |
| `QA - quality tests`, `QA - docker`, `QA - reliability tests` | pull requests or master, every day | contracts, Docker image, crash and load |
| `QA - weekly campaign`, `QA - mutation tests` | every week | random faults, quality of the tests |
| `QA - performance tests`, `QA - full campaign` | by hand | load on an own computer |
| `security` and the audit workflows | pull requests, by schedule | scanners and attacks on a test instance |
| `Quality Gate` | every pull request | collects the results; only green may be merged |
| `Wiki screenshots` | by hand | new pictures for this Wiki |
| `Wiki` | every pull request and push to `master` | compares the Wiki with the code and writes the completeness report; after a change on `master` it copies the articles to the Wiki tab on GitHub |
| `PR Title Check` | every pull request | title of the form `type: text` |

## Release

1. The section `[Unreleased]` of `CHANGELOG.md` becomes the section of the version.
2. The owner creates the tag `fork-v...`.
3. The workflow builds the zip and the MSI and adds them with checksums to the release.

Details are in `docs/releasing.md`.

## Rules for workflows

- Actions of others are fixed to a commit.
- A job gets only the rights that it needs.
- Secrets are never printed; tests create their own accounts and passwords.
