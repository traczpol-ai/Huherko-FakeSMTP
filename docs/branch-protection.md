# Proposed branch protection for `master` (not applied)

These rules are a proposal. They were not applied; changing them needs the repository owner.

Ruleset for `master`: require a pull request; require status check **Quality Gate** (last job of the workflow `CI`,
which checks the required suites from `tools/qa/gate-policy.json`); require branches to be up to date; block force pushes
and deletion.

The gate fails when: a required functional test fails; a critical regression or data-integrity check fails; an accepted
SMTP message is lost; a confirmed Critical/High vulnerability is open; a required suite did not run; a critical E2E
test fails. Heavy scheduled suites (soak, volume, stress, weekly mutation) do not block pull requests; their status is
shown in the report.
