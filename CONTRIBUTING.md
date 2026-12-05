# Zasady wprowadzania zmian

1. Każda zmiana na osobnej gałęzi, scalana przez pull request do `master`.
2. Tytuły PR i commitów w konwencji [Conventional Commits](https://www.conventionalcommits.org/)
   (`feat:`, `fix:`, `docs:`, `test:`, `ci:`, `chore:`, ...); sprawdza to workflow `pr-title-check`.
3. Przed PR: `dotnet test` (bez E2E i E2E), `npm run lint` w `Huherko.FakeSmtp/ClientApp`, a przy zmianach
   w `deploy/windows` także Pester i PSScriptAnalyzer (`deploy/windows/tests`).
4. Decyzje architektoniczne zapisujemy w `docs/customization/ARCHITECTURE-DECISIONS.md`, stan prac
   w `docs/customization/PROJECT-STATE.md`.
5. Nie zmieniamy ani nie usuwamy `LICENSE.md` (licencja BSD 3-Clause projektu bazowego).
