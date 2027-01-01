# Nullable Reference Types — Pass 0 (Infrastructure + Pilot) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Put in place everything needed to annotate the driver incrementally (polyfills, regression guard, conventions) and prove it end to end on two pilot files in `MongoDB.Bson`.

**Architecture:** Per-file opt-in. Projects keep nullable off; a file opts in with `#nullable enable` after its license header. `net472` lacks the BCL nullable attributes, so an internal `NullableAttributes.cs` polyfill is linked from `MongoDB.Shared`. A bash guard (modelled on `.github/scripts/check-license-headers.sh`) prevents regressions in CI.

**Tech Stack:** C# 14, .NET SDK 11.0, targets `net472;net6.0;net8.0;net10.0`, xUnit + FluentAssertions, bash/awk, GitHub Actions.

**Spec:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md` (uncommitted by request; do not commit it).

**Scope of this plan:** Pass 0 only. Passes 1–3 (public surface, trace inward, flip) are too large and too dependent on what Pass 0/1 teach us to detail up front; each area of Pass 1 gets its own plan written from the playbook at the end of this document.

## Global Constraints

- Targets: `net472`, `net6.0`, `net8.0`, `net10.0`; `LangVersion` 14.0; `TreatWarningsAsErrors=true` (`src/Directory.Build.props`).
- Every `.cs` file starts with the license banner in `.github/license-header.txt` (enforced by `.github/scripts/check-license-headers.sh`).
- Preserve file BOMs and LF line endings (`.editorconfig`: `[*.cs] end_of_line = lf`). Never rewrite a whole file; edit in place.
- `dotnet format CSharpDriver.sln --verify-no-changes` must stay clean (CI `format.yml`).
- Polyfill attribute types are `internal` — nothing in the public API may change because of Pass 0 except nullable annotations on the two pilot files.
- Test projects stay nullable-disabled.
- Commit subjects: `CSHARP-XXXX: Description`. `XXXX` is the Jira key — **ask the user for it once at the start of execution**; branch name = the key. Never commit on `main`. Never commit anything under `docs/superpowers/` (spec and plan stay local).
- Small follow-up fixes amend the prior commit rather than adding new ones.
- Long test runs: wrap with `caffeinate -ims`.

## Review Focus

1. **BOM/line-ending damage when inserting `#nullable enable`** — a BOM-bearing file silently losing its BOM; pinned by Task 2 byte checks and `git diff --stat` showing only the intended lines.
2. **Duplicate polyfill types across assemblies** (`MongoDB.Bson` grants `InternalsVisibleTo("MongoDB.Driver")`, so Driver could see Bson's internal attributes *and* its own → CS0436 as error) — pinned by Task 1 full-solution build on `net472` and `net10.0`.
3. **Guard false positives**: `!=`, logical-not `!x`, `"Hello!"` inside strings, `!` inside `//` comments must NOT be flagged — pinned by Task 3 test cases.
4. **Guard ratchet vs. file deletion/rename**: a deleted annotated file must not fail the guard; a file that loses the directive must — pinned by Task 3 test cases.
5. **Attribute actually reaches the compiled API on every TFM** (`[NotNullWhen(true)]` on `ObjectId.TryParse` present on net472 via polyfill and on net6+ via BCL) — pinned by Task 2 reflection test (net6+) and the net472 build.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/MongoDB.Shared/NullableAttributes.cs` (create) | `internal` polyfills for `System.Diagnostics.CodeAnalysis` nullable attributes, compiled only when `NET` is not defined |
| `src/MongoDB.Bson/MongoDB.Bson.csproj` (modify) | link the polyfill into Bson (Driver sees it via `InternalsVisibleTo`) |
| `src/MongoDB.Driver.Encryption/MongoDB.Driver.Encryption.csproj`, `src/MongoDB.Driver.Authentication.AWS/MongoDB.Driver.Authentication.AWS.csproj` (modify, if needed) | link the polyfill where no `InternalsVisibleTo` from Bson exists |
| `src/MongoDB.Bson/ObjectModel/BsonNull.cs`, `ObjectId.cs` (modify) | pilot annotations |
| `tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs` (create) | reflection test that pilot annotations are emitted |
| `.github/scripts/check-nullable.sh` (create) | regression guard |
| `.github/scripts/test-check-nullable.sh` (create) | tests for the guard |
| `.github/workflows/format.yml` (modify) | run guard + its tests in CI |
| `AGENTS.md` (modify) | annotation conventions |

---

### Task 1: Nullable-attribute polyfills

**Files:**
- Create: `src/MongoDB.Shared/NullableAttributes.cs`
- Modify: `src/MongoDB.Bson/MongoDB.Bson.csproj:19-23` (the `Compile Include` ItemGroup)
- Modify (only if Step 5 shows it is needed): Encryption and AWS csproj files

**Interfaces:**
- Produces: `internal` attribute types in namespace `System.Diagnostics.CodeAnalysis` on non-`NET` targets: `AllowNullAttribute`, `DisallowNullAttribute`, `MaybeNullAttribute`, `NotNullAttribute`, `MaybeNullWhenAttribute(bool)`, `NotNullWhenAttribute(bool)`, `NotNullIfNotNullAttribute(string)`, `DoesNotReturnAttribute`, `DoesNotReturnIfAttribute(bool)`, `MemberNotNullAttribute(params string[])`, `MemberNotNullWhenAttribute(bool, params string[])`. Later tasks and all of Pass 1 use these by name.

- [ ] **Step 1: Create the branch**

```bash
git checkout -b CSHARP-XXXX main   # replace XXXX with the Jira key supplied by the user
git branch --show-current
```
Expected: prints the new branch name.

- [ ] **Step 2: Write the polyfill file**

Create `src/MongoDB.Shared/NullableAttributes.cs`. The first 14 lines must be exactly `.github/license-header.txt` (run `cat .github/license-header.txt` and paste it), followed by a blank line and:

```csharp
#if !NET

namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property, Inherited = false)]
    internal sealed class AllowNullAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property, Inherited = false)]
    internal sealed class DisallowNullAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.ReturnValue, Inherited = false)]
    internal sealed class MaybeNullAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.ReturnValue, Inherited = false)]
    internal sealed class NotNullAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class MaybeNullWhenAttribute : Attribute
    {
        public MaybeNullWhenAttribute(bool returnValue) { ReturnValue = returnValue; }
        public bool ReturnValue { get; }
    }

    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class NotNullWhenAttribute : Attribute
    {
        public NotNullWhenAttribute(bool returnValue) { ReturnValue = returnValue; }
        public bool ReturnValue { get; }
    }

    [AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.ReturnValue, AllowMultiple = true, Inherited = false)]
    internal sealed class NotNullIfNotNullAttribute : Attribute
    {
        public NotNullIfNotNullAttribute(string parameterName) { ParameterName = parameterName; }
        public string ParameterName { get; }
    }

    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    internal sealed class DoesNotReturnAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Parameter, Inherited = false)]
    internal sealed class DoesNotReturnIfAttribute : Attribute
    {
        public DoesNotReturnIfAttribute(bool parameterValue) { ParameterValue = parameterValue; }
        public bool ParameterValue { get; }
    }

    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, AllowMultiple = true, Inherited = false)]
    internal sealed class MemberNotNullAttribute : Attribute
    {
        public MemberNotNullAttribute(string member) { Members = new[] { member }; }
        public MemberNotNullAttribute(params string[] members) { Members = members; }
        public string[] Members { get; }
    }

    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, AllowMultiple = true, Inherited = false)]
    internal sealed class MemberNotNullWhenAttribute : Attribute
    {
        public MemberNotNullWhenAttribute(bool returnValue, string member) { ReturnValue = returnValue; Members = new[] { member }; }
        public MemberNotNullWhenAttribute(bool returnValue, params string[] members) { ReturnValue = returnValue; Members = members; }
        public bool ReturnValue { get; }
        public string[] Members { get; }
    }
}

#endif
```

- [ ] **Step 3: Link it into `MongoDB.Bson`**

In `src/MongoDB.Bson/MongoDB.Bson.csproj`, inside the existing `<ItemGroup>` with the three Shared `Compile Include` lines, add:

```xml
    <Compile Include="..\MongoDB.Shared\NullableAttributes.cs" Link="Shared\NullableAttributes.cs" />
```

- [ ] **Step 4: Build Bson on every target, expecting zero warnings**

Run: `dotnet build src/MongoDB.Bson/MongoDB.Bson.csproj 2>&1 | tail -15`
Expected: `Build succeeded.`, `0 Warning(s)`, `0 Error(s)`, all four target frameworks built (`net472`, `net6.0`, `net8.0`, `net10.0`).

- [ ] **Step 5: Build everything and check for duplicate-type diagnostics**

Run: `dotnet build CSharpDriver.sln 2>&1 | grep -E "CS0436|CS0433|error|Build succeeded|Warning\(s\)" | sort -u`
Expected: `Build succeeded.`, `0 Warning(s)`, no `CS0436`/`CS0433`.

- If `CS0436` appears in `MongoDB.Driver` (it sees Bson's internal types through `InternalsVisibleTo`): the file is being compiled into Driver as well as Bson. Find the extra link and remove it; do not suppress the warning with `NoWarn`. The existing csproj comment ("accessed indirectly through MongoDB.Bson, otherwise there will be a double definition") is the precedent: Driver relies on Bson's copy.
- If Encryption or AWS later (Task 2 onward, or Pass 1) fail with `CS0246: NotNullWhenAttribute` on `net472` because neither Bson nor Driver grants them `InternalsVisibleTo`, add the same `<Compile Include="..\MongoDB.Shared\NullableAttributes.cs" Link="Shared\NullableAttributes.cs" />` line to that project's csproj and rebuild. Record in the commit message which projects needed it. (Neither needs it in Pass 0, since no file in them is annotated yet — do not add speculatively.)

- [ ] **Step 6: License-header check**

Run: `.github/scripts/check-license-headers.sh`
Expected: exit 0, no findings.

- [ ] **Step 7: Format check**

Run: `dotnet format src/MongoDB.Bson/MongoDB.Bson.csproj --verify-no-changes`
Expected: exit 0.

- [ ] **Step 8: Commit**

```bash
git add src/MongoDB.Shared/NullableAttributes.cs src/MongoDB.Bson/MongoDB.Bson.csproj
git commit -m "CSHARP-XXXX: Add nullable attribute polyfills for net472"
```

---

### Task 2: Pilot annotations in `MongoDB.Bson`

Two files that exercise the machinery: `BsonNull.cs` (`==`/`!=` operators, `Equals`, `CompareTo`, interface implementations — BCL-driven `T?`) and `ObjectId.cs` (a `Try*` method that needs `[NotNullWhen]`, `IConvertible` explicit implementations).

**Files:**
- Modify: `src/MongoDB.Bson/ObjectModel/BsonNull.cs`
- Modify: `src/MongoDB.Bson/ObjectModel/ObjectId.cs`
- Create: `tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs`

**Interfaces:**
- Consumes: the attribute names from Task 1 (`NotNullWhen`).
- Produces: nothing later tasks depend on; this is the worked example referenced by the `AGENTS.md` conventions in Task 4.

- [ ] **Step 1: Record BOM state of both pilot files**

```bash
for f in src/MongoDB.Bson/ObjectModel/BsonNull.cs src/MongoDB.Bson/ObjectModel/ObjectId.cs; do printf "%s: " "$f"; head -c3 "$f" | xxd -p; done
```
Expected: prints the first three bytes of each (`2f2a20` = no BOM, `efbbbf` = BOM). Note both values.

- [ ] **Step 2: Write the failing reflection test**

Create `tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs` (license banner first, as in Task 1 Step 2):

```csharp
#if NET6_0_OR_GREATER
using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using FluentAssertions;
using MongoDB.Bson;
using Xunit;

namespace MongoDB.Bson.Tests
{
    // Pilot check for the nullable rollout: annotations written in the library must be visible
    // to consumers through reflection (NullabilityInfoContext is not available on net472).
    public class NullableAnnotationPilotTests
    {
        private static readonly NullabilityInfoContext __context = new NullabilityInfoContext();

        [Fact]
        public void BsonNull_Equals_object_parameter_should_be_nullable()
        {
            var method = typeof(BsonNull).GetMethod("Equals", new[] { typeof(object) });

            var info = __context.Create(method.GetParameters()[0]);

            info.WriteState.Should().Be(NullabilityState.Nullable);
        }

        [Fact]
        public void BsonNull_equality_operator_parameters_should_be_nullable()
        {
            var method = typeof(BsonNull).GetMethod("op_Equality", new[] { typeof(BsonNull), typeof(BsonNull) });

            foreach (var parameter in method.GetParameters())
            {
                __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            }
        }

        [Fact]
        public void ObjectId_TryParse_string_parameter_should_be_nullable_and_NotNullWhen_true()
        {
            var method = typeof(ObjectId).GetMethod("TryParse", new[] { typeof(string), typeof(ObjectId).MakeByRefType() });
            var parameter = method.GetParameters()[0];

            __context.Create(parameter).WriteState.Should().Be(NullabilityState.Nullable);
            parameter.GetCustomAttribute<NotNullWhenAttribute>().ReturnValue.Should().BeTrue();
        }
    }
}
#endif
```

- [ ] **Step 3: Run the tests to verify they fail**

Run: `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableAnnotationPilotTests" 2>&1 | tail -20`
Expected: 3 tests FAIL (state is `Unknown`/oblivious, and `GetCustomAttribute<NotNullWhenAttribute>()` returns null → NullReferenceException).

- [ ] **Step 4: Annotate `BsonNull.cs`**

Insert `#nullable enable` + blank line between the license banner (ends ` */` on line 14, blank line 15) and `using System;`, i.e. the file becomes:

```csharp
 */

#nullable enable

using System;
using MongoDB.Shared;
```

Then change exactly these signatures (BCL precedent: `IComparable<T>.CompareTo(T? other)`, `IEquatable<T>.Equals(T? other)`, `object.Equals(object? obj)`; the existing bodies already handle `null`, which is why `?` is correct):

```csharp
public static bool operator !=(BsonNull? lhs, BsonNull? rhs)
public static bool operator ==(BsonNull? lhs, BsonNull? rhs)
public int CompareTo(BsonNull? other)
public override int CompareTo(BsonValue? other)
public bool Equals(BsonNull? rhs)
public override bool Equals(object? obj)
```

Build: `dotnet build src/MongoDB.Bson/MongoDB.Bson.csproj -f net10.0 2>&1 | grep -E "warning|error" | sort -u`
If `CS8602` is reported at `lhs.Equals(rhs)` or `rhs.GetType()` (flow analysis not narrowing through `object.ReferenceEquals(x, null)`), change that null check to `lhs is null` / `rhs is null` — same behavior, and no `!` is needed. Do not use `!`.

- [ ] **Step 5: Annotate `ObjectId.cs`**

Insert `#nullable enable` + blank line before the first `using` (same placement as Step 4). Then build and work through every warning with the conventions in the spec. Decisions already made (verify each against the actual body before editing — the guard clause wins):

- `TryParse(string s, out ObjectId objectId)` → `TryParse([NotNullWhen(true)] string? s, out ObjectId objectId)` (BCL precedent: `Guid.TryParse`). Add `using System.Diagnostics.CodeAnalysis;`.
- `Parse(string s)` and `ObjectId(string value)` stay non-nullable *only if* their bodies throw `ArgumentNullException` for `null`; if either accepts `null` silently, annotate `string?` and note it in the commit message.
- `ObjectId(byte[] bytes)` — same rule.
- `Equals(object obj)` → `Equals(object? obj)`.
- `IConvertible` explicit implementations: match the BCL's annotations (`IFormatProvider? provider`, `string ToString(IFormatProvider? provider)`, `object ToType(Type conversionType, IFormatProvider? provider)`); the compiler reports mismatches as `CS8767`/`CS8769`.
- Any `!` you are tempted to add: don't, unless an invariant makes it unavoidable, and then it needs a `// invariant: ...` comment on the same line.

Run: `dotnet build src/MongoDB.Bson/MongoDB.Bson.csproj 2>&1 | grep -E "warning|error|Build succeeded" | sort -u`
Expected: `Build succeeded.` with no warnings on all four TFMs (net472 proves the Task 1 polyfill resolves `NotNullWhen`).

- [ ] **Step 6: Run the pilot tests and the existing tests for both types**

Run: `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableAnnotationPilotTests|FullyQualifiedName~ObjectId|FullyQualifiedName~BsonNull" 2>&1 | tail -15`
Expected: all pass (the 3 new tests plus existing `ObjectId*`/`BsonNull*` tests).

- [ ] **Step 7: Verify BOMs and that the diff is only what was intended**

```bash
for f in src/MongoDB.Bson/ObjectModel/BsonNull.cs src/MongoDB.Bson/ObjectModel/ObjectId.cs; do printf "%s: " "$f"; head -c3 "$f" | xxd -p; done
git diff --stat
git diff src/MongoDB.Bson/ObjectModel | grep -c $'\r'
```
Expected: first-three-bytes identical to Step 1; diffstat touches only the two pilot files; CR count `0`.

- [ ] **Step 8: Run the repo checks and commit**

```bash
.github/scripts/check-license-headers.sh && dotnet format CSharpDriver.sln --verify-no-changes
git add src/MongoDB.Bson/ObjectModel/BsonNull.cs src/MongoDB.Bson/ObjectModel/ObjectId.cs tests/MongoDB.Bson.Tests/NullableAnnotationPilotTests.cs
git commit -m "CSHARP-XXXX: Annotate BsonNull and ObjectId for nullable reference types (pilot)"
```
Expected: both checks exit 0.

---

### Task 3: Regression guard script

**Files:**
- Create: `.github/scripts/check-nullable.sh`
- Create: `.github/scripts/test-check-nullable.sh`
- Modify: `.github/workflows/format.yml` (append a job)

**Interfaces:**
- Produces: `check-nullable.sh [--base <git-ref>]` — exit 0 clean, 1 findings, 2 usage/environment error. Prints one `path:line: message` finding per line, then a summary. Rules, applied to files under `src/` containing a line that is exactly `#nullable enable`:
  1. (with `--base`) every file annotated in `<git-ref>` that still exists must still contain the directive;
  2. every null-forgiving `!` in an annotated file must have a non-empty trailing `//` comment on the same line.

- [ ] **Step 1: Write the failing guard tests**

Create `.github/scripts/test-check-nullable.sh` and `chmod +x` it:

```bash
#!/usr/bin/env bash
# Tests for check-nullable.sh. Builds a throwaway git repo per case.
#
#     .github/scripts/test-check-nullable.sh

set -uo pipefail
export LC_ALL=C

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
guard=$here/check-nullable.sh
failures=0

new_repo() {
    repo=$(mktemp -d)
    mkdir -p "$repo/.github/scripts" "$repo/src/P"
    cp "$guard" "$repo/.github/scripts/check-nullable.sh"
    git -C "$repo" init -q
    git -C "$repo" config user.email t@example.com
    git -C "$repo" config user.name t
}

# expect <name> <expected-exit> [guard args...]   (runs in $repo)
expect() {
    local name=$1 want=$2; shift 2
    local out got
    out=$("$repo/.github/scripts/check-nullable.sh" "$@" 2>&1); got=$?
    if [[ $got -ne $want ]]; then
        echo "FAIL: $name (exit $got, wanted $want)"; echo "$out" | sed 's/^/    /'
        failures=$((failures + 1))
    else
        echo "ok:   $name"
    fi
}

write() { printf '%s\n' "$2" > "$repo/src/P/$1"; }

# 1. annotated file without '!' passes
new_repo
write A.cs $'#nullable enable\nclass A { string? S; }'
expect "clean annotated file" 0

# 2. unjustified '!' fails
new_repo
write A.cs $'#nullable enable\nclass A { void M(string? s) { s!.ToString(); } }'
expect "unjustified null-forgiving" 1

# 3. justified '!' passes
new_repo
write A.cs $'#nullable enable\nclass A { void M(string? s) { s!.ToString(); // invariant: set in ctor\n} }'
expect "justified null-forgiving" 0

# 4. != , logical not, '!' in strings and comments are not null-forgiving
new_repo
write A.cs $'#nullable enable\nclass A { bool M(object a, object b, bool f) { var s = "Hello!"; // wow!\nreturn a != b || !f || a!=b; } }'
expect "no false positives" 0

# 5. '!' in a file that is not annotated is ignored (opt-in only)
new_repo
write A.cs $'class A { void M(string s) { s!.ToString(); } }'
expect "unannotated file ignored" 0

# 6. ratchet: losing the directive fails
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
write A.cs $'class A { }'
expect "lost directive" 1 --base HEAD

# 7. ratchet: deleted annotated file passes
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
rm "$repo/src/P/A.cs"
expect "deleted file" 0 --base HEAD

# 8. ratchet: still-annotated file passes
new_repo
write A.cs $'#nullable enable\nclass A { }'
git -C "$repo" add -A && git -C "$repo" commit -qm base
write A.cs $'#nullable enable\nclass A { int X; }'
expect "still annotated" 0 --base HEAD

if [[ $failures -ne 0 ]]; then echo "$failures case(s) failed"; exit 1; fi
echo "all cases passed"
```

- [ ] **Step 2: Run to verify it fails**

Run: `chmod +x .github/scripts/test-check-nullable.sh && .github/scripts/test-check-nullable.sh`
Expected: fails — `cp` cannot find `check-nullable.sh` (script not written yet).

- [ ] **Step 3: Write the guard**

Create `.github/scripts/check-nullable.sh` and `chmod +x` it:

```bash
#!/usr/bin/env bash
# Guard for the incremental nullable-reference-types rollout.
#
# A source file opts in with a line that is exactly "#nullable enable". For every such
# file under src/:
#   1. (with --base) a file that was annotated in <ref> must still be annotated;
#   2. every null-forgiving '!' must carry a trailing // comment stating the invariant.
#
# Known limits: the '!' scan is line-based, so '//' inside a string literal or a '!' inside a
# multi-line /* */ comment can give a false result. Fix the code or reword rather than
# loosening the check.
#
#     .github/scripts/check-nullable.sh [--base origin/main]

set -uo pipefail
export LC_ALL=C

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)
cd "$root" || exit 2

base=""
while [[ $# -gt 0 ]]; do
    case $1 in
        --base) base=${2:-}; [[ -n $base ]] || { echo "error: --base needs a ref"; exit 2; }; shift 2 ;;
        *) echo "usage: $0 [--base <git-ref>]"; exit 2 ;;
    esac
done

directive='^#nullable enable[[:space:]]*$'
findings=$(mktemp) || exit 2
trap 'rm -f "$findings"' EXIT

# Rule 1: the ratchet.
if [[ -n $base ]]; then
    while IFS= read -r entry; do
        file=${entry#"$base":}
        [[ -f $file ]] || continue   # deleted or renamed away
        grep -qE "$directive" "$file" ||
            echo "$file:1: lost '#nullable enable' (annotated in $base)" >> "$findings"
    done < <(git grep -lE "$directive" "$base" -- src 2>/dev/null)
fi

# Rule 2: justified null-forgiving operators.
annotated=$(grep -rlE --include='*.cs' "$directive" src 2>/dev/null | grep -vE '/(obj|bin)/' || true)
count=0
if [[ -n $annotated ]]; then
    count=$(printf '%s\n' "$annotated" | wc -l | tr -d ' ')
    printf '%s\n' "$annotated" | tr '\n' '\0' | xargs -0 awk '
        {
            code = $0; comment = ""
            i = index($0, "//")
            if (i > 0) { code = substr($0, 1, i - 1); comment = substr($0, i + 2) }
            gsub(/"[^"]*"/, "\"\"", code)
            if (code ~ /[]A-Za-z0-9_)]![.;,)\]]/ || code ~ /[]A-Za-z0-9_)]![[:space:]]*$/) {
                if (comment ~ /^[[:space:]/]*$/)
                    printf "%s:%d: null-forgiving \"!\" needs a // comment stating the invariant\n", FILENAME, FNR
            }
        }' >> "$findings"
fi

if [[ -s $findings ]]; then
    sort -u "$findings"
    echo "error: nullable guard found $(sort -u "$findings" | wc -l | tr -d ' ') problem(s)"
    exit 1
fi
echo "nullable guard: $count annotated file(s), no problems"
```

- [ ] **Step 4: Run the guard tests**

Run: `.github/scripts/test-check-nullable.sh`
Expected: 8 `ok:` lines and `all cases passed`. If case 4 fails, fix the awk regexes (BSD awk on macOS and gawk/mawk on the CI runner must both pass — if you have another awk available, run the test with it too).

- [ ] **Step 5: Run the guard on the real tree**

Run: `.github/scripts/check-nullable.sh --base main`
Expected: `nullable guard: 2 annotated file(s), no problems`, exit 0 (the two pilot files from Task 2).

- [ ] **Step 6: Add the CI job**

In `.github/workflows/format.yml`, append under `jobs:` (same indentation as `license-headers`; copy the pinned `actions/checkout` SHA used there):

```yaml
  # Opt-in nullable rollout: annotated files must stay annotated and '!' must be justified.
  nullable-guard:
    name: nullable guard
    runs-on: ubuntu-latest
    timeout-minutes: 5
    steps:
      - uses: actions/checkout@11d5960a326750d5838078e36cf38b85af677262 # v4
        with:
          fetch-depth: 0
          persist-credentials: false

      - name: Test the guard
        run: .github/scripts/test-check-nullable.sh

      - name: Verify nullable annotations
        run: .github/scripts/check-nullable.sh --base "origin/${{ github.base_ref }}"
```

- [ ] **Step 7: Commit**

```bash
git add .github/scripts/check-nullable.sh .github/scripts/test-check-nullable.sh .github/workflows/format.yml
git commit -m "CSHARP-XXXX: Add CI guard for incremental nullable annotation"
```

---

### Task 4: Conventions in AGENTS.md and whole-pass verification

**Files:**
- Modify: `AGENTS.md` (repo root, `mongo-csharp-driver/AGENTS.md`) — add a section after "Async conventions".

- [ ] **Step 1: Add the section**

Insert after the `## Async conventions` section:

```markdown
## Nullable reference types

The driver is being annotated incrementally, outside-in from the public surface (4.0 work). Nothing is project-wide yet.

- **Opt-in per file.** Put `#nullable enable` on its own line after the license header (before `using`s). The annotation unit is the whole file: build with zero warnings on all four target frameworks. Never add `#nullable disable` to a file that has `enable`.
- **Once annotated, always annotated.** `.github/scripts/check-nullable.sh --base origin/main` runs in CI and fails if a file loses the directive.
- **`T?` only where `null` is a real, reachable value for callers.** Where behavior and existing guard clauses disagree, the guard clause wins: a parameter that throws `ArgumentNullException` is non-nullable.
- **Follow BCL precedent** for edge cases: `Equals(object?)`, `IComparable<T>.CompareTo(T?)`, `IEquatable<T>.Equals(T?)`, `IFormatProvider?`, and `[NotNullWhen(true)] string?` on `Try*` input parameters (as `Guid.TryParse`).
- **`!` needs a reason.** A null-forgiving operator requires a trailing `// invariant: ...` comment on the same line. Prefer restructuring (`is null`, pattern matching) over `!`.
- **Attributes.** `net472` has no BCL nullable attributes; `src/MongoDB.Shared/NullableAttributes.cs` provides `internal` polyfills (`#if !NET`), linked into `MongoDB.Bson` (the other assemblies see them through `InternalsVisibleTo` where granted). If a project gets `CS0246` for one of them on `net472`, link the file into that project.
- **Signature changes** (not just annotations) are allowed for 4.0 but must be listed in the PR description for the release notes.
- **Worked example:** `src/MongoDB.Bson/ObjectModel/BsonNull.cs` and `ObjectId.cs`.
- Test projects stay nullable-disabled for now.
```

- [ ] **Step 2: Whole-pass verification**

```bash
caffeinate -ims dotnet build CSharpDriver.sln 2>&1 | grep -E "Warning\(s\)|Error\(s\)|Build succeeded"
dotnet format CSharpDriver.sln --verify-no-changes && echo FORMAT-OK
.github/scripts/check-license-headers.sh && echo LICENSE-OK
.github/scripts/test-check-nullable.sh && .github/scripts/check-nullable.sh --base main
caffeinate -ims dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 2>&1 | tail -8
```
Expected: `Build succeeded`, `0 Warning(s)`, `0 Error(s)`; `FORMAT-OK`; `LICENSE-OK`; guard tests pass; guard prints 2 annotated files; Bson test suite passes with no failures. (Driver tests are not required for Pass 0 — no Driver code changed — but if the build of `MongoDB.Driver` required any change in Task 1 Step 5, also run `dotnet test tests/MongoDB.Driver.Tests -f net10.0 --filter "FullyQualifiedName~Linq"`.)

- [ ] **Step 3: Commit**

```bash
git add AGENTS.md
git commit -m "CSHARP-XXXX: Document nullable annotation conventions"
```

- [ ] **Step 4: Report to the user**

Summarize: files annotated, guard behavior, any polyfill-linking decisions from Task 1 Step 5, and the four commits on the branch. Do not push or open a PR unless asked.

---

## Playbook for later passes (each area gets its own plan)

This is the procedure every Pass 1/Pass 2 plan instantiates; the area plan supplies the concrete file list and test commands.

**Progress metric:** `grep -rlE '^#nullable enable' src --include='*.cs' | wc -l` (annotated) versus `find src -name '*.cs' -not -path '*/obj/*' | wc -l` (total).

**Pass 1 order:** `MongoDB.Bson` (ObjectModel → IO → Serialization → Conventions/attributes) → `MongoDB.Driver` by the functional areas in `AGENTS.md` (client facades/settings, builders, aggregation/change streams, LINQ, GridFS, search, diagnostics, GeoJSON, Core transport, Core operations) → `MongoDB.Driver.Encryption` → `MongoDB.Driver.Authentication.AWS`.

**Per-area plan skeleton (one PR per area, titled `CSHARP-XXXX: Annotate <area> for nullable reference types`):**
1. List public/protected surface files in the area; order base types and interfaces before implementers so oblivious-base overrides are re-checked as bases get annotated.
2. For each file: insert the directive, build all four TFMs, resolve every warning with the conventions; add/extend a reflection test (`NullabilityInfoContext`, net6+) only for APIs whose annotation is a deliberate contract decision (e.g. a parameter that is `?` despite looking required), not for every signature.
3. Re-annotate any previously annotated *dependents* that gained new warnings from the newly annotated bases.
4. Run the area's existing test suite plus `dotnet format --verify-no-changes`, the license check and `check-nullable.sh --base origin/main`.
5. Run `/review-areas` (area reviewer, `api-stability-reviewer`, `async-reviewer`); put every signature change (beyond annotation) in the PR description for the 4.0 release notes.

**Pass 2:** the same skeleton over internal-only files, ordered by number of references from already-annotated code.

**Pass 3:** per project, set `<Nullable>enable</Nullable>` in the csproj, delete every `#nullable enable` line (a mechanical, per-project PR; preserve BOMs), fix leftover warnings, then retire `check-nullable.sh` and its CI job and update the `AGENTS.md` section.
