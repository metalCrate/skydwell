# Automated review

Commit: b08cb8917b9eb76ff3cebb25d636e891fe32c7ad

Model: openrouter/deepseek/deepseek-v4.1-flash-1214 (high)

CHANGES_REQUESTED

## Scope

Recheck 13 of Slice 3E-3 at commit `b08cb8917b9eb76ff3cebb25d636e891fe32c7ad` against the supplied diff and `Docs/CONTRACTS.md`. I verified the three claimed #467 fixes in `ComputeCustomTerrainDigest` (`SimCore/SimWorld.Rf.cs`) and inspected the new regression fixtures in `SimTests/MultiBodyRfCombatTests.cs`.

The direct #467 fixes are present:
- `GenericMethodInfo`/`GenericFieldInfo` are resolved through `GetMethodFromHandle`/`GetFieldFromHandle`; probes confirm generic method/field tokens hash distinctly and stably across processes.
- `PushMethodMetadata` hashes declaring type, name, metadata token, parameter types, and generic arguments; overloaded and generic method probes produce distinct hashes.
- `DynamicMethod.InitLocals` is hashed at `SimCore/SimWorld.Rf.cs:269`.

However, the custom terrain digest still has concrete determinism and collision defects.

## Findings

### 1. Medium — Resolver `DynamicMethod` tokens are still reflection-walked, making `ComputeStateHash` nondeterministic across processes

At `SimCore/SimWorld.Rf.cs:415-417`, resolver tokens of type `DynamicMethod` are explicitly pushed into the generic reflection walker. A valid terrain containing a `DynamicMethod` delegate whose IL calls another `DynamicMethod` therefore stores the inner `DynamicMethod` object in the resolver token table. The walker descends its runtime internals and hashes process-local handles, violating the deterministic/no-native-padding state-hash contract (`Docs/CONTRACTS.md:293`).

This is a residual of #467 finding 1 (resolver tokens hashing internal `IntPtr`s): the new special cases exclude unknown internal token types, but `DynamicMethod` tokens remain routed through generic reflection.

Probe: outer DynamicMethod calls inner DynamicMethod (`OpCodes.Call`), both delegates return `2`; token table shows `[2] System.Reflection.Emit.DynamicMethod name=Inner`. Three identical process runs produced three different hashes:

```text
4DD4007A19103702513DC93C6D77B28B68E7BCC65DD502EB89C9336EF3D5481F
9A696D7D2A9DB01E3A95F8C4AA36DE43C3C4BA9AE8BF67A99ED0484041C58AB9
B50B013475E35A81192ECCE54CF2D379DEB444AECA13A7FC5AB52A172D5EE1ED
```

### 2. Medium — Terrain fields holding `MethodInfo` or `DynamicMethod` objects are reflection-walked and hash process-local runtime internals

The generic reflection fallback at `SimCore/SimWorld.Rf.cs:521-537` traverses any non-delegate reference object. `Type` is special-cased, and the delegate branch special-cases a delegate's `Method` being a `DynamicMethod`, but a terrain field that directly holds a `MethodInfo` (e.g., cached `RuntimeMethodInfo`) or a `DynamicMethod` is still walked through runtime reflection internals, including native handles, producing process-dependent hashes.

Probe: a custom `ITerrainService` with a `MethodInfo` field (`typeof(Math).GetMethod("Sin")`) produced three different hashes across three identical runs:

```text
59EB46C5259ACF3E086D26AEB4436B35DD5DA38015DBFD77156A81CCA98C922D
635354FCEC4EA5F90A9A4CD054076FF2C8F4E05AC60DAC13D68B800ED9F61FFE
235C493CDB0FAE32B8AF73CED5A5E06312269F4974D6E50D4684850186F455BC
```

A terrain with a compiled `DynamicMethod` field likewise produced three different hashes (`FEC05F...`, `FEFD41...`, `E5764F...`), while a `FieldInfo` field stayed stable (`69826BC3...`).

### 3. Low — Field token hashing omits `MetadataToken`, colliding for distinct same-named, same-typed fields

Both the `RuntimeFieldHandle` branch (`SimCore/SimWorld.Rf.cs:379-384`) and the `GenericFieldInfo` branch (`SimCore/SimWorld.Rf.cs:401-412`) hash only `DeclaringType`, `Name`, and `FieldType`. Valid CLI metadata can define two fields with the same name and type in one type via `TypeBuilder`; those fields have distinct metadata tokens and separate storage. Dynamic methods loading the two fields hash identically.

Probe: `TypeBuilder` defined two static `double` fields named `Val` with tokens `67108865` and `67108866`, set to different values, loaded by separate DynamicMethods. `ComputeStateHash` produced identical digests:

```text
fi1=DupType Val token=67108865 fi2 token=67108866
h1=B1EF48A0842C5D63A7EB05018B0F90AA2632A2D034458783F3C9C7CED2A3DEEE
h2=B1EF48A0842C5D63A7EB05018B0F90AA2632A2D034458783F3C9C7CED2A3DEEE
same=True
```

Including `MetadataToken` (as `PushMethodMetadata` now does for methods) would distinguish such fields.

### 4. Info — Regression comment claims overload-selection coverage that the test does not exercise

`SimTests/MultiBodyRfCombatTests.cs:788` comments “DynamicMethod InitLocals, overload selection, generic instantiation, and generic-type field access”, but the following tests cover only `InitLocals`, generic-method instantiation (`GenericSizeOf<T>`), and generic-type field access (`GenericStaticBox<T>.Value`). There is no overload-selection assertion in the repository test, so the newly added `PushMethodMetadata` parameter-type/metadata-token path for overloaded methods is unpinned by the test suite despite the comment. (A probe confirmed overloads are distinguished by the implementation.)

## Evidence and commands run

All `dotnet` commands below were run with the standard Windows NuGet environment prefix (the sandbox otherwise fails restore with `Value cannot be null. (Parameter 'path1')`):

```text
env "PROGRAMFILES=C:\Program Files" "PROGRAMFILES(X86)=C:\Program Files (x86)" "PROGRAMDATA=C:\ProgramData" "ALLUSERSPROFILE=C:\ProgramData" "COMMONPROGRAMFILES=C:\Program Files\Common Files" "COMMONPROGRAMFILES(X86)=C:\Program Files (x86)\Common Files" dotnet ...
```

- `dotnet restore SimTests/SimTests.csproj -m:1 -nodeReuse:false` — exit `0`.
- `dotnet build -c Release -m:1 -nodeReuse:false --no-restore` — exit `0`; `0 Warning(s), 0 Error(s)`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false --filter FullyQualifiedName~MultiBodyRfCombatTests` — exit `0`; `Passed! - Failed: 0, Passed: 7, Skipped: 0, Total: 7`.
- `dotnet test -c Release --no-build -m:1 -nodeReuse:false` — exit `0`; `Passed! - Failed: 0, Passed: 365, Skipped: 4, Total: 369` (four `SharedTableTests` skips).
- `git status` — failed with `fatal: not a git repository (or any of the parent directories): .git`; review used the supplied diff and checked-out files.
- Temporary probe projects outside the worktree (`/tmp/probe14`, `/tmp/probe15`, `/tmp/probe17`), each referencing worktree `SimCore.csproj` and built with `dotnet build -c Release -m:1 -nodeReuse:false` (exit `0`):
  - `cd /tmp/probe14 && for i in 1 2 3; do dotnet bin/Release/net8.0/probe14.dll; echo EXIT:$?; done` — three runs, each `outer result=2`, three different `hash-outer` values shown above, all `EXIT:0`.
  - `cd /tmp/probe15 && for i in 1 2 3; do dotnet bin/Release/net8.0/probe15.dll; echo EXIT:$?; done` — three runs, all `EXIT:0`, differing hashes for `MethodInfo` and `DynamicMethod` terrain fields shown above.
  - `cd /tmp/probe17 && dotnet bin/Release/net8.0/probe17.dll` — `EXIT:0`; duplicate-field hash collision shown above.
  - Earlier `/tmp/probe13` runs also confirmed cross-process stability and distinctness for `GenericMethodInfo`/`GenericFieldInfo` tokens and generic methods, and that `OpCodes.Calli` signature tokens materialize as `byte[]` rather than an unhandled token type.

## Verification limits

The worktree export has no `.git` directory, so review was against the supplied diff and checked-out files rather than `git diff`. I did not run `dotnet format --verify-no-changes`, `verify-configs`, or the `SimInvariants=true` suite. Findings 1-3 are not covered by the repository test suite and were demonstrated with temporary probes outside the worktree; finding 4 is direct file inspection.

```findings
[
  {
    "severity": "medium",
    "title": "DynamicMethod resolver tokens are still reflection-walked, hashing process-local runtime internals and making ComputeStateHash nondeterministic across processes",
    "location": "SimCore/SimWorld.Rf.cs:415"
  },
  {
    "severity": "medium",
    "title": "Terrain fields holding MethodInfo or DynamicMethod objects are reflection-walked and hash process-local runtime internals",
    "location": "SimCore/SimWorld.Rf.cs:521"
  },
  {
    "severity": "low",
    "title": "Field token hashing omits MetadataToken, colliding for distinct same-named same-typed fields",
    "location": "SimCore/SimWorld.Rf.cs:379"
  },
  {
    "severity": "info",
    "title": "Regression comment claims overload-selection test coverage that the repository test does not exercise",
    "location": "SimTests/MultiBodyRfCombatTests.cs:788"
  }
]
```
