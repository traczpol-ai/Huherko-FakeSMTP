# Contribution rules

1. Every change goes on its own branch and is merged into `master` through a pull request.
2. PR and commit titles follow [Conventional Commits](https://www.conventionalcommits.org/)
   (`feat:`, `fix:`, `docs:`, `test:`, `ci:`, `chore:`, ...); the `pr-title-check` workflow verifies this.
3. Before a PR: `dotnet test` (non-E2E and E2E), `npm run lint` in `Huherko.FakeSmtp/ClientApp`, and for changes
   in `deploy/windows` also Pester and PSScriptAnalyzer (`deploy/windows/tests`).
4. Write architecture decisions in `docs/customization/ARCHITECTURE-DECISIONS.md` and the state of the work in
   `docs/customization/PROJECT-STATE.md`.
5. Do not change or remove `LICENSE.md` (the BSD 3-Clause license of the base project).
6. Documentation, README and code comments are written in English.
