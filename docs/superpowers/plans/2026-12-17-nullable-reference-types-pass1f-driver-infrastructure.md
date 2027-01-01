# Nullable Reference Types — Pass 1f (MongoDB.Driver infrastructure: Misc, Configuration, Events) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` the 92 Driver files that declare a public/protected type in `Core/Misc` (13, incl. `Ensure`), `Core/Configuration` (14), `Core/Events` incl. `Diagnostics` (62), plus `Core/Logging/LogCategories.cs`, `Compression/CompressorType.cs` and `Support/IndexMap.cs`. Internal-only siblings (the rest of `Core/Misc`, `Core/Logging`, `Compression`, `Core/Events` helpers such as `EventAggregator`/`IEvent`) wait for Pass 2.

**Architecture:** Same per-file opt-in as Passes 0–1e. Bottom-up: the shared helpers first (`Ensure`, `SemanticVersion`, `Feature`, `EndPointHelper`…), then the settings classes, then `ConnectionString`/`ClusterBuilder`, then the event structs. One commit per task; each builds all four TFMs with zero warnings (`dotnet build CSharpDriver.sln`) and runs the new contract tests on net6.0/net8.0/net10.0.

**Spec / roadmap:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`; `docs/superpowers/plans/2026-12-16-nullable-reference-types-driver-roadmap.md`. Predecessors: Pass 0, 1a–1e (branch `CSHARP-0000`, HEAD `37274f53b1`, pushed to the user's fork `origin`; do NOT push from tasks). Read `src/MongoDB.Bson/AGENTS.md` and `src/MongoDB.Driver/AGENTS.md` "Nullable annotations" first (decisions and the Pass 1e notes for later sub-passes).

## Global Constraints

Identical to the Pass 1e plan's Global Constraints (`docs/superpowers/plans/2026-12-16-nullable-reference-types-pass1e-driver-core-values.md`, which defers to Pass 1d/1b) and the shared guides: implementer guide `.superpowers/sdd/driver-implementer-guide.md`, reviewer guide `.superpowers/sdd/driver-reviewer-guide.md`. Key points: four TFMs, `TreatWarningsAsErrors`, preserve BOM/line endings per file, `dotnet format` clean, stay on `CSHARP-0000`, commit subjects `CSHARP-0000: ...`, nothing under `docs/superpowers/` or `.superpowers/` committed, fold small fixes into the task commit, annotation-only (no runtime change except behavior-identical flow rewrites), consumers stay oblivious (full-solution build 0 warnings), `!` needs a same-line true `// invariant:` comment, no server on this machine (contract tests must not connect), **run the contract class on net6.0, net8.0 and net10.0 before reporting**. Contract tests live in `tests/MongoDB.Driver.Tests/Core/NullableInfrastructureContractTests.cs` (create in Task 1: license banner, `#if NET6_0_OR_GREATER` with the net472 comment, `Param`/`Return` helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableCoreContractTests.cs`); run with `--filter "FullyQualifiedName~NullableInfrastructureContractTests"`.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson and Pass 1e (see the two AGENTS.md files): guard → non-null; null meaningful → `?`; `Equals(object?)`; `Try*` `[NotNullWhen(true)] out T?`; `NotNullIfNotNull`; unguarded-but-non-null by convention is acceptable when every in-repo creator passes non-null (record the evidence); `Optional<RefType?>` for unset-able options (CS8620 caveat); `IAsyncCursor` etc. unchanged.

Pass 1f starting points (verify against bodies):
1. **`Ensure` (Task 1) is the guard-clause helper used everywhere; annotating it changes how every annotated caller narrows.** `Ensure.IsNotNull<T>(T value, string paramName)` returns `T`: annotate so that a non-null return is promised (`[NotNull]` on the parameter and `T` return, `T : ` unconstrained → e.g. `[return: NotNullIfNotNull]`/`[NotNull] T? value` returning `T`), `IsNotNullOrEmpty(string)` returns `string` (non-null), `IsNullOrNotEmpty` returns `string?`, `IsNull<T>` returns `T?`, `That`, `IsBetween…`, `IsGreaterThan…`, `IsInfiniteOrZeroOrPositive…`, `IsEqualTo<T>` (Damien used `where T : notnull`; decide from body — a `notnull` constraint is a signature change visible to aware callers: justify or avoid). Every already-annotated Driver file (1e, 65 files) and Bson caller must still build with **0 warnings** after this change (fix at the consumer if a narrowing now shows a redundant/changed flow, never by weakening Ensure). Reviewers must grep all `Ensure.` call patterns in the 442 annotated files.
2. **`SemanticVersion`/`Feature`/`EndPointHelper`/`Range`/`IndexMap`/`OperationCallbackState`/`TaskExtensions`/`SemaphoreSlimSignalable`/`BatchableSource`/`IBatchableSource`/serializers**: `Parse`/`TryParse` shapes, `CompareTo(T?)`, `Equals(object?)`, `EndPointHelper.Parse(string)`/`TryParse`/`ToString(EndPoint)` etc. return nullability from bodies; batchable serializers follow the Bson serializer decisions (`<T?>` only where BSON null ↔ C# null is mapped).
3. **Settings classes (Task 2)** hold `Optional<…>`-style options, immutable `With…` methods, delegates (`Func<…>`/`Action<…>`), `IEnumerable<T>` lists. Unset-able reference values are `?` (decide each); interface-typed `Optional<IFoo?>` (ClusterSettings pre/postServerSelector, ConnectionSettings `IAuthenticatorFactory`…) cannot use the implicit conversion (CS1503) — decide deliberately from the probe and record a Ruling (see ledger NOTE FOR LATER SUB-PASSES in `.superpowers/sdd/2026-12-16-nullable-reference-types-pass1e-driver-core-values/progress.md`).
4. **`ConnectionString` (Task 3)** parses URIs: nearly every property is nullable-valued (`ApplicationName`, `AuthMechanism`, `AuthSource`, `DatabaseName`, `Password`, `Username`, `ReplicaSet`, …) where the URI may omit them; `Hosts` non-null; `Resolve`/`ResolveAsync` return non-null; `ToString`; `Equals`. Reference-typed properties that default to null when absent are `?`; value-typed ones (`int?`, `bool?`, `TimeSpan?`) stay. `ClusterBuilder` takes delegates and returns itself (fluent `this`).
5. **Events (Tasks 4–5)** are `struct` events implementing the internal `IEvent`: constructor parameters mostly unguarded; properties hold `ConnectionId`, `ServerId`, `ClusterId`, `EndPoint`, `Exception`, `BsonDocument` command/reply, descriptions. Rule: unguarded constructor parameter → non-null iff **every** in-repo creator passes non-null (grep `new XxxEvent(`); a creator that passes null or a property documented as optional (e.g. `CommandStartedEvent.OperationId` is `long?` already; exceptions on failure events) → `?`. `default(struct)` is outside the contract. `ToString`/`Equals` follow BCL precedent. Subscribers (`IEventSubscriber.TryGetEventHandler<TEvent>(out Action<TEvent> handler)`) → `[NotNullWhen(true)] out Action<TEvent>?`; `ReflectionEventSubscriber`/`SingleEventSubscriber`/diagnostics subscribers: ctor guards.

## The annotation audit

As in 1b–1e: `python3 .superpowers/scratch/enable-nullable.py <files>`; grep null-relevant lines per file; decide every public/protected member from the body; implementations against interfaces/bases; build; fix annotations first; `!` only with a true invariant. Behavior tests per type family (no server): construct each type, assert null/non-null outcomes and guarded ctors throwing.

## Standard task procedure

As in 1e: Build `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings/errors); contract class on net6.0/net8.0/net10.0; existing server-free tests for the changed types; guard `.github/scripts/check-nullable.sh --base main` (start 442; counts below); license; `dotnet format --verify-no-changes`; bytes; probe a nullable-enabled consumer project (record warnings for the release notes).

## Review Focus

1. **`Ensure`'s effect on already-annotated callers** (1e Core files, Bson) — zero new warnings; narrowing correct; no accidental weakening of the guard semantics; `notnull` constraints justified.
2. **Settings classes** — unset vs default semantics; `Optional<…>` shapes; immutable `With`.
3. **ConnectionString** — which properties can be null for which URIs (read the parser and the existing ConnectionStringTests data, run the server-free tests).
4. **Events** — consistency across the 62 files (same member, same rule); every creator checked.
5. **Consumers** — full-solution build 0 warnings; nullable-enabled probe of everyday use (event subscribers, `ClusterBuilder` configuration, `ConnectionString` reading, `Ensure` in user code).
6. **Bytes** — BOM/line endings preserved.

## File Structure (92 files; `ls` counts verified by script)

| Task | Files |
|---|---|
| T1 infrastructure helpers | `Core/Misc`: BatchableSource EndPointHelper Ensure Feature FixedCountBatchableSourceSerializer IBatchableSource IndexMap OperationCallbackState Range SemanticVersion SemaphoreSlimSignalable SizeLimitingBatchableSourceSerializer TaskExtensions; `Core/Logging/LogCategories`; `Compression/CompressorType`; `Support/IndexMap` (16) |
| T2 settings classes | `Core/Configuration`: ClusterSettings ConnectionPoolSettings ConnectionSettings CryptClientSettings LibraryInfo LoggingSettings ServerSettings Socks5ProxyStreamSettings SslStreamSettings TcpStreamSettings TracingOptions (11) |
| T3 connection string and cluster builder | `Core/Configuration`: ClusterBuilder ClusterBuilderExtensions ConnectionString (3) |
| T4 connection and connection-pool events | `Core/Events`: ConnectionCheckOutFailedReason ConnectionClosedEvent ConnectionClosedReason ConnectionClosingEvent ConnectionCreatedEvent ConnectionFailedEvent ConnectionOpenedEvent ConnectionOpeningEvent ConnectionOpeningFailedEvent ConnectionPoolAddedConnectionEvent ConnectionPoolAddingConnectionEvent ConnectionPoolCheckedInConnectionEvent ConnectionPoolCheckedOutConnectionEvent ConnectionPoolCheckingInConnectionEvent ConnectionPoolCheckingOutConnectionEvent ConnectionPoolCheckingOutConnectionFailedEvent ConnectionPoolClearedEvent ConnectionPoolClearingEvent ConnectionPoolClosedEvent ConnectionPoolClosingEvent ConnectionPoolOpenedEvent ConnectionPoolOpeningEvent ConnectionPoolReadyEvent ConnectionPoolRemovedConnectionEvent ConnectionPoolRemovingConnectionEvent ConnectionReceivedMessageEvent ConnectionReceivingMessageEvent ConnectionReceivingMessageFailedEvent ConnectionSendingMessagesEvent ConnectionSendingMessagesFailedEvent ConnectionSentMessagesEvent (31) |
| T5 cluster, server, command events and subscribers | `Core/Events` (incl. `Diagnostics/`): ClusterAddedServerEvent ClusterAddingServerEvent ClusterClosedEvent ClusterClosingEvent ClusterDescriptionChangedEvent ClusterOpenedEvent ClusterOpeningEvent ClusterRemovedServerEvent ClusterRemovingServerEvent ClusterSelectedServerEvent ClusterSelectingServerEvent ClusterSelectingServerFailedEvent CommandFailedEvent CommandStartedEvent CommandSucceededEvent PerformanceCounterEventSubscriber TraceSourceCommandEventSubscriber TraceSourceEventSubscriber TraceSourceSdamEventSubscriber IEventSubscriber ReflectionEventSubscriber SdamInformationEvent ServerClosedEvent ServerClosingEvent ServerDescriptionChangedEvent ServerHeartbeatFailedEvent ServerHeartbeatStartedEvent ServerHeartbeatSucceededEvent ServerOpenedEvent ServerOpeningEvent SingleEventSubscriber (31) |
| T6 docs/verification | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md` |

16+11+3+31+31 = 92. Guard counts (from 442): T1 458, T2 469, T3 472, T4 503, T5 534.

---

### Task 1: Infrastructure helpers (+ contract-test file)

**Files:** the 16 T1 files; create `tests/MongoDB.Driver.Tests/Core/NullableInfrastructureContractTests.cs`.

**Interfaces:** Produces: annotated `Ensure` (consumed everywhere) and helpers. See Pass 1f decisions 1–2. **Highest blast radius of the sub-pass: after annotating `Ensure`, `dotnet build CSharpDriver.sln` must stay at 0 warnings.**

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableInfrastructureContractTests.cs` (state **and** behavior). Pin: `Ensure` (every method's parameter/return nullability and attributes: `IsNotNull<T>`, `IsNotNullOrEmpty`, `IsNullOrNotEmpty`, `IsNull<T>`, `IsNotNullAndIsNotEmpty`-like variants, `That`, `IsEqualTo`, range helpers — behavior tests: the helpers throw `ArgumentNullException`/`ArgumentException` with param names; return the argument; verify narrowing through a compile-time probe in the consumer probe project), `SemanticVersion` (`Parse`/`TryParse` shapes; `CompareTo(SemanticVersion?)`; `Equals(object?)`; operators with nullable operands), `Feature` (static instances non-null; `IsSupported`), `EndPointHelper` (parse/format functions), `Range`, `IndexMap`(s), `OperationCallbackState`, `TaskExtensions`, `SemaphoreSlimSignalable`, `BatchableSource`/`IBatchableSource` and the two batchable serializers, `LogCategories`, `CompressorType`.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInfrastructureContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **458**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver infrastructure helpers (+ contract-test file) for nullable reference types`.

---

### Task 2: Settings classes

**Files:** the 11 T2 files.

**Interfaces:** Consumes: Task 1. See Pass 1f decisions 3 and the Optional<IFoo?> ledger NOTE.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableInfrastructureContractTests.cs` (state **and** behavior). Pin: each settings class: ctor parameters (`Optional<…>` per option, nullable where unset-able), properties (reference-typed unset-able → `?`), `With…` methods, `Equals(object?)`/`GetHashCode`/`ToString`, delegates (`Func<…>`/`Action<…>`), `IEnumerable<T>` lists (non-null, guarded), `LibraryInfo`, `LoggingSettings` (`ILoggerFactory?`), `TracingOptions`, `CryptClientSettings`, `SslStreamSettings` (certificate collections, callbacks `RemoteCertificateValidationCallback?`), `TcpStreamSettings` (socket configurator), `Socks5ProxyStreamSettings`. Behavior tests: construct each with minimal args and `With…` combinations; defaults; `Equals`.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInfrastructureContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **469**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver settings classes for nullable reference types`.

---

### Task 3: ConnectionString and ClusterBuilder

**Files:** the 3 T3 files.

**Interfaces:** Consumes: Tasks 1–2. See Pass 1f decision 4.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableInfrastructureContractTests.cs` (state **and** behavior). Pin: `ConnectionString` (properties for each URI option from the parser; the parse state; `Resolve`/`ResolveAsync`; `Equals`/`ToString`; constructors `(string)`/`(string, bool resolveHosts)`/…; ParseTheirOptions), `ClusterBuilder` (fluent `ConfigureX(Func<…,…>)` delegates non-null guards; `BuildCluster`), `ClusterBuilderExtensions` (`this` non-null; delegates). Behavior tests via the server-free ConnectionString parsing: URIs with/without credentials, options, srv (do not resolve DNS: `resolveHosts: false`); assert which properties are null/non-null; cross-check with the existing `ConnectionStringTests` data.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInfrastructureContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **472**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver connectionstring and clusterbuilder for nullable reference types`.

---

### Task 4: Connection and connection-pool events

**Files:** the 31 T4 files (`Core/Events/Connection*.cs`, incl. `ConnectionPool*` events and the reason enums).

**Interfaces:** Consumes: Tasks 1–3. See Pass 1f decision 5. Produces: event shapes reused by Task 5.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableInfrastructureContractTests.cs` (state **and** behavior). Pin: each event struct: ctor parameter rule (unguarded → non-null iff every in-repo creator passes non-null; grep creators in `src/MongoDB.Driver/Core/Connections`, `ConnectionPools`, `Servers`), properties (`ConnectionId`, `ServerId`, `EndPoint`, `Exception`, `Reason`, `Duration`, `OperationId`…), `ToString`, `Equals`. Tests: one test per family pattern construct+assert; do a mechanical audit script across all 31 and report its output (the files are repetitive; do the first family carefully and apply the same shape).
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInfrastructureContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **503**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver connection and connection-pool events for nullable reference types`.

---

### Task 5: Cluster, server and command events; subscribers

**Files:** the 31 T5 files (cluster/server/command/SDAM events, `IEventSubscriber`, `SingleEventSubscriber`, `ReflectionEventSubscriber`, `Core/Events/Diagnostics/*Subscriber`).

**Interfaces:** Consumes: Tasks 1–4. See Pass 1f decision 5.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableInfrastructureContractTests.cs` (state **and** behavior). Pin: events: `CommandStartedEvent` (`Command`, `CommandName`, `DatabaseNamespace`, `OperationId`, `RequestId`, `ConnectionId`, `ServiceId`), `CommandSucceededEvent` (`Reply`), `CommandFailedEvent` (`Failure`), `ClusterDescriptionChangedEvent`, `ServerDescriptionChangedEvent`, `ServerHeartbeat*Event` (`Exception`), `ClusterSelecting*Event` (`ServerSelector`, `ClusterDescription`, `OperationId`), `SdamInformationEvent`; subscribers: `IEventSubscriber.TryGetEventHandler<TEvent>(out Action<TEvent> handler)` → `[NotNullWhen(true)] out Action<TEvent>?`, `SingleEventSubscriber<TEvent>` (ctor guard), `ReflectionEventSubscriber` (public ctor `(object subscriber, BindingFlags)`; reflection locals), `TraceSource*Subscriber`, `PerformanceCounterEventSubscriber` (platform guards `#if`; keep them intact). Behavior tests: subscriber dispatch with an in-memory `SingleEventSubscriber`/`ReflectionEventSubscriber` (no server).
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInfrastructureContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **534**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver cluster, server and command events; subscribers for nullable reference types`.

---

### Task 6: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` (extend "Nullable annotations": Pass 1f status/decisions, release-note changes with warning codes — especially `Ensure` — , notes for later sub-passes, pre-existing issues), root `AGENTS.md` progress sentence.

- [ ] **Step 1:** write the docs from the task reports and ledger lines (every claim traceable; verify counts by grep).
- [ ] **Step 2:** full verification: solution build (0 warnings), contract classes on net6.0/net8.0/net10.0 (both `NullableCoreContractTests` and `NullableInfrastructureContractTests`), guard (534), license, format, `api-surface.sh`-equivalent over the pass.
- [ ] **Step 3:** commit `CSHARP-0000: Document Driver infrastructure nullable decisions`.
