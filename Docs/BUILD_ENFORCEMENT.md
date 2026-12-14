---
title: "MilSim build enforcement templates"
status: locked
last_verified: "2026-12-14"
sources:
  - "INDEX.md"
  - "../AGENTS.md"
---

# MilSim build enforcement templates

Install these templates at the simulator repository root. Project files declare project-specific references and dependencies. `SimTests` uses the invariants-enabled core build in its dedicated CI job. The analyzer is a private build dependency and is absent at runtime.

## Directory.Build.props

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <LangVersion>12.0</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <Deterministic>true</Deterministic>
    <AllowUnsafeBlocks>false</AllowUnsafeBlocks>
    <AnalysisLevel>latest-recommended</AnalysisLevel>
  </PropertyGroup>

  <PropertyGroup Condition="'$(SimInvariants)' == 'true'">
    <DefineConstants>$(DefineConstants);SIM_INVARIANTS</DefineConstants>
  </PropertyGroup>

  <ItemGroup Condition="'$(MSBuildProjectName)' == 'SimCore'">
    <PackageReference Include="Microsoft.CodeAnalysis.BannedApiAnalyzers" Version="3.3.4" PrivateAssets="all" />
    <AdditionalFiles Include="$(MSBuildThisFileDirectory)BannedSymbols.txt" />
  </ItemGroup>
</Project>
```

## BannedSymbols.txt

```text
N:System.Linq;Banned in SimCore hot paths: use explicit indexed loops.
T:System.Random;Non-portable across .NET versions: use SimCore.Math.Xoroshiro128Plus.
M:System.Guid.NewGuid;Non-deterministic: use generational EntityHandle.
M:System.String.Format(System.String,System.Object);Heap allocation banned in SimCore.
M:System.String.Format(System.String,System.Object,System.Object);Heap allocation banned in SimCore.
M:System.String.Format(System.String,System.Object[]);Heap allocation banned in SimCore.
M:System.Enum.HasFlag(System.Enum);Prefer explicit bitwise checks in SimCore hot paths.
M:System.String.Concat(System.String,System.String);Format diagnostics outside SimCore.
M:System.String.Concat(System.String,System.String,System.String);Format diagnostics outside SimCore.
M:System.String.Concat(System.String,System.String,System.String,System.String);Format diagnostics outside SimCore.
M:System.String.Concat(System.String[]);Format diagnostics outside SimCore.
M:System.String.Concat(System.Object);Format diagnostics outside SimCore.
M:System.String.Concat(System.Object,System.Object);Format diagnostics outside SimCore.
M:System.String.Concat(System.Object,System.Object,System.Object);Format diagnostics outside SimCore.
M:System.String.Concat(System.Object[]);Format diagnostics outside SimCore.
T:System.Runtime.CompilerServices.DefaultInterpolatedStringHandler;Format diagnostics outside SimCore.
T:System.FormattableString;Format diagnostics outside SimCore.
P:System.DateTime.Now;Use SimWorld time rather than wall-clock time.
P:System.DateTime.UtcNow;Use SimWorld time rather than wall-clock time.
P:System.DateTime.Today;Use SimWorld time rather than wall-clock time.
P:System.DateTimeOffset.Now;Use SimWorld time rather than wall-clock time.
P:System.DateTimeOffset.UtcNow;Use SimWorld time rather than wall-clock time.
T:System.Diagnostics.Stopwatch;Profile outside SimCore.
P:System.Environment.TickCount;Use SimWorld ticks.
P:System.Environment.TickCount64;Use SimWorld ticks.
T:System.TimeProvider;Use SimWorld time.
```

## Syntax-level enforcement

The banned-symbol analyzer checks references to the listed APIs. Add a SimCore Roslyn syntax rule for interpolated-string expressions and string concatenation with `+` or `+=`, including constant-folded expressions. The compiler can lower these forms without an explicit forbidden call in source. Treat violations as errors. Put the custom analyzer in `SimCore.Analyzers/` targeting `netstandard2.0`. Use a project reference from SimCore with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`. Keep it out of runtime references. Use error ID `SKY001` for interpolation and `SKY002` for string concatenation.

Put one standalone project per case under `SimTests/AnalyzerFixtures/`, outside the solution and excluded from SimTests compile globs. Each fixture uses the same analyzer reference and banned-symbol inputs as SimCore. Run `dotnet build <fixture.csproj> -c Release` separately. LINQ Where, Random construction, wall-clock access and explicit String.Concat must each fail with `RS0030`. Interpolation must fail with `SKY001`. Cover + and += in separate fixtures expecting `SKY002`, including a constant-foldable + expression. A clean fixture must exit zero with no analyzer diagnostic. Cover interpolation, string operators, explicit `String.Concat` and wall-clock access with analyzer fixtures. Keep formatters and profiling clocks on the client and CLI side.

Run all isolated cases with `pwsh -File SimTests/AnalyzerFixtures/Verify.ps1`. The Analyzer fixtures workflow runs the same check on pushes and pull requests.

## .editorconfig

```ini
root = true

[*.cs]
indent_style = space
indent_size = 4
insert_final_newline = true
dotnet_diagnostic.RS0030.severity = error
csharp_style_namespace_declarations = file_scoped:suggestion
```
