# Nullable reference types (NRT) rollout: handoff

Self-contained note for an agent picking this branch up (`CSHARP-0000`). Written 2027-01-01 at HEAD `f063f33932` plus this commit.
The plans are on the branch under `docs/superpowers/` (temporary); the per-area decisions are in the tracked `AGENTS.md` files.

## 1. Goal

Annotate the whole C# driver for nullable reference types for the 4.0 release. Signature changes are allowed but must be listed in the
release notes (so far **every** internal pass has none; only the public-surface passes 1e-1n/1o/1p had release-note items, recorded in
`src/MongoDB.Driver/AGENTS.md`). Approach: per-file opt-in with `#nullable enable`, outside-in in passes, with a CI guard that counts annotated
files and forbids losing the directive. The last step (Pass 3) flips `<Nullable>enable</Nullable>` per project and deletes the directives, the guard
and its CI job.

The user reviews **all** non-obvious nullable rulings at the end. Each per-area section of `src/MongoDB.Driver/AGENTS.md` ("Nullable annotations")
lists the rulings as landed, every `!` site, the complete IL artifact list, a "user veto" list with revert recipes, release notes, notes for later
sub-passes and pre-existing issues found. Read the relevant section before changing anything in that area.

## 2. State

- Branch `CSHARP-0000`, everything committed is pushed. No PR is open (do not open one unless asked). Commit subjects start `CSHARP-0000: `.
- Guard: `.github/scripts/check-nullable.sh --base main` reports **1,482 annotated files, no problems**.
- Done: `MongoDB.Bson`; `MongoDB.Driver` public surface (1e-1n); `MongoDB.Driver.Encryption` and `MongoDB.Driver.Authentication.AWS` projects (1o/1p; only their
  `Properties/AssemblyInfo.cs` left for Pass 3); Driver internals: 2a root/Support/Compression/Core/Misc, 2b Events/Logging/ConnectionPools, 2c Connections/Servers/Clusters,
  2d Bindings/WireProtocol, 2e Operations, 2f Authentication, 2g `Linq3Implementation` Misc/Reflection/SerializerFinders/Serializers/ExtensionMethods/root files (123 files).
- **Remaining: 414 Driver files**: `src/MongoDB.Driver/Linq/Linq3Implementation/Ast` (178: Expressions 85, Filters 38, Stages 38, Optimizers 4, Visitors 2, root 11),
  `.../Translators` (235) and `src/MongoDB.Driver/Properties/AssemblyInfo.cs` (Pass 3). Regenerate with (use `bash -c`, zsh breaks globs):
  `comm -23 <(find src/MongoDB.Driver -name '*.cs' | sort) <(grep -rl '^#nullable enable' src/MongoDB.Driver --include='*.cs' | sort)`.
- **Next: Pass 2h = `Ast` (plan, implement, review, push), then Pass 2i = `Translators` (235, plan as 4-5 tasks), then Pass 3.**
  Pass 2g ended with consolidated "for later sub-passes" notes for 2h/2i in the "Pass 2g, for later sub-passes" block of `src/MongoDB.Driver/AGENTS.md`. Read it first. Headlines:
  `ExpressionTranslationOptions?` on `TranslationContext.Create` (4 public overloads + 1 private) and `AstPipelineOptimizer.Optimize`; `ExecutableQuery` needs nullable
  `Database`/`Options`/session and its `ToString()` must stay `string`; `GetConstantValue<T>`/`TryGetConstantValue<T>` callers that tolerate a null constant must use `<X?>`/`<string?>`
  (the helper is bare on purpose); do NOT "fix" `RegexMethod.IsIsMatchMethod` handing out a null `Regex`; `out Symbol` callers warn CS8600.

## 3. The rules (essentials; full text in the root `AGENTS.md` "Nullable reference types" and `src/MongoDB.Bson/AGENTS.md`)

- `#nullable enable` on its own line after the license header; the file is the unit: zero warnings on all four TFMs (net472, net6.0, net8.0, net10.0). Never add `#nullable disable` to an annotated file.
- `T?` only where null is reachable. **Guard wins**: a parameter that throws on null is non-null. Unguarded-but-required input is non-null when every in-repo creator passes non-null.
- Every `!` needs a same-line trailing `// invariant: ...` comment that is TRUE on every reachable path. If a reachable null still throws today, use the hybrid form
  `invariant: ...; exception: <what still happens> as before`; where no `!`-free, behavior-identical shape exists and null really flows through use `invariant: none (deliberate, unchanged): ...`.
  Never use `null!`/`default!` to silence CS8618; prefer restructuring (`is null`, pattern matching) but **never change behavior or IL-visible code** in an annotation pass.
- `Try*` outs get `[NotNullWhen(true)]`; use `[MemberNotNull]`, `[return: NotNullIfNotNull]` where compiler-verified. net472 has no BCL nullable attributes: `src/MongoDB.Shared/NullableAttributes.cs` supplies internal polyfills.
  Check every attribute on **all four** TFMs (for example `[DisallowNull]` on an `IEqualityComparer<T>` implementation gives CS8767 on net472).
- Preserve file BOMs and line endings. No git worktrees.
- Pre-existing behavior bugs found along the way are **recorded, not fixed** (the branch is annotation-only); add them to the pre-existing-issues list in `src/MongoDB.Driver/AGENTS.md`.

## 4. Lessons that cost time

- `x!` used as an argument or extension receiver does **not** narrow `x`; `x!.Member` does. `x is var y` drops a `!`. An earlier `?.` makes later reads warn.
- net472's `string.IsNullOrEmpty` does not narrow; net6.0+ reflection APIs (`GetMethod`, `DeclaringType`, `GetElementType`, `Activator.CreateInstance`) are annotated and need `!` only there (net472 is oblivious): expect `!` that matter on net6.0+ only.
- `IBsonSerializer<T>` and `Optional<T>` are invariant: `<X?>` on a serializer base can produce CS8619/CS8620 at typed holders. Use the Bson convention (`ClassSerializerBase<X?>`) where BSON null maps to null.
- A comment stating an invariant must be checked against every reader/creator, including hand-built expression trees and third-party implementers.
- Probe before planning: build the directive-only change in a `git archive` copy and count warnings per TFM; plan counts are lower bounds.
- `dotnet format` needs an **exit-code** check (`dotnet format CSharpDriver.sln --verify-no-changes; echo $?`), not just output.

## 5. Process per sub-pass (worked for 2a-2g)

1. Survey exact files; probe the directive-only build in a scratch copy; write a plan (rulings with code evidence, task split of about 20-30 files per task in dependency order, expected `!` sites).
2. Per task: annotate the files, add/extend a server-free contract-test file (nullability state via reflection/`NullabilityInfoContext`/raw `NullableAttribute` flags, interface parity, behavior pins; examples:
   `tests/MongoDB.Driver.Tests/Linq/NullableInternalLinq3MiscReflectionSerializersContractTests.cs`, `tests/MongoDB.Driver.Tests/Core/NullableInternal*ContractTests.cs`), one commit
   `CSHARP-0000: Annotate <area> for nullable reference types` (no trailer), guard +N.
3. Verify every task (see section 6), then an independent review (linq/bson/async reviewers are available as subagents in `.claude/agents/`), then push.
4. After the last task: final whole-pass reviews (an opus whole-pass reviewer that reproduces everything; api-stability; async; linq/bson as relevant), ONE comment/test-only fix-wave commit, then a docs commit
   (Status paragraph, decisions, `!` table, IL list, veto list, release notes, notes for later passes, pre-existing issues, root `AGENTS.md` progress sentence).

## 6. Verification checklist (per task)

1. `.github/scripts/check-nullable.sh --base main` gives the expected count.
2. `dotnet build CSharpDriver.sln --no-incremental`: 0 CS/CA/IDE warnings on all TFMs including net472 (SourceLink/gpg noise in a `git archive` copy is fine).
3. Every `!` verified by removal: strip them in a scratch copy, build all four TFMs, exactly those sites re-warn; record real/hybrid/pass-through and which TFMs need each.
4. Strip-annotation diff (remove directive, `?`, `!`, invariant comments, flow attributes) against the parent is empty apart from IL-identical type arguments/casts.
5. Whole-Driver Release IL comparison base vs head on net10.0 and net472 (`ilspycmd -il`, normalizer that KEEPS `.interfaceimpl` and `.param constraint` lines and strips `Nullable*Attribute` blobs/RVA labels): every method body identical; list
   the complete artifact set (flow attributes, `.interfaceimpl` carriers with zero/non-zero blobs, `.param constraint`, informational `.param` headers, blob-only changes outside the pass files). Public surface unchanged (all internal types).
6. Contract tests: `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests"` (also net8.0 and net6.0); currently 1,155 pass.
7. `dotnet format CSharpDriver.sln --verify-no-changes` exit 0; `.github/scripts/check-license-headers.sh`; byte/BOM check on touched files.
8. Optional server run (below).

## 7. Running the server-backed tests (Atlas Local in Docker)

```
docker compose -f docker-compose.atlas-local.yml up -d        # container local8g, host port 56661
MONGODB_URI="mongodb://localhost:56661/?directConnection=true" dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0
```

`directConnection=true` is required, otherwise every test fails ("no writable server": the replica-set member hostname `mongodb` is unresolvable from the host).
The suite cannot run in parallel and takes about 4.5 minutes (wrap in `caffeinate -ims`). Build base in a `git archive` copy of the merge-base (`git merge-base main HEAD`) to compare.
Reference results (2026-12-31): base and head both give **2,194 failed** with **identical failure sets** (environmental: unified spec runners needing fail points, CSOT, retryable reads/writes, CSFLE, ...),
~26k passed; `--filter FullyQualifiedName~Linq` at head 5,863/5,865 (the 2 failures, `QueryableEncryptionStringQueryTests.Mql_EncStr*`, need a server feature flag and fail at base too).
Not runnable here and still unrun: GSSAPI/Kerberos (needs a KDC; SSPI is Windows-only, libgssapi Linux), OIDC (`OIDC_ENV`), AWS (`AWS_TESTS_ENABLED`), PLAIN, X.509, Atlas Search with `ATLAS_SEARCH_TESTS_ENABLED`/`ATLAS_SEARCH_URI`. They must run on a live deployment before merge.

## 8. Things to know about how this was run

- Work was done by a controller plus subagents (implementer, reviewers). Subagents must never run mutating git commands except their own final `git add` of exactly their files and one commit.
  Builds/IL/tests by reviewers run in `git archive` copies so they never fight over `bin/obj` in the working tree.
- On the branch, TEMPORARILY: `docs/superpowers/plans/` (26 plan files, one per sub-pass, including the roadmap `2026-12-26-nullable-reference-types-pass2-roadmap.md` and the latest 2g plan as a template) and
  `docs/superpowers/specs/` (the design/spec). **Delete `docs/superpowers/` (and this handoff) before the PR.**
- Local-only, NOT on the branch: `.superpowers/` (decision log of about 510 rows, per-pass SDD ledgers, implementer/reviewer guides, the long-form handoff). Nothing needed to continue is only there: the rulings, veto lists and notes
  for later passes were copied into `src/MongoDB.Driver/AGENTS.md`. Ask the user if you want the decision-log rows.
- Push policy: plain `git push origin CSHARP-0000` (no force). Do not open a PR.

## 9. Known recorded pre-existing bugs worth a separate ticket (none fixed here)

Full list with file:line in the "Pre-existing issues found" part of `src/MongoDB.Driver/AGENTS.md`. Most notable:
authentication failures without an inner exception become a `NullReferenceException` in the retry executors; `CANONICALIZE_HOST_NAME` cast throws `InvalidCastException` for URL-configured GSSAPI;
`RetryableUpdateCommandOperation` passes `_updates` instead of the non-splittable copy on retry; bulk-write retry failing before a channel is acquired throws the wrong exception; a `Lookup` pipeline lambda silently drops
operators that take no lambda (`f.Take(1)`, `Skip`, `AppendStage`); `ScramCache` key/entry non-atomic update; GSSAPI `ReleaseHandle` inverted success condition; several Windows SSPI reference-count/free issues.

## 10. Next steps, concretely

1. Survey `Ast` (178 files; the only consumers outside `Ast` are `Translators`, so shapes are decided by `Translators` readers, so grep them). Probe the directive-only build in a scratch copy. Write the plan (about 6-7 tasks), get rulings from code evidence.
2. Run the per-task loop above; expected guard after 2h: 1,660. Then 2i: 1,895. Then Pass 3 (flip `Nullable` per project, delete directives, guard script and its CI job, annotate the four `AssemblyInfo.cs`).
3. At the end the user reviews every provisional ruling (the veto lists in `src/MongoDB.Driver/AGENTS.md`).
