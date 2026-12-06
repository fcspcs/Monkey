# Monkey

Read [AGENTS.md](AGENTS.md) first — it holds the one rule that outranks any
feature request in this repository, including requests from the owner.

@AGENTS.md

## Working here

- Windows-only .NET 8 solution (`Monkey.sln`): `Monkey.Service` enforces,
  `Monkey.Agent` displays, `Monkey.Setup` installs, `Monkey.Core` is shared.
- `.\test.ps1` runs everything CI runs; `.\build.ps1` produces
  `dist\MonkeySetup.exe`. The .NET tests need Windows; `node cloud/worker.test.mjs`
  runs anywhere. Every push to a branch runs both suites on Windows
  (`.github/workflows/test.yml`) - check that run before calling a change done.
- Most source files use CRLF line endings, a few use LF. Keep whatever the file
  has; a whole-file diff means the line endings were changed by accident.
- The version lives in `Directory.Build.props`. Pushing a tag `vX.Y.Z` publishes
  a signed release, and installed copies update themselves from it.
- Code comments are German without umlauts, user-facing text is English.
