# Nullable Reference Types — Pass 1a (MongoDB.Bson object model, root, exceptions) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate every file in `src/MongoDB.Bson/ObjectModel/`, `src/MongoDB.Bson/Exceptions/` and the 10 root files of `src/MongoDB.Bson/` (58 files) with `#nullable enable`, with public/protected signatures that tell the truth about `null`.

**Architecture:** Per-file opt-in from Pass 0 (`#nullable enable` after the license banner). Work bottom-up by dependency: `BsonValue` first (everything derives from it), then leaf values, then containers, then the raw/lazy/materialized variants, then mapper/utilities/exceptions. Each task is one commit, builds all four TFMs with zero warnings, and runs the full `MongoDB.Bson.Tests` suite.

**Tech Stack:** C# 14, `net472;net6.0;net8.0;net10.0`, xUnit + FluentAssertions, `NullableAttributes.cs` polyfills (Pass 0), `.github/scripts/check-nullable.sh`.

**Spec:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md` (uncommitted). Predecessor: `docs/superpowers/plans/2026-12-14-nullable-reference-types-pass0.md` (done, on branch `CSHARP-0000`).

## Global Constraints

- Targets `net472;net6.0;net8.0;net10.0`; `TreatWarningsAsErrors=true`; every `.cs` keeps the `.github/license-header.txt` banner (`check-license-headers.sh`).
- **Preserve each file's BOM and line endings.** Some files have BOMs and some do not (the pilot files do not). Never rewrite a whole file; use the insertion script in Task 1 Step 2 and edit signatures in place.
- `dotnet format CSharpDriver.sln --verify-no-changes` stays clean.
- Branch: stay on `CSHARP-0000` (user decision: stack Pass 1 on the Pass 0 branch). Commit subjects `CSHARP-0000: ...`. Never commit under `docs/superpowers/` or `.superpowers/`. Fold small follow-up fixes into the task's commit (fixup + autosquash; branch is unpushed).
- `T?` only where `null` is a real, reachable value for callers; a parameter whose guard clause throws `ArgumentNullException` is non-nullable; BCL precedent decides edge cases; `!` needs a trailing `// invariant: ...` comment (spec "Conventions").
- Annotation changes are not behavior changes: **no runtime code changes** in this pass except where a task explicitly rules otherwise (e.g. replacing `ReferenceEquals(x, null)` with `x is null` to satisfy flow analysis is allowed because it is behavior-identical for reference types).
- Signature changes beyond annotation (4.0 allows them) must be recorded in the ledger as a Ruling and listed in the PR description.
- Consumers (`MongoDB.Driver`, tests, other assemblies) are nullable-oblivious, so annotating Bson must not create any new warning elsewhere: the full-solution build stays at 0 warnings.
- Long runs: wrap with `caffeinate -ims`.

## The annotation audit (how every file is done)

The compiler warns about *flow* mistakes but is silent when a signature lies in the other direction (a parameter declared non-null whose body tolerates `null`, or a return typed non-null that can return `null`). So each file gets an explicit audit, then a build:

1. Insert the directive (Task 1 Step 2 script).
2. List null-relevant lines: `grep -nE "== null|!= null|is null|is not null|\?\?|return null|= null|default\(|ArgumentNullException" <file>`.
3. For every **public/protected** reference-typed parameter, return, property, field, event and generic constraint decide per the rules above, reading the body: guard clause that throws → non-null; body handles `null` or `ReferenceEquals(x, null)` → `?`; `return null` / `out x = null` → `?` / `[NotNullWhen]`/`[MaybeNullWhen]`.
4. Build; resolve warnings (`CS8600`–`CS8604`, `CS8618`, `CS8625`, `CS8765`, `CS8767`) by fixing the annotation if it is wrong, otherwise the code; never with `!` unless an invariant comment is justified.
5. `internal`/`private` members are annotated in the same pass (the file is the unit), using the same audit.

## Decisions fixed up front (found by reading the code; apply consistently)

| API | Decision | Why |
|---|---|---|
| `BsonValue` `implicit operator BsonValue(string/byte[]/Regex/Enum…)` | return type **`BsonValue?`**, parameter `string?` etc. | bodies return `null` for `null` input |
| `BsonValue` `explicit operator string(BsonValue)` / `byte[]` / `Regex` | `string?(BsonValue?)` | body returns `null` for `null` |
| `BsonValue` `explicit operator bool/int/long/double/DateTime/ObjectId/Guid/decimal/Decimal128` | parameter `BsonValue` (non-null) | bodies throw `ArgumentNullException` |
| `BsonValue` `explicit operator bool?/int?/…` | `(BsonValue?)` | nullable-value conversions treat `null` |
| `BsonValue.<`, `>`, `<=`, `>=`, `==`, `!=` | both parameters `BsonValue?` | bodies handle `null` |
| `BsonValue.Create(object)` | `Create(object? value)` returns non-null `BsonValue` | `null` → `BsonNull.Value` |
| `BsonValue.CompareTo(BsonValue)`, `Equals(BsonValue)`, `Equals(object)` | `BsonValue?` / `object?` | BCL: `IComparable<T>.CompareTo(T?)`, `IEquatable<T>.Equals(T?)` |
| `BsonDocument`/`BsonArray` indexer **setters**, `Add(...)`, `Set(...)` | value non-null; name non-null | bodies throw `ArgumentNullException` |
| `BsonDocument.TryGetValue/TryGetElement`, `BsonArray`/mapper `Try*` with `out` reference | `[NotNullWhen(true)] out BsonValue? value` (precedent: `Uri.TryCreate`) | `out` is `null` when `false` |
| `BsonDocument.TryParse(string, out BsonDocument)` | `[NotNullWhen(true)] string? s, [NotNullWhen(true)] out BsonDocument? result` | all exceptions (including from `null`) are caught → `false` |
| `BsonDocument.Parse(string)` | non-null `json` | `JsonReader` throws on `null` |
| `BsonDocument.GetValue(name, BsonValue defaultValue)` | decide in Task 4 from the body; record the decision | returns `defaultValue` verbatim |

If reading a body contradicts a row, the body wins: change the row in the plan's ledger as a `Ruling:` and record it in `src/MongoDB.Bson/AGENTS.md` (Task 7).

## Review Focus

1. **Null-returning conversions typed as non-null** — `(BsonValue)(string)null` must be typed `BsonValue?`; pinned by Task 1 contract tests.
2. **Throwing APIs accidentally typed nullable** — `BsonDocument.Add(name, null)`, indexer setters, `Parse(null)` must stay non-null; pinned by Task 4 contract tests.
3. **`Try*` out-parameter attributes on `net472` (polyfill) and `net6+` (BCL)** — `TryGetValue`, `TryParse`, `TryMapToBsonValue` carry `NotNullWhen(true)`; pinned by Task 4/6 contract tests (net6+) and by every task's four-TFM build.
4. **`==`/`!=`/`Equals`/`CompareTo` with `null` operands** across all `BsonValue` subclasses — a subclass annotated `T?` while the base is not (or vice versa) gives `CS8765/CS8767`; pinned by building after Task 1 then each subclass task.
5. **BOM / line-ending damage across 58 files** — pinned by the per-task byte check in Step "Verify bytes".
6. **Silent API drift** — the only public-surface differences allowed are nullable annotations and `[NotNullWhen]`-style attributes; pinned by the per-task `api-surface` diff check (Step "Verify surface").

## File Structure

| Group | Files |
|---|---|
| T1 base | `ObjectModel/BsonValue.cs`, `BsonType.cs`, `BsonTypeExtensions.cs`, `BsonBinarySubType.cs`, `GuidRepresentation.cs`, `BinaryVectorDataType.cs` |
| T2 leaf scalars | `BsonBoolean, BsonDateTime, BsonDecimal128, BsonDouble, BsonInt32, BsonInt64, BsonJavaScript, BsonJavaScriptWithScope, BsonMaxKey, BsonMinKey, BsonObjectId, BsonRegularExpression, BsonString, BsonSymbol, BsonTimestamp, BsonUndefined, BsonBinaryData, BinaryVector, BsonElement, Decimal128, UInt128, GuidConverter` (`BsonNull`, `ObjectId` are done) |
| T3 interfaces/options | `IConvertibleToBsonDocument.cs, ICustomBsonTypeMapper.cs, BsonTypeMapperOptions.cs` |
| T4 containers | `BsonDocument.cs, BsonArray.cs, BsonDocumentWrapper.cs` |
| T5 raw/lazy/on-demand | `RawBsonDocument, RawBsonArray, LazyBsonDocument, LazyBsonArray, MaterializedOnDemandBsonDocument, MaterializedOnDemandBsonArray` |
| T6 mapper, root, exceptions | `ObjectModel/BsonTypeMapper.cs`; root `BsonConstants, BsonDefaults, BsonDefaultsRegistry, BsonExtensionMethods, BsonUtils, HexUtils, IBsonDefaults, PowerOf2, PreserveAttribute, TargetFramework`; `Exceptions/*` (5 files) |
| T7 docs | `src/MongoDB.Bson/AGENTS.md` (nullable decisions section), root `AGENTS.md` (progress note) |
| tests | `tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs` (rename to `NullableContractTests.cs` in Task 1, then extend per task) |

Total = 58 files. Verify the grouping covers them: `ls src/MongoDB.Bson/*.cs src/MongoDB.Bson/Exceptions/*.cs src/MongoDB.Bson/ObjectModel/*.cs | wc -l` → `58`.

---

### Task 1: Tooling, contract-test file, and `BsonValue`

**Files:**
- Create (scratch, git-excluded): `.superpowers/scratch/enable-nullable.py`, `.superpowers/scratch/verify-bytes.sh`, `.superpowers/scratch/api-surface.sh`
- Rename: `tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs` → `tests/MongoDB.Bson.Tests/NullableContractTests.cs` (class `NullableContractTests`)
- Modify: the six T1 files in `src/MongoDB.Bson/ObjectModel/`

**Interfaces:**
- Produces: the scratch scripts (used by every later task) and the `NullableContractTests` class + private helpers `Param(MethodBase, int)` and `Return(MethodInfo)` returning `NullabilityInfo` (used by later tasks' tests); the annotated `BsonValue` API per the decisions table.

- [ ] **Step 1: Confirm branch and baseline**

```bash
git checkout CSHARP-0000 && git status --short && git log --oneline -1
ls src/MongoDB.Bson/*.cs src/MongoDB.Bson/Exceptions/*.cs src/MongoDB.Bson/ObjectModel/*.cs | wc -l
```
Expected: on `CSHARP-0000`; only `?? docs/superpowers/` untracked; count `58`.

- [ ] **Step 2: Write the three scratch scripts**

```bash
mkdir -p .superpowers/scratch
cat > .superpowers/scratch/enable-nullable.py <<'EOF'
#!/usr/bin/env python3
"""Insert '#nullable enable' after the license banner, byte-exact (BOM/CRLF safe)."""
import sys
for path in sys.argv[1:]:
    data = open(path, 'rb').read()
    if b'#nullable enable' in data:
        print('skip (already enabled):', path); continue
    nl = b'\r\n' if b'\r\n' in data else b'\n'
    lines = data.split(nl)
    end = next((i for i, l in enumerate(lines) if l.strip() == b'*/'), None)
    if end is None or lines[end + 1].strip() != b'':
        sys.exit('unexpected banner layout: ' + path)
    lines[end + 2:end + 2] = [b'#nullable enable', b'']
    open(path, 'wb').write(nl.join(lines))
    print('enabled:', path)
EOF
cat > .superpowers/scratch/verify-bytes.sh <<'EOF'
#!/usr/bin/env bash
# usage: verify-bytes.sh <base-commit> <files...>  — BOM and CRLF status must equal the base's.
base=$1; shift
for f in "$@"; do
  b=$(git show "$base:$f" | head -c3 | xxd -p); n=$(head -c3 "$f" | xxd -p)
  [[ ($b == efbbbf) == ($n == efbbbf) ]] || echo "BOM CHANGED: $f"
  bc=$(git show "$base:$f" | grep -c $'\r'); nc=$(grep -c $'\r' "$f")
  [[ $bc -eq 0 && $nc -eq 0 || $bc -gt 0 && $nc -gt 0 ]] || echo "LINE ENDINGS CHANGED: $f"
done; echo "verify-bytes done"
EOF
cat > .superpowers/scratch/api-surface.sh <<'EOF'
#!/usr/bin/env bash
# usage: api-surface.sh <base-commit> — signature lines that changed other than by adding '?' / [NotNullWhen] / '#nullable'
base=${1:?base commit}
git diff -U0 "$base" -- src/MongoDB.Bson | grep -E '^[-+][^-+]' | grep -vE '^[-+]\s*(///|#nullable|$)' |
  sed -E 's/\?//g; s/\[(NotNullWhen|MaybeNullWhen|NotNull|MaybeNull|AllowNull|DisallowNull|NotNullIfNotNull)\([^]]*\)\] ?//g; s/^[-+]\s*//' |
  sort | uniq -c | awk '$1 % 2 == 1' | sed 's/^ *[0-9]* //'
EOF
chmod +x .superpowers/scratch/*
```
Meaning: after stripping `?` and nullable attributes, every changed line should appear equally on the `-` and `+` side (even count → cancels); anything left is a **non-annotation change** to review. Expected on an annotation-only change: no output.

Verify the scripts: `python3 .superpowers/scratch/enable-nullable.py src/MongoDB.Bson/ObjectModel/BsonNull.cs` → `skip (already enabled)`.

- [ ] **Step 3: Rename the test file and add the shared helper**

```bash
git mv tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs tests/MongoDB.Bson.Tests/NullableContractTests.cs
```
Edit it: class `NullableContractTests`; replace the comment header with `// Contract tests for the nullable rollout: annotations that encode a deliberate decision must be visible to consumers through reflection (NullabilityInfoContext is not available on net472).`; add inside the class (keep existing tests):

```csharp
        private static NullabilityInfo Param(MethodBase method, int index) =>
            __context.Create(method.GetParameters()[index]);

        private static NullabilityInfo Return(MethodInfo method) =>
            __context.Create(method.ReturnParameter);
```
Add `using System;` only if needed by compiler.

- [ ] **Step 4: Write the failing `BsonValue` contract tests**

Add to `NullableContractTests` (names are the contract; one behavior each):

```csharp
        [Fact]
        public void BsonValue_implicit_conversion_from_string_should_return_nullable_BsonValue()
        {
            var method = typeof(BsonValue).GetMethod("op_Implicit", new[] { typeof(string) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonValue_implicit_conversion_from_string_should_actually_return_null_for_null()
        {
            BsonValue result = (string)null;

            result.Should().BeNull();   // pins the behavior the annotation describes
        }

        [Fact]
        public void BsonValue_explicit_conversion_to_string_should_accept_and_return_null()
        {
            var method = typeof(BsonValue).GetMethods().Single(m => m.Name == "op_Explicit" && m.ReturnType == typeof(string));

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonValue_explicit_conversion_to_bool_should_require_non_null_argument()
        {
            var method = typeof(BsonValue).GetMethods().Single(m => m.Name == "op_Explicit" && m.ReturnType == typeof(bool));

            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonValue_Create_should_accept_null_and_return_non_null()
        {
            var method = typeof(BsonValue).GetMethod("Create", new[] { typeof(object) });

            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonValue_equality_members_should_accept_null()
        {
            Param(typeof(BsonValue).GetMethod("CompareTo", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonValue).GetMethod("Equals", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(typeof(BsonValue).GetMethod("Equals", new[] { typeof(object) }), 0).WriteState.Should().Be(NullabilityState.Nullable);
            var lessThan = typeof(BsonValue).GetMethod("op_LessThan", new[] { typeof(BsonValue), typeof(BsonValue) });
            Param(lessThan, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Param(lessThan, 1).WriteState.Should().Be(NullabilityState.Nullable);
        }
```
Add `using System.Linq;` and `using System.Reflection;` (already) as needed. The whole file stays inside `#if NET6_0_OR_GREATER`.

- [ ] **Step 5: Run to verify failure**

Run: `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableContractTests" 2>&1 | grep -E "Failed |Passed!|Failed!"`
Expected: the nullability-state tests FAIL (`Unknown`); `..._actually_return_null_for_null` PASSES (it pins existing behavior — that is intended; a test that passes now documents the fact the annotation must match).

- [ ] **Step 6: Annotate the six T1 files**

```bash
cd src/MongoDB.Bson/ObjectModel
python3 ../../../.superpowers/scratch/enable-nullable.py BsonValue.cs BsonType.cs BsonTypeExtensions.cs BsonBinarySubType.cs GuidRepresentation.cs BinaryVectorDataType.cs
cd ../../..
```
Run the audit (Step 2–3 of "The annotation audit") on `BsonValue.cs` (1642 lines: operators, `As*`/`To*` conversions, `Create`, `Compare*`, `Equals`, `IConvertible` explicit implementations, `Raw`, `Parse`-like helpers). Apply the decisions table. Specifics to check in the body before editing: `BsonValue.RawValue`/`Raw`-like properties (`object`), `ToString()`, `GetHashCode`, `IComparable.CompareTo(object)` (`object?`), `IConvertible` methods (`IFormatProvider?`, `ToType` returns `object`), `AsBsonArray/AsBsonDocument` etc. (non-null returns that throw on wrong type), `this[int]`/`this[string]` getters/setters (non-null; `BsonValue` base setters throw `NotSupportedException`).

The enums and `BsonType*` files only need the directive; `BsonTypeExtensions` may have `this BsonType`-style helpers with no reference parameters.

Build: `dotnet build src/MongoDB.Bson/MongoDB.Bson.csproj 2>&1 | grep -E "warning|error|Build succeeded" | sort -u`.
Expected after fixing: `Build succeeded.` with zero warnings across all four TFMs. Existing annotated subclasses (`BsonNull`, `ObjectId` is a struct) must not report `CS8765`; if `BsonNull`'s `CompareTo(BsonValue?)` now agrees with the base, no change is needed.

- [ ] **Step 7: Run the Bson suite**

Run: `caffeinate -ims dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 2>&1 | tail -3`
Expected: `Passed!` including the new `NullableContractTests` (all green), only the 1 pre-existing skip.

- [ ] **Step 8: Verify bytes, surface, checks**

```bash
BASE=$(git rev-parse HEAD)
.superpowers/scratch/verify-bytes.sh $BASE $(git diff --name-only -- src)
.superpowers/scratch/api-surface.sh $BASE
dotnet build CSharpDriver.sln 2>&1 | grep -E "Warning\(s\)|Error\(s\)|CS8"
.github/scripts/check-license-headers.sh && dotnet format CSharpDriver.sln --verify-no-changes && .github/scripts/check-nullable.sh --base main
```
Expected: `verify-bytes done` with no `CHANGED` lines; `api-surface.sh` prints nothing (anything printed is a non-annotation change: either revert it, or record a `Ruling:`); the solution build has `0 Warning(s)`/`0 Error(s)` (consumers are oblivious); the other checks exit 0.

- [ ] **Step 9: Commit**

```bash
git add src/MongoDB.Bson/ObjectModel tests/MongoDB.Bson.Tests/NullableContractTests.cs
git commit -m "CSHARP-0000: Annotate BsonValue and BSON enums for nullable reference types"
```

---

### Task 2: Leaf scalar value types

Mechanical but must be audited per file. **Files:** the 22 files listed under "T2 leaf scalars" in `src/MongoDB.Bson/ObjectModel/`. Test: `tests/MongoDB.Bson.Tests/NullableContractTests.cs`.

**Interfaces:**
- Consumes: annotated `BsonValue` (Task 1): `CompareTo(BsonValue?)`, `Equals(object?)`, `Equals(BsonValue?)`.
- Produces: annotated leaf types; `BsonBinaryData`, `BsonElement`, `BsonRegularExpression` string/byte[]/Regex members decided here and referenced by Tasks 4–6.

- [ ] **Step 1: Write failing contract tests for the decisions that are not mechanical**

Read the bodies first (`BsonBinaryData(byte[] bytes)`, `BsonString(string)`, `BsonRegularExpression(string pattern)`, `BsonJavaScript(string code)`, `BsonSymbol`, `BsonElement(string name, BsonValue value)` — each probably throws `ArgumentNullException`), then add one test per *distinct* rule (not per type), e.g.:

```csharp
        [Fact]
        public void BsonString_constructor_should_require_non_null_value()
        {
            var ctor = typeof(BsonString).GetConstructor(new[] { typeof(string) });
            Param(ctor, 0).WriteState.Should().Be(NullabilityState.NotNull);
            // and the behavior the annotation describes:
            var act = () => new BsonString(null);
            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void BsonElement_constructor_should_require_non_null_name_and_value() { /* same shape, 2 params */ }

        [Fact]
        public void BsonBinaryData_constructor_should_require_non_null_bytes() { /* same shape */ }
```
Replace the *expectation* with what the body actually does if it differs (body wins): if a constructor tolerates `null`, assert `Nullable` and `Should().NotThrow()` instead. Write one such pair for every distinct null-tolerant or null-returning public member you find (e.g. `BsonRegularExpression.Options`, `BsonJavaScriptWithScope.Scope`, `Decimal128`/`UInt128` have no reference parameters → no test).

- [ ] **Step 2: Run to verify the nullability-state assertions fail**

Run: `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableContractTests" 2>&1 | grep -E "Failed |Passed!|Failed!"`
Expected: new state assertions FAIL (`Unknown`), behavior assertions pass.

- [ ] **Step 3: Insert directives, audit, annotate**

```bash
cd src/MongoDB.Bson/ObjectModel
python3 ../../../.superpowers/scratch/enable-nullable.py BsonBoolean.cs BsonDateTime.cs BsonDecimal128.cs BsonDouble.cs BsonInt32.cs BsonInt64.cs BsonJavaScript.cs BsonJavaScriptWithScope.cs BsonMaxKey.cs BsonMinKey.cs BsonObjectId.cs BsonRegularExpression.cs BsonString.cs BsonSymbol.cs BsonTimestamp.cs BsonUndefined.cs BsonBinaryData.cs BinaryVector.cs BsonElement.cs Decimal128.cs UInt128.cs GuidConverter.cs
cd ../../..
```
Typical mechanical edits (apply only after reading the body): `operator ==/!=(T? lhs, T? rhs)`, `CompareTo(T? other)`, `CompareTo(BsonValue? other)`, `Equals(T? rhs)`, `Equals(object? obj)`, `IConvertible` explicit implementations `IFormatProvider? provider`, `ToString()` unchanged (non-null), `TryParse([NotNullWhen(true)] string? s, out T result)` (and `out T? result` only for reference-type `T`), `GetHashCode` unchanged. `Decimal128` and `UInt128` are structs with `Parse/TryParse/Equals(object?)/IConvertible/IFormattable.ToString(string? format, IFormatProvider? provider)`: follow BCL (`decimal`'s shape) for each. `BsonDateTime`/`BsonTimestamp` etc. have no references to audit beyond these.

- [ ] **Step 4: Build and run**

```bash
dotnet build src/MongoDB.Bson/MongoDB.Bson.csproj 2>&1 | grep -E "warning|error|Build succeeded" | sort -u
caffeinate -ims dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 2>&1 | tail -3
```
Expected: `Build succeeded.`, zero warnings on all four TFMs; suite `Passed!`.

- [ ] **Step 5: Verify bytes, surface, checks, commit**

Same as Task 1 Step 8 (use `BASE=$(git rev-parse HEAD)` before staging), then:
```bash
git add src/MongoDB.Bson/ObjectModel tests/MongoDB.Bson.Tests/NullableContractTests.cs
git commit -m "CSHARP-0000: Annotate BSON scalar value types for nullable reference types"
```

---

### Task 3: Interfaces and options

**Files:** `ObjectModel/IConvertibleToBsonDocument.cs`, `ICustomBsonTypeMapper.cs`, `BsonTypeMapperOptions.cs`. Test: `NullableContractTests.cs`.

**Interfaces:**
- Produces: `ICustomBsonTypeMapper.TryMapToBsonValue(object value, [NotNullWhen(true)] out BsonValue? bsonValue)` and `IConvertibleToBsonDocument.ToBsonDocument()` (returns non-null `BsonDocument`) — consumed by Task 6 (`BsonTypeMapper`).

- [ ] **Step 1: Write failing contract test**

```csharp
        [Fact]
        public void ICustomBsonTypeMapper_TryMapToBsonValue_should_have_NotNullWhen_true_on_out_parameter()
        {
            var method = typeof(ICustomBsonTypeMapper).GetMethod("TryMapToBsonValue");
            var parameter = method.GetParameters()[1];

            parameter.GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull();
            __context.Create(parameter).ReadState.Should().Be(NullabilityState.Nullable);
        }
```
(`Should().NotBeNull()` first, so a missing attribute is an assertion failure, not an NRE.) Run; expect FAIL.

- [ ] **Step 2: Annotate** (insert directives with the script; read each interface member; `TryMapToBsonValue(object value, ...)`: parameter non-null unless implementations in `BsonTypeMapper` accept `null` — check the single call site and its guard). Build + suite as in Task 2 Step 4 (zero warnings, `Passed!`), verify bytes/surface/checks, commit:

```bash
git commit -m "CSHARP-0000: Annotate BSON mapper interfaces and options for nullable reference types"
```
(with the explicit `git add` of the three files and the test file.)

---

### Task 4: `BsonDocument`, `BsonArray`, `BsonDocumentWrapper`

**Files:** `ObjectModel/BsonDocument.cs` (1120 lines), `BsonArray.cs` (721), `BsonDocumentWrapper.cs`. Test: `NullableContractTests.cs`.

**Interfaces:**
- Consumes: annotated `BsonValue`, `BsonElement` (Tasks 1–2).
- Produces: the container contracts in the decisions table; `Raw`/`Lazy`/`MaterializedOnDemand` subclasses (Task 5) override these, so their signatures must be final here.

- [ ] **Step 1: Write failing contract tests** (state assertion + behavior assertion for each row that applies)

```csharp
        [Fact]
        public void BsonDocument_Add_name_and_value_should_require_non_null()
        {
            var method = typeof(BsonDocument).GetMethod("Add", new[] { typeof(string), typeof(BsonValue) });
            Param(method, 0).WriteState.Should().Be(NullabilityState.NotNull);
            Param(method, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var act = () => new BsonDocument().Add("a", (BsonValue)null);
            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void BsonDocument_indexer_set_should_require_non_null_value()
        {
            var setter = typeof(BsonDocument).GetProperty("Item", new[] { typeof(string) }).SetMethod;
            Param(setter, 1).WriteState.Should().Be(NullabilityState.NotNull);
            var act = () => { new BsonDocument()["a"] = null; };
            act.Should().Throw<ArgumentNullException>();
        }

        [Fact]
        public void BsonDocument_TryGetValue_should_be_NotNullWhen_true_on_out_parameter()
        {
            var parameter = typeof(BsonDocument).GetMethod("TryGetValue").GetParameters()[1];
            parameter.GetCustomAttribute<NotNullWhenAttribute>().Should().NotBeNull();
            __context.Create(parameter).ReadState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonDocument_TryParse_should_accept_null_string()
        {
            var method = typeof(BsonDocument).GetMethod("TryParse");
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            BsonDocument.TryParse(null, out _).Should().BeFalse();
        }

        [Fact]
        public void BsonDocument_Parse_should_require_non_null_json()
        {
            Param(typeof(BsonDocument).GetMethod("Parse"), 0).WriteState.Should().Be(NullabilityState.NotNull);
        }

        [Fact]
        public void BsonArray_Add_should_require_non_null_value()
        {
            Param(typeof(BsonArray).GetMethod("Add", new[] { typeof(BsonValue) }), 0).WriteState.Should().Be(NullabilityState.NotNull);
            var act = () => new BsonArray().Add((BsonValue)null);
            act.Should().Throw<ArgumentNullException>();
        }
```
Before keeping each test, read the body of the member it names; flip the expectation where the body disagrees (body wins; Ruling in ledger). Run: expect the state assertions FAIL, behavior assertions pass.

- [ ] **Step 2: Insert directives and audit**

```bash
cd src/MongoDB.Bson/ObjectModel && python3 ../../../.superpowers/scratch/enable-nullable.py BsonDocument.cs BsonArray.cs BsonDocumentWrapper.cs && cd ../../..
grep -nE "== null|!= null|is null|\?\?|return null|= null|default\(" src/MongoDB.Bson/ObjectModel/BsonDocument.cs | head -80
```
Annotate every public/protected member: non-null by default; the exceptions are `TryGetValue/TryGetElement` (`[NotNullWhen(true)] out`, plus the `BsonElement` out is a struct → no attribute), `TryParse`, `GetValue(name, defaultValue)` (read the body: it returns `defaultValue` unchanged → if callers pass `null` deliberately make the parameter `BsonValue?` **and** the return `BsonValue?`; otherwise non-null; record the Ruling), `ToBsonDocument(...)` conversions, `Equals(BsonDocument? obj)`, `Equals(object? obj)`, `CompareTo(BsonValue? other)`, `ContainsValue(BsonValue)` (check), `Merge(BsonDocument)` (check guard), `AddRange(...)` overloads (guards), `IEnumerable<BsonElement> Elements` etc. (non-null). `BsonDocumentWrapper`: constructor `(object wrapped, IBsonSerializer serializer)` — read guards; `Create<TNominalType>(object wrapped)`: `object?`/`null` handling per body; `CreateMultiple` return types.

- [ ] **Step 3: Build and run** (Task 2 Step 4 commands). Expected: zero warnings; contract tests and suite `Passed!`.

- [ ] **Step 4: Verify bytes/surface/checks and commit**

```bash
git commit -m "CSHARP-0000: Annotate BsonDocument, BsonArray and BsonDocumentWrapper for nullable reference types"
```

---

### Task 5: Raw, lazy and materialized-on-demand documents/arrays

**Files:** `RawBsonDocument.cs, RawBsonArray.cs, LazyBsonDocument.cs, LazyBsonArray.cs, MaterializedOnDemandBsonDocument.cs, MaterializedOnDemandBsonArray.cs`. Test: `NullableContractTests.cs`.

**Interfaces:**
- Consumes: Task 4 container signatures (all overridden here; any `CS8765`/`CS8767`/`CS8610` mismatch is a bug in *this* task's annotation or in Task 4's — fix the root cause, record a Ruling if Task 4's signature changes).
- Produces: nothing later tasks depend on.

- [ ] **Step 1: Write the failing contract test** for the members whose contract differs from the container base (e.g. `RawBsonDocument(byte[] bytes)` guard, `IByteBuffer slice` ctor guard, `LazyBsonDocument`'s buffer parameter, `Dispose` patterns) — one state+behavior pair per distinct rule, as in Task 2. Run; expect FAIL on the state assertions.

- [ ] **Step 2: Insert directives, audit, annotate.** Override signatures must match the annotated base exactly (the compiler checks). Fields like `_slice`/`_materializedDocument` that are set lazily: use `T?` where they are legitimately null before materialization; do **not** silence `CS8618` with `null!` — either mark the field nullable and check at use sites, or (if an invariant truly holds) `!` with an `// invariant:` comment.

- [ ] **Step 3: Build and run** (zero warnings on four TFMs; suite `Passed!`), verify bytes/surface/checks, commit:

```bash
git commit -m "CSHARP-0000: Annotate raw, lazy and on-demand BSON documents and arrays for nullable reference types"
```

---

### Task 6: `BsonTypeMapper`, root files and exceptions

**Files:** `ObjectModel/BsonTypeMapper.cs`; root `BsonConstants.cs, BsonDefaults.cs, BsonDefaultsRegistry.cs, BsonExtensionMethods.cs, BsonUtils.cs, HexUtils.cs, IBsonDefaults.cs, PowerOf2.cs, PreserveAttribute.cs, TargetFramework.cs`; `Exceptions/BsonException.cs, BsonInternalException.cs, BsonSerializationException.cs, DuplicateBsonMemberMapAttributeException.cs, TruncationException.cs`. Test: `NullableContractTests.cs`.

**Interfaces:**
- Consumes: `ICustomBsonTypeMapper` (Task 3), `BsonValue`/containers.
- Produces: `BsonTypeMapper.TryMapToBsonValue(object value, [NotNullWhen(true)] out BsonValue? bsonValue)`, `MapToBsonValue(object? value)` returns non-null, `TryMapToDotNetValue(BsonValue value, [NotNullWhen(true)] out object? dotNetValue)` (or `[MaybeNullWhen(false)]`/`out object?` if `null` is a valid mapped value — **decide from the body**: `BsonNull` maps to `null`, so `TryMapToDotNetValue` returns `true` with a `null` `dotNetValue`; therefore it must be `out object?` with **no** `NotNullWhen`), `BsonExtensionMethods.ToBson(...)`/`ToJson(...)`/`ToBsonDocument(...)` conventions, `BsonUtils` helpers.

- [ ] **Step 1: Write failing contract tests**

```csharp
        [Fact]
        public void BsonTypeMapper_TryMapToDotNetValue_should_allow_null_value_with_true_result()
        {
            var parameter = typeof(BsonTypeMapper).GetMethod("TryMapToDotNetValue").GetParameters()[1];
            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);   // out object?
            BsonTypeMapper.TryMapToDotNetValue(BsonNull.Value, out var value).Should().BeTrue();
            value.Should().BeNull();                                                         // why NotNullWhen would be wrong
        }

        [Fact]
        public void BsonTypeMapper_MapToBsonValue_should_accept_null_and_return_non_null()
        {
            var method = typeof(BsonTypeMapper).GetMethods().First(m => m.Name == "MapToBsonValue" && m.GetParameters().Length == 1);
            Param(method, 0).WriteState.Should().Be(NullabilityState.Nullable);
            Return(method).ReadState.Should().Be(NullabilityState.NotNull);
        }
```
Keep only assertions the bodies support (verify `MapToBsonValue(null)` behavior first; flip otherwise). Run; expect FAIL.

- [ ] **Step 2: Insert directives, audit, annotate.** `BsonConstants`, `PowerOf2`, `PreserveAttribute`, `TargetFramework`, `HexUtils` need little. For `BsonDefaults`/`BsonDefaultsRegistry` check static fields initialized lazily (`T?` + guards vs. `CS8618`). Exceptions: constructors `(string message)`, `(string message, Exception innerException)` → `Exception? innerException` (BCL: `Exception(string? message, Exception? innerException)`), `string? message` per BCL for `BsonException`; serialization-info constructors are gone or `[Obsolete]`; check. `BsonSerializationException` / `DuplicateBsonMemberMapAttributeException` — match the body's guards.

- [ ] **Step 3: Build and run** (zero warnings; suite `Passed!`), verify bytes/surface/checks.

- [ ] **Step 4: Commit**

```bash
git commit -m "CSHARP-0000: Annotate BsonTypeMapper, Bson root files and exceptions for nullable reference types"
```

---

### Task 7: Record the decisions; verify the sub-pass

**Files:**
- Modify: `src/MongoDB.Bson/AGENTS.md` (add a "Nullable annotations" section near the top)
- Modify: `AGENTS.md` (root) — one sentence in the "Nullable reference types" section: progress and where per-area decisions live.

- [ ] **Step 1: Write the decisions section**

Add to `src/MongoDB.Bson/AGENTS.md` after the intro list, with the final decisions (edit the table below to match every `Ruling:` recorded in the ledger before committing):

```markdown
## Nullable annotations

Annotated (Pass 1a): `ObjectModel/`, `Exceptions/`, and the root files. Not yet: `IO/`, `Serialization/`.

- Implicit conversions from reference types (`string`, `byte[]`, `Regex`) return `BsonValue?`: `null` in, `null` out. Explicit conversions to those types accept and return `null`. Explicit conversions to value types require a non-null `BsonValue`.
- `BsonDocument`/`BsonArray` reject `null` values and names (`ArgumentNullException`); their `Try*` methods use `[NotNullWhen(true)] out`.
- `BsonTypeMapper.TryMapToDotNetValue` returns `true` with a `null` result for `BsonNull`, so its `out` is `object?` with no `NotNullWhen`.
- `Equals(object?)`, `CompareTo(T?)`, `==`/`!=` and relational operators accept `null` operands.
- (add any further `Ruling:` outcomes from the ledger here)
```
Root `AGENTS.md`: append to the "Nullable reference types" section: `Per-area decisions are recorded in each area's AGENTS.md (see src/MongoDB.Bson/AGENTS.md).`

- [ ] **Step 2: Whole-sub-pass verification**

```bash
caffeinate -ims dotnet build CSharpDriver.sln 2>&1 | grep -E "Warning\(s\)|Error\(s\)|CS8|CS0436|CS0433"
dotnet format CSharpDriver.sln --verify-no-changes && echo FORMAT-OK
.github/scripts/check-license-headers.sh && .github/scripts/test-check-nullable.sh | tail -1 && .github/scripts/check-nullable.sh --base main
caffeinate -ims dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 2>&1 | tail -3
caffeinate -ims dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~Linq3Implementation.Translators&FullyQualifiedName~Filter" 2>&1 | tail -3
echo "annotated: $(grep -rlE '^#nullable enable' src --include='*.cs' | wc -l) / $(find src -name '*.cs' -not -path '*/obj/*' | wc -l)"
for d in ObjectModel Exceptions; do printf "%s unannotated: " $d; comm -23 <(ls src/MongoDB.Bson/$d/*.cs | sort) <(grep -rlE '^#nullable enable' src/MongoDB.Bson/$d | sort) | wc -l; done
comm -23 <(ls src/MongoDB.Bson/*.cs | sort) <(grep -lE '^#nullable enable' src/MongoDB.Bson/*.cs | sort) | wc -l
```
Expected: build `0 Warning(s)`/`0 Error(s)` with no `CS8`/`CS0436`/`CS0433`; format OK; the nullable guard passes and reports **58** annotated files (the 58 files of the three folders; `BsonNull` and `ObjectId` are among them); the three `unannotated` counts are `0`; the Bson suite and the sampled Driver suite `Passed!`.

- [ ] **Step 3: Commit**

```bash
git add src/MongoDB.Bson/AGENTS.md AGENTS.md
git commit -m "CSHARP-0000: Document BSON object model nullable decisions"
```

- [ ] **Step 4: Run the area reviewers**

Run `/review-areas` on the branch (at minimum `bson-reviewer`, `api-stability-reviewer`, `async-reviewer`), grade findings, fix Critical/Important with a failing test first, ledger the rest. Then report: 58 files annotated, Rulings made, deferred minors, and the signature-level list for the 4.0 release notes (every annotation that tightens or loosens a consumer-visible contract: the `BsonValue?`-returning conversions are the main one).

---

## What comes next

Sub-pass 1b (`IO/`, 71 files), 1c (`Serialization/Serializers`, `Options`, `IdGenerators`), 1d (`BsonClassMap`, member maps, conventions, attributes, registry/providers), then the `MongoDB.Driver` areas — each gets its own plan from the Pass 0 playbook, informed by the decisions recorded in `src/MongoDB.Bson/AGENTS.md`.
