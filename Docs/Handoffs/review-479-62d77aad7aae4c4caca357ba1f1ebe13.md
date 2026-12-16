# Automated review

Commit: f7afcaddff3ac250cc78eb681e65a972784c08eb

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

# Automated recheck — Slice 3E-3 (Recheck 15)

## Scope

Reviewed commit `f7afcaddff3ac250cc78eb681e65a972784c08eb` (disposable export without `.git`; `git log` exits `128`, so review used the supplied diff and checked-out files) against prior review #475 findings 1–3, `Docs/CONTRACTS.md` state-hash/RF contracts, `SimCore/SimWorld.Rf.cs`, and `SimTests/MultiBodyRfCombatTests.cs`. I verified the three #475 fixes directly and then adversarially probed the new custom-terrain digest handling with temporary projects outside the worktree.

The three direct #475 fixes are present:
- **#475 finding 1** no longer reflection-walks ordinary `Assembly`, `Module`, or `ParameterInfo` runtime internals; each is intercepted explicitly (`SimCore/SimWorld.Rf.cs:492-510`).
- **#475 finding 2** hashes the `ILGenerator` dynamic scope token table when `_resolver` is null (`SimCore/SimWorld.Rf.cs:388-408`); the new uncompiled `Ldstr` test passes.
- **#475 finding 3** adds an identical-IL `Ldnull; Call; Ret` overload test (`SimTests/MultiBodyRfCombatTests.cs:853-867`); since both dynamic methods use resolved method token `0x06000001` in their own scopes, the IL bytes are identical and the test genuinely requires token-target metadata to differ.

However, the reflection-metadata handling introduced by the #475-1/#475-2 fixes still has concrete determinism and collision defects, all demonstrated by probes.

## Findings

### 1. Medium — `ParameterInfo` digest omits the owning member and parameter metadata token, causing deterministic collisions

`ComputeCustomTerrainDigest` hashes only `Name`, `Position`, and `ParameterType` for a `ParameterInfo` (`SimCore/SimWorld.Rf.cs:505-510`). It omits `paramObj.Member` and `paramObj.MetadataToken`. Two `ParameterInfo` objects from different methods with the same parameter name, position, and type therefore produce identical digests even when terrain behavior depends on the owning member.

Probe (`/tmp/probe16`, referencing worktree `SimCore`):

```text
p1 name=parameter pos=0 type=System.Int32 member=Alpha token=134217729
p2 name=parameter pos=0 type=System.Int32 member=BetaLong token=134217730
param behavior 5 vs 8
param sameHash=True
```

The same-type `ParamTerrain` instances return heights `5` and `8` (from `param.Member.Name.Length`) but their `ComputeStateHash` digests are identical. The new `ReflectionMetaTerrain` regression test uses `Compute(int)` vs `Compute(double)`, whose `ParameterType` already differs, so it cannot catch this (`SimTests/MultiBodyRfCombatTests.cs:884-888`).

### 2. Medium — Uncompiled `DynamicMethod` digest still omits local signature and exception metadata, colliding for different try/finally vs try/fault methods

When `_resolver` is null, the digest collects only `ILGenerator`'s scope token table (`SimCore/SimWorld.Rf.cs:388-391`). The `m_localSignature` and `m_exceptions` data are read and pushed only inside the `resolver is not null` branch (`SimCore/SimWorld.Rf.cs:368-386`). Those fields exist on the uncompiled `DynamicILGenerator`/`RuntimeILGenerator` (confirmed by reflection dump: `RuntimeILGenerator.m_localSignature : SignatureHelper`, `m_exceptions : __ExceptionInfo[]`, `m_exceptionCount : Int32`).

Probe (`/tmp/probe_rev16b`, referencing worktree `SimCore`) built same-named, uncompiled `DynamicMethod`s with identical IL bytes and local signature but finally vs fault exception blocks:

```text
try IL same=True
try IL finally=160A00DD00000000DD00000000170ADC066C2A fault=160A00DD00000000DD00000000170ADC066C2A
try hash same=True
try behavior finally=1 fault=0
compiled try hash same=False
```

The uncompiled methods have identical state hashes while their compiled behavior differs (`finally` returns `1`, `fault` returns `0`); once compiled, the resolver path hashes `m_exceptions` and the hashes differ. A local-signature probe (`int` vs `double` local, same IL bytes) also produced `local hash same=True`. This is a residual of #475 finding 2: the uncompiled path still hashes only IL bytes and token scope, not all `DynamicMethod` state.

### 3. Medium — `Module` digest hashes process-random `ModuleVersionId`, making `ComputeStateHash` nondeterministic across processes for dynamic modules

The `Module` branch hashes `ScopeName` and `ModuleVersionId` (`SimCore/SimWorld.Rf.cs:498-502`). For a runtime `ModuleBuilder` (e.g., from `AssemblyBuilder.DefineDynamicModule`), `ModuleVersionId` is a newly generated GUID per constructed module/process. Identically constructed worlds holding the same dynamic module therefore produce different state hashes across runs.

Probe (`/tmp/probe_rev16c`) built the same `AssemblyBuilder`/`ModuleBuilder` and `ModTerrain` in three separate process runs:

```text
RUN1 mod mvid=1e2b13a9-2b58-418c-b342-0777ed584ee0 behavior=1 hash=2FFF603F8EA984BA1045C8B7DE1CE51D70A258562D163E0FA502BBCD76120FF0
RUN2 mod mvid=0d08aa0a-799a-47a2-8ab2-1899a4e6f6c8 behavior=1 hash=8DC010646C105B50DC0BA5612274244F4CE04A4DE29B9248992FD9A3EC5058CE
RUN3 mod mvid=82ed85fb-2994-4894-b1c7-faa220eadec4 behavior=1 hash=8A8C9F6D4EC433B48B74C12EDE23D33F62ECCF899BCEF8CC7560BC25D6A389A6
```

Terrain behavior (`Module.MetadataToken`) is identical (`1`) across all runs, but the digest differs due to the random MVID. This violates the deterministic state-hash contract (`Docs/CONTRACTS.md:293`) and is a cross-process nondeterminism residual of #475 finding 1's `Module` handling.

### 4. Low — `Assembly` digest hashes only `FullName`, colliding for distinct same-named assemblies with different contents

The `Assembly` branch hashes only `FullName`/name (`SimCore/SimWorld.Rf.cs:492-495`). Two distinct runtime assemblies can share a full name (for example two `AssemblyBuilder` instances with the same `AssemblyName`) while defining different types/values. A terrain that looks up a type/field in the assembly then has different behavior but an identical digest.

Probe (`/tmp/probe_rev16c`):

```text
asm behavior 1 vs 2; sameHash=True
```

Two `AsmValTerrain` instances resolve `T.V` from two same-named dynamic assemblies (`1.0` vs `2.0`) and hash identically. (Like the existing `Type` digest by assembly-qualified name, full-name identity cannot distinguish load contexts/same-name dynamic assemblies; report as a concrete collision.)

### 5. Low — New regression tests do not pin the claimed Assembly/Module/ParameterInfo or uncompiled exception/local state

The test added for #475 finding 1 passes the *same* `Assembly` and *same* `Module` on both sides and differs only in `ParameterType` (`SimTests/MultiBodyRfCombatTests.cs:884-888`). It never compares two distinct `Module` instances or same-signature `ParameterInfo`s from different members, and it does not check cross-process determinism of a dynamic module. Similarly, the uncompiled `DynamicMethod` test (`SimTests/MultiBodyRfCombatTests.cs:869-882`) only varies a `Ldstr` token target, so it cannot detect the missing local-signature/exception-metadata hashing demonstrated in finding 2. The tests therefore pass while findings 1–3 remain.

## Evidence and commands run

Worktree export has no `.git`: `git log --oneline -3` — exit `128`, `fatal: not a git repository`.

Environment for NuGet/restore: `PROGRAMFILES`, `PROGRAMDATA`, `ALLUSERSPROFILE`, `COMMONPROGRAMFILES` etc. supplied (unset sandbox vars otherwise cause the known `Value cannot be null (path1)` restore failure).

- `dotnet restore SimTests/SimTests.csproj -m:1 -nodeReuse:false` — exit `0`; all four projects restored.
- `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` — build succeeded, `0 Warning(s), 0 Error(s)`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false --filter FullyQualifiedName~MultiBodyRfCombatTests` — exit `0`; `Passed: 7, Failed: 0, Skipped: 0`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false` — exit `0`; `Passed: 365, Failed: 0, Skipped: 4, Total: 369` (4 `SharedTableTests` skips).
- `dotnet test -c Release -p:SimInvariants=true -m:1 -nodeReuse:false --no-restore` — exit `0`; `Passed: 367, Failed: 0, Skipped: 4, Total: 371`.
- `dotnet format --verify-no-changes --no-restore` — exit `0`; workspace-load warning only, no changes.
- `dotnet run --project SimCli -c Release --no-build -- verify-configs configs/` — exit `0`; `atmospheres=1 terrains=1 config-set-hash=0xff34a221fc8e9829 airframes=1`.
- Temporary probe `/tmp/probe16` (outside worktree, referencing worktree `SimCore.csproj`): `dotnet run -c Release` — build/run succeeded; output confirmed `param behavior 5 vs 8`, `param sameHash=True`, `ILOffset=10`, `uncompiled resolver=null`, `uncompiled local sameHash=True`; field dump showed `DynamicILGenerator.m_scope` and `RuntimeILGenerator.m_ILStream`, `m_exceptions`, `m_localSignature`.
- Temporary probe `/tmp/probe_rev16` (outside worktree): built and ran three times; output showed `asmHash` stable, `modHash` three different values across runs, `asmValHash same=True`, `local hash same=True`. Its `dump` mode showed `DynamicILGenerator.m_scope`, `RuntimeILGenerator.m_ILStream`, `m_exceptionCount=1`, `m_exceptions`, `m_localSignature`.
- Temporary probe `/tmp/probe_rev16b` (outside worktree): build succeeded; output: `IL same=True`, `local hash same=True`, `behavior double=0 int=0`, `try IL same=True`, identical finally/fault IL bytes, `try hash same=True`, `try behavior finally=1 fault=0`, `compiled try hash same=False`.
- Temporary probe `/tmp/probe_rev16c` (outside worktree): built and ran three times; output:
  - `mod mvid=<random per run> behavior=1 hash=<three distinct hashes>`
  - `asm behavior 1 vs 2; sameHash=True`

## Verification limits

The export has no `.git` directory, so findings are against the checked-out files and supplied diff rather than `git diff`. All existing claimed build, test, invariant-test, format, and config-verification results were reproduced successfully; those tests do not cover the residual defects above. Findings 1–4 were demonstrated by temporary probe projects outside the worktree; finding 5 is direct inspection of the new test assertions. Probe command exit codes were not individually captured for the early failed stale-binary run under `/tmp/probe17`; that stale directory was abandoned, and all reported probes in `/tmp/probe16`, `/tmp/probe_rev16`, `/tmp/probe_rev16b`, and `/tmp/probe_rev16c` were freshly built and produced the outputs shown.

```findings
[
  {
    "severity": "medium",
    "title": "ParameterInfo digest omits owning member and MetadataToken, colliding for same-signature parameters from different methods",
    "location": "SimCore/SimWorld.Rf.cs:505"
  },
  {
    "severity": "medium",
    "title": "Uncompiled DynamicMethod digest omits ILGenerator local signature and exception metadata, colliding for differing finally/fault methods",
    "location": "SimCore/SimWorld.Rf.cs:388"
  },
  {
    "severity": "medium",
    "title": "Module digest hashes process-random ModuleVersionId, making ComputeStateHash nondeterministic across processes for dynamic modules",
    "location": "SimCore/SimWorld.Rf.cs:501"
  },
  {
    "severity": "low",
    "title": "Assembly digest hashes only FullName, colliding for distinct same-named assemblies with different behavior",
    "location": "SimCore/SimWorld.Rf.cs:494"
  },
  {
    "severity": "low",
    "title": "New regression tests do not isolate Assembly/Module hashing, same-signature ParameterInfo identity, or uncompiled exception/local signature state",
    "location": "SimTests/MultiBodyRfCombatTests.cs:884"
  }
]
```
