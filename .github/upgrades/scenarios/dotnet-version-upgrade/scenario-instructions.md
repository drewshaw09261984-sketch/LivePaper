# .NET Version Upgrade

## Preferences
- **Flow Mode**: Automatic
- **Target Framework**: net10.0
- **Pending Changes Action**: Stash

## Source Control
- **Source Branch**: main
- **Working Branch**: upgrade-dotnet-10
- **Commit Strategy**: After Each Task
- **Branch Sync**: Auto (Merge)

## Upgrade Options

### Strategy
- Upgrade Strategy: All-at-Once

### Reliability
- Test Coverage: Skip

## Strategy
**Selected**: All-at-Once
**Rationale**: Four SDK-style .NET 8 projects with low difficulty, a straightforward dependency graph, and no binary- or source-incompatible APIs suit a single atomic upgrade.

### Execution Constraints
- Upgrade all four projects together; do not introduce dependency tiers or phased rollout. This strategy recommends a single commit at the end; the initialized `After Each Task` setting is preserved, and this single-task plan still yields one commit.
- Verify the .NET 10 SDK/toolchain; no `global.json` currently exists, so do not add one unless required.
- Restore and build the full solution after the atomic project, package, and code changes; resolve compilation errors in one bounded pass.
- Run the existing applicable test suite after the solution builds; generated test-baseline work is skipped.
- Preserve the current Windows platform targeting version `10.0.19041.0` unless compatibility research establishes a requirement to raise it; do not propagate the malformed assessment TFM or adopt the App's `22000.0` proposal without evidence.
