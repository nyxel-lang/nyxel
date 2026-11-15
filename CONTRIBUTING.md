# Contributing to Nyxel

Nyxel is at an early design stage. The most useful contributions right now are discussions about the language design, in issues.

Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md). Do not report security vulnerabilities in public issues; see [SECURITY.md](SECURITY.md).

## Ground rules

- **Readability over brevity.** Nyxel optimizes for code that agents write and humans read ([ADR-0003](docs/decisions/0003-design-goals.md)). Language proposals should show before / after code and explain why a reader would understand the new form.
- **Decisions are recorded and kept current.** Anything that constrains several components, was chosen between real alternatives, or would be expensive to undo gets an ADR in [docs/decisions/](docs/decisions/) (`tools/new-adr.ps1 <slug>`). ADRs always state the current rule ([ADR-0028](docs/decisions/0028-keep-adrs-current.md)): when a new ADR overturns an earlier decision, it lists the ADRs it changes, and those are rewritten to the new rule. The old choice moves to their alternatives with the reason it was dropped, and a revision log at the end records the date and the ADR that has the discussion. The original wording stays in the git history.
- **Design docs describe the current state.** [docs/design/](docs/design/) is updated together with the code.

## Building and testing

Requires the .NET 10 SDK.

```powershell
tools\build.cmd --test
```

`--test` builds, runs every test project, the syntax highlighting snapshots (needs npm) and the same format check as CI (`dotnet format Nyxel.slnx --verify-no-changes`). If the format check fails, run `dotnet format Nyxel.slnx` and review the diff. Without `build.cmd`, run `dotnet build`, `dotnet test` and the format check on Nyxel.slnx.

Warnings are errors. Build outputs go to `build/`; nothing should appear under `src/` or `tests/`.

## Commits

- Message: `<area>: <summary>` in the imperative, e.g. `compiler: parse match expressions`. The body says what changed and why, and how it was tested.
- One topic per commit.

## License

By contributing you agree that your contributions are licensed under the [Apache License 2.0](LICENSE).
