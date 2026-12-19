# .NET Version Upgrade Plan

## Overview

**Target**: .NET 10 (`net10.0`), retaining the projects' Windows platform target
**Scope**: 4 SDK-style projects, approximately 6,423 LOC

**Projects**: `src/LivePaper.Core/LivePaper.Core.csproj`, `src/LivePaper.App/LivePaper.App.csproj`, `tests/LivePaper.Core.Tests/LivePaper.Core.Tests.csproj`, and `tools/LivePaper.Bench/LivePaper.Bench.csproj`.

### Selected Strategy
**All-at-Once** — All projects upgraded simultaneously in a single operation.
**Rationale**: Four projects, all on .NET 8, with a clear dependency structure and no binary- or source-incompatible API changes.

## Upgrade Options

| Option | Selected | Why |
|--------|----------|-----|
| Upgrade Strategy | All-at-Once | Four low-difficulty SDK-style projects and a straightforward dependency graph suit an atomic upgrade. |
| Test Coverage | Skip | Generated baseline coverage is opt-in; the existing test suite remains part of final validation. |

## Tasks

### 01-net10-upgrade: Upgrade all projects to .NET 10

Upgrade the four listed projects together, including the shared `LivePaper.Core` library, WinUI/Windows App SDK application, xUnit test project, and benchmark executable. Verify the .NET 10 SDK/toolchain as part of this atomic change; there is no repository `global.json` to update. The assessment found no binary- or source-incompatible APIs, but lists 12 behavioral API notices (8 in App and 4 in Core) and an optional deprecated xUnit package finding; review these notices and package compatibility without treating advisory behavior changes as automatic fixes.

The assessment's `net10.0--windows10.0.19041.0` proposal for Core, tests, and Bench is malformed. All four current project files use the valid `net8.0-windows10.0.19041.0` target; the App proposal instead raises the Windows platform target to `22000.0`, while its current target and the other projects' supported/minimum OS properties do not establish that increase as necessary. Use the confirmed .NET 10 target with the existing Windows platform target (`net10.0-windows10.0.19041.0`) as the evidence-based plan, and verify package/API compatibility before any project-specific deviation.

**Done when**: All four projects use valid .NET 10 Windows TFMs, with the Windows platform target retained at `10.0.19041.0` unless compatibility research justifies a documented deviation; required package updates are compatible and restore successfully; relevant API/compiler issues are resolved; the whole solution builds without errors; and the existing applicable test suite passes.
