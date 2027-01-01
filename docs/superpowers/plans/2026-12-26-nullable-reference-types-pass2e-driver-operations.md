# Nullable Reference Types — Pass 2e (Driver `Core/Operations`) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `#nullable enable` to the **83** still-oblivious `.cs` files of `src/MongoDB.Driver/Core/Operations` and annotate them. The roadmap (`docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2-roadmap.md`, row 2e) said 83 files, split in two halves; the survey at `6c5ce8e8d3` confirms exactly 83: the folder has 88 files, 5 of which were annotated in 1g (`BulkUnmixedWriteOperationBase`, `BulkWriteOperationResult` and three of the four `ElementNameValidators`). The 83 are 82 top-level files plus `ElementNameValidators/ElementNameValidatorFactory.cs`, **13,238 lines** in all, by far the largest internal sub-pass so far (2d was 5,199). **Every one of the 83 declares only internal types.** The strict public/protected type regex finds nothing. A read of all 107 type declarations finds 97 `internal` types and 10 `private` nested ones (`BulkInsertOperation.InsertRequestSerializer`, `BulkMixedWriteOperation.Batch`/`BatchHelper`/`WriteRequestWithIndex`, `ClientBulkWriteOperation.BulkWriteRawResult`, `DistinctOperation.DistinctResult`/`DistinctResultDeserializer`, `RetryableDeleteCommandOperation.DeleteRequestSerializer`, `RetryableUpdateCommandOperation.UpdateRequestSerializer`, `RetryableWriteCommandOperationBase.CommandArgs`). The operation interfaces (`IReadOperation<T>`, `IWriteOperation<T>`, `IRetryable*Operation<T>`, `IExecutableInRetryable*Context<T>`, `ICommandCreator`, `IOperationClock`) are internal and still oblivious: none was annotated in Pass 1. So 2e changes no public signature, there is no release-note list, and the `api-stability-reviewer` only confirms that the public surface of `MongoDB.Driver.dll` is unchanged. The guard goes from **1,203 to 1,286**. Afterwards `Core/Operations` is fully annotated, and 2f (`Authentication`, about 96 files) is next.

**Architecture:** The same per-file opt-in as Passes 0–2d, inside `MongoDB.Driver.csproj`:
- four TFMs, `TreatWarningsAsErrors` and `LangVersion 14`;
- `src/MongoDB.Shared/NullableAttributes.cs` is visible through `InternalsVisibleTo` from `MongoDB.Bson`, so internal and private members may carry flow attributes on net472.

**The two halves.** The roadmap's "split in 2" becomes one plan, one ledger and one contract-test file with eight dependency-ordered annotation tasks and a natural half boundary:
- **2e-1 (T1–T4, 42 files, 6,174 lines):** contracts and helpers, the retryable execution infrastructure and command bases, cursors, and the concrete read operations.
- **2e-2 (T5–T8, 41 files, 7,064 lines):** aggregation and change streams, the CRUD write operations and requests, bulk write, and the collection/index/search admin operations.

The controller may pause at the boundary after T4 (for example to report to the user). By default it runs straight through, and the final reviews cover the whole range.

The tasks run in dependency order, leaf first:
1. the operation contracts, clocks, concern/query/retryability helpers and leaf enums (everything else consumes them, and the annotated `CommandWireProtocol` already calls three of the helpers);
2. the retryable read/write contexts and executors and the command-operation bases, including `EndTransactionOperation`;
3. `AsyncCursor` and the cursor enumerators/adapters (the read operations create cursors);
4. the concrete read operations (find, count, distinct, list, map-reduce);
5. aggregation and change streams (`AggregateOperation`, `AggregateToCollectionOperation`, `ChangeStreamOperation`, `ChangeStreamCursor`);
6. the write requests, the retryable insert/update/delete command operations and the find-and-modify family;
7. the bulk write results, errors, converter, the bulk operations and `ClientBulkWriteOperation`;
8. the collection, view, index and search-index admin operations and `CompositeWriteOperation`.

The key risk the user named is real and is now measured (see "Directive-only probe"). About 2,500 lines of facade code assign nullable options and nullable settings concerns into operation properties that are oblivious today. With the directive alone, **159 of the 451 warning sites are in 9 annotated consumers**: `MongoCollectionImpl` 104, `MongoDatabase` 32, `GridFSBucket` 8, `ChangeStreamHelper` 5, `BulkUnmixedWriteOperationBase` 3, `MongoClient` 3, `CoreSession` 2, `CommandWireProtocol` 1, `GridFSForwardOnlyUploadStream` 1. A shape probe applies the recommended property policy (E1: unguarded optional properties become `T?`). It clears **116 of those 159 with no consumer edit**. The truthful shapes of E2/E5/E9–E12/E15 clear 24 more. That leaves **19 consumer `!`**, all at reads of nullable settings concerns into the 11 guarded `ReadConcern`/`WriteConcern` setters (E1b), plus one at `WritableServerSelector.cs:81` (E5).

Each annotation task is one commit that builds all four TFMs with zero warnings and runs the contract tests on net6.0/net8.0/net10.0. After the eight annotation tasks come:
- the final reviews;
- a **code fix wave placeholder (Task 9), only if the final reviews find something that needs a code change; it may be skipped**;
- the docs (Task 10, with the final-review triage list);
- a docs check;
- a docs-only fold into the docs commit with `--amend`.

**Spec / roadmap / templates:**
- Spec: `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`.
- Roadmap: the Pass 2 roadmap above (row 2e; "each sub-pass: survey → plan → per-task implementer + reviewers → docs task → final reviews → ONE fix wave").
- Template: the 2d plan `docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2d-driver-bindings-wireprotocol.md` (and 2c).
- Predecessors: Pass 0, 1a–1p, 2a–2d (branch `CSHARP-0000`, HEAD `6c5ce8e8d3`, 1,203 annotated; 1o, 1p and 2a–2d, 35 commits, are not pushed). Tasks never push.

**Read first:**
- `.superpowers/HANDOFF-nullable-reference-types.md` §5–7 (process, rules, gotchas) and §15–18 (state after 2a–2d).
- `src/MongoDB.Driver/AGENTS.md` "Nullable annotations". These are the Pass 1e–2d decisions, especially:
  - the general rules: row 54 (net472 `string.IsNullOrEmpty` does not narrow), row 67, row 80 (unguarded-but-required), 1l P3 (non-defaulted parameters whose bodies accept null → `?`), 1l P4 (no private non-null accessors; a `!` only where the compiler flags a read), row 160 (implementers copy interface shapes);
  - the settings-concern wordings: row 162 (`MongoCollectionImpl` hybrid), row 169 (`MongoDatabase` real) and 1m M4 (GridFS hybrid);
  - the 2c rulings C1/C6 and the 2d rulings D1 (`IChannel` four nullable inputs), D3 option B (`TResult?` command results), D6 (`IdsMap` `Dictionary<int, object?>`) and D11 (`IMayUseSecondaryCriteria`);
  - the 2c/2d **Lessons** paragraphs and complete IL artifact lists;
  - "Notes for later sub-passes": the 1e `AsyncCursor`/`ChangeStreamCursor` `Current` note, the 1g sessions note (`ReadConcernHelper.cs:48`), the 1j `ClientBulkWriteOperation`/Core creators note, the 1l "Pass 2" list (session plumbing done in 2d; `FindAndModifyValueDeserializer`, `CreateSearchIndexRequest`, settings reads into Core properties), the 1m GridFS note, the 2a `ExceptionMapper` note and **the "Pass 2d, for later sub-passes" list** (every 2e item is placed below).
- `src/MongoDB.Driver/Core/Operations/AGENTS.md` (retryable reads/writes, bindings, pinning, sessions, transactions, recovery token, CSOT propagation, cursor lifecycle, "Common pitfalls") and `src/MongoDB.Driver/Core/AGENTS.md` (operations ↔ wire protocol boundary).
- `.superpowers/DECISIONS-nullable-reference-types.md`: append a row for every difficult nullable-or-not call; **new rows start at 380**.
- The shared guides `.superpowers/sdd/driver-implementer-guide.md` and `driver-reviewer-guide.md`. Their "`Ensure.*` is oblivious" line is stale: `Ensure` has been annotated since 1f and narrows, also on net472.
- The 2d ledger `.superpowers/sdd/2026-12-26-nullable-reference-types-pass2d-driver-bindings-wireprotocol/progress.md` and `final-review.md` (IL normalizer, complete artifact list with informational `.param` counts, the 2e notes).

## Global Constraints

As in the 2d plan, for `MongoDB.Driver`:
- **Builds and format:** four TFMs (`net472`, `net6.0`, `net8.0`, `net10.0`), `TreatWarningsAsErrors`, and zero warnings for both `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` and `caffeinate -ims dotnet build CSharpDriver.sln`. `dotnet format CSharpDriver.sln --verify-no-changes` must be clean: check the real exit code and never pipe it through `tail`.
- **Bytes:** all 83 files are BOM-less, with LF endings, a final newline, block-scoped namespaces and the standard `/* Copyright 20xx-present MongoDB Inc.` banner (surveyed). Preserve that per file with `.superpowers/scratch/verify-bytes.sh`, including every annotated consumer touched.
- **Git:** stay on `CSHARP-0000`; commit subjects `CSHARP-0000: ...`; nothing under `docs/superpowers/` or `.superpowers/` is committed; no worktrees.
  - **Only the task implementer runs mutating git commands, and only its own final `git add <files>` and `git commit`.** Reviewers, probes and every concurrently running agent never run `checkout`, `switch`, `reset`, `stash`, `commit`, `rebase`, `clean`, `restore`, `worktree` or `branch -f` (a 2c security reviewer tried `git checkout --detach` and was denied).
  - **Nobody creates files in the repo root.** Use `/private/tmp/nrt-scratch/<task>/` or `.superpowers/scratch/<tag>/`.

**Annotation-only.** No runtime change except documented IL-identical rewrites. Never:
- add null checks, throws or `??`, or remove a defensive `?.`; that includes the dead `?.AsString` at `ClientBulkWriteOperation.cs:382` (E9), because removing it changes the IL;
- add or remove parameter defaults, or rename parameters;
- touch `ConfigureAwait` (all 86 awaits in the 83 files already use `ConfigureAwait(false)`, a few on a continuation line), `CancellationToken`/`OperationContext` flow, `ThrowIfTimedOutOrCanceled`, `RemainingTimeout`, `IsRootContextTimeoutConfigured`, `maxTimeMS`/`MaxTimeHelper` computation or `WithTimeout`;
- touch the retry logic: `RetryabilityHelper` classification, `ShouldRetry`/`AreRetriesAllowed`/`IsOperationAcknowledged`, `deprioritizedServers`/`UpdateServerList`, backoff and `IRandom`, `transactionNumber ??= …AdvanceTransactionNumber()`, `MaxAdaptiveRetries`, `EnableOverloadRetargeting`, the "original exception" bookkeeping;
- touch the command shapes: element names and the conditional `Add` conditions, `readConcern`/`writeConcern`/`$readPreference`/`txnNumber`/`lsid` placement, `ReadConcernHelper`/`WriteConcernHelper` decisions, `bypassDocumentValidation`, `let`, `comment`, `hint`, the `$out`/`$merge` simplification, `encryptedFields` handling and the QE `enxcol_` collections;
- touch cursor and session lifecycle: `AsyncCursor` `getMore`/`killCursors`, disposal and channel-source/session release, `ChangeStreamCursor` resume logic and resume-token tracking, binding/handle reference counting, `TransactionHelper` pinning calls, `EndTransactionOperation` retry/majority-write-concern logic;
- touch the bulk-write batching and result merging: `BatchableSource` advance, `IndexMap`, w:0 → w:1 `ChangeWriteConcernFromW0ToW1`, `BulkWriteBatchResultCombiner`, `ClientBulkWriteOperation` result assembly and the `ClientBulkWriteException` partial results;
- touch the existing `#pragma warning disable CS0618` pairs (`QueryHelper.cs:42/75`) or `CA2213` pairs (`RetryableReadContext.cs:27`, `RetryableWriteContext.cs:27`), or the `[SuppressMessage("…CA2202…")]` attributes on `ChangeStreamCursor.cs:174` and `CursorBatchDeserializationHelper.cs:37`.

**`!` rules.** Every `!` carries a same-line `// invariant:` comment that is true on every path, using the hybrid `invariant …; exception …` and pass-through `none (deliberate, unchanged)` forms per `src/MongoDB.Driver/AGENTS.md`. It is verified by removal on all four TFMs, and the report records which TFMs it serves.
- Prefer no pragma. 2b and 2c each added a nullable pragma and the user flagged them. A new one needs a Ruling with the probed `!`-count alternative. E13 deliberately avoids roughly 25 pragmas.
- **Parenthesize a `!` meant for a whole null-conditional chain:** `a?.B!` applies the `!` to `B` inside the chain and the result stays maybe-null; write `(a?.B)!` (IL-identical).

**TFM differences seen in the directive-only probe:** 6 of the 451 sites are net6.0+ only:
- `BulkWriteBatchResultCombiner.cs:105` and `BulkWriteOperationResultConverter.cs:78` (`LastOrDefault` returns `T?` on net6.0+);
- `IndexNameHelper.cs:41` (`object.ToString()` returns `string?` on net6.0+);
- `RetryableReadOperationExecutor.cs:148/150` and `RetryableWriteOperationExecutor.cs:202` (`Exception.InnerException` is `Exception?` on net6.0+).

These are original line numbers, which is the probe's minus 2 in the 83 files. Everything else warns on all four TFMs, and there is no `#if` in the 83 files. Still build all four: flow results differ by TFM once shapes change.

**Third-party packages:** none of the 83 files uses M.E.Logging. The BSON types are annotated (Pass 1):
- `BsonDocument.TryGetValue` and `TryGetElement` have `[MaybeNullWhen(false)]` outs;
- `GetValue(string, BsonValue?)` returns `BsonValue?` when given a null default;
- `ArraySerializer<T>`, `SerializerBase<T>` and `IBsonSerializer<T>` are annotated, and `ArraySerializer<T>` maps null, which is why `MapReduceOperation.cs:138` gives CS8620.

Re-check any surprise with `ilspycmd -il` on the asset resolved per TFM (`src/MongoDB.Driver/obj/project.assets.json`) and record it in the report.

**Internal-only.** `InternalsVisibleTo` (to `MongoDB.Driver.Tests`, `TestHelpers`, `Benchmarks`, `AtlasConnectivity.Tests`, `MongoDB.Analyzer.MQLGenerator`, `DynamicProxyGenAssembly2`) does not make anything public (root `AGENTS.md` versioning conventions). So no change here is a SemVer item and there are no release notes. Flow attributes on internal and private members are fine. Neither separately compiled project (`MongoDB.Driver.Encryption`, AWS) references any of the 107 type names (grep-verified).

**Contract tests: a new file, `tests/MongoDB.Driver.Tests/Core/NullableInternalOperationsContractTests.cs`.** Namespace `MongoDB.Driver.Tests.Core`. Task 1 creates it with:
- the banner and `#if NET6_0_OR_GREATER` plus the net472 comment;
- the helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableInternalBindingsWireProtocolContractTests.cs` (the newest copy): `Param`/`Return`/`Property`/`Field`/`Methods`/`AssertParameters`/`FlowAttributes`/`GenericArgumentStates`/`NullableFlag`/`NestedNotNotNull`/`CheckPosition`/`SweepAll`/`AssertInterfaceParity(…, params string[] widenedParameters)`/`Nested`;
- one new helper, `AssertAsyncTwinParity(Type type)`. For every method `Foo` with a `FooAsync` twin, it compares the parameter states (ignoring the trailing `CancellationToken`) and the `Task<T>` element state against `Foo`'s return state.

**Decision: a new file, not an extension of the 2d file.** Reasons:
- the roadmap convention is one `Nullable<X>ContractTests.cs` per sub-pass;
- the 2d file is already 1,250 lines and its sweeps and counts must not be disturbed. The only edit allowed to it is E5's update of the `Task4_pins` `IMayUseSecondaryCriteria` assertions (and its sweep count, if that pin counts those positions);
- a separate class gives an independent filter. `--filter "FullyQualifiedName~NullableInternalOperationsContractTests"` matches no other class, and no other contract class name is a substring of it (verified against the 17 existing `Nullable*ContractTests.cs` names).

**Policy for the many operation property pins** (about 120 nullable properties, 11 guarded ones and roughly 80 nullable constructor and method parameters). **No single-property pins.** Each task instead adds:
1. **one reflection sweep per task** over that task's types (`BindingFlags.Public | NonPublic | Instance | Static | DeclaredOnly`, compiler-generated members excluded). It visits properties (read and write state), fields, constructor and method parameters and returns. It asserts that the set of `?` positions **equals** an explicit sorted allow-list of `"Type.Member"`/`"Type.Method(param)"` strings, so a missing and an extra `?` both fail. It also asserts the visited-position count;
2. **one "guarded concern setters" fact** (T4, T5, T7, T2 for `WriteCommandOperation`). The 11 guarded `ReadConcern`/`WriteConcern`/`ReadPreference` properties read `NotNull`, and setting each to `null` throws `ArgumentNullException` (pins E1b's guard-wins premise);
3. **raw `NullableAttribute` flags** for the generic positions (E3's `BsonDocument?` type arguments, E4's `TResult?` results, bare `TResult` on the interfaces), because reflection reports bare type-parameter element nullability as Unknown and TFM-variable;
4. **parity**: `AssertInterfaceParity` for every implementer of a 2e interface and of the annotated `IAsyncCursor<T>`/`IChangeStreamCursor<T>`/`IEnumerator<T>`; `AssertAsyncTwinParity` for every type with sync/async pairs;
5. **a few server-free behavior pins per task.** Constructing operations and reading their null defaults. Rendering commands through `CreateCommand` with an `OperationContext` over `NoCoreSession` and a hand-built `ConnectionDescription`, the way `tests/MongoDB.Driver.Tests/Core/Operations/OperationTestHelper.cs` and the existing `*OperationTests` build them, asserting that null optional members are omitted. Helper null paths (`WriteConcernHelper`, `ReadConcernHelper`, `QueryHelper`). `ElementDeserializer` on an absent element. `CreateSearchIndexRequest(null, …)` rendering no `name`.

**Behavior pins must be server-free and network-free:**
- no `IServer.GetChannel`, no real cluster, no `BinaryConnection`, no `Execute` against a binding that reaches a server;
- use Moq (`IReadBinding`, `IWriteBinding`, `IChannelSourceHandle`, `IChannelHandle`, `ICoreSessionHandle`) where an object graph needs one;
- every created cursor, context, binding, handle, session and operation-owned disposable is `Dispose`d in `finally`;
- no global state (no registry or `BsonSerializer` registration, no `EventContext` leakage: dispose every `BeginOperation` disposer);
- no brittle values (no enum counts, no request ids).

**Scratch:** implementer `.superpowers/scratch/<tag>/`; clones and probes under `/private/tmp/nrt-scratch/<task>/` (fresh dirs; `rm` is denied; the folder is wiped on reboot); never leave probe files in the repo root. Start every shell command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`. Use `bash -c` for globs **and for word-splitting a file list held in a variable**: zsh breaks `--include=*.cs` and does not split `$F`.

## Directive-only probe (plan-time, `/private/tmp/nrt-scratch/plan-2e/`)

**Setup.** A `git archive` copy of `6c5ce8e8d3` (`probe/`), with only the directive inserted into the 83 files by `enable-nullable.py`. The copy's guard shows 1,286 files with the directive. It was built with `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj -p:TreatWarningsAsErrors=false` and bucketed with `bucket.py` (copied from `plan-2c`).

**Result: 451 warning sites** (2,146 warnings over four TFMs).
- By TFM: 445 sites on all TFMs, 6 on net6.0+ only.
- By code: CS8601 164, CS8618 64, CS8629 59, CS8604 40, CS8600 40, CS8603 37, CS8625 32, CS8765 5, CS8602 5, CS8620 3, CS8619 2.
- **292 sites are in 67 of the 83 files** (16 are silent). **159 are in 9 annotated consumers** (CS8601 149, CS8604 10): `MongoCollectionImpl.cs` 104, `MongoDatabase.cs` 32, `GridFS/GridFSBucket.cs` 8, `ChangeStreamHelper.cs` 5, `Core/Operations/BulkUnmixedWriteOperationBase.cs` 3, `MongoClient.cs` 3, `Core/Bindings/CoreSession.cs` 2, `Core/WireProtocol/CommandWireProtocol.cs` 1, `GridFS/GridFSForwardOnlyUploadStream.cs` 1.
- Almost every consumer site is an object-initializer or property assignment of a nullable option (`Collation = options.Collation`, `Hint`, `Let`, `Comment`, `Filter`, `Sort`, `Projection`, …) or of a `[DisallowNull] X?` settings concern (`ReadConcern = _settings.ReadConcern`, `WriteConcern = _settings.WriteConcern`) into an operation property that the directive alone makes non-null.

**Files** (recreate them the same way if the folder is gone):
- `files.txt`: the 83 files;
- `lines.txt`: lines, BOM and CRLF per file;
- `types.txt`: the 107 type declarations;
- `by-site.txt`: probe line numbers, +2 in the 83 files;
- `by-site-orig.txt`: original line numbers, used below;
- `ops-sites.txt`, `consumer-sites.txt`, `consumer-map.txt`: each site with its source line and the targeted operation and property;
- `revdeps.txt`: annotated files referencing each 2e type;
- `tasks.py`/`gen.py`/`ctask.py`: the task partition and its counts.

**Shape probe (`probe2/`, `shapes.py`, then `by-site2.txt`).** The directive plus E1a, applied mechanically: every unguarded settable reference-type property (block `get { return _x; } set { _x = value; }` or `=>` forms, and `{ get; set; }` auto-properties) and its backing field become `T?`. That is 119 properties; the 11 `Ensure.IsNotNull` setters stay non-null. The result is 355 sites:
- **Consumer sites drop from 159 to 43.** The remaining 43 are:
  - 19 reads of settings concerns into the 11 guarded setters (E1b);
  - 14 `MongoCollectionImpl.cs:654–708` assignments into the `init`-only `DeleteRequest`/`UpdateRequest` members, which the heuristic does not edit; E11's `?` clears them;
  - 10 constructor or method arguments, each cleared by a truthful parameter shape: `CoreSession.cs:435/442` (E15 `recoveryToken`), `BulkUnmixedWriteOperationBase.cs:182/184/278` (E10), `CommandWireProtocol.cs:378` (E6), `MongoClient.cs:510` (E9), `MongoCollectionImpl.cs:1776` (E12 `CreateSearchIndexRequest`), `MongoDatabase.cs:637/685` (E12 `encryptedFields`).
- **New sites inside the 83 files:**
  - 14 CS8766: `IRetryableWriteOperation<T>.WriteConcern` is still non-null in the probe; E2 makes it `?`;
  - 16 CS8602 on reference-typed conditional-`Add` factories (E13);
  - the `WriteConcernHelper.GetEffectiveWriteConcern`, `AsyncCursor` `comment`, `ChangeStreamCursor` resume-value and `MayUseSecondary` arguments, which the E2/E5/E8/E19 parameter shapes clear.
- The heuristic over-includes initializer-backed auto-properties (`BulkWriteRawResult.ConcernErrors { get; set; } = new()`: 3 CS8602), and E1c/E14 keep those non-null. The code wins over the heuristic in every case.

**Retryable-context alternative (`by-site3.txt`).** `probe2` plus `IChannelHandle? Channel`/`IChannelSourceHandle? ChannelSource` on both retryable contexts gives **101 new sites in 26 files**: 60 `context.Channel.` and 39 `context.ChannelSource` dereferences in operations and executors, roughly 80–90 `!` after narrowing. That is the measured cost of E7's alternative.

**Hidden sites (counts are lower bounds).** After a warned argument the compiler treats the value as non-null, which hides later sites in the same method. For example, `CommandWireProtocol.cs:399` (`GetReadConcernForFirstCommandInTransaction(_session, connectionDescription)`) is hidden behind `:378`; E6 makes both helpers take `ConnectionDescription?`. E2's `string? OperationName` adds sites the probe could not see: the predicted `CreateOperationContext(…, operation.OperationName, …)` calls in `MongoCollectionImpl.cs:1223/1233/1239/1245`, `MongoDatabase.cs:808/818/824/830` and `MongoClient.cs`.

## Provisional rulings (USER MAY VETO; none blocks implementation)

The user reviews all decisions at the end and asked that work continue. Each ruling gets a decision-log row (from 380) and an entry in the "for the user's end-of-pass review" list in `src/MongoDB.Driver/AGENTS.md`, with its revert recipe. Everything is internal, so every revert is consumer-invisible apart from the listed annotation-only consumer edits. The recommended option comes first, with the alternative after it.

- **E1 (all tasks): the general operation-property policy.** Apply guard-wins and creator evidence, add no new null checks, and decide per property from the setter, the initializer, every constructor and every reader.
  - **(a) Optional settable properties → `T?` on the property and its backing field (truthful).** These are properties whose setter is unguarded, whose backing field every constructor leaves at its null default, and whose readers test `!= null`, use `?.`, or feed a conditional `Add`/`WriteConcernHelper`/`ReadConcernHelper` that tolerates null. Examples: `Collation`, `Comment`, `Hint`, `Let`, `Filter`, `Sort`, `Projection`, `Max`, `Min`, `MaxTime`-style `T?` value types (already nullable), `WriteConcern` on the admin operations, `ReadConcern`/`ReadPreference`/`WriteConcern` on `AggregateToCollectionOperation`, the map-reduce `Scope`/`FinalizeFunction`, `CommitQuorum`, the create-collection options. The shape probe counted about 119. This clears 116 of the 159 consumer sites with **no consumer edit**.
  - **(b) Guarded setters stay non-null (guard wins), and the 19 annotated callers that pass a `[DisallowNull] X?` settings concern get one `!` each, with their class's established wording.** The 11 guarded setters each have a non-null initializer (`ReadConcern.Default`, `WriteConcern.Acknowledged`, `ReadPreference.Primary`): `ReadConcern` on `AggregateOperation`, `ChangeStreamOperation`, `CountDocumentsOperation`, `CountOperation`, `DistinctOperation`, `EstimatedDocumentCountOperation`, `FindOperation` and `MapReduceOperation`; `WriteConcern` on `BulkMixedWriteOperation` and `CreateIndexesOperation`; `ReadPreference` on `WriteCommandOperation`. The 19 `!`:
    - `MongoCollectionImpl` hybrid, row 162 wording (`MongoCollectionSettings.Clone` is virtual), 10: `:733` (Aggregate), `:749`/`:1085`/`:1172` (Find), `:881` (CountDocuments), `:909`/`:936` (Distinct), `:1115` (MapReduce), `:840` (BulkMixed `effectiveWriteConcern`), `:1575` (CreateIndexes);
    - `MongoDatabase` real, row 169 wording, 2: `:549` (Aggregate), `:570` (Find);
    - GridFS hybrid, M4 wording, 7: `GridFSBucket.cs:629/643` (CreateIndexes `WriteConcern`), `:740/765/787/803` (`GetReadConcern()!` into Find), `GridFSForwardOnlyUploadStream.cs:297` (BulkMixed). Exception half: a database whose settings were never defaulted (a decorator or mock) passes null, and the guarded setter throws `ArgumentNullException` as before.

    By task: T4 12, T5 2, T7 2, T8 3.
  - **(c) Unguarded properties with a non-null initializer** (`RetryableWriteCommandOperationBase._writeConcern = WriteConcern.Acknowledged`, `_isOrdered = true`-style value types aside) become `?` only if a product creator can assign null or a reader tests null (creator evidence, row 80); otherwise they stay non-null. `RetryableWriteCommandOperationBase.WriteConcern` → `WriteConcern?`: `ClientBulkWriteOperation.cs:55` assigns `options?.WriteConcern`, and `IRetryableWriteOperation.WriteConcern` treats null as "server default", E2. Its two dereferences (`GetPostWriteAction` `:194`, `GetResponseHandling` `:213`) get **hybrid** `!`: "invariant: every product creator sets a write concern before execution (BulkUnmixedWriteOperationBase passes its own; MongoClient.BulkWrite replaces a null options value with the client's settings, `MongoClient.cs:516-519`); exception: a caller leaving it null throws NullReferenceException as before".
  - **(d)** Constructor-guarded get-only members stay non-null.
  - **(e)** **No `[DisallowNull]`/`[MaybeNull]` on operation properties.** The 1i "null until set + guarded setter" shape does not occur: every guarded setter has a non-null initializer. Verify; any exception is a Ruling.

  **Alternative:** keep the unguarded properties non-null (row 80) and add a `!` at each nullable caller. That is measured at ≥116 consumer `!`, and it misstates properties whose own commands omit null members. Rejected.
- **E2 (Task 1): the operation contracts.**
  - `IReadOperation<TResult>.OperationName` and `IWriteOperation<TResult>.OperationName` → `string?`. Three implementers return null: `RetryableInsert/Update/DeleteCommandOperation.OperationName => null` (`RetryableWriteCommandOperationBase.OperationName` is abstract `string?`). `ReadCommandOperation`/`WriteCommandOperation`/`CompositeWriteOperation` store a `string? operationName = null`.
    - **Consumer edit (T1, annotation-only, P3):** the private `CreateOperationContext(…, string? operationName, …)` at `MongoCollectionImpl.cs:1186`, `MongoDatabase.cs:775` and `MongoClient.cs:584`. Each body stores it into `OperationContext.OperationName` (`string?`, 2a) through `isTracingEnabled ? operationName : null`.
    - `EventContext.BeginOperation(string?)` (2b) accepts the operation readers.
    - **Alternative:** keep `string` and give the three overrides a `null!`: forbidden, an untrue non-null.
  - `IRetryableWriteOperation<TResult>.WriteConcern` → `WriteConcern?`. `RetryableWriteOperationExecutor.IsOperationAcknowledged` says "null means use server default write concern", and `AggregateToCollectionOperation`/`FindAndModifyOperationBase`/`RetryableWriteCommandOperationBase` can hold null. The annotated implementer `BulkUnmixedWriteOperationBase` returns a non-null `WriteConcern`, a narrower return, so no CS8766. `EndTransactionOperation.WriteConcern` is guarded and stays non-null.
  - `IOperationClock.OperationTime`/`OperationClock.OperationTime`/`NoOperationClock.OperationTime` → `BsonTimestamp?` (`NoOperationClock` returns null; the field is null until advanced). `AdvanceOperationTime(BsonTimestamp?)` if the body tolerates null; check `CoreSession` (1g).
  - `TResult` stays bare on every operation interface (callers choose the type argument; E3/E4 choose nullable ones).
  - `ICommandCreator.CreateCommand(OperationContext, ConnectionDescription)` stays non-null in and out. Every caller passes `context.Channel.ConnectionDescription` (C6 non-null), and every implementer returns a new document.
- **E3 (Tasks 2, 3): command results under 2d D3 option B.**
  - **`CommandOperationBase.ExecuteProtocol(Async)` (`:57/:81`)** always pass `CommandResponseHandling.Return`. `TCommandResult` stays bare, with **2 real `!`**: `channel.Command(…)!` (CS8603) and `channel.CommandAsync(…)!` (CS8619; the `!` also suppresses the nested `Task<T?>` → `Task<T>` conversion). Wording: `// invariant: CommandResponseHandling.Return always reads and deserializes the reply; only NoResponseExpected yields default`. The channel-source overloads forward and need nothing. (The 2d note's "`?` for the w:0 chain" does not apply here: `CommandOperationBase` never requests `NoResponseExpected`.)
  - **`AsyncCursor` killCursors (orig `:311/:329`)**: `ThrowIfKillCursorsCommandFailed(result!, …)`, **2 real `!`** with the same wording. killCursors uses `Return`, and the helper dereferences the result.
  - **`RetryableWriteCommandOperationBase` is the genuine `?` chain.** Its `GetResponseHandling` (`:213`) requests `NoResponseExpected` for unacknowledged writes, and `CommandWireProtocol` then returns default.
    - Shapes: `: IWriteOperation<BsonDocument?>, IRetryableWriteOperation<BsonDocument?>` (which brings `IExecutableInRetryableWriteContext<BsonDocument?>`); `Execute`/`ExecuteAttempt` → `BsonDocument?` and `ExecuteAsync`/`ExecuteAttemptAsync` → `Task<BsonDocument?>`, the virtual ones copied by every override; `GetPostWriteAction` → `Action<IMessageEncoderPostProcessor>?`.
    - Private `CommandArgs`: `BsonDocument? Command` (set right after construction in `GetCommandArgs`; read at `:145/:160` with **2 real `!`**, `// invariant: GetCommandArgs assigns Command before returning args`), with `List<BatchableCommandMessageSection>? CommandPayloads`, `Action<IMessageEncoderPostProcessor>? PostWriteAction` and `MessageEncoderSettings? MessageEncoderSettings`. The `IChannel` parameters are already nullable (D1), so those three need no `!`. Never `null!` for CS8618.
    - The annotated `BulkUnmixedWriteOperationBase` already stores the result in `BsonDocument? operationResult` (clean). `ClientBulkWriteOperation`'s `serverResponse` locals become `BsonDocument?`.

    **Alternative:** keep `BsonDocument` with 2 hybrid `!` at the `ExecuteAttempt(Async)` returns ("exception: unacknowledged w:0 writes return null as before"). Rejected for the D3 B reason (states a reachable null as non-null).
- **E4 (Tasks 1, 6): find-and-modify results are `TResult?` (the 1l P1 note).**
  - **`FindAndModifyOperationBase<TResult>`:** `: IWriteOperation<TResult?>, IRetryableWriteOperation<TResult?>` (unconstrained `TResult?` is legal in type-argument position at LangVersion 14). `Execute`/`ExecuteAttempt` → `TResult?` and the async twins → `Task<TResult?>`. Reason: findAndModify returns `value: null` when nothing matched, which `ElementDeserializer<TResult>(…, deserializeNull: false)` turns into `default`, and the D3 B channel result is already `TResult?`.
  - **`FindAndModifyValueDeserializer<TResult> : SerializerBase<TResult>` stays bare** (caller-chosen generic; Bson convention). It needs `Equals(object?)` and the directive only.
  - **`ElementDeserializer<TValue> : SerializerBase<TValue>` stays bare** (T1). `TValue value = default!;` is **one pass-through `!`**: `// invariant: none (deliberate, unchanged): returns default(TValue) when the element is absent or is BSON null with deserializeNull false; callers that can see that choose a nullable TValue or treat default as no value`. No `!`-free shape exists for an unconstrained `TValue` here. `MapReduceOperation.cs:138` writes the explicit `new ElementDeserializer<TResult[]?>(…)`, which is IL-identical and clears its CS8620.
  - **Consumer edit (T6):** the three `ExecuteWriteOperationAsync(…)!` at `MongoCollectionImpl.cs:414/446/489` (row 163, 1l P1) become unnecessary, because the inferred `TResult` is now `TProjection?`. Remove each `!` and its comment (IL-identical; a `!` that no longer suppresses anything fails "verified by removal"). The sync twins already return `TProjection?`.
  - **Alternative:** bare `TResult` with real `!` at the four `ExecuteAttempt(Async)`/`Execute(Async)` returns. That would be untrue: a no-match result is default. The MCI `!` would stay.
- **E5 (Task 5): `AggregateToCollectionOperation.ReadPreference` becomes `ReadPreference?` (the 2d note).**
  - `_readPreference` is assigned by neither constructor (`AggregateToCollectionOperation.cs:51–66`), and `WritableServerSelector.cs:101` already tests `_mayUseSecondary?.ReadPreference == null`. Shapes: `MayUseSecondary(ReadPreference? readPreference)`, `MayUseSecondary.ReadPreference`/`EffectiveReadPreference` → `ReadPreference?`.
  - **Consumer edits (annotation-only):**
    - `Core/Bindings/IBinding.cs` `IMayUseSecondaryCriteria.ReadPreference`/`EffectiveReadPreference` → `ReadPreference?` (2d D11 revisited, as the 2d note planned);
    - **one real `!`** at `Core/Clusters/ServerSelectors/WritableServerSelector.cs:81`: `new ReadPreferenceServerSelector(_mayUseSecondary.ReadPreference!)`, `// invariant: CanUseSecondaries returned true, and it returns false when _mayUseSecondary?.ReadPreference is null`. `[MemberNotNullWhen]` cannot name an interface property of a field. `:80` assigns into the now-nullable `EffectiveReadPreference` and needs none;
    - the 2d contract file's `Task4_pins` (`NullableInternalBindingsWireProtocolContractTests.cs:985–987`): the three `IMayUseSecondaryCriteria` assertions become `Nullable`, and the comment at `:983` is updated. Adjust its sweep allow-list or count if it covers those positions.
  - This also clears the shape probe's `MayUseSecondary` CS8604 at `AggregateToCollectionOperation.cs:179/195` (orig).
  - **Alternative:** keep `ReadPreference` non-null with a hybrid `!` where the operation constructs `MayUseSecondary`. Untrue: the facades leave it null when no read preference applies.
- **E6 (Task 1): `ReadConcernHelper` (the 2d and 1g notes).**
  - The four public helpers take `ConnectionDescription? connectionDescription` (`CommandWireProtocol` passes the D2 `ConnectionDescription?`), and all four return `BsonDocument?` (each returns null on a path). This clears `CommandWireProtocol.cs:378` and the hidden `:399`.
  - Private `AreSessionsSupported([NotNullWhen(true)] ConnectionDescription? connectionDescription)`: the body is `connectionDescription?.HelloResult.LogicalSessionTimeout != null || connectionDescription?.ServiceId != null`, so the snapshot branch's `connectionDescription.MaxWireVersion` (`:56`) narrows without a `!`. **Probe CS8762 on all four TFMs.** If the compiler cannot verify the attribute, drop it and use one real `!` at `:56`.
  - `GetReadConcernForFirstCommandInTransaction` (orig `:48`): `session.CurrentTransaction!` is **real** (1g note: the only caller, `CommandWireProtocol.cs:397`, is inside `if (_session.IsInTransaction)`, and `[MemberNotNullWhen]` does not cross the call). The following `TransactionOptions.ReadConcern` (1e `ReadConcern?`) flows into the private `ToBsonDocument(…, ReadConcern readConcern)`, which dereferences it. Use a real `!` if `CoreSession.StartTransaction`/`CoreTransaction` creation always fills the read concern from the effective defaults (verify `CoreSession`, `TransactionOptions` merging); otherwise use the hybrid form.
  - `ToBsonDocument` `:81` `session.OperationTime!` is **real**: the `shouldSendAfterClusterTime` local includes `session.OperationTime != null`, and a bool local does not narrow.
  - **Alternative:** `ReadConcern? readConcern` on the private `ToBsonDocument`. Rejected: its body dereferences.
- **E7 (Task 2): the retryable contexts and executors.**
  - **`RetryableReadContext`/`RetryableWriteContext`:** `IRandom? random = null` (the body does `random ?? DefaultRandom.Instance`); the fields `IChannelHandle? _channel`/`IChannelSourceHandle? _channelSource` (null before selection, after `ReplaceChannelSource`, after a failed acquisition and after `Dispose`).
  - **The `Channel`/`ChannelSource` properties stay non-null**, with **4 hybrid `!`** in their getters: `// invariant: operations and executors read it only after SelectServer and AcquireChannel succeeded; exception: null before server selection, after a failed acquisition and after Dispose (RetryableWriteOperationExecutor tests context.Channel is null), returned as before`.
  - `SelectServer(Async)(OperationContext, IReadOnlyCollection<ServerDescription>? deprioritizedServers)` (the 2d note; the bindings take `?` since D11).
  - **Executors:** `HashSet<ServerDescription>? deprioritizedServers` locals, `Exception? originalException`, `ServerDescription? server`, and `UpdateServerList`/`ShouldRetry` parameters per their bodies: P3 if they tolerate null; otherwise a real `!` where every catch path follows a successful `SelectServer`, or the hybrid form. The code wins; record which. The net6.0+ `InnerException` sites (orig `RetryableReadOperationExecutor.cs:148/150`, `RetryableWriteOperationExecutor.cs:202`) get `Exception?` locals with a real `!` (or P3 on `RetryabilityHelper.IsRetryableReadException` if its body tolerates null). Record the TFMs served.
  - **Alternative (measured):** `IChannelHandle? Channel`/`IChannelSourceHandle? ChannelSource`, which is truthful but costs 101 new sites in 26 files (about 80–90 `!` at operation dereferences). The 2c C1 precedent chose the truthful shape at about 8 readers; at about 90 the user may prefer it anyway. The C6 precedent (a non-null `IChannel.ConnectionDescription` with one `!` in the getter) supports the recommendation.
- **E8 (Task 3): cursors.**
  - `AsyncCursor<T>.Current` and `ChangeStreamCursor<T>.Current` (T5) return their nullable fields with the 1e note's **pass-through `!`**: `// invariant: none (deliberate, unchanged): null before the first MoveNext and after MoveNext returned false; IAsyncCursor<T>.Current is defined only after MoveNext returned true`. `IAsyncCursor<T>.Current` is non-null (1e).
  - `AsyncCursor` fields: `_currentBatch`/`_firstBatch`/`_channelSource`/`_session` become `?` (each is nulled after consumption or `Dispose`). Their in-body readers narrow or take a real `!`.
  - Constructor parameters: `BsonValue? comment` (the read operations pass their nullable `_comment`; shape-probe CS8604 in Find/Aggregate/ListCollections/ListIndexesUsingCommand), `BsonDocument? postBatchResumeToken`, `IReadOnlyList<TDocument>? firstBatch` only if a creator passes null (verify). `ICoreSessionHandle session`/`IChannelSource channelSource` stay guarded and non-null.
  - `AsyncCursorEnumerator`: `IEnumerator<TDocument>? _batchEnumerator`; `object? IEnumerator.Current` (BCL shape on net6.0+; oblivious on net472, so no CS8766 there). `AsyncCursorSourceEnumerator`: `IEnumerator<TDocument>? _cursorEnumerator`.
  - `CursorBatchDeserializationHelper.cs:49`: `batch.Slice` (`IByteBuffer?` from `RawBsonArray`?) into `ByteBufferStream(IByteBuffer, …)`. Use a real `!` if the batch comes from a raw array read from a reply (verify the Bson shape), else hybrid.
  - **Alternative for `Current`:** a private `NonNull…` accessor. Rejected by 1l P4 (adds IL).
- **E9 (Task 7): `ClientBulkWriteOperation` (the 1j and 2d notes).**
  - `_idsMap` → `Dictionary<int, object?>` (readonly, `new()`; clears the CS8620 at orig `:92` against D6's `IdsMap`).
  - Constructor `ClientBulkWriteOptions? options` (every read is `options?.`; clears `MongoClient.cs:510`).
  - `ToClientBulkWriteResult` → `ClientBulkWriteResult?` (`return null` at orig `:404/:409`), with the `partialResult` locals `?` into the 1j `ClientBulkWriteException(…, ClientBulkWriteResult? partialResult, …)`. `ToFinalResultsOrThrow` keeps a non-null return with **one real `!`** at `return result!`: null results arise only when `Errors.Count > 0`, and that throws first.
  - Orig `:382` `(operationResponse["errmsg"]?.AsString)!` gets **one real `!`**, parenthesized. Wording: `// invariant: the BsonDocument indexer throws for a missing element and never returns null, so the ?. is dead`. The `?.` stays (the 1j note's "drop it" would change the IL).
  - `errInfo` `BsonDocument?` into `BulkWriteOperationError(…, BsonDocument? details)` (E10); `BulkWriteRawResult.TopLevelException` → `Exception?`; `ConcernErrors` stays non-null (initializer); `GetIndividualResultsCursor` → `IAsyncCursor<BsonDocument>?` (returns null); `_let` `BsonDocument?`.
  - **Alternative for `ToFinalResultsOrThrow`:** a `ClientBulkWriteResult?` return through `IWriteOperation<ClientBulkWriteResult?>`. That makes `MongoClient.BulkWrite` need a `!`. Rejected.
- **E10 (Task 7): the bulk results, errors and the `ExceptionMapper` half.**
  - `BulkWriteOperationError`: `Message` stays non-null. `ClientBulkWriteOperation` takes E9's `!`; `BulkWriteBatchResult` reads `errmsg` through the indexer, so verify whether its cast needs a `!`. `Details` → `BsonDocument?`.
  - `BulkWriteConcernError`: `CodeName`/`Details` → `?` (`this(code, null, message, details)`).
  - `MongoBulkWriteOperationException.WriteConcernError` and `BulkWriteBatchResult.WriteConcernError` → `BulkWriteConcernError?`; `CreateWriteConcernError` returns `?`; `BulkWriteBatchResultCombiner`'s `LastOrDefault(e => e != null)` result is `?`.
  - **`BulkWriteBatchResult.Create(…, BsonDocument? writeCommandResponse, …, MongoWriteConcernException? writeConcernException)`** (its body tests `writeCommandResponse != null`) clears `BulkUnmixedWriteOperationBase.cs:182/184`. **`BulkWriteBatchResultCombiner.CreateResultOrThrowIfHasErrors(ConnectionId? connectionId, …)`** clears `:278`, which passes `channel?.ConnectionDescription.ConnectionId`. Check the `MongoBulkWriteOperationException(ConnectionId, …)` constructor it reaches: if that constructor is guarded or annotated non-null, the combiner needs a hybrid `!` there instead, with the 1g `channel?` evidence. Record which.
  - `GetValue("codeName", null)`-style casts → `(string?)`/`(BsonDocument?)` (IL-identical).
  - **`BulkWriteOperationResultConverter`** (the 2a/2d `ExceptionMapper` half):
    - `ToWriteConcernResult(…)` → `WriteConcernResult?` (returns null when unacknowledged);
    - private `MongoBulkWriteOperationException? bulkWriteException` (the public overload passes null);
    - the `ExceptionMapper.Map` results are `Exception?` locals tested `!= null` (clean);
    - `new MongoWriteConcernException(connectionId, message, writeConcernResult)`: the 1e/1j constructor shape decides between P3-clean, a real `!` (an exception path implies an acknowledged result) or a hybrid `!`;
    - `new List<WriteConcernResult?>(new[] { writeConcernResult })` (IL-identical type argument) or a real `!`, whichever is true;
    - orig `:112` `() => upsert.Id` is E13.
  - The annotated consumers `WriteConcernError.cs`, `BulkWriteError.cs`, `BulkWriteUpsert.cs`, `MongoBulkWriteException.cs` and `BulkWriteOperationResult.cs` are clean with the directive alone. Re-check after the shapes change. `WriteRequest.CorrelationId` stays `int?` (1j note).
- **E11 (Task 6): write requests.** The optional `init` members of `DeleteRequest`/`UpdateRequest` become `?`: `Collation? Collation`, `BsonValue? Hint`, `BsonDocument? Sort`, `IEnumerable<BsonDocument>? ArrayFilters`. That clears 14 `MongoCollectionImpl.cs:654–708` sites with no edit. `Filter`/`Update`/`InsertRequest.Document` stay non-null (constructor-guarded; every creator uses the constructor). `WriteRequest.CorrelationId` stays `int?`. The private request serializers in `RetryableDelete/UpdateCommandOperation`/`BulkInsertOperation` read the members with conditional `Add` (E13 where a factory dereferences). **Alternative:** none truthful.
- **E12 (Task 8): admin operations.**
  - `CreateSearchIndexRequest(string? name, SearchIndexType? type, BsonDocument definition)` and `string? Name` (the 1j note; the body already omits a null name). This clears `MongoCollectionImpl.cs:1776`.
  - `CreateIndexRequest` optional auto-properties → `?` (`AdditionalOptions`, `Collation`, `DefaultLanguage`, `LanguageOverride`, `Name`, `PartialFilterExpression`, `StorageEngine`, `Weights`, `WildcardProjection`; `TryGetValue` local `BsonValue?`). `Keys` stays guarded and non-null.
  - `CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(…, BsonDocument? encryptedFields, …)` and the `DropCollectionOperation` twin (clear `MongoDatabase.cs:637/685`). The private constructor takes `Feature? supportedFeature`, and the short constructor passes `supportedFeature: null`.
  - The "namespace not found" catches return `ex.Result` (`MongoCommandException.Result` is `BsonDocument?` since 1e): `DropCollectionOperation` ×2, `DropIndexOperation` ×2, `DropSearchIndexOperation` ×2 get **real `!`** (2d D5 precedent: the exception that `ShouldIgnoreException` matched was built from the reply document). The results stay `BsonDocument`.
  - **`CompositeWriteOperation<TResult>`**: `TResult result = default;` returned after a loop over guarded non-empty `operations`. Use one real `!` at the return if the constructor guards non-empty (verify), else pass-through. `string? operationName` (the short constructor passes null).
  - **Alternative for `ex.Result`:** `IWriteOperation<BsonDocument?>` on the drop operations, which states a null that the catch never produces.
- **E13 (Tasks 1–8): the conditional-`Add` factory idiom.** In `{ "name", () => _x.Value, _x.HasValue }` and `{ "name", () => _y.ToBsonDocument(), _y != null }` the factory lambda does not see the condition. The shape probe measures **79 sites in 24 files**: 58 CS8629, 16 CS8602, 4 CS8603, 1 CS8604. The largest are `CreateIndexRequest` 16, `FindOperation` 11 and `CreateCollectionOperation` 8. Follow the 1e `Collation.cs:429–436` and 2c `HelloHelper.cs:59–60` precedent: a `!` inside the factory (`_x!.Value`, `_y!.ToBsonDocument()`; `!` on a `Nullable<T>` suppresses CS8629) with `// invariant: Add invokes the factory only when its condition (_x.HasValue) is true`. Expect about 79 `!`, counted by removal. **Alternative:** a nullable pragma pair around each command builder (about 25 new pragmas). Rejected: the user flagged the existing two.
- **E14 (Tasks 4, 5, 7): nested result and data classes** (`AggregateOperation.AggregateResult`, `DistinctOperation.DistinctResult`, `BulkMixedWriteOperation.Batch`, `ClientBulkWriteOperation.BulkWriteRawResult`, `ChangeStreamCursor.ResumeValues`).
  - Public fields or auto-properties become `?` where a reader tests null or they stay default until set: `AtClusterTime`, `PostBatchResumeToken`, `CollectionNamespace`, `ResumeAfter`/`StartAfter`/`StartAtOperationTime`, `TopLevelException`. `TResult[]? Results`/`TValue[]? Values` where `ArraySerializer.Deserialize` (`T[]?`) is stored.
  - Members always assigned by their single creator right after construction (`Batch.Requests`/`IndexMap`/`WriteConcern`/`Result`) become `?` + real `!` at the read, or stay non-null only if the compiler accepts it without `null!`. Never `null!`.
  - The deserializers' `AggregateResult result = null` locals → `AggregateResult?`. The returns get a real `!` if the reply always contains the cursor document, else `?` on the private `Deserialize` contract. Follow the serializer base shape: `SerializerBase<AggregateResult>` returning `AggregateResult` with a hybrid `!` when a malformed reply could leave it null.
- **E15 (Task 2): `EndTransactionOperation` and the command-operation encoder settings.**
  - `EndTransactionOperation(BsonDocument? recoveryToken, WriteConcern writeConcern)` (the short constructor passes `recoveryToken: null`; the command adds it conditionally) clears `CoreSession.cs:435/442`.
  - `MessageEncoderSettings? MessageEncoderSettings` on `EndTransactionOperation`: never set by product code (grep: no assignment outside tests), so always null.
  - **`CommandOperationBase(…, MessageEncoderSettings? messageEncoderSettings)`**, with `ReadCommandOperation`/`WriteCommandOperation` copying it. The base does **not** guard it, it flows into `IChannel.Command(…, MessageEncoderSettings?)` (D1), and `EndTransactionOperation` passes null (2c/2d I1 precedent). The `MessageEncoderSettings` property follows.
  - Orig `:180` `TransactionHelper.UnpinServerIfNeededOnRetryableCommitException(operationContext.Session.CurrentTransaction!, exception)` takes a real or hybrid `!` (commit runs inside a transaction; verify `CoreSession.CommitTransaction` state checks).
  - `ReadCommandOperation`'s two `_command`/`_commandCreator` fields (each constructor sets one) become `?`, read through the branch that tested which is set. The code wins.
- **E16 (all tasks): routine shapes.**
  - `Equals(object? obj)` ×5 (CS8765).
  - `(string?)`/`(BsonDocument?)` casts of `GetValue(…, null)` (6) and `BsonValue?` locals for `TryGetValue` (IL-identical, 2d precedent).
  - `string? operationName = null`-style defaulted parameters (`BulkMixedWriteOperation`, `ReadCommandOperation`, `WriteCommandOperation`, `RetryableWriteOperationExecutor`'s `null` default at orig `:28/:102`).
  - The net6.0+ `LastOrDefault` results become nullable types, not `!`, wherever they land in a nullable slot (row 67).
  - `IndexNameHelper.cs:41` `value.ToString()!` is real on net6.0+ (BsonValue overrides return non-null).
- **E17 (all tasks): `Try*` and flow attributes.** The only `Try*` declaration is `AsyncCursor.TryMoveNext(out bool hasMore)` (value-type out, no attribute). Any private `Try*` added or found takes `[NotNullWhen(true)]` on its `out`, and a `Try*` string input takes `[NotNullWhen(true)] string?` (BCL precedent). Expected flow attributes:
  - `[NotNullWhen(true)]` on `ReadConcernHelper.AreSessionsSupported` (E6);
  - any compiler-verified `[MemberNotNull(nameof(_x))]` on a private `Ensure…`/`Initialize…` helper (one attribute per member: no `params string[]`, CS3016).

  Every other attribute is a Ruling (verify by removal; no CS8762/CS8774/CS8775).
- **E18 (all tasks): sync/async twins are annotated identically.** The 83 files declare 150 `Execute*` and 96 `*Async` members, and 65 `async` methods: every `Execute`/`ExecuteAsync`, `ExecuteAttempt`/`ExecuteAttemptAsync`, `ExecuteProtocol`/`ExecuteProtocolAsync`, `SelectServer`/`SelectServerAsync`, `AcquireChannel`/`AcquireChannelAsync`, `GetMore`/`GetMoreAsync`, `KillCursors`/`KillCursorsAsync`, `MoveNext`/`MoveNextAsync`, `Resume`/`ResumeAsync` and the executor pairs. A `!` on one twin has its counterpart on the other twin with the same wording, unless a TFM-specific API differs (record it). `AssertAsyncTwinParity` pins it.
- **E19 (Task 5): change streams.**
  - The `IChangeStreamOperation<TResult>` properties `ResumeAfter`/`StartAfter` → `BsonDocument?` and `StartAtOperationTime` → `BsonTimestamp?` (set from nullable 1j `ChangeStreamOptions`; clears `ChangeStreamHelper.cs:139/141/142`), with `ChangeStreamOperation` copying them. `Collation?`/`Comment?` per E1a. `ReadConcern` stays guarded (E1b).
  - `GetInitialPostBatchResumeTokenIfRequired` → `BsonDocument?` and `GetInitialOperationTimeIfRequired` → `BsonTimestamp?` (orig `:434/:446/:451`).
  - `ChangeStreamCursor(…, BsonDocument? initialStartAfter, BsonDocument? initialResumeAfter, BsonTimestamp? initialStartAtOperationTime, BsonDocument? postBatchResumeToken, …)`, with `_documentResumeToken`/`_postBatchResumeToken`/`_current` `?` and `ResumeValues` members `?` (E14).
  - `RawBsonDocument? lastRawDocument` local. The resume-token update logic is untouched.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson and 1e–2d:
- guard → non-null; null meaningful → `?`;
- unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required (rows 2/80);
- P3: non-defaulted parameters whose bodies accept null → `?`;
- `Equals(object?)`;
- `Try*` → `[NotNullWhen(true)] out T?`; a `Try*` string input → `[NotNullWhen(true)] string?`;
- **implementers copy their interface's exact shapes** (row 160): every operation against `IReadOperation<T>`/`IWriteOperation<T>`/`IRetryableReadOperation<T>`/`IRetryableWriteOperation<T>`/`IExecutableInRetryable*Context<T>`/`ICommandCreator`; `ChangeStreamOperation<T> : IChangeStreamOperation<T>`; `AsyncCursor<T> : IAsyncCursor<T>, ICursorBatchInfo` (1e); `ChangeStreamCursor<T> : IChangeStreamCursor<T>` (1e); the enumerators against `IEnumerator<T>`/`IAsyncEnumerator<T>` (BCL); `OperationClock`/`NoOperationClock : IOperationClock`; `MayUseSecondary : IMayUseSecondaryCriteria` (E5); the serializers against Bson `SerializerBase<T>`/`IBsonSerializer<T>` (1c); `RetryableWriteCommandOperationBase` subclasses against its abstract members (E2/E3);
- `T?` fields plus flow or a true `!`, never `null!`/`default!` to silence CS8618 (E4's `default!` is a pass-through on a local, not a CS8618 silencer);
- flow attributes on private and internal members where they are true and compiler-verified, with no `[MemberNotNullWhen]` the compiler cannot verify (CS8775), no `[MemberNotNull(params string[])]` (CS3016), and override copies of base flow attributes (CS8765);
- the 1e exception rule;
- the row 54 net472 convention: `string.IsNullOrEmpty` does not narrow on net472 (none of the 83 files uses it today);
- row 67 (`?` with no `[return: NotNullIfNotNull]` when every result lands in a nullable slot);
- **2c/2d lessons:**
  - `x!` as an argument or as an extension-method receiver suppresses the warning but does **not** narrow `x` (each later use needs its own `!`; put the `!` on a `x!.Member` read or on the local's initializer);
  - an earlier `?.` on a value makes later dereferences of it warn (44 `?.` in the 83 files);
  - `[MemberNotNull]` on an early-return path proves only what the early return tested;
  - a warned argument hides later sites in the same method.

## Reverse dependencies (survey at `6c5ce8e8d3`; verify in each task's build)

The annotated files that reference a 2e type were found with `grep -lw <Type>` over the `grep -rl '^#nullable enable'` set (`revdeps.txt`):
- the facades: `MongoCollectionImpl.cs` (about 30 operation and request types), `MongoDatabase.cs`, `MongoClient.cs`, `ChangeStreamHelper.cs`, `IOperationExecutor.cs`/`OperationExecutor.cs` (`IReadOperation`/`IWriteOperation`);
- GridFS: `GridFSBucket.cs`, `GridFSForwardOnlyUploadStream.cs`, `GridFSForwardOnlyDownloadStream.cs`, `GridFSSeekableDownloadStream.cs` (`FindOperation`, bulk/index/drop operations, `RetryabilityHelper`/`OperationRetryBackpressureConstants`);
- the 1j/1e result and model types: `WriteModel.cs` (requests, `WriteRequestType`), `WriteConcernError.cs`, `BulkWriteError.cs`, `BulkWriteUpsert.cs`, `MongoBulkWriteException.cs`, `ClientBulkWriteResult.cs`, `MapReduceOptions.cs` (`MapReduceOutputMode`), `Core/IAsyncCursor.cs`/`Core/IAsyncCursorSource.cs` (the enumerable adapters);
- settings: `ClientSessionOptions.cs`, `Core/Bindings/CoreSessionOptions.cs`, `MongoClientSettings.cs`, `TransactionExecutor.cs` (`RetryabilityHelper` constants);
- the 1g Operations files `BulkUnmixedWriteOperationBase.cs` (implements `IRetryableWriteOperation`, `IExecutableInRetryableWriteContext`; uses the executors, `BulkWriteBatchResult`, `BulkWriteBatchResultCombiner`, the requests) and `BulkWriteOperationResult.cs`;
- 2d: `Core/Bindings/CoreSession.cs` (`Abort/CommitTransactionOperation`, `OperationClock`, `RetryableWriteContext`, the write executor), `Core/Bindings/EndTransactionReadWriteBinding.cs`, `Core/WireProtocol/CommandWireProtocol.cs` (`ReadConcernHelper`, `QueryHelper`, `RetryabilityHelper`), `ClientBulkWriteOpsSectionFormatter.cs` (`ElementNameValidatorFactory`, `UpdateType`);
- 2c: `Core/Clusters/ServerSelectors/WritableServerSelector.cs` (`MayUseSecondary`), `Core/Misc/SizeLimitingBatchableSourceSerializer.cs`.

| Annotated consumer | 2e member | Directive-only result | Fix | Task |
|---|---|---|---|---|
| `CommandWireProtocol.cs:378` (+ hidden `:399`) | `ReadConcernHelper` `connectionDescription` | CS8604 | E6 `ConnectionDescription?` | 1 |
| `MongoCollectionImpl.cs:1186`, `MongoDatabase.cs:775`, `MongoClient.cs:584` callers | `IRead/IWriteOperation.OperationName` | clean now; predicted CS8604 ×8–12 under E2 | private `string? operationName` (consumer edit, P3) | 1 |
| `CoreSession.cs:435/442` | `Abort/CommitTransactionOperation(recoveryToken)` | CS8604 ×2 | E15 `BsonDocument?` | 2 |
| `MongoCollectionImpl.cs` 37, `MongoDatabase.cs` 6, `GridFSBucket.cs` 5, `MongoClient.cs` 2 | find/count/distinct/list/map-reduce properties | CS8601 ×50 | E1a clears 38; **E1b: 12 `!`** (MCI `:749/881/909/936/1085/1115/1172`, MDB `:570`, GridFS `:740/765/787/803`) | 4 |
| `MongoCollectionImpl.cs` 12, `MongoDatabase.cs` 12, `ChangeStreamHelper.cs` 5 | aggregate/aggregate-to-collection/change-stream properties | CS8601 ×29 | E1a/E19 clear 27; **E1b: 2 `!`** (MCI `:733`, MDB `:549`) | 5 |
| `IBinding.cs` (`IMayUseSecondaryCriteria`), `WritableServerSelector.cs:81`, 2d `Task4_pins` | `MayUseSecondary.ReadPreference` | clean now | E5: `ReadPreference?` + 1 real `!` + test update | 5 |
| `MongoCollectionImpl.cs` 36 (`:654–708` requests; find-and-modify initializers) | requests, find-and-modify properties | CS8601 ×36 | E11/E1a; **remove 3 `!`** at `:414/446/489` (E4) | 6 |
| `BulkUnmixedWriteOperationBase.cs:182/184/278`, `MongoClient.cs:510`, `MongoCollectionImpl.cs` 3, `GridFSForwardOnlyUploadStream.cs:297` | bulk results, `ClientBulkWriteOperation(options)`, `BulkMixedWriteOperation` properties | CS8604 ×4, CS8601 ×4 | E10/E9/E1a; **E1b: 2 `!`** (MCI `:840`, upload stream `:297`) | 7 |
| `MongoCollectionImpl.cs` 16, `MongoDatabase.cs` 14, `GridFSBucket.cs` 3 | admin operation properties, `CreateIndexRequest`, `CreateSearchIndexRequest(name)`, `encryptedFields` | CS8601 ×30, CS8604 ×3 | E1a/E12; **E1b: 3 `!`** (MCI `:1575`, GridFS `:629/643`) | 8 |
| `WriteModel.cs`, `WriteConcernError.cs`, `BulkWriteError.cs`, `BulkWriteUpsert.cs`, `MongoBulkWriteException.cs`, `ClientBulkWriteResult.cs`, `BulkWriteOperationResult.cs`, `IOperationExecutor.cs`, `OperationExecutor.cs`, `IAsyncCursor.cs`, `IAsyncCursorSource.cs`, `MapReduceOptions.cs`, the GridFS download streams, the settings files, `TransactionExecutor.cs`, `EndTransactionReadWriteBinding.cs`, `ClientBulkWriteOpsSectionFormatter.cs`, `SizeLimitingBatchableSourceSerializer.cs` | requests, errors, interfaces, adapters, constants | clean | non-null shapes, `string?`/`WriteConcern?` contract changes re-checked | 1–8 |

Directive-only consumer sites by task: T1 1, T2 2, T3 0, T4 50, T5 29, T6 36, T7 8, T8 33 = 159. **Expected consumer edits:**
- 19 E1b `!`;
- E5's `IBinding.cs`, `WritableServerSelector.cs:81` and 2d test update;
- E2's three private `string? operationName` parameters;
- E4's three `!` removals.

Any further annotated consumer that warns is a Ruling: fix it annotation-only in the consumer (or adjust the 2e shape if the consumer is right), and list the file in the report.

**Annotated-callee / oblivious-caller silence:** between tasks, an annotated consumer that references a not-yet-annotated operation stays silent. Each task therefore fixes exactly the consumer sites of the operations it annotates (the per-task counts above). The Linq3 (`Linq3Implementation`) and `Authentication` callers of operation types stay oblivious until 2f–2i; record any operation shape they will meet as a note for later.

## Carry-forward decisions that land in 2e (from `src/MongoDB.Driver/AGENTS.md` "Notes for later sub-passes")

| Note | Placed in |
|---|---|
| 2d: `CommandOperationBase.cs:57/81` `TResult?` results | E3 (T2): 2 real `!` (always `Return`) |
| 2d: `AsyncCursor.cs:300/317` killCursors results | E3 (T3): 2 real `!` |
| 2d: `RetryableWriteCommandOperationBase.cs:141` genuine `?` chain, w:0 requester `:213`, `GetPostWriteAction` null | E3 (T2): `BsonDocument?` type arguments, `Action<…>?` |
| 2d: `ReadConcernHelper` receives `ConnectionDescription?`; `[NotNullWhen(true)]` on `AreSessionsSupported` | E6 (T1), with the CS8762 probe |
| 2d: `AggregateToCollectionOperation.ReadPreference` WILL become nullable; `WritableServerSelector.cs:81` one real `!`; 2d `Task4_pins` | E5 (T5) |
| 2d: `ClientBulkWriteOperation._idsMap` → `Dictionary<int, object?>` | E9 (T7) |
| 2d: `RetryableReadContext.cs:68/84`/`RetryableWriteContext.cs:71/89` `deprioritizedServers?`; executors start with null | E7 (T2) |
| 2d: `CursorBatchDeserializationHelper` uses `GetOrDefault` | T3: directive check against D7 (`GetOrDefault<T>` bare, explicit `?` type argument where a null default is passed) |
| 2a/2c/2d: `BulkWriteOperationResultConverter.cs:35/38` `ExceptionMapper` half | E10 (T7) |
| 1l/HANDOFF: `MongoCollectionImpl` 18 direct assignments + `:840`; `MongoDatabase` 9 reads (`:549/570/601/602/604/654/676/689/738`) | E1 (T4–T8). **Code vs note:** the directive-only probe shows 104/32 sites (options as well as concerns); E1a clears all but the 10 MCI and 2 MDB reads into guarded setters (MDB `:601/602/604/654/676/689/738` clear: unguarded `AggregateToCollection`/`CreateCollection`/`CreateView`/`DropCollection`/`RenameCollection` properties) |
| 1m: `GridFSBucket.cs:629/643/686` + 4 `GetReadConcern()`; `GridFSForwardOnlyUploadStream.cs:297` | E1 (T4/T7/T8): `:686` clears (`DropCollectionOperation.WriteConcern?`); `:629/643`, the 4 reads and `:297` get M4 hybrid `!` |
| 1j/1l: `CreateSearchIndexRequest(string? name)` | E12 (T8) |
| 1j: `ClientBulkWriteOperation.cs:382` dead `?.AsString`; `ToClientBulkWriteResult` `?`; Core `BulkWriteOperationError`/`BulkWriteConcernError`/`MongoBulkWriteOperationException` shapes | E9/E10 (T7); the `?.` stays (IL), with a parenthesized real `!` |
| 1l: `FindAndModifyValueDeserializer`/`FindOneAnd*Operation` `TResult?`; `MongoCollectionImpl.cs:414/446/489` | E4 (T1/T6): `TResult?` on the operation results; remove the 3 MCI `!` |
| 1e: `AsyncCursor`/`ChangeStreamCursor` `Current` | E8 (T3), E19 (T5): pass-through `!` |
| 1g: `ReadConcernHelper.cs:48` `CurrentTransaction` | E6 (T1): real `!` |
| 1g: test doubles with `IsInTransaction == true` and null `CurrentTransaction` (`WriteConcernHelperTests.cs:68`, `RetryableRead/WriteOperationExecutorTests`, `ReadConcernHelperTests.cs:199`) | no action (tests stay nullable-disabled); re-check they still pass |

**Already DONE in 2d (not in 2e, despite the roadmap row):** `TransactionActivityScope`, `ICoreSessionInternal`, `ICoreSessionExtensions` and `ClientBulkWriteOpsSectionFormatter` (all `Core/Bindings`/`Core/WireProtocol`). The docs task corrects the roadmap row (controller; uncommitted).

**Not in 2e (stay open; do not touch):** the SASL/GSSAPI/OIDC notes (`SaslAuthenticator`, `MongoDBX509Authenticator`, `AuthenticationHelper.cs:30/48`, `GssapiSaslMechanism.cs:106`, the OIDC `GetEnvironmentVariable` callers: 2f); Linq3 (`MongoQuery`, `MongoQueryProvider`, `ClientSideProjectionTranslator`, the translators: 2g–2i); the 2a/2b `Optional`/M.E.Logging bump notes.

## Scope decisions

Survey at `6c5ce8e8d3`, with `bash -c` over `find` and `grep -q '^#nullable enable'`:
- `Core/Operations/` has 88 `.cs` files including `ElementNameValidators/` (4). Five were annotated in 1g: `BulkUnmixedWriteOperationBase`, `BulkWriteOperationResult`, `ElementNameValidators/ReplacementElementNameValidator`, `UpdateElementNameValidator` and `UpdateOrReplacementElementNameValidator`.
- Unannotated: **83** (13,238 lines), all internal (see Goal).

Judgment calls:
- **Eight annotation tasks**, against the requested 6–8 and at most about 15 files each (T1 15, T2 9, T3 6, T4 12, T5 4, T6 12, T7 12, T8 13). Line counts run 1,025–2,455 per task.
  - **T5 has only 4 files but 1,627 lines.** It carries the aggregation/change-stream semantics, the E5 cross-folder edits and 29 consumer sites, and it stays alone so `aggregation-reviewer` can focus.
  - **T2 has 9 files** but owns retry, the contexts, the command result chain and `EndTransactionOperation`, the riskiest semantics.
- **Contracts and helpers first (T1).** The annotated `CommandWireProtocol` already calls `ReadConcernHelper`/`QueryHelper`/`RetryabilityHelper`, and every operation implements the T1 interfaces. `ElementDeserializer` rides along because both T4 (`MapReduceOperation`) and T6 (`FindAndModifyValueDeserializer`) consume it.
- **Cursors (T3) before read operations (T4) and aggregation (T5)**, which construct `AsyncCursor` with their nullable `_comment`.
- **Write requests ride with the CRUD write operations (T6), not with bulk (T7).** The `RetryableInsert/Update/DeleteCommandOperation` serializers read the request members; the bulk operations consume both.
- **`CompositeWriteOperation` rides with the admin operations (T8)**, its only creators (`CreateCollectionOperation`/`DropCollectionOperation` with encrypted fields).
- **`MapReduceOutputToCollectionOperation` rides with the map-reduce read family (T4)**: it shares `MapReduceOperationBase`.
- **Docs go into `src/MongoDB.Driver/AGENTS.md`** ("Nullable annotations": the intro sentence, a Status paragraph, "Pass 2e decisions", the release-note section "None: internal only", the review list, notes for later, pre-existing issues) plus the root `AGENTS.md` progress sentence. `Core/Operations/AGENTS.md` gets no nullable section (2a–2d precedent); stale statements found by the tasks are fixed there in one sentence each.

## Plan-premise doubts (verify; the code wins)

1. **The roadmap's "split in 2"** is realized as one plan with a half boundary after T4 (2e-1/2e-2), not as two plans. If the user wants two ledgers, cut after T4 and give 2e-2 its own final reviews.
2. **The 1l/HANDOFF counts "MongoCollectionImpl 18 direct + `:840`, MongoDatabase 9" are not the directive-only reality.** The probe shows 104 and 32 sites, because every nullable option assignment also warns, not only the concern reads. They are also not the post-policy reality: under E1a only 10 MCI and 2 MDB sites remain, all reads into guarded setters. Several listed MDB lines (`:601/602/604/654/676/689/738`) clear with no `!`.
3. **The roadmap row lists `TransactionActivityScope`, `ICoreSessionInternal` and `ClientBulkWriteOpsSectionFormatter` as 2e carry-forwards**, but 2d annotated them (they live in `Core/Bindings`/`Core/WireProtocol`).
4. **The 2d note "`?` for the w:0 chain" at `CommandOperationBase`** does not apply: `CommandOperationBase` always passes `Return`. Only `RetryableWriteCommandOperationBase` requests `NoResponseExpected` (E3).
5. **`CommandOperationBase` does not guard `messageEncoderSettings`, and `EndTransactionOperation.MessageEncoderSettings` is never assigned in product code**, so commit/abort always send null settings (E15). Not a bug (the wire layer tolerates null since I1/D8), but the "guarded" assumption in some briefs would be wrong.
6. **E7 is a genuine trade-off with a measured cost**: truthful nullable `Channel`/`ChannelSource` costs about 101 sites. The plan recommends the C6-style getter `!` (4 hybrid). The user may prefer truthfulness.
7. **The 1j note "drop the dead `?.` at `ClientBulkWriteOperation.cs:382`"** conflicts with annotation-only (removing `?.` changes IL); E9 keeps it with a parenthesized `!`.
8. **Counts are probe-based lower bounds.** Warned arguments hide later sites (`CommandWireProtocol.cs:399`), E2's `OperationName` change creates consumer sites the probes could not see, and the shape heuristic over-includes initializer-backed auto-properties and skips `init` members.

## The annotation audit

As in 1b–2d:
1. `python3 .superpowers/scratch/enable-nullable.py <files>`.
2. Grep null-relevant lines per file **with `bash -c`**: `= null`, `== null`, `!= null`, `is null`, `is not null`, `?.`, `??`, `??=`, ` as `, `Ensure.`, `return null`, `return default`, `default(`, `TryGetValue`, `TryGetElement`, `GetValue(`, `out `, `HasValue`, `.Value`, `() =>`, `CurrentTransaction`, `IsInTransaction`, `OperationTime`, `ClusterTime`, `Channel`, `ChannelSource`, `ConnectionDescription`, `Result`, `RecoveryToken`, `WriteConcern`, `ReadConcern`, `ReadPreference`, `Comment`, `Collation`, `Hint`, `Let`, `Dispose`, `override`, `new `, `LastOrDefault`, `FirstOrDefault`, `InnerException`, `ToString()`.
3. Decide every member (public, internal and private) from the body, its setter or guard, its initializer, every constructor and every product creator (E1).
4. Build all four TFMs.
5. Fix annotations first, and use `!` only with a true (or hybrid) invariant.

**Expected directive-only files** (silent in the probe and expected to stay shape-free): `ICommandCreator`, `IOperationClock` (unless E2's `BsonTimestamp?` reaches the interface: expected to change), `RetryabilityHelper`, `ElementNameValidatorFactory`, `UpdateType`, `WriteRequestType`, `MapReduceOutputMode`, `AsyncCursorEnumerableOneTimeAdapter`, `AsyncCursorSourceEnumerableAdapter`, `WriteRequest`, `InsertRequest`, `BulkWriteOperationUpsert`. Expected to change although silent: `IOperation` and `IRetryableOperation` (E2), `BulkWriteOperationError` (E10 `Details?`), `CreateSearchIndexRequest` (E12).

**Expected `!` sites (about 140; anything else is a finding to justify):**

| Task | Expected `!` | Form | Count |
|---|---|---|---|
| T1 | `ElementDeserializer.cs:47` `default!` | pass-through, E4 | 1 |
| T1 | `ReadConcernHelper` `CurrentTransaction!` (`:48`), `TransactionOptions.ReadConcern!` (`:49`, if true), `OperationTime!` (`:81`), `:56` only if the E6 attribute is rejected | real (or hybrid), E6 | 2–4 |
| T1 | `IndexNameHelper.cs:41` `ToString()!` | real, net6.0+ | 1 |
| T1 | conditional-`Add` factories (`QueryHelper` 2, `OperationClock`/others as found) | E13 | ~2 |
| T2 | `CommandOperationBase.cs:57/81` | real, E3 | 2 |
| T2 | `RetryableWriteCommandOperationBase` `args.Command!` ×2, `_writeConcern!` ×2 | real / hybrid, E3/E1c | 4 |
| T2 | retryable-context getters `_channel!`/`_channelSource!` ×2 classes | hybrid, E7 | 4 |
| T2 | executors (`server`, `InnerException`) | real or hybrid, E7 | ~3–6 |
| T2 | `EndTransactionOperation` `CurrentTransaction!` | real or hybrid, E15 | 1 |
| T2 | conditional-`Add` factories | E13 | ~4 |
| T3 | `AsyncCursor` killCursors `result!` ×2, `Current` pass-through, disposed-field reads | real / pass-through, E3/E8 | ~4–6 |
| T3 | `CursorBatchDeserializationHelper.cs:49` | real or hybrid, E8 | 0–1 |
| T4 | consumer concern reads | E1b | 12 |
| T4 | conditional-`Add` factories (`FindOperation` 11, `CountOperation` 4, `ListCollections` 3, `MapReduceOperationBase` 3, `Distinct` 2, `ListIndexesUsingCommand` 1) | E13 | ~24 |
| T5 | consumer concern reads | E1b | 2 |
| T5 | `WritableServerSelector.cs:81` (consumer) | real, E5 | 1 |
| T5 | `ChangeStreamCursor.Current` | pass-through, E19 | 1 |
| T5 | conditional-`Add` factories (`AggregateOperation` 4, `AggregateToCollectionOperation` 4) | E13 | ~8 |
| T6 | conditional-`Add` factories (`FindOneAndUpdate` 4, `FindOneAndReplace` 3, `FindOneAndDelete` 2, `RetryableUpdate` 2, `RetryableInsert` 1, `RetryableDelete` 1) | E13 | ~13 |
| T6 | `MongoCollectionImpl.cs:414/446/489` (consumer) | **removed**, E4 | −3 |
| T7 | consumer concern reads | E1b | 2 |
| T7 | `ClientBulkWriteOperation` `errmsg` (parenthesized), `return result!` | real, E9 | 2 |
| T7 | `Batch` members, converter results, combiner connection id (if hybrid) | real / hybrid, E10/E14 | ~3–6 |
| T7 | conditional-`Add` factories (`ClientBulkWriteOperation` 1, converter 1) | E13 | ~2 |
| T8 | consumer concern reads | E1b | 3 |
| T8 | `Drop*` `ex.Result!` | real, E12 | 6 |
| T8 | `CompositeWriteOperation` return | real or pass-through, E12 | 1 |
| T8 | conditional-`Add` factories (`CreateIndexRequest` 16, `CreateCollection` 8, `CreateIndexes` 2, `CreateView` 1, `DropIndex` 1, `RenameCollection` 1) | E13 | ~29 |

Totals: E13 about 79, E1b 19 consumer, E5 1 consumer, E4 −3 consumer, everything else about 40–50.

**Expected flow attributes:** `[NotNullWhen(true)]` on `ReadConcernHelper.AreSessionsSupported` (E6). Any other is a Ruling (verify by removal; no CS8762/CS8774/CS8775).

## Standard task procedure

**Builds:** `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings).

**Contract tests:** the 2e contract class on net6.0/net8.0/net10.0, plus every other contract class that pins a file the task edits:
- the 2d `NullableInternalBindingsWireProtocolContractTests` for T5 (`IBinding`) and any task touching `CommandWireProtocol`/`CoreSession`;
- the 2c `NullableInternalTopologyContractTests` for T5 (`WritableServerSelector`);
- `NullableRootFacadesContractTests` for the T1/T4–T8 `MongoCollectionImpl`/`MongoDatabase`/`MongoClient` edits;
- `NullableRootGridFsSearchEncryptionContractTests` for the T4/T7/T8 GridFS edits.

At the end of each task, run the whole set (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net10.0; 995 facts before the pass.

**Baseline diff of the existing tests.** Run at `BASE` in a `git archive` copy under `/private/tmp/nrt-scratch/<task>/` and at head, on net10.0; the failing-test name sets must be identical:

```
dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "<2e baseline filter>"
```

The 2e baseline filter is:

```
FullyQualifiedName~Core.Operations|FullyQualifiedName~Tests.Operations|FullyQualifiedName~MongoCollectionImplTests|FullyQualifiedName~MongoDatabaseTests|FullyQualifiedName~MongoClientTests|FullyQualifiedName~GridFS|FullyQualifiedName~ClientBulkWrite|FullyQualifiedName~ChangeStream|FullyQualifiedName~CoreSessionTests|FullyQualifiedName~WritableServerSelector|FullyQualifiedName~Specifications.crud|FullyQualifiedName~retryable_reads|FullyQualifiedName~retryable_writes|FullyQualifiedName~Specifications.transactions|FullyQualifiedName~Specifications.change_streams|FullyQualifiedName~read_write_concern
```

- The operation tests live in `tests/MongoDB.Driver.Tests/Core/Operations/` (57 files in `MongoDB.Driver.Core.Operations`, 3 in `MongoDB.Driver.Core.Tests.Core.Operations`, 2 in `MongoDB.Driver.Core.Tests.Operations`, 1 in `MongoDB.Driver.Tests.Core.Operations`).
- No `mongod` runs here, so server-backed tests (most `*OperationTests` `Execute` facts, the spec runners, the GridFS integration tests) fail identically at base and head. CSFLE/QE tests need `CRYPT_SHARED_LIB_PATH` and Atlas Search index tests need `ATLAS_SEARCH_TESTS_ENABLED`/`ATLAS_SEARCH_URI`. They are not in scope; the contract pins cover the shapes.
- Wrap the run in `caffeinate -ims`.

**Repository checks:**
- guard `.github/scripts/check-nullable.sh --base main` (counts below);
- `.github/scripts/check-license-headers.sh`;
- `dotnet format CSharpDriver.sln --verify-no-changes` (real exit code);
- bytes: `.superpowers/scratch/verify-bytes.sh <BASE> <files>`, including every annotated consumer touched.

**IL comparison.** Compare the whole `MongoDB.Driver.dll`, base vs head, on net10.0 + net472, with `ilspycmd -il` and a normalizer. The normalizer is the 2c `/private/tmp/nrt-scratch/2c-final/tools/norm2.py`, mode `mid`; copy it into the task folder, or recreate it from the 2c/2d `final-review.md` if it is gone. It:
- strips the `Nullable*Attribute` blobs and blank lines;
- masks the `<PrivateImplementationDetails>` RVA labels;
- drops the `.param type`/`.param [n]` headers;
- **keeps the `.param constraint` and `.interfaceimpl` headers**.

The result must be identical except for documented artifacts:
- flow attributes on internal or private members (E6, and any Ruling);
- `.interfaceimpl` `NullableAttribute` carriers on every 2e type and compiler-generated async state machine that implements an interface. Expect many: roughly 150–200 across the pass (the 65 `async` methods' state machines, every operation implementing `IReadOperation`/`IWriteOperation`/`IRetryable*`/`IExecutableInRetryable*`/`ICommandCreator`, the cursors, enumerators, adapters and clocks, `MayUseSecondary`, the interfaces that inherit an interface). **List separately the carriers with a non-zero type-argument flag:**
  - `RetryableWriteCommandOperationBase : IWriteOperation<BsonDocument?>, IRetryableWriteOperation<BsonDocument?>, IExecutableInRetryableWriteContext<BsonDocument?>` (E3);
  - `FindAndModifyOperationBase<TResult> : IWriteOperation<TResult?>, IRetryableWriteOperation<TResult?>, IExecutableInRetryableWriteContext<TResult?>` (E4);
  - `IChangeStreamOperation<TResult> : IReadOperation<IChangeStreamCursor<TResult>>` if its type argument carries a flag;
  - any other that the implementer finds;
- informational `.param type`/`.param [0]` headers on generic positions (E3/E4 results, `ElementDeserializer<TResult[]?>`), and the `SetStateMachine` `.param [1]` swap of every async state machine that 2c/2d documented (-N on net10.0, +N on net472);
- the `#nullable enable` cached-delegate artifact of 1k/1n. The 83 files hold about 357 `=>` (many lambdas, including the 79 E13 factories). Confirm any lambda or method-group delegate surprise with a control build of the base file with only the directive;
- consumer-side: the E4 `!` removals and the E1b/E5 `!` additions are IL-identical; the E2 private `string?` parameters and the E5 `IBinding.cs`/`WritableServerSelector.cs` edits add nullable metadata only.

**Every task report lists its complete artifact set**, not a sample: counts per kind and per TFM, every carrier named, the non-zero blobs, and the informational `.param` +/- counts per TFM.

**Public surface dump** of `MongoDB.Driver.dll`, base vs head (reflection or `ilspycmd` over public/protected members, nullable attributes filtered): identical, since 2e has no public type. There is no idiom probe (nothing is public); record the annotated-consumer build result instead.

## Review Focus

1. **Reverse dependencies:** every annotated consumer in the table builds clean on four TFMs. The only consumer edits are:
   - E2's three private `string? operationName` parameters (T1);
   - E1b's 19 `!` (T4 12, T5 2, T7 2, T8 3), each with its class's established wording (row 162 MCI hybrid, row 169 MDB real, M4 GridFS hybrid);
   - E5's `IBinding.cs`, `WritableServerSelector.cs:81` and 2d `Task4_pins` (T5);
   - E4's three `!` removals (T6).
2. **E1–E19** applied exactly where stated, with counts. E1a properties really are optional: every constructor leaves them null, and their readers tolerate null. E1b setters really guard. E1c's creators are listed. E7's alternative count is restated against the code.
3. **Every `!`** audited by removal on all four TFMs, with true (or hybrid/pass-through) wording and the TFMs it serves (expected list above). E13 factories carry the precedent wording. No `a?.B!` mistakes.
4. **Interface parity** (no CS8764–CS8769, CS8612 or CS8615):
   - every operation against `IReadOperation<T>`/`IWriteOperation<T>`/`IRetryableReadOperation<T>`/`IRetryableWriteOperation<T>`/`IExecutableInRetryable*Context<T>` (with E3/E4's nullable type arguments) and `ICommandCreator`;
   - `ChangeStreamOperation<T> : IChangeStreamOperation<T>`;
   - `AsyncCursor<T> : IAsyncCursor<T>, ICursorBatchInfo`, `ChangeStreamCursor<T> : IChangeStreamCursor<T>` (1e);
   - the enumerators against `IEnumerator<T>`/`IAsyncEnumerator<T>`;
   - `OperationClock`/`NoOperationClock : IOperationClock`, `MayUseSecondary : IMayUseSecondaryCriteria`;
   - the 1g `BulkUnmixedWriteOperationBase` against the changed `IRetryableWriteOperation<T>`;
   - the serializers against `SerializerBase<T>`.
5. **Operations semantics (operations-reviewer):** no change to retry classification or eligibility, `deprioritizedServers`, backoff, transaction numbers, session attachment, causal consistency, the read/write-concern decisions, pinning (`TransactionHelper`), `EndTransactionOperation` majority-concern retry, cursor `getMore`/`killCursors`/disposal and session release, the CSOT `maxTimeMS` rules, `EventContext.BeginOperation` scoping.
6. **Aggregation and change streams (aggregation-reviewer):** pipeline shape, `$out`/`$merge` simplification, `MayUseSecondary` secondary-routing and fallback-to-primary, resume token / `postBatchResumeToken` / `startAtOperationTime` logic, `ResumeValues`.
7. **Bulk write:** batching and `IndexMap`, the w:0 → w:1 post-write action, result merging and `ClientBulkWriteException` partial results, `ExceptionMapper` use, the `errmsg`/`errInfo` parsing.
8. **Async/threading:** twins annotated identically (E18, `AssertAsyncTwinParity`); no token, timeout, `OperationContext` or `ConfigureAwait` expression changed.
9. **Security:** annotation-only in the encrypted-collection create/drop paths (`encryptedFields`, the QE `enxcol_` collections, `Feature.Csfle2QEv2`); no change to command shapes that carry user data or credentials; the hybrids hide nothing security-relevant.
10. **BSON:** `ElementDeserializer`/`FindAndModifyValueDeserializer`/the private result deserializers/request serializers/`CursorBatchDeserializationHelper` unchanged in behavior; the `ArraySerializer` type arguments are IL-identical.
11. **Search:** `CreateSearchIndexRequest` (null name omitted), the create/update/drop search-index operations.
12. **IL/public surface:** identical except the documented artifacts, which are listed completely. **Bytes:** no BOM added, LF preserved.

## File Structure (83 files)

All paths are under `src/MongoDB.Driver/Core/Operations/`. Lines / directive-only sites per file in parentheses.

| Task | Files | Lines | Probe sites |
|---|---|---|---|
| T1 Operation contracts, clocks, helpers and leaf enums (+ contract-test file) | `IOperation.cs` (34/0) `IRetryableOperation.cs` (48/0) `ICommandCreator.cs` (36/0) `IOperationClock.cs` (26/0) `OperationClock.cs` (62/2) `WriteConcernHelper.cs` (40/1) `ReadConcernHelper.cs` (92/8) `QueryHelper.cs` (81/7) `RetryabilityHelper.cs` (336/0) `IndexNameHelper.cs` (78/1) `ElementDeserializer.cs` (82/3) `ElementNameValidators/ElementNameValidatorFactory.cs` (35/0) `UpdateType.cs` (24/0) `WriteRequestType.cs` (24/0) `MapReduceOutputMode.cs` (27/0) (15) | 1,025 | 22 + 1 consumer (+ E2 predicted) |
| T2 Retryable contexts, executors and command-operation bases | `RetryableReadContext.cs` (163/5) `RetryableWriteContext.cs` (169/6) `RetryableReadOperationExecutor.cs` (202/14) `RetryableWriteOperationExecutor.cs` (291/15) `CommandOperationBase.cs` (104/2) `ReadCommandOperation.cs` (141/4) `WriteCommandOperation.cs` (71/1) `RetryableWriteCommandOperationBase.cs` (225/8) `EndTransactionOperation.cs` (284/3) (9) | 1,650 | 58 + 2 consumer |
| T3 Cursors, enumerators and adapters | `AsyncCursor.cs` (626/11) `AsyncCursorEnumerator.cs` (150/6) `AsyncCursorEnumerableOneTimeAdapter.cs` (61/0) `AsyncCursorSourceEnumerableAdapter.cs` (50/0) `AsyncCursorSourceEnumerator.cs` (89/1) `CursorBatchDeserializationHelper.cs` (68/1) (6) | 1,044 | 19 |
| T4 Read operations (find, count, distinct, list, map-reduce) | `FindOperation.cs` (392/11) `CountOperation.cs` (200/4) `CountDocumentsOperation.cs` (206/1) `EstimatedDocumentCountOperation.cs` (129/1) `DistinctOperation.cs` (247/6) `ListCollectionsOperation.cs` (205/4) `ListDatabasesOperation.cs` (149/1) `ListIndexesOperation.cs` (125/1) `ListIndexesUsingCommandOperation.cs` (194/2) `MapReduceOperationBase.cs` (212/3) `MapReduceOperation.cs` (145/1) `MapReduceOutputToCollectionOperation.cs` (251/1) (12) | 2,455 | 36 + 50 consumer |
| T5 Aggregation and change streams | `AggregateOperation.cs` (539/14) `AggregateToCollectionOperation.cs` (320/4) `ChangeStreamOperation.cs` (472/4) `ChangeStreamCursor.cs` (296/7) (4) | 1,627 | 29 + 29 consumer (+ E5 edits) |
| T6 Write requests, retryable CRUD commands and find-and-modify | `WriteRequest.cs` (30/0) `InsertRequest.cs` (33/0) `DeleteRequest.cs` (37/1) `UpdateRequest.cs` (81/1) `RetryableInsertCommandOperation.cs` (106/2) `RetryableDeleteCommandOperation.cs` (124/3) `RetryableUpdateCommandOperation.cs` (176/4) `FindAndModifyOperationBase.cs` (167/1) `FindAndModifyValueDeserializer.cs` (47/1) `FindOneAndDeleteOperation.cs` (97/2) `FindOneAndReplaceOperation.cs` (141/3) `FindOneAndUpdateOperation.cs` (169/3) (12) | 1,208 | 21 + 36 consumer (+ 3 `!` removals) |
| T7 Bulk write results, bulk operations and client bulk write | `BulkWriteOperationError.cs` (81/0) `BulkWriteConcernError.cs` (75/1) `BulkWriteOperationUpsert.cs` (51/0) `MongoBulkWriteOperationException.cs` (121/1) `BulkWriteBatchResult.cs` (323/10) `BulkWriteBatchResultCombiner.cs` (169/2) `BulkWriteOperationResultConverter.cs` (122/9) `BulkInsertOperation.cs` (70/1) `BulkDeleteOperation.cs` (60/2) `BulkUpdateOperation.cs` (61/2) `BulkMixedWriteOperation.cs` (412/11) `ClientBulkWriteOperation.cs` (442/17) (12) | 1,987 | 56 + 8 consumer |
| T8 Collection, view, index and search-index admin operations | `CompositeWriteOperation.cs` (72/5) `CreateCollectionOperation.cs` (339/10) `CreateViewOperation.cs` (193/1) `CreateIndexRequest.cs` (103/13) `CreateIndexesOperation.cs` (202/3) `CreateSearchIndexRequest.cs` (42/0) `CreateSearchIndexesOperation.cs` (164/1) `UpdateSearchIndexOperation.cs` (155/1) `DropCollectionOperation.cs` (234/5) `DropDatabaseOperation.cs` (158/1) `DropIndexOperation.cs` (225/6) `DropSearchIndexOperation.cs` (180/3) `RenameCollectionOperation.cs` (175/2) (13) | 2,242 | 51 + 33 consumer |
| T9 Final reviews, then the code fix wave (**may be skipped** if no finding needs a code change) | files named by the findings | | |
| T10 Docs and verification (+ final-review triage list) | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md`, stale sentences in `Core/Operations/AGENTS.md` | | |

15 + 9 + 6 + 12 + 4 + 12 + 12 + 13 = 83 files (13,238 lines), disjoint and equal to the survey (script-verified by `gen.py`). Probe sites: 292 in the 83 files + 159 in the 9 annotated consumers = 451. Half boundary: 2e-1 = T1–T4 (42 files, 6,174 lines), 2e-2 = T5–T8 (41 files, 7,064 lines).

**Guard counts (cumulative, from 1,203):**

| After | Guard |
|---|---|
| T1 | **1,218** |
| T2 | **1,227** |
| T3 | **1,233** |
| T4 | **1,245** |
| T5 | **1,249** |
| T6 | **1,261** |
| T7 | **1,273** |
| T8 | **1,286** |
| T9, T10 | **1,286** |

**Order:**
1. **T1–T8.** Each task: opus implementer → opus task reviewer + area reviewers in parallel → fix round via `SendMessage`. Amend with `--amend` while unpushed and before the next task commits; otherwise use a new commit.
   - The reviewers run on a `git archive` copy of the task's HEAD under `/private/tmp/nrt-scratch/2e-t<N>-review/`, **never building in the repo**, because the next task's implementer overlaps them in the repo. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only use). Reviewers never run a mutating git command and never create files in the repo.
2. **T9: final reviews** over `BASE_T1..HEAD_T8`, in parallel; the list is in T9. **Then, only if a finding needs a code change, one code fix wave** (one NEW commit; Important findings + chosen Minors; guard unchanged). If nothing needs code, record "no fix wave" in the ledger and skip the commit (2b precedent).
3. **T10: docs.** They describe the final code and include the triage table of every final-review finding and deferred task-review Minor.
4. **Docs check.** The opus whole-pass reviewer, `operations-reviewer` and `aggregation-reviewer` re-read the docs against the code.
5. **Fold the docs fixes into the T10 commit with `--amend`** (docs only). A code finding at this stage gets its own commit and a re-verify, then the docs are amended to match.

**Ledger hygiene (2a–2d lesson):** save **every reviewer Minor's full text verbatim** into `progress.md` (task reviewers, area reviewers and final reviewers alike), not a paraphrase.

---

### Task 1: Operation contracts, clocks, helpers and leaf enums (+ contract-test file)

**Files:** the 15 T1 files. Create `tests/MongoDB.Driver.Tests/Core/NullableInternalOperationsContractTests.cs`. Consumer edits: `MongoCollectionImpl.cs:1186`, `MongoDatabase.cs:775`, `MongoClient.cs:584` (E2, if the build shows the predicted sites).

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (concern helpers, retryability, operation contracts, `OperationClock`) + `transport-reviewer` (the `CommandWireProtocol` consumer of `ReadConcernHelper`/`QueryHelper`/`RetryabilityHelper`) + `bson-reviewer` (`ElementDeserializer`) + `client-api-reviewer` (the three facade `CreateOperationContext` edits).

**Interfaces.**
- *Consumes:* 1e `ReadConcern`/`WriteConcern`/`ReadPreference`/`TransactionOptions` (`ReadConcern?`), 1g `ICoreSession` (`[MemberNotNullWhen]` on `IsInTransaction`, nullable `CurrentTransaction`/`OperationTime`/`SnapshotTime`), 2c `ConnectionDescription`/`HelloResult`, 2a `OperationContext` (`string? OperationName`, non-null `Session`), 2a `Feature`, Bson.
- *Produces:* the operation interfaces (every T2–T8 operation; annotated `OperationExecutor`, `IOperationExecutor`, the facades, `BulkUnmixedWriteOperationBase`), the clocks (annotated `CoreSession`), the helpers (annotated `CommandWireProtocol`, the settings files, GridFS streams, `TransactionExecutor`), `ElementDeserializer` (T4, T6), the enums (annotated `WriteModel`, `MapReduceOptions`, `ClientBulkWriteOpsSectionFormatter`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E2:** `IOperation.cs` `string? OperationName` ×2; `IRetryableOperation.cs` `WriteConcern? WriteConcern`; `IOperationClock`/`OperationClock`/`NoOperationClock` `BsonTimestamp?`; `TResult` bare; `ICommandCreator` non-null.
2. **E6:** `ReadConcernHelper` (`ConnectionDescription?` ×4, `BsonDocument?` returns, `[NotNullWhen(true)]` probe, the real `!`).
3. **`WriteConcernHelper.GetEffectiveWriteConcern(OperationContext, WriteConcern? writeConcern)` → `BsonDocument?`** (tests `writeConcern != null`; returns null).
4. **`QueryHelper`:** returns `BsonDocument?`/`BsonArray?` where it returns null (orig `:31/:38/:46/:58`); `BsonArray? tagSets`; `readPreference.Hedge` factory (E13); the CS0618 pragmas untouched.
5. **`RetryabilityHelper`:** directive only expected (verify `IsRetryableReadException(Exception)` against E7's executor callers: P3 if the body tolerates null).
6. **`IndexNameHelper`:** E16 net6.0+ `!`. **`ElementDeserializer`:** E4 pass-through, `Equals(object?)`. **`ElementNameValidatorFactory`**, the enums: directive only.

**Review focus (in addition to the header):** E2/E6 shapes; `CommandWireProtocol.cs:378/399` clean with no edit; the facade `CreateOperationContext` edits annotation-only; `BulkUnmixedWriteOperationBase` clean against the changed interfaces.

- [ ] **Step 1:** `git branch --show-current` is `CSHARP-0000`; record `BASE=$(git rev-parse HEAD)` (expect `6c5ce8e8d3` or a later docs-free HEAD); confirm the scratch scripts exist; guard 1203.
- [ ] **Step 2 (RED):** create the contract-test file (banner, gating, helpers copied from the 2d file, the new `AssertAsyncTwinParity`), then add pins (state **and** behavior).
  - **Sweep:** the 15 files' types, with an allow-list of the `?` positions and a count. Expected: the two `OperationName` properties, `IRetryableWriteOperation.WriteConcern`, the clock `OperationTime`s (and `AdvanceOperationTime` parameter if P3), the `ReadConcernHelper` parameters and returns, the `WriteConcernHelper` parameter and return, the `QueryHelper` returns. Adjust to the code.
  - **Raw flags:** `IReadOperation<T>.Execute` returns bare `TResult`; `ElementDeserializer<T>.Deserialize` bare.
  - **Flow attribute:** `NotNullWhenAttribute(true)` on `AreSessionsSupported`'s parameter (if kept).
  - **Behavior (server-free):**
    - `WriteConcernHelper.GetEffectiveWriteConcern(context, null)` is null;
    - `ReadConcernHelper.GetReadConcernForSnapshotSession(session, null)` is null for a non-snapshot Moq `ICoreSession`;
    - `QueryHelper.CreateReadPreferenceDocument(null)` and `(ReadPreference.Primary)` are null;
    - `new ElementDeserializer<BsonDocument>("x", BsonDocumentSerializer.Instance)` on `{ }` returns null, and with `deserializeNull: false` on `{ x: null }` returns null;
    - `new NoOperationClock().OperationTime` is null (if reachable by name).
  - **Run** `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInternalOperationsContractTests"`: the state assertions FAIL and the behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate; edit the facade parameters (E2); append decision-log rows (from 380).
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract classes: the new one, plus 2d and `NullableRootFacadesContractTests`). Expected: zero warnings; consumer edits only per E2; contract tests pass on all three TFMs; public surface unchanged; guard **1218**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations contracts, clocks and helpers for nullable reference types`.

---

### Task 2: Retryable contexts, executors and command-operation bases

**Files:** the 9 T2 files.

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (retry eligibility, contexts, executors, deprioritization, transaction numbers, `EndTransactionOperation`, CSOT) + `transport-reviewer` (`IChannel.Command(Async)` calls, channel/channel-source lifetime) + `async-reviewer` (every executor and context twin).

**Interfaces.**
- *Consumes:* Task 1, 2d `IChannel`/`IChannelHandle` (four nullable inputs, `TResult?` results), `IReadBinding`/`IWriteBinding` (`deprioritizedServers?`, `IMayUseSecondaryCriteria`), `IChannelSourceHandle`, `ChannelPinningHelper`, 2d `ICoreSessionHandle`, 1g `CoreTransaction`, the annotated `TransactionHelper`, 2c `ServerDescription`, 2a `IRandom`/`DefaultRandom`, `OperationContext`.
- *Produces:* the contexts and executors (every T3–T8 operation; annotated `BulkUnmixedWriteOperationBase`, `CoreSession`), `CommandOperationBase`/`ReadCommandOperation`/`WriteCommandOperation` (annotated `MongoDatabase`, `MongoClient`; T8; oblivious Linq3/auth callers), `RetryableWriteCommandOperationBase` (T6, T7), `EndTransactionOperation` (annotated `CoreSession`, `EndTransactionReadWriteBinding`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E7** (contexts, getters, `deprioritizedServers?`, executor locals, the TFM-specific `InnerException` sites); record the chosen option and the measured alternative.
2. **E3** (`CommandOperationBase` 2 `!`; `RetryableWriteCommandOperationBase` `BsonDocument?` chain, `CommandArgs`, `GetPostWriteAction`); **E1c** (`WriteConcern?` with the 2 hybrid `!`); E2's abstract `string? OperationName`.
3. **E15** (`EndTransactionOperation` `recoveryToken?`, `MessageEncoderSettings?`, `CurrentTransaction`; `CommandOperationBase`/`ReadCommandOperation`/`WriteCommandOperation` `MessageEncoderSettings?`; `ReadCommandOperation` `_command`/`_commandCreator`; `string? operationName = null`).
4. **`WriteCommandOperation.ReadPreference`:** guarded setter, stays non-null (E1b).
5. **`RetryableWriteOperationExecutor` `Execute(…, … = null)` defaults** (orig `:28/:102`): `?` per the default.

**Review focus (in addition to the header):** E3/E7/E15 with counts; `CoreSession.cs:435/442` clean with no edit; `BulkUnmixedWriteOperationBase` and `EndTransactionReadWriteBinding` clean; retry and transaction semantics unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 9 files' types (`CommandArgs` through `NonPublic`), with an allow-list and a count.
  - **Raw flags:** `RetryableWriteCommandOperationBase`'s interface type arguments (`BsonDocument?`) through `GetInterfaces()` + `NullableAttribute` on the `InterfaceImpl` (or the `Execute` return flag); `CommandOperationBase<T>.ExecuteProtocol` return bare.
  - **Parity/twins:** `AssertInterfaceParity` for `ReadCommandOperation : IReadOperation, IRetryableReadOperation`, `WriteCommandOperation : IWriteOperation`, `EndTransactionOperation : IRetryableWriteOperation`; `AssertAsyncTwinParity` for every T2 type.
  - **Guarded setter:** `WriteCommandOperation.ReadPreference = null` throws `ArgumentNullException`.
  - **Behavior (server-free):**
    - a `RetryableReadContext` over a Moq `IReadBinding` has a null `Channel`/`ChannelSource` before selection (the hybrid's exception half) and disposes cleanly;
    - `new CommitTransactionOperation(null, WriteConcern.Acknowledged).MessageEncoderSettings` is null;
    - the abort command built through `CreateCommand` (if reachable) omits `recoveryToken` when null.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `RetryableReadOperationExecutorTests`, `RetryableWriteOperationExecutorTests`, `CommandOperationBaseTests`, `ReadCommandOperationTests`, `WriteCommandOperationTests`, `EndTransactionOperationTests`, `CoreSessionTests`). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1227**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations retryable contexts, executors and command bases for nullable reference types`.

---

### Task 3: Cursors, enumerators and adapters

**Files:** the 6 T3 files.

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (cursor lifecycle, `getMore`/`killCursors`, session and channel-source release, CSOT on `getMore`) + `bson-reviewer` (`CursorBatchDeserializationHelper`, raw batches) + `async-reviewer` (`MoveNextAsync`, `GetNextBatchAsync`, `KillCursorsAsync`, the enumerators).

**Interfaces.**
- *Consumes:* Tasks 1–2, 1e `IAsyncCursor<T>`/`ICursorBatchInfo`/`IAsyncCursorSource<T>`, 2d `IChannelSource`/`IChannelHandle`/`ICoreSessionHandle`, 2d `CursorBatch<T>` (`BsonDocument? PostBatchResumeToken`), `MessageEncoderSettings.GetOrDefault` (D7), Bson raw types.
- *Produces:* `AsyncCursor<T>` (T4, T5, T7 `ClientBulkWriteOperation`; annotated `IAsyncCursor.cs`/`IAsyncCursorSource.cs` adapters), the enumerators/adapters, `CursorBatchDeserializationHelper` (T4, T5).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E8** (`Current` pass-through, nullable fields, constructor `comment`/`postBatchResumeToken`, enumerator shapes).
2. **E3** killCursors `!` ×2 (orig `:311/:329`).
3. **`CursorBatchDeserializationHelper`:** E8 `batch.Slice`; `GetOrDefault` per D7.
4. **The adapters:** directive only expected.

**Review focus (in addition to the header):** E3/E8; `AsyncCursor` disposal/release order unchanged; the 1e `Current` wording.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 6 files' types, with an allow-list and a count.
  - **Parity/twins:** `AsyncCursor<BsonDocument> : IAsyncCursor<BsonDocument>, ICursorBatchInfo`, `AsyncCursorEnumerator<T> : IEnumerator<T>`, `AsyncCursorSourceEnumerator<T>`; `AssertAsyncTwinParity` for `AsyncCursor`.
  - **Behavior (server-free; Moq `IChannelSource`/`ICoreSessionHandle`; everything disposed):**
    - an `AsyncCursor<BsonDocument>` with `cursorId: 0` and a one-document first batch yields it through `MoveNext`/`Current` and then `MoveNext` false, with no channel request (Moq `Verify` never);
    - its `PostBatchResumeToken` is null (short constructor);
    - `new AsyncCursorEnumerator<BsonDocument>(cursor, default)` enumerates the same document.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `AsyncCursorTests`, `AsyncCursorEnumeratorTests`, the adapter tests, `CursorBatchDeserializationHelperTests`). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1233**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations cursors and cursor enumerators for nullable reference types`.

---

### Task 4: Read operations (find, count, distinct, list, map-reduce)

**Files:** the 12 T4 files. Consumer edits: the 12 E1b `!` (`MongoCollectionImpl.cs:749/881/909/936/1085/1115/1172`, `MongoDatabase.cs:570`, `GridFS/GridFSBucket.cs:740/765/787/803`).

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (read operations, retryable reads, read concern, cursor creation) + `client-api-reviewer` (the MCI/MDB `!`) + `gridfs-reviewer` (the four `GetReadConcern()!`) + `async-reviewer`.

**Interfaces.**
- *Consumes:* Tasks 1–3, 1e concerns, `MaxTimeHelper` (2a), `CursorBatchDeserializationHelper`, `ElementDeserializer` (map-reduce).
- *Produces:* the read operations (annotated `MongoCollectionImpl`, `MongoDatabase`, `MongoClient`, `GridFSBucket`, the GridFS download streams).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E1a** on every optional property and backing field; **E1b** guarded `ReadConcern` on Find/Count/CountDocuments/EstimatedDocumentCount/Distinct/MapReduce, and the 12 consumer `!` with the class wordings.
2. **E13** factories (`FindOperation` 11, `CountOperation` 4, …).
3. **`DistinctOperation`:** private `DistinctResult` (E14) and `DistinctResultDeserializer` (`Equals(object?)`).
4. **`MapReduceOperation.cs:138`:** `ElementDeserializer<TResult[]?>` (E4). `MapReduceOperationBase` `Scope`/`FinalizeFunction`/`Filter`/`Sort` `?`.
5. **`ListDatabasesOperation`/`ListCollectionsOperation`/`ListIndexes*`:** `Filter`/`Comment` `?`; the cursor `comment` argument clean after T3.

**Review focus (in addition to the header):** the 12 consumer `!` and their wordings; every other MCI/MDB/GridFS/MongoClient T4 site clean with no edit; command shapes unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 12 files' types, with an allow-list and a count.
  - **Guarded setters:** the 6 `ReadConcern` properties read `NotNull`, and `= null` throws `ArgumentNullException`.
  - **Parity/twins:** every operation against `IReadOperation`/`IRetryableReadOperation`/`IExecutableInRetryableReadContext`/`ICommandCreator`; `AssertAsyncTwinParity`.
  - **Behavior (server-free):** `new FindOperation<BsonDocument>(ns, BsonDocumentSerializer.Instance, settings)` has null `Collation`/`Comment`/`Hint`/`Let`/`Filter`/`Sort`/`Projection`, and its `CreateCommand(context, connectionDescription)` (over `NoCoreSession`) renders `{ find: "…" }` with none of them. The same for `CountOperation`/`DistinctOperation` (one each).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, edit the 12 consumer sites, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootFacadesContractTests`, `NullableRootGridFsSearchEncryptionContractTests`; baseline diff including the 12 operation test classes and the GridFS tests). Expected: zero warnings; consumer edits only the 12 E1b `!`; contract tests pass on all three TFMs; public surface unchanged; guard **1245**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations read operations for nullable reference types`.

---

### Task 5: Aggregation and change streams

**Files:** the 4 T5 files. Consumer edits: `MongoCollectionImpl.cs:733`, `MongoDatabase.cs:549` (E1b); `Core/Bindings/IBinding.cs` (`IMayUseSecondaryCriteria`), `Core/Clusters/ServerSelectors/WritableServerSelector.cs:81`, `tests/MongoDB.Driver.Tests/Core/NullableInternalBindingsWireProtocolContractTests.cs` `Task4_pins` (E5).

**Per-task review (parallel):** opus task reviewer + `aggregation-reviewer` (pipeline shape, `$out`/`$merge`, change-stream resume) + `operations-reviewer` (retryable reads/writes, `MayUseSecondary` routing, read concern) + `transport-reviewer` (the `IBinding`/`WritableServerSelector` edits) + `async-reviewer`.

**Interfaces.**
- *Consumes:* Tasks 1–3, 1e `ChangeStreamOptions`-derived values, 1e `IChangeStreamCursor<T>`, 2d `IMayUseSecondaryCriteria`, 2c `WritableServerSelector`.
- *Produces:* the aggregate operations (annotated `MongoCollectionImpl`, `MongoDatabase`), `ChangeStreamOperation`/`IChangeStreamOperation` (annotated `ChangeStreamHelper`, `MongoClient`, `MongoCollectionImpl`, `MongoDatabase`), `ChangeStreamCursor`, `MayUseSecondary` (annotated `WritableServerSelector`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E1a/E1b** (`AggregateOperation`/`ChangeStreamOperation` guarded `ReadConcern`; `AggregateToCollectionOperation`'s `ReadConcern`/`ReadPreference`/`WriteConcern` unguarded `?`).
2. **E5** (`MayUseSecondary`, `IMayUseSecondaryCriteria`, `WritableServerSelector.cs:81`, 2d test update).
3. **E19** (`IChangeStreamOperation`, `ChangeStreamOperation` helpers, `ChangeStreamCursor` constructor/fields, `ResumeValues`, `Current`).
4. **E14** (`AggregateResult`, its deserializer, `Equals(object?)` ×2).
5. **E13** factories (Aggregate 4, AggregateToCollection 4).

**Review focus (in addition to the header):** E5's three consumer files; `ChangeStreamHelper.cs:133–142` clean with no edit; resume logic and `$out`/`$merge` unchanged; secondary routing and the fallback to primary unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 4 files' types (nested `MayUseSecondary`, `AggregateResult`, `ResumeValues`), with an allow-list and a count.
  - **Guarded setters:** `AggregateOperation.ReadConcern`, `ChangeStreamOperation.ReadConcern`.
  - **Parity/twins:** `ChangeStreamOperation<T> : IChangeStreamOperation<T>`, `ChangeStreamCursor<T> : IChangeStreamCursor<T>`, `MayUseSecondary : IMayUseSecondaryCriteria` (with E5's nullable members); `AssertAsyncTwinParity`.
  - **Behavior (server-free):**
    - `new AggregateToCollectionOperation(ns, new[] { $out stage }, settings).ReadPreference` is null;
    - `new AggregateToCollectionOperation.MayUseSecondary(null)` has null `ReadPreference`/`EffectiveReadPreference`;
    - `new WritableServerSelector(mayUseSecondary)` with a null-read-preference criteria selects only writable servers from a hand-built `ClusterDescription` and sets `EffectiveReadPreference` to `Primary`;
    - `AggregateOperation.CreateCommand` omits `collation`/`hint`/`let`/`comment` when null.
  - **Update** the 2d `Task4_pins` assertions per E5 (and its count if needed).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, edit the consumers, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, 2d, 2c, `NullableRootFacadesContractTests`; baseline diff including `AggregateOperationTests`, `AggregateToCollectionOperationTests`, `ChangeStreamOperationTests`, `ChangeStreamCursorTests`, `WritableServerSelectorTests`, the change-stream runners). Expected: zero warnings; consumer edits only per E1b/E5; contract tests pass on all three TFMs; public surface unchanged; guard **1249**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations aggregate and change stream operations for nullable reference types`.

---

### Task 6: Write requests, retryable CRUD commands and find-and-modify

**Files:** the 12 T6 files. Consumer edit: remove the three `!` at `MongoCollectionImpl.cs:414/446/489` (E4).

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (retryable writes, request serialization, find-and-modify) + `bson-reviewer` (the request serializers, `FindAndModifyValueDeserializer`) + `client-api-reviewer` (the MCI removals, `FindOneAnd*` P1 chain) + `async-reviewer`.

**Interfaces.**
- *Consumes:* Tasks 1–2 (`RetryableWriteCommandOperationBase`, `ElementDeserializer`), 2d `BatchableCommandMessageSection`/`Type1CommandMessageSection`, 1g element-name validators, 1j models (via MCI).
- *Produces:* the requests (annotated `MongoCollectionImpl`, `WriteModel`, GridFS, `BulkUnmixedWriteOperationBase`; T7), the retryable CRUD command operations (annotated `BulkUnmixedWriteOperationBase` subclasses in T7), the find-and-modify operations (annotated `MongoCollectionImpl`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E11** (request members).
2. **E4** (`FindAndModifyOperationBase` `TResult?` chain; `FindAndModifyValueDeserializer` bare + `Equals(object?)`; MCI removals).
3. **E1a** on the find-and-modify optional properties (`Collation`, `Comment`, `Hint`, `Let`, `Projection`, `Sort`, `ArrayFilters`, `WriteConcern`).
4. **E2/E3:** the three `OperationName => null` overrides are `string?`; the subclasses copy E3's `BsonDocument?` overrides.
5. **E13** factories (13).

**Review focus (in addition to the header):** the 36 MCI sites clean with only the three removals; P1 `FindOneAnd*` `TProjection?` results unchanged at the public surface (`NullableRootFacadesContractTests` still passes); request serialization unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 12 files' types (private serializers through `NonPublic`), with an allow-list and a count.
  - **Raw flags:** `FindAndModifyOperationBase<T>.Execute` return `TResult?` and its interface type arguments.
  - **Parity/twins:** the find-and-modify operations against `IWriteOperation<TResult?>`/`IRetryableWriteOperation<TResult?>`/`ICommandCreator` (if implemented); `AssertAsyncTwinParity`.
  - **Behavior (server-free):**
    - `new UpdateRequest(UpdateType.Update, filter, update)` has null `Collation`/`Hint`/`Sort`/`ArrayFilters`;
    - `new FindAndModifyValueDeserializer<BsonDocument>(BsonDocumentSerializer.Instance)` on `{ value: null }` returns null and on `{ value: { a: 1 } }` returns the document;
    - `new RetryableDeleteCommandOperation(...).OperationName` is null.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, remove the three MCI `!`, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootFacadesContractTests`; baseline diff including the `FindOneAnd*` and `Retryable*CommandOperation` tests, `UpdateRequestTests`, `FindAndModifyValueDeserializerTests`). Expected: zero warnings; the only consumer edit is the three removals; contract tests pass on all three TFMs; public surface unchanged; guard **1261**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations write requests, retryable write commands and find-and-modify operations for nullable reference types`.

---

### Task 7: Bulk write results, bulk operations and client bulk write

**Files:** the 12 T7 files. Consumer edits: `MongoCollectionImpl.cs:840`, `GridFS/GridFSForwardOnlyUploadStream.cs:297` (E1b).

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (bulk batching, retryable writes, result merging, `ExceptionMapper`) + `bson-reviewer` (`BulkWriteBatchResult`/`ClientBulkWriteOperation` reply parsing, the insert serializer) + `client-api-reviewer` (`MongoClient`/`MongoCollectionImpl` consumers, `ClientBulkWriteException`/`MongoBulkWriteException` results) + `gridfs-reviewer` (the upload-stream `!`) + `async-reviewer`.

**Interfaces.**
- *Consumes:* Tasks 1–3, 6 (requests, retryable CRUD commands), 1g `BulkUnmixedWriteOperationBase`/`BulkWriteOperationResult`, 2a `ExceptionMapper` (`Exception?`), 1j `ClientBulkWriteOptions`/`ClientBulkWriteResult`/`ClientBulkWriteException`/`WriteError`/`MongoWriteConcernException`/`WriteConcernResult`, 2d `ClientBulkWriteOpsCommandMessageSection` (`Dictionary<int, object?>`).
- *Produces:* the bulk results and errors (annotated `WriteConcernError`, `BulkWriteError`, `BulkWriteUpsert`, `MongoBulkWriteException`, `BulkWriteOperationResult`, `BulkUnmixedWriteOperationBase`), `BulkMixedWriteOperation` (annotated MCI, GridFS), `ClientBulkWriteOperation` (annotated `MongoClient`, `ClientBulkWriteResult`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E9** (`ClientBulkWriteOperation`).
2. **E10** (errors, results, combiner, converter, the `BulkUnmixedWriteOperationBase` sites).
3. **E1b** `BulkMixedWriteOperation.WriteConcern` (guarded) and the 2 consumer `!`; E1a `Comment`/`Let`; `string? operationName = null`.
4. **E14** (`Batch`, `BulkWriteRawResult`, `WriteRequestWithIndex`).
5. **`BulkInsert/Delete/UpdateOperation`:** subclasses of the 1g base; copy its shapes; `_let`/`Comment` `?`.

**Review focus (in addition to the header):** `BulkUnmixedWriteOperationBase.cs:182/184/278` and `MongoClient.cs:510` clean with no edit; result merging, partial results and exception mapping unchanged; the parenthesized `errmsg` `!`.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 12 files' types (private nested through `NonPublic`), with an allow-list and a count.
  - **Guarded setter:** `BulkMixedWriteOperation.WriteConcern`.
  - **Parity/twins:** the bulk operations against `IWriteOperation`/`IExecutableInRetryableWriteContext`; `ClientBulkWriteOperation`; `AssertAsyncTwinParity`.
  - **Behavior (server-free):**
    - `new BulkWriteConcernError(1, "m", null, null)` (or the short constructor) has null `CodeName`/`Details`;
    - `BulkWriteBatchResult.Create(isOrdered, requests, null, indexMap, null)` produces a result with no write-concern error;
    - `new ClientBulkWriteOperation(models, null, settings, renderArgs)` has a null `WriteConcern` and `Comment` before `MongoClient` sets them;
    - `new BulkWriteOperationResultConverter().ToWriteConcernResult(unacknowledgedResult)` is null (if constructible server-free).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, edit the 2 consumer sites, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootFacadesContractTests`, `NullableRootGridFsSearchEncryptionContractTests`, `NullableRootOptionsContractTests` (client bulk write results); baseline diff including the bulk operation tests, `MongoBulkWriteOperationExceptionTests`, `BulkWriteOperationErrorTests`, the client bulk write tests). Expected: zero warnings; consumer edits only the 2 E1b `!`; contract tests pass on all three TFMs; public surface unchanged; guard **1273**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations bulk write results and bulk write operations for nullable reference types`.

---

### Task 8: Collection, view, index and search-index admin operations

**Files:** the 13 T8 files. Consumer edits: `MongoCollectionImpl.cs:1575`, `GridFS/GridFSBucket.cs:629/643` (E1b).

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (admin commands, write concern, encrypted-collection composites) + `search-reviewer` (search-index operations and `CreateSearchIndexRequest`) + `security-reviewer` (QE `encryptedFields`, `enxcol_` collections, `Feature.Csfle2QEv2`) + `client-api-reviewer` (MCI/MDB consumers) + `gridfs-reviewer` (GridFS index creation `!`) + `async-reviewer`.

**Interfaces.**
- *Consumes:* Tasks 1–2 (`WriteConcernHelper`, executors, `CompositeWriteOperation` consumers), 1e `Collation`/`TimeSeriesOptions`/`WriteConcern`, 1j `CreateSearchIndexModel`/`SearchIndexType`, 2a `Feature`, `EncryptedCollectionHelper` (1m).
- *Produces:* the admin operations (annotated `MongoCollectionImpl`, `MongoDatabase`, `MongoClient`, `GridFSBucket`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **E1a** (every optional property; `WriteConcern` on the unguarded admin operations); **E1b** `CreateIndexesOperation.WriteConcern` (guarded) and the 3 consumer `!`.
2. **E12** (`CreateSearchIndexRequest`, `CreateIndexRequest`, `encryptedFields`, `Feature?`, `Drop*` `ex.Result!`, `CompositeWriteOperation`).
3. **E13** factories (`CreateIndexRequest` 16, `CreateCollectionOperation` 8, …).
4. **`RenameCollectionOperation`/`DropDatabaseOperation`/`CreateViewOperation`/`UpdateSearchIndexOperation`/`CreateSearchIndexesOperation`:** E1a `WriteConcern?`/`Collation?`/`Comment?`; guarded constructor parameters non-null.

**Review focus (in addition to the header):** `MongoDatabase.cs:637/642–654/672/676/685/689/700–718/738`, `MongoCollectionImpl.cs:1776` and the other T8 sites clean with no edit; the encrypted create/drop composites unchanged; search-index command shapes unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 13 files' types, with an allow-list and a count.
  - **Guarded setter:** `CreateIndexesOperation.WriteConcern`.
  - **Parity/twins:** every operation against `IWriteOperation`/`IExecutableInRetryableWriteContext`/`IRetryableWriteOperation` (where implemented); `AssertAsyncTwinParity`.
  - **Behavior (server-free):**
    - `new CreateSearchIndexRequest(null, null, new BsonDocument()).CreateIndexDocument()` has no `name` and no `type`;
    - `new CreateIndexRequest(keys)` has null optional members and its `CreateIndexDocument` (or equivalent) renders only `key` and the default `name`;
    - `new DropCollectionOperation(ns, settings).WriteConcern` is null;
    - `CreateCollectionOperation.CreateEncryptedCreateCollectionOperationIfConfigured(ns, null, settings, …)` returns a plain `CreateCollectionOperation` (not a composite).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, edit the 3 consumer sites, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootFacadesContractTests`, `NullableRootGridFsSearchEncryptionContractTests`; baseline diff including the create/drop/rename/index/search-index operation tests and `CompositeWriteOperationTests`). Expected: zero warnings; consumer edits only the 3 E1b `!`; contract tests pass on all three TFMs; public surface unchanged; guard **1286**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Operations collection, index and search index admin operations for nullable reference types`.

---

### Task 9: Final reviews, then the code fix wave (before the docs; may be skipped)

**Run the final reviews first.** They run in parallel, each on its own `git archive` copy under `/private/tmp/nrt-scratch/2e-final-<reviewer>/`, over `BASE_T1..HEAD_T8`, and never run a mutating git command or create files in the repo:
- **opus whole-pass reviewer:**
  - IL base vs head on net10.0 + net472 for `MongoDB.Driver.dll` with the header-keeping normalizer, and the **complete** artifact list: counts per kind and per TFM, every `.interfaceimpl` carrier named, the non-zero type-argument blobs (E3, E4, others), the flow attributes, and the informational `.param` +/- per TFM including the `SetStateMachine` swap;
  - the strip-annotation diff;
  - every `!` by removal on four TFMs (expected list; E13 wording; no `a?.B!`);
  - cross-task consistency of E1–E19 and of the directive-only claims, including E1a's "every constructor leaves it null" premise;
  - the reverse-dependency table re-checked, with the consumer edits listed;
  - the deferred task-review Minors triaged;
- **`operations-reviewer`:** all 83 files' retry, session, transaction, cursor, concern and CSOT behavior; E1/E2/E3/E6/E7/E15 and the 2f notes;
- **`aggregation-reviewer`:** `AggregateOperation`, `AggregateToCollectionOperation`, `ChangeStreamOperation`, `ChangeStreamCursor`, `ChangeStreamHelper`, E5/E19;
- **`transport-reviewer`:** the `IChannel.Command(Async)` call sites (E3), the retryable contexts' channel lifetime (E7), the `IBinding`/`WritableServerSelector` edits (E5), `CommandWireProtocol`'s helper calls (E6);
- **`security-reviewer`:** the encrypted-collection create/drop paths, command shapes carrying user data, the hybrids (E1b, E1c, E7);
- **`bson-reviewer`:** `ElementDeserializer`, `FindAndModifyValueDeserializer`, the private result deserializers and request serializers, `CursorBatchDeserializationHelper`, the `ArraySerializer` type arguments;
- **`search-reviewer`:** `CreateSearchIndexRequest`, `CreateSearchIndexesOperation`, `UpdateSearchIndexOperation`, `DropSearchIndexOperation`;
- **`diagnostics-reviewer`:** `EventContext.BeginOperation(OperationName)` uses and E2's `string? OperationName` into `OperationContext` (operation names in events and tracing);
- **`client-api-reviewer`:** every `MongoCollectionImpl`/`MongoDatabase`/`MongoClient` edit (E1b wordings, E2 parameters, E4 removals);
- **`gridfs-reviewer`:** the 7 GridFS `!` (M4 wording);
- **`async-reviewer`:** every async twin in the 83 files and the consumer edits; nothing changed;
- **`api-stability-reviewer`:** the public surface dump of `MongoDB.Driver.dll` filtered of nullable attributes (expected identical); confirm that no type among the 83 is reachable as public.

Write `final-review.md` in the ledger folder with **every finding's full text**.

**Then, only if a finding needs a code change,** one opus (or sonnet) implementer applies every Important finding and the chosen Minors, annotation-only, in **one new commit** `CSHARP-0000: Address Pass 2e review feedback (…)`. Contract tests are updated with each change, the Standard task procedure runs, and the guard stays at **1286**. **If nothing needs a code change, record that in the ledger and skip the commit** (2b precedent).

---

### Task 10: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` ("Nullable annotations"):
- **Intro sentence:** the sentence that lists the covered sub-passes gains Pass 2e.
- **Status paragraph** after the Pass 2d one:
  - the 83 internal files in their eight groups, the total 1,286, and that `Core/Operations` is fully annotated (all 88 `.cs` files);
  - about 610 Driver files left oblivious (693 minus the 83);
  - the annotated consumers touched (expected: `MongoCollectionImpl.cs`, `MongoDatabase.cs`, `MongoClient.cs`, `GridFS/GridFSBucket.cs`, `GridFS/GridFSForwardOnlyUploadStream.cs`, `Core/Bindings/IBinding.cs`, `Core/Clusters/ServerSelectors/WritableServerSelector.cs`) and the 2d contract-file edit;
  - IL identical except the documented artifacts; public surface unchanged;
  - the contract-test file and its fact count (995 before the pass).
- **Pass 2e decisions:**
  - E1–E19 with counts and file:line, marking **code vs plan** deviations;
  - every `!` with its TFMs, in a table like 2d's (E13's factories may be summarized per file with the count, the wording and the precedent);
  - the flow attributes;
  - the directive-only list;
  - the **complete IL artifact list** (every kind, counts per TFM, every `.interfaceimpl` carrier, the non-zero blobs, the informational `.param` counts), from the whole-pass review.
- **Signature-level changes for the 4.0 release notes (Pass 2e):** one sentence, "None: every 2e type is internal (InternalsVisibleTo does not make anything public)".
- **The "for the user's end-of-pass review" list:** E1–E19 with revert recipes. Call out E7 (getter `!` vs the measured truthful alternative), E13 (about 79 factory `!` vs pragmas), E4 (FindAndModify `TResult?` and the MCI removals), E2 (`string? OperationName` and the facade parameters) and E5 (the `IMayUseSecondaryCriteria` change to a 2d shape).
- **Notes for later sub-passes** (new, each verified by grep at the 2e head):
  - **2f:** authenticator callers of `CommandWireProtocol`/operations (unchanged notes);
  - **2g–2i:** Linq3 creators of operations (for example `MongoQueryProvider`/`MongoQuery` executing `AggregateOperation`/`FindOperation`) meet E1a's nullable properties and E2's `string? OperationName`;
  - anything the tasks report.
- **Mark DONE** the carried notes in the carry-forward table (the 2d "for later" 2e items, the 1l "Pass 2" settings-reads/`FindAndModifyValueDeserializer`/`CreateSearchIndexRequest` items, the 1m GridFS note, the 1j `ClientBulkWriteOperation` note, the 1e `Current` note, the 1g `ReadConcernHelper.cs:48` item, the 2a/2d `ExceptionMapper` 2e half). Fix stale current-state sentences that call `Core/Operations` oblivious. Leave historical per-pass statements, adding "now annotated in Pass 2e" pointers where a reader could be misled.
- **Pre-existing issues found (not fixed):** anything the tasks report. Plan-time candidates to confirm or drop:
  - `EndTransactionOperation.MessageEncoderSettings` is never set in product code (commit/abort always send null settings; harmless since I1/D8, but likely unintended);
  - the dead `?.AsString` at `ClientBulkWriteOperation.cs:382` (1j note);
  - the E1c/E7 hybrid exception halves, if any is reachable through a public API.
- **Stale area-doc fixes:** any sentence in `src/MongoDB.Driver/Core/Operations/AGENTS.md` that the tasks find wrong, one sentence each, factual only.

Root `AGENTS.md` progress sentence: 1,286 annotated; Pass 2e done (`Core/Operations`); next is 2f (`Authentication`). The controller updates the handoff (`.superpowers/HANDOFF-nullable-reference-types.md`) and the Pass 2 roadmap, including the row 2e correction (the 2d-landed carry-forwards); both stay uncommitted.

**Final-review triage list.** The docs task works from it; fill it in from `final-review.md` and `progress.md`. It is a table with one row per final-review finding and per deferred task-review Minor: id, source (reviewer + task), **full text**, and disposition (`T9 fix wave` (commit sha) / `T10 docs` (section) / `dropped` (reason) / `pre-existing` / `note for 2f+`). Every row must be resolved before Step 3; the docs check after T10 re-verifies the table against the final code.

- [ ] **Step 1:** write the docs from the task reports, `final-review.md`, the fix-wave report (if any) and the ledger. Every claim must be traceable; verify counts and file:line references by grep against the final code.
- [ ] **Step 2:** full verification:
  - solution build (0 warnings);
  - every Driver contract class (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net6.0/net8.0/net10.0 (expect 995 + the 2e facts);
  - the 2e baseline diff;
  - guard (1286);
  - license;
  - format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Pass 2e nullable decisions`.

**Docs check** (parallel, after Task 10): the opus whole-pass reviewer (docs spot-check against the code, the triage table, counts and file:line, the complete IL artifact list), `operations-reviewer` (the Operations docs and any `Core/Operations/AGENTS.md` fixes) and `aggregation-reviewer` (the aggregate/change-stream decisions). Fold docs-only fixes into the Task 10 commit with `git commit --amend` (re-run guard, license and format). A code finding at this stage gets its own commit, a re-verify and an amended docs commit that matches. Then ledger the pass complete (HEAD, 1,286) and update the handoff (controller).

## Known pitfalls (from 2a–2d and this survey)

- **zsh:** `--include=*.cs` globs break, and a `$F` holding a file list is not word-split (`File name too long`). Run such commands under `bash -c`. Start every command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`, because cwd drifts.
- **Concurrency: use `git archive` copies, and never mutate git state.**
  - Reviewers, and any probe or base build that runs while the next task's implementer works in the repo, build only in `git archive` copies under `/private/tmp/nrt-scratch/<task>-review/`, never in the repo.
  - A copy has no `.git`, so SourceLink/gpg warnings are noise; the real check is 0 CS/CA/IDE warnings. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only).
  - No reviewer or concurrent agent runs `git checkout`/`switch`/`reset`/`stash`/`restore`/`clean`/`commit`/`rebase`/`worktree`. Implementers make their `BASE` copies with `git archive` and run only their own final `git add <files>` + `git commit`.
- **Never create files in the repo root** (or anywhere in the repo outside the task's files, the contract-test file and `.superpowers/`).
- **Save each reviewer Minor's full text into `progress.md`** (task and final reviews, opus and area reviewers alike), not a paraphrase.
- **The IL normalizer must KEEP the `.interfaceimpl` and `.param constraint` lines.** Every report (and then the docs) lists the **complete** artifact set: flow attributes, every carrier, **the non-zero type-argument blobs** (E3, E4) and the informational `.param` +/- counts per TFM. With 65 async methods and roughly 70 interface-implementing types, the carrier list is long; never sample it.
- **Sync/async twin parity (E18):** annotate both twins in the same edit, give a `!` on one twin its counterpart on the other, and let `AssertAsyncTwinParity` catch drift.
- **net472 `string.IsNullOrEmpty` does not narrow** (row 54). None of the 83 files uses it today; any new dependence gets a real-invariant `!`, not a flow rewrite.
- **`x!` does not narrow `x` when it is an argument or an extension-method receiver** (2c `BinaryConnection.cs:385/417`, `ClusterFactory.cs:91`): put the `!` on the first member access (`x!.Member`) or on a local's initializer where IL-identical, or expect a `!` per use. This matters for the E1b settings reads (each is an assignment: one `!` per site), E3's `result!` arguments and E7's executor locals.
- **`a?.B!` keeps the result maybe-null:** parenthesize, `(a?.B)!` (E9 `errmsg`).
- **An earlier `?.` makes later reads warn.** The 83 files hold 44 `?.` (for example `channel?.ConnectionDescription` in the 1g base, `options?.` in `ClientBulkWriteOperation`). Fields are not narrowed across methods.
- **A warned argument hides later sites** (`CommandWireProtocol.cs:399` behind `:378`): re-build after each shape change; the probe counts are lower bounds.
- **The conditional-`Add` factory idiom (E13)** needs a `!` inside the lambda even though the condition tests the same member: the lambda body is analyzed separately. `!` on a `Nullable<T>` suppresses CS8629. Use the precedent wording.
- **Prefer no pragma** (two nullable pragmas exist, both flagged by the user); probe and record the `!` count instead.
- **`Try*` inputs take `[NotNullWhen(true)]`** (BCL precedent); the only `Try*` today (`AsyncCursor.TryMoveNext(out bool)`) needs none.
- **Generic results:** reflection reports bare `TResult`/`TDocument` positions as Unknown; pin them with the raw `NullableAttribute` flag (E3, E4). `Task<TResult?>` and `IWriteOperation<TResult?>` on an unconstrained type parameter are legal in this internal code (LangVersion 14).
- **Third-party nullability:** BCL `LastOrDefault`, `object.ToString()` and `Exception.InnerException` differ by TFM (6 of the 451 sites are net6.0+ only), so record the TFMs each `!` serves.
- **Contract tests:** reflection sweeps with set-equality allow-lists and counts; behavior pins never execute against a server, never leave an `EventContext` operation open, and dispose every cursor/context/binding.
- **`rm` is denied** (use fresh dirs only), and `/private/tmp/nrt-scratch` is wiped on reboot. Recreate the probes from this plan's recipe: `probe/` directive only; `probe2/` = `shapes.py` on top of it (then the E7 alternative's 4-line edit for `by-site3.txt`); `bucket.py`/`bucket2.py`, `showsites.py`, `mapsites.py`, `gen.py`, `ctask.py`.
- **Never pipe `dotnet format … --verify-no-changes` through `tail`**: it hides the exit code.
