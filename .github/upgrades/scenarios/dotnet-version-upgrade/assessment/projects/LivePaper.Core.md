# src\LivePaper.Core\LivePaper.Core.csproj

[← Back to the assessment index](../../assessment.md)

## Project Info

- **Current Target Framework:** net8.0-windows10.0.19041.0
- **Proposed Target Framework:** net10.0--windows10.0.19041.0
- **SDK-style**: True
- **Project Kind:** ClassLibrary
- **Dependencies**: 0
- **Dependants**: 3
- **Number of Files**: 17
- **Number of Files with Incidents**: 3
- **Lines of Code**: 4267
- **Estimated LOC to modify**: 4+ (at least 0.1% of the project)

## Related Projects

**Depended on by (3)** — projects that reference this one:

- [C:\Users\Drew\Desktop\LivePaper\src\LivePaper.App\LivePaper.App.csproj](../projects/LivePaper.App.md)
- [C:\Users\Drew\Desktop\LivePaper\tests\LivePaper.Core.Tests\LivePaper.Core.Tests.csproj](../projects/LivePaper.Core.Tests.md)
- [C:\Users\Drew\Desktop\LivePaper\tools\LivePaper.Bench\LivePaper.Bench.csproj](../projects/LivePaper.Bench.md)

## Dependency Graph

Legend:
📦 SDK-style project
⚙️ Classic project

```mermaid
flowchart TB
    subgraph upstream["Dependants (3)"]
        P2["<b>📦&nbsp;LivePaper.App.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
        P3["<b>📦&nbsp;LivePaper.Core.Tests.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
        P4["<b>📦&nbsp;LivePaper.Bench.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
        click P2 "../projects/LivePaper.App.md"
        click P3 "../projects/LivePaper.Core.Tests.md"
        click P4 "../projects/LivePaper.Bench.md"
    end
    subgraph current["LivePaper.Core.csproj"]
        MAIN["<b>📦&nbsp;LivePaper.Core.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
        click MAIN "../projects/LivePaper.Core.md"
    end
    P2 --> MAIN
    P3 --> MAIN
    P4 --> MAIN

```

## API Compatibility

| Category | Count | Impact |
| :--- | :---: | :--- |
| 🔴 Binary Incompatible | 0 | High - Require code changes |
| 🟡 Source Incompatible | 0 | Medium - Needs re-compilation and potential conflicting API error fixing |
| 🔵 Behavioral change | 4 | Low - Behavioral changes that may require testing at runtime |
| ✅ Compatible | 3752 |  |
| ***Total APIs Analyzed*** | ***3756*** |  |

