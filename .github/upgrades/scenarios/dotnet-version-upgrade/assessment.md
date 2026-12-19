# Projects and dependencies analysis

This document provides a comprehensive overview of the projects and their dependencies in the context of upgrading to .NETCoreApp,Version=v10.0.

Detailed findings live alongside this file in `assessment/`. This page is the index: read it first, then open only the documents you need.

## Table of Contents

- [Executive Summary](#executive-summary)
  - [Highlevel Metrics](#highlevel-metrics)
  - [Projects Compatibility](#projects-compatibility)
  - [Package Compatibility](#package-compatibility)
  - [API Compatibility](#api-compatibility)
- [Top API Migration Challenges](#top-api-migration-challenges)
  - [Technologies and Features](#technologies-and-features)
  - [Most Frequent API Issues](#most-frequent-api-issues)
- [Detailed Reports](#detailed-reports)
  - [Projects Relationship Graph](assessment/project-graph.md)
  - [Aggregate NuGet packages details](assessment/nuget/aggregate-packages.md)
  - [Most Frequent API Issues (complete list)](assessment/api-issues/most-frequent-api-issues.md)
  - [Project Details](#project-details)

## Executive Summary

### Highlevel Metrics

| Metric | Count | Status |
| :--- | :---: | :--- |
| Total Projects | 4 | All require upgrade |
| Total NuGet Packages | 30 | 1 need upgrade |
| Total Code Files | 30 |  |
| Total Code Files with Incidents | 8 |  |
| Total Lines of Code | 6423 |  |
| Total Number of Issues | 17 |  |
| Proposed Target Framework | net10.0--windows10.0.19041.0, net10.0-windows10.0.22000.0 |  |
| Estimated LOC to modify | 12+ | at least 0.2% of codebase |

### Projects Compatibility

| Project | Target Framework | Difficulty | Test Coverage | Package Issues | API Issues | Binding Issues | Est. LOC Impact | Description |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| [src\LivePaper.App\LivePaper.App.csproj](assessment/projects/LivePaper.App.md) | net8.0-windows10.0.19041.0 | 🟢 Low | 🧪 Recommended | 0 | 8 | 0 | 8+ | WinForms, Sdk Style = True |
| [src\LivePaper.Core\LivePaper.Core.csproj](assessment/projects/LivePaper.Core.md) | net8.0-windows10.0.19041.0 | 🟢 Low | 🧪 Recommended | 0 | 4 | 0 | 4+ | ClassLibrary, Sdk Style = True |
| [tests\LivePaper.Core.Tests\LivePaper.Core.Tests.csproj](assessment/projects/LivePaper.Core.Tests.md) | net8.0-windows10.0.19041.0 | 🟢 Low | — | 1 | 0 | 0 |  | DotNetCoreApp, Sdk Style = True |
| [tools\LivePaper.Bench\LivePaper.Bench.csproj](assessment/projects/LivePaper.Bench.md) | net8.0-windows10.0.19041.0 | 🟢 Low | — | 0 | 0 | 0 |  | DotNetCoreApp, Sdk Style = True |

🧪 **Test Coverage** — projects risky enough to add behavior-locking tests before upgrading, to catch regressions the upgrade may introduce. Requires the **dotnet-test** plugin.

### Package Compatibility

| Status | Count | Percentage |
| :--- | :---: | :---: |
| ✅ Compatible | 29 | 96.7% |
| ⚠️ Incompatible | 1 | 3.3% |
| 🔄 Upgrade Recommended | 0 | 0.0% |
| ***Total NuGet Packages*** | ***30*** | ***100%*** |

### API Compatibility

| Category | Count | Impact |
| :--- | :---: | :--- |
| 🔴 Binary Incompatible | 0 | High - Require code changes |
| 🟡 Source Incompatible | 0 | Medium - Needs re-compilation and potential conflicting API error fixing |
| 🔵 Behavioral change | 12 | Low - Behavioral changes that may require testing at runtime |
| ✅ Compatible | 7890 |  |
| ***Total APIs Analyzed*** | ***7902*** |  |

## Top API Migration Challenges

### Technologies and Features

| Technology | Issues | Percentage | Migration Path |
| :--- | :---: | :---: | :--- |

### Most Frequent API Issues

| API | Count | Percentage | Category |
| :--- | :---: | :---: | :--- |
| M:System.Uri.#ctor(System.String) | 5 | 41.7% | Behavioral Change |
| T:System.Uri | 5 | 41.7% | Behavioral Change |
| M:System.ValueType.Equals(System.Object) | 1 | 8.3% | Behavioral Change |
| P:System.Uri.AbsoluteUri | 1 | 8.3% | Behavioral Change |

The table above is the top 10. See [the complete list](assessment/api-issues/most-frequent-api-issues.md) for every affected API.

## Detailed Reports

- [Projects Relationship Graph](assessment/project-graph.md)
- [Aggregate NuGet packages details](assessment/nuget/aggregate-packages.md)
- [Most Frequent API Issues (complete list)](assessment/api-issues/most-frequent-api-issues.md)

### Project Details

- [src\LivePaper.App\LivePaper.App.csproj](assessment/projects/LivePaper.App.md)
- [src\LivePaper.Core\LivePaper.Core.csproj](assessment/projects/LivePaper.Core.md)
- [tests\LivePaper.Core.Tests\LivePaper.Core.Tests.csproj](assessment/projects/LivePaper.Core.Tests.md)
- [tools\LivePaper.Bench\LivePaper.Bench.csproj](assessment/projects/LivePaper.Bench.md)


