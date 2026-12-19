# src\LivePaper.App\LivePaper.App.csproj

[← Back to the assessment index](../../assessment.md)

## Project Info

- **Current Target Framework:** net8.0-windows10.0.19041.0
- **Proposed Target Framework:** net10.0-windows10.0.22000.0
- **SDK-style**: True
- **Project Kind:** WinForms
- **Dependencies**: 1
- **Dependants**: 0
- **Number of Files**: 8
- **Number of Files with Incidents**: 3
- **Lines of Code**: 1388
- **Estimated LOC to modify**: 8+ (at least 0.6% of the project)

## Related Projects

**Depends on (1)** — projects this one references:

- [C:\Users\Drew\Desktop\LivePaper\src\LivePaper.Core\LivePaper.Core.csproj](../projects/LivePaper.Core.md)

## Dependency Graph

Legend:
📦 SDK-style project
⚙️ Classic project

```mermaid
flowchart TB
    subgraph current["LivePaper.App.csproj"]
        MAIN["<b>📦&nbsp;LivePaper.App.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
        click MAIN "../projects/LivePaper.App.md"
    end
    subgraph downstream["Dependencies (1)"]
        P1["<b>📦&nbsp;LivePaper.Core.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
        click P1 "../projects/LivePaper.Core.md"
    end
    MAIN --> P1

```

## API Compatibility

| Category | Count | Impact |
| :--- | :---: | :--- |
| 🔴 Binary Incompatible | 0 | High - Require code changes |
| 🟡 Source Incompatible | 0 | Medium - Needs re-compilation and potential conflicting API error fixing |
| 🔵 Behavioral change | 8 | Low - Behavioral changes that may require testing at runtime |
| ✅ Compatible | 3124 |  |
| ***Total APIs Analyzed*** | ***3132*** |  |

