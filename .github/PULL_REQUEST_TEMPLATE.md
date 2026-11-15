## What and why

<!-- One paragraph. Link the issue or ADR this implements. -->

## Checklist

- [ ] `tools\build.cmd --test` passes (it includes the format check; without it, `dotnet build`, `dotnet test` and `dotnet format Nyxel.slnx --verify-no-changes` on Nyxel.slnx)
- [ ] Tests cover the change
- [ ] Docs updated: design doc for behavior changes, a new ADR for new or changed decisions
- [ ] CHANGELOG.md has an entry under "Unreleased" if users can see the change
