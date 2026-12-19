# Projects Relationship Graph

[← Back to the assessment index](../assessment.md)

Legend:
📦 SDK-style project
⚙️ Classic project

```mermaid
flowchart LR
    P1["<b>📦&nbsp;LivePaper.Core.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
    P2["<b>📦&nbsp;LivePaper.App.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
    P3["<b>📦&nbsp;LivePaper.Core.Tests.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
    P4["<b>📦&nbsp;LivePaper.Bench.csproj</b><br/><small>net8.0-windows10.0.19041.0</small>"]
    P2 --> P1
    P3 --> P1
    P4 --> P1
    click P1 "projects/LivePaper.Core.md"
    click P2 "projects/LivePaper.App.md"
    click P3 "projects/LivePaper.Core.Tests.md"
    click P4 "projects/LivePaper.Bench.md"

```

