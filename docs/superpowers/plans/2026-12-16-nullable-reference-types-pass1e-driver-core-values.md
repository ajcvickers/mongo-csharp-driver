# Nullable Reference Types — Pass 1e (MongoDB.Driver `Core/` public value types) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` the 65 files directly in `src/MongoDB.Driver/Core/` (read/write concerns, read preference, collation, namespaces, options, exceptions, cursors, change-stream types), with signatures that tell the truth about `null`.

**Architecture:** Same per-file opt-in as Passes 0–1d. Bottom-up: enums and small value types, then concerns/preferences/collation, then exceptions, then cursors, then change-stream types, then docs. One commit per task; each builds all four TFMs with zero warnings (`dotnet build CSharpDriver.sln`) and runs the new contract tests on net6.0/net8.0/net10.0.

**Spec / roadmap:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`; `docs/superpowers/plans/2026-12-16-nullable-reference-types-driver-roadmap.md` (read its "Driver-specific global decisions"). Predecessors: Pass 0, 1a–1d (branch `CSHARP-0000`, HEAD `e897838fcb`). Read `src/MongoDB.Bson/AGENTS.md` "Nullable annotations" first.

## Global Constraints

Identical to the Pass 1d plan's Global Constraints (`docs/superpowers/plans/2026-12-15-nullable-reference-types-pass1d-bson-classmaps-conventions-attributes.md`, which defers to Pass 1b): four TFMs, `TreatWarningsAsErrors`, license banner, **preserve BOM/line endings**, `dotnet format` clean, stay on `CSHARP-0000`, commit subjects `CSHARP-0000: ...`, never commit under `docs/superpowers/` or `.superpowers/`, fold small fixes into the task commit (amend), annotation-only (no runtime change except behavior-identical flow rewrites; adding a null check where there was none is NOT allowed), consumers stay oblivious so the full-solution build stays at 0 warnings, `!` needs a same-line `// invariant:` comment true on every reachable path ("none (deliberate, unchanged)" pass-through only where no `!`-free shape exists — try alternatives first), signature changes beyond nullability recorded as `Ruling:`, `caffeinate -ims` for long runs, no MongoDB server on this machine (contract tests must not connect), avoid broad `sed`, no stray probe files in the repo root, run from the real repo path. **Run new contract tests on net6.0, net8.0 and net10.0 before reporting; do not pin TFM-specific behavior.** Tests live in `tests/MongoDB.Driver.Tests/Core/NullableCoreContractTests.cs` (create in Task 1: license banner, `#if NET6_0_OR_GREATER` with the net472 explanatory comment, `Param`/`Return` helpers copied from `tests/MongoDB.Bson.Tests/Serialization/NullableClassMapContractTests.cs`); run with `--filter "FullyQualifiedName~NullableCoreContractTests"` (no server needed; check the test class has no server-dependent fixture).

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson: guard → non-null; null meaningful → `?`; `Equals(object?)`; `Try*` shapes; `NotNullIfNotNull`; exception constructors `string?`/`Exception?` (BCL precedent; `MongoException(string message, Exception innerException)` — read each ctor); serializers per the Bson decisions (`SerializerBase<T?>` only for fixed types whose body maps null↔BSON null).

Driver-specific starting points (verify against bodies):
1. Value types with `Optional<T>` (`Optional<T>.Value`; `HasValue`) keep their own semantics — the type parameter carries nullability.
2. `ReadConcern`/`WriteConcern`/`ReadPreference`/`Collation`/`ServerApi`/`TransactionOptions` have nullable properties for "unset" (`Level`, `W`, `WTimeout`, `Journal`, `FSync`, `MaxStaleness`, `Locale`, `Backwards`, …) — nullable value types stay as they are; reference-typed ones (`WriteConcern.WValue`/`WMode`, `ReadPreference.TagSets`, `Collation.Locale`, …) follow the body. Static instances (`ReadConcern.Default`, `WriteConcern.Acknowledged`, …) non-null; `With*` methods return non-null; `FromBsonDocument`/`ToBsonDocument` non-null; `Equals(object?)`.
3. Exceptions: public ctors `(string message)`, `(string message, Exception innerException)`, protected `(SerializationInfo, StreamingContext)` — parameters per BCL (`string?`, `Exception?`) only where the body tolerates null; properties like `MongoCommandException.Result`/`CommandName`/`ConnectionId`, `MongoWriteConcernException.WriteConcernResult`, `ServerErrorCode`… follow the body (guards in the ctor win). Serialization ctor/`GetObjectData` (`SerializationInfo`) per BCL (non-null `info`).
4. Cursors: `IAsyncCursor<TDocument>.Current` is `IEnumerable<TDocument>` non-null? (null before the first `MoveNext` in some implementations — read each implementer: `AsyncCursor`, `BatchTransformingAsyncCursor`, `SingleBatchAsyncCursor`, `DeferredAsyncCursor`, `Linq`/Driver ones; decide `?`/non-null from bodies and the interface contract and record the ruling); `MoveNext`/`MoveNextAsync` non-null; `IAsyncCursorSource<T>.ToCursor` non-null; extension methods (`IAsyncCursorExtensions`/`IAsyncCursorSourceExtensions` live in `IAsyncCursor.cs`/`IAsyncCursorSource.cs`): `this` non-null, return types per body, `NotNullIfNotNull` where null-in null-out; `FirstOrDefault`-style helpers return `TDocument?`.
5. Change streams: `ChangeStreamDocument<TDocument>` members that are absent depending on operation type (`FullDocument`, `FullDocumentBeforeChange`, `DocumentKey`, `UpdateDescription`, `CollectionNamespace`, `DatabaseNamespace`, `RenameTo`, `Extra`…) are nullable where the serializer/ctor allow null; `BsonDocument` members per the Bson object-model decisions; read `ChangeStreamDocumentSerializer`'s deserialization (what it passes for missing elements).

## The annotation audit

As in 1b–1d: insert the directive with `python3 .superpowers/scratch/enable-nullable.py <files>`; grep null-relevant lines per file (`== null`, `!= null`, `is null`, `??`, `return null`, `= null`, `default(`, `ArgumentNullException`, `Ensure.IsNotNull`); decide every public/protected member from the body; interface implementations against the interface; overrides against the base; build; resolve warnings by fixing annotations first, `!` only with a true invariant. `Ensure.IsNotNull(x, nameof(x))` in this codebase is the guard clause equivalent (the parameter is non-null for callers); `Ensure.*` helpers live in oblivious `Core/Misc/Ensure.cs` (annotating that file is in a later sub-pass; until then `Ensure.IsNotNull(x, nameof(x))` does not narrow nullability for the compiler — where an annotated file needs a non-null local after an `Ensure.IsNotNull` call, treat the guard as an invariant carrier with a true comment rather than restructuring behavior).

## Standard task procedure

Same as the 1b plan's (contract tests first, Build, Suite, Bytes, Surface, Solution, Repo checks, one commit, report), with these Driver specifics: Build `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (all four TFMs) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings, 0 errors); Suite = the new contract class on net6.0/net8.0/net10.0 (`dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f <tfm> --filter "FullyQualifiedName~NullableCoreContractTests"`); additionally run `dotnet test tests/MongoDB.Bson.Tests/... -f net10.0` only if a Bson file changed (it should not). Guard: `.github/scripts/check-nullable.sh --base main` → annotated count must rise by exactly the task's file count (start 377).

## Review Focus

1. **Value types vs option sentinels** — `WriteConcern`/`ReadConcern` unset semantics; `Optional<T>`.
2. **Exceptions** — serialization ctors, `InnerException`, properties populated lazily.
3. **Cursors** — `Current` before first `MoveNext`; dispose paths; `DeferredAsyncCursor` fields null before init/after dispose (use `T?` + `NonNull…` accessor with truthful comment).
4. **Change-stream document absent members.**
5. **Consumers** — full-solution build 0 warnings; nullable-enabled probe of everyday Core usage (`new WriteConcern(...)`, `WriteConcern.Majority`, `ReadPreference.Secondary`, `new Collation("en")`, catching `MongoCommandException` and reading `.Result`, iterating `IAsyncCursor<T>`, `ChangeStreamDocument<T>.FullDocument`) compiles without new warnings except those listed in the release notes.
6. **Bytes** — BOM/line endings preserved in all 65 files.

## File Structure (65 files, all in `src/MongoDB.Driver/Core/`; verify `ls src/MongoDB.Driver/Core/*.cs | wc -l` → `65`)

| Task | Files |
|---|---|
| T1 enums and small value types | ChangeStreamFullDocumentBeforeChangeOption ChangeStreamFullDocumentOptions ChangeStreamNamespaceType ChangeStreamOperationType DocumentValidationAction DocumentValidationLevel ReadConcernLevel ReadPreferenceMode ServerApiVersion ServerErrorCategory ServerErrorCode TimeSeriesGranularity Tag TagSet CollectionNamespace DatabaseNamespace Optional CreateIndexCommitQuorum ReadPreferenceHedge ServerApi TimeSeriesOptions TransactionOptions MongoInternalDefaults (23) |
| T2 concerns, preferences, collation | ReadConcern WriteConcern WriteConcernResult ReadPreference Collation (5) |
| T3 exceptions | MongoAuthenticationException MongoClientException MongoCommandException MongoConfigurationException MongoConnectionClosedException MongoConnectionException MongoConnectionPoolPausedException MongoCursorNotFoundException MongoDuplicateKeyException MongoException MongoExecutionTimeoutException MongoIncompatibleDriverException MongoInternalException MongoNodeIsRecoveringException MongoNotPrimaryException MongoProxyConnectionException MongoQueryException MongoServerException MongoWriteConcernException (19) |
| T4 cursors and helpers | IAsyncCursor IAsyncCursorSource BatchTransformingAsyncCursor DeferredAsyncCursor SingleBatchAsyncCursor IMongoQueryableForwarder ChannelPinningHelper TransactionHelper (8) |
| T5 change-stream types and serializers | ChangeStreamDocument ChangeStreamUpdateDescription ChangeStreamSplitEvent ChangeStreamDocumentCollectionNamespaceSerializer ChangeStreamDocumentDatabaseNamespaceSerializer ChangeStreamDocumentSerializer ChangeStreamNamespaceTypeSerializer ChangeStreamOperationTypeSerializer ChangeStreamSplitEventSerializer ChangeStreamUpdateDescriptionSerializer (10) |
| T6 docs/verification | `src/MongoDB.Driver/AGENTS.md` (add a "Nullable annotations" section; model on `src/MongoDB.Bson/AGENTS.md`), root `AGENTS.md` progress sentence |

23+5+19+8+10 = 65. Guard counts after each task (from 377): T1 400, T2 405, T3 424, T4 432, T5 442.

---

### Task 1: Enums and small value types (+ contract-test file)

**Files:** the 23 T1 files; create `tests/MongoDB.Driver.Tests/Core/NullableCoreContractTests.cs`.

**Interfaces:** Produces: annotated namespace/tag/optional/options value types consumed by every later task.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableCoreContractTests.cs` (state **and** behavior). Pin: `CollectionNamespace`/`DatabaseNamespace` (ctor guards, `FullName`, `Parse`/`TryParse` shapes, `Equals(object?)`, `IsValid`…), `Tag`/`TagSet` (`Equals`, `Parse`), `Optional<T>` (type parameter carries nullability), `ServerApi`, `TimeSeriesOptions`, `TransactionOptions` (nullable-valued properties), `CreateIndexCommitQuorum` (static instances, `Create`, `ToBsonValue`?), `ReadPreferenceHedge`, `ServerErrorCode/Category` helpers, enums need only the directive.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableCoreContractTests"` — state assertions FAIL, behavior assertions pass. (If the Driver test project cannot start without a server for this filter, report it and put the tests in a plain xunit class that does not touch fixtures.)
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **400**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver enums and small value types (+ contract-test file) for nullable reference types`.

---

### Task 2: Concerns, preferences, collation

**Files:** the 5 T2 files.

**Interfaces:** Consumes: Task 1. See Driver decision 2.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableCoreContractTests.cs` (state **and** behavior). Pin: `WriteConcern` (`W`, `WValue`/`WMode`, `WTimeout`, `Journal`, `FSync`; `With*`, `Parse`, `FromBsonDocument`, `ToBsonDocument`, `IsAcknowledged`, `Equals(object?)`, static instances), `ReadConcern` (`Level`, `With*`, `FromBsonDocument`), `ReadPreference` (`TagSets`, `MaxStaleness`, `HedgeOptions`, `With*`), `Collation` (`Locale` guard, all `Optional`/nullable props, `FromBsonDocument`, `ToBsonDocument`), `WriteConcernResult` (`Response`, `GetValue`). Behavior: `With*(null)` where tolerated; `ToString`.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableCoreContractTests"` — state assertions FAIL, behavior assertions pass. (If the Driver test project cannot start without a server for this filter, report it and put the tests in a plain xunit class that does not touch fixtures.)
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **405**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver concerns, preferences, collation for nullable reference types`.

---

### Task 3: Exceptions

**Files:** the 19 T3 files (`Mongo*Exception`).

**Interfaces:** Consumes: Task 1/2 types they expose (`ConnectionId`, `WriteConcernResult`, …). See Driver decision 3.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableCoreContractTests.cs` (state **and** behavior). Pin: each exception's public/protected ctors (`string?` message per BCL where body tolerates; `Exception?` inner), `ISerializable` ctor (`SerializationInfo info, StreamingContext context`, non-null `info` and overridden `GetObjectData`), properties (`Code`, `CodeName`, `Result`, `CommandName`, `ConnectionId`, `ErrorLabels`, `WriteConcernResult`…), `HasErrorLabel(string)`, `AddErrorLabel`, `ErrorLabels` collection non-null?; `[Serializable]` handling on net472; per-TFM differences in serialization (`#if`) — read carefully and keep the file's `#if` structure intact. Behavior tests: construct each family, round-trip through `BinaryFormatter`-free paths only (do not use BinaryFormatter), assert property nullability and that guarded ctors throw.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableCoreContractTests"` — state assertions FAIL, behavior assertions pass. (If the Driver test project cannot start without a server for this filter, report it and put the tests in a plain xunit class that does not touch fixtures.)
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **424**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver exceptions for nullable reference types`.

---

### Task 4: Cursors and helpers

**Files:** the 8 T4 files.

**Interfaces:** Consumes: Tasks 1–3. See Driver decision 4. Produces: annotated `IAsyncCursor<T>`/`IAsyncCursorSource<T>` and the extension classes consumed by every later sub-pass.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableCoreContractTests.cs` (state **and** behavior). Pin: `IAsyncCursor<TDocument>` members and its extension methods (`ForEachAsync`, `ToList`, `ToListAsync`, `FirstOrDefault`, `Any`, `SingleOrDefault`…: `this` non-null, results `TDocument?` where default), `IAsyncCursorSource`, `BatchTransformingAsyncCursor` (ctor guards; `Current` before first `MoveNext`; dispose), `DeferredAsyncCursor` (fields null before init and after dispose: `T?` + `NonNull…` accessors with truthful comments), `SingleBatchAsyncCursor`, `IMongoQueryableForwarder`, `ChannelPinningHelper`, `TransactionHelper` (internal statics: annotate honestly). Behavior tests for the managed-cursor classes (batch transform over a `SingleBatchAsyncCursor` of a list; `Current` access before `MoveNext`; dispose idempotence), no server.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableCoreContractTests"` — state assertions FAIL, behavior assertions pass. (If the Driver test project cannot start without a server for this filter, report it and put the tests in a plain xunit class that does not touch fixtures.)
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **432**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver cursors and helpers for nullable reference types`.

---

### Task 5: Change-stream types and serializers

**Files:** the 10 T5 files.

**Interfaces:** Consumes: Tasks 1, 4 and the annotated Bson serializer bases. See Driver decision 5.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableCoreContractTests.cs` (state **and** behavior). Pin: `ChangeStreamDocument<TDocument>` (absent members nullable), `ChangeStreamUpdateDescription`, `ChangeStreamSplitEvent`, and the seven serializers (`SerializerBase<T>` descendants: `ChangeStreamDocumentSerializer<TDocument>`, namespace/operation-type/split-event/update-description serializers — apply the Bson serializer decisions: `<T?>` only where the body maps null↔BSON null; hooks, `Equals(object?)`, `Instance` statics non-null, constructor guards; the known `BsonSerializationInfo.ElementName` `string?` flows at `ChangeStreamDocument*NamespaceSerializer` — `new BsonSerializationInfo("coll", ...)` etc.). Behavior tests: deserialize a representative change-stream BSON document (insert/update/rename) via `BsonSerializer.Deserialize` with a private domain or the default domain and assert which members are null/non-null; serializer round trips where Serialize is supported (read bodies: many throw `NotSupportedException`).
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableCoreContractTests"` — state assertions FAIL, behavior assertions pass. (If the Driver test project cannot start without a server for this filter, report it and put the tests in a plain xunit class that does not touch fixtures.)
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **442**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver change-stream types and serializers for nullable reference types`.

---

### Task 6: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` (add a "Nullable annotations" section modeled on `src/MongoDB.Bson/AGENTS.md`: Pass 1e decisions, "Signature-level changes for the 4.0 release notes", Driver sites already known from Bson, pre-existing issues found), root `AGENTS.md` (progress sentence: `MongoDB.Driver` `Core/` top-level public value types annotated; next sub-pass).

- [ ] **Step 1:** write the docs from the task reports and ledger `Ruling:` lines (every claim traceable; verify counts by grep).
- [ ] **Step 2:** full verification: solution build (0 warnings), contract tests on net6.0/net8.0/net10.0, Bson suite once on net10.0 (unchanged Bson), guard (442), license, format, `api-surface.sh` over the whole pass.
- [ ] **Step 3:** commit `CSHARP-0000: Document Driver Core value type nullable decisions`.
