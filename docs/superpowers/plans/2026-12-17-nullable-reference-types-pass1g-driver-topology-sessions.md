# Nullable Reference Types — Pass 1g (MongoDB.Driver topology, connections, sessions, operations/authentication public types) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` the 54 Driver files that declare a public/protected type in `Core/Clusters` (15), `Core/Servers` (7), `Core/Connections` (7), `Core/Bindings` (9), `Core/Operations` (5), `Core/WireProtocol` (2) and `Authentication` (9). (`Core/ConnectionPools` has no public types.) Internal-only siblings (about 800 files: the operations, wire protocol, authenticators, cluster/server implementations, `AsyncCursor`, `ChangeStreamCursor`…) wait for Pass 2.

**Architecture:** Same per-file opt-in as Passes 0–1f. Bottom-up: topology descriptions/selectors first, then connection types, then sessions (`ICoreSession` family), then the small remaining public types. One commit per task; each builds all four TFMs with zero warnings and runs the new contract tests on net6.0/net8.0/net10.0.

**Spec / roadmap:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`; `docs/superpowers/plans/2026-12-16-nullable-reference-types-driver-roadmap.md`. Predecessors: Pass 0, 1a–1f (branch `CSHARP-0000`, HEAD `13b7f7b557`; do NOT push from tasks). Read `src/MongoDB.Bson/AGENTS.md` and `src/MongoDB.Driver/AGENTS.md` "Nullable annotations" first (decisions + "Notes for later sub-passes" from 1e and 1f — several land in this sub-pass: GetHostAndPort null host callers (DefaultServer, Gssapi, Socks5Helper…), `Socks5ProxySettings.Create` string?, `ClientMetadata`).

## Global Constraints

Identical to the Pass 1f plan's Global Constraints (`docs/superpowers/plans/2026-12-17-nullable-reference-types-pass1f-driver-infrastructure.md`) and the shared guides `.superpowers/sdd/driver-implementer-guide.md` and `.superpowers/sdd/driver-reviewer-guide.md`: four TFMs, `TreatWarningsAsErrors`, preserve BOM/line endings per file, `dotnet format` clean, stay on `CSHARP-0000`, commit subjects `CSHARP-0000: ...`, nothing under `docs/superpowers/` or `.superpowers/` committed, annotation-only (no runtime change except behavior-identical flow rewrites), consumers stay oblivious (full-solution build 0 warnings), `!` needs a same-line true `// invariant:` comment, no server on this machine (contract tests must not connect), **run the contract class on net6.0, net8.0 and net10.0 before reporting**. Contract tests live in `tests/MongoDB.Driver.Tests/Core/NullableTopologyContractTests.cs` (create in Task 1: banner, `#if NET6_0_OR_GREATER` + net472 comment, `Param`/`Return` helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableInfrastructureContractTests.cs`); run with `--filter "FullyQualifiedName~NullableTopologyContractTests"`.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson, 1e and 1f (both AGENTS.md files): guard → non-null; null meaningful → `?`; unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required (test placeholders and `default(struct)` don't count); `Optional<RefType?>` for unset-able options; `Equals(object?)`; `Try*` `[NotNullWhen(true)]`; pass-through `!` only where no `!`-free behavior-identical shape exists; `Ensure.*` is annotated now (narrows).

Pass 1g starting points (verify against bodies and creators):
1. **Topology descriptions** (`ClusterDescription`, `ServerDescription`, `ClusterId`, `ServerId`, `ElectionId`, `ReplicaSetConfig`, `TopologyVersion`, `ClusterDescriptionChangedEventArgs`, `ServerDescriptionChangedEventArgs`): immutable values; ctors guard identity members (`ServerId(clusterId, endPoint)`); optional pieces (`ReplicaSetConfig`, `ElectionId`, `TopologyVersion`, `HeartbeatException`, `Tags`?, `ServerVersion`, `LastWriteTimestamp`…) → decide from bodies + creators (grep `new ServerDescription(` incl. `With(...)`; `Servers` collections non-null; `ClusterDescription.Servers`). Each class's `Equals(object?)`/`GetHashCode`/`ToString`.
2. **Selectors** (`IServerSelector.SelectServers(ClusterDescription, IEnumerable<ServerDescription>)` returns non-null `IEnumerable<ServerDescription>` — verify every implementer incl. internal ones and tests; `ReadPreferenceServerSelector`, `LatencyLimitingServerSelector`, `RandomServerSelector`, `EndPointServerSelector`, `DelegateServerSelector` (delegate guard), `CompositeServerSelector` (`IEnumerable<IServerSelector>` guards)). `ICluster` (public interface): members + implementers (Cluster, LoadBalancedCluster, test doubles).
3. **Connections**: `ConnectionId` (guards `serverId`), `ConnectionDescription` (`HelloResult`, `ServiceId`, `ConnectionId` etc.), `HelloResult` (BsonDocument wrapper; optional elements `null` when absent: `ReplicaSetConfig`, `ServiceId`, `TopologyVersion`, `ElectionId`, `Me`, `ArbiterOnly`…), `IStreamFactory`, `SslStreamFactory`, `Socks5ProxySettings`/`Socks5AuthenticationSettings` (the `Socks5ProxySettings.Create(string host, int? port, string username, string password)` internal factory should take `string?` username/password per the 1f note: verify the body and annotate; fix the 1f doc statement if it becomes current).
4. **Sessions**: `ICoreSession`/`ICoreSessionHandle`/`ICoreServerSession` (public interfaces; note the repo's spelling `ICoreServerSesssion`), `CoreSession`, `CoreSessionHandle`, `WrappingCoreSession`, `NoCoreSession`, `CoreSessionOptions`, `CoreTransaction`: nullable members `ClusterTime`, `OperationTime`, `Options`?, `CurrentTransaction` (non-null?), `ServerSession`, `PinnedServer`/`PinnedChannel`, `WrappedCoreSession`, `Id`; fields null before init/after dispose: `T?` + private `NonNull…` accessor with a truthful comment (no `null!`); implementers outside this task (internal ones, Moq test doubles, MongoDB.Driver.Encryption) must still compile at 0 warnings. Note the 1e NOTE: `ChannelPinningHelper` predicates → `[NotNullWhen(true)]` once `ICoreSession` is annotated (internal file, not this sub-pass: record only).
5. **Remaining**: `Core/Operations` public types (`BulkUnmixedWriteOperationBase<TWriteRequest>` abstract, `BulkWriteOperationResult` (`[Serializable]`? read it), the three element-name validators (`IElementNameValidator` implementers; Bson interface decisions: `StartDocument`/`ValidateElementName` shapes)); `Core/WireProtocol` `IBinaryCommandFieldEncryptor`/`IBinaryDocumentFieldDecryptor` (public interfaces implemented in Encryption: Encryption project is oblivious: no warnings); `Authentication`: `ISaslMechanism`/`ISaslMechanismRegistry`/`ISaslStep`/`IOidcCallback`/`SaslContext`/`SaslConversation`, the Gssapi exception types (`GssapiException`, `LibgssapiException`, `Win32Exception` — platform `#if`s: keep structure intact; BCL `Win32Exception` precedent).

## The annotation audit

As in 1b–1f: `python3 .superpowers/scratch/enable-nullable.py <files>`; grep null-relevant lines per file; decide every public/protected member from the body; implementers against interfaces; build; fix annotations first; `!` only with a true invariant. Behavior tests per family (no server): construct each type, assert null/non-null outcomes, guarded ctors throw.

## Standard task procedure

As in 1f: Build `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings/errors); contract class on net6.0/net8.0/net10.0; existing server-free tests for the changed types; guard `.github/scripts/check-nullable.sh --base main` (start 534; counts below); license; `dotnet format --verify-no-changes`; bytes; nullable-enabled consumer probe (record warnings for the release notes).

## Review Focus

1. **Topology immutability and equality** — `ClusterDescription`/`ServerDescription` equality ignoring/including optional members; `With…` methods.
2. **`ICoreSession` family** — public interface implemented by several classes and Moq doubles; nullable members correct; disposal paths; transaction state.
3. **Selectors** — non-null results; guards.
4. **Interfaces implemented outside the Driver** (`ICluster`, `IServerSelector`, `ICoreSession`, `IStreamFactory`, `IBinaryCommandFieldEncryptor`, `IBinaryDocumentFieldDecryptor`, `ISaslMechanism`…) — member nullability must match what implementers (Driver, Encryption, tests) actually accept/return; no members added.
5. **Consumers** — full-solution build 0 warnings; nullable-enabled probe of everyday use (custom `IServerSelector`, reading `ServerDescription` in event handlers, `ClusterDescription.Servers`).
6. **Bytes** — BOM/line endings preserved.

## File Structure (54 files)

| Task | Files |
|---|---|
| T1 clusters and servers | `Core/Clusters`: ClusterDescription ClusterDescriptionChangedEventArgs ClusterId ClusterState ClusterType ElectionId ICluster ReplicaSetConfig CompositeServerSelector DelegateServerSelector EndPointServerSelector IServerSelector LatencyLimitingServerSelector RandomServerSelector ReadPreferenceServerSelector; `Core/Servers`: ServerDescription ServerDescriptionChangedEventArgs ServerId ServerMonitoringMode ServerState ServerType TopologyVersion (22) |
| T2 connections | `Core/Connections`: ConnectionDescription ConnectionId HelloResult IStreamFactory Socks5AuthenticationSettings Socks5ProxySettings SslStreamFactory (7) |
| T3 sessions and transactions | `Core/Bindings`: CoreSession CoreSessionHandle CoreSessionOptions CoreTransaction CoreTransactionState ICoreServerSesssion ICoreSession NoCoreSession WrappingCoreSession (9) |
| T4 operations, wire protocol, authentication public types | `Core/Operations`: BulkUnmixedWriteOperationBase BulkWriteOperationResult ReplacementElementNameValidator UpdateElementNameValidator UpdateOrReplacementElementNameValidator; `Core/WireProtocol`: IBinaryCommandFieldEncryptor IBinaryDocumentFieldDecryptor; `Authentication`: LibgssapiException Win32Exception GssapiException ISaslMechanism ISaslMechanismRegistry ISaslStep IOidcCallback SaslContext SaslConversation (16) |
| T5 docs/verification | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md` |

22+7+9+16 = 54. Guard counts (from 534): T1 556, T2 563, T3 572, T4 588.

---

### Task 1: Clusters, servers and selectors (+ contract-test file)

**Files:** the 22 T1 files; create `tests/MongoDB.Driver.Tests/Core/NullableTopologyContractTests.cs`.

**Interfaces:** Produces: annotated topology value types and selector/`ICluster` interfaces used by every later task and the (oblivious) cluster implementations. See Pass 1g decisions 1–2.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableTopologyContractTests.cs` (state **and** behavior). Pin: `ClusterId`, `ServerId`, `ElectionId`, `ReplicaSetConfig`, `TopologyVersion`, `ClusterDescription`, `ServerDescription` (the many nullable pieces; read the ctor, the `With…` methods and every creator), the two EventArgs types, `ICluster`, `IServerSelector` and the six selectors (guards; `SelectServers` result non-null; `EndPointServerSelector` endpoint list; `ReadPreferenceServerSelector` readPreference guard; `RandomServerSelector` static instance; `LatencyLimitingServerSelector` ctor), `ClusterState`/`ClusterType`/`ServerState`/`ServerType`/`ServerMonitoringMode` enums (directive only). Behavior: construct topologies; `Equals`/`GetHashCode`; selectors on in-memory descriptions (no server).
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableTopologyContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **556**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver clusters, servers and selectors (+ contract-test file) for nullable reference types`.

---

### Task 2: Connection types

**Files:** the 7 T2 files.

**Interfaces:** Consumes: Task 1. See Pass 1g decision 3.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableTopologyContractTests.cs` (state **and** behavior). Pin: `ConnectionId` (guards; `LongLocalValue`…), `ConnectionDescription`, `HelloResult` (each optional element: read the property bodies — `GetValue(name, default)` patterns), `IStreamFactory`, `SslStreamFactory`, `Socks5AuthenticationSettings` (abstract/derived: `UsernamePassword` etc.), `Socks5ProxySettings` (`Create` internal factory). Behavior: `HelloResult` over BSON documents missing optional elements.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableTopologyContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **563**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver connection types for nullable reference types`.

---

### Task 3: Sessions and transactions

**Files:** the 9 T3 files.

**Interfaces:** Consumes: Tasks 1–2. See Pass 1g decision 4. Highest-risk task of the sub-pass (public `ICoreSession` family with many implementers).

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableTopologyContractTests.cs` (state **and** behavior). Pin: `ICoreSession`/`ICoreSessionHandle`/`ICoreServerSesssion` members vs ALL implementers (grep `: ICoreSession`, `: ICoreServerSession`, Moq `Mock<ICoreSession>` usage and Encryption/other assemblies); `CoreSession` (fields nulled on dispose; `ClusterTime`, `OperationTime`, `CurrentTransaction`, `ServerSession`, `PinnedServer`/pinning; `AdvanceClusterTime(BsonDocument)` null handling), `CoreSessionHandle`, `WrappingCoreSession` (`_wrapped` field), `NoCoreSession` (static `NewInstance`; throws NotSupported), `CoreSessionOptions`, `CoreTransaction` (state machine), `CoreTransactionState`. Behavior: `NoCoreSession` members, `CoreSessionOptions`, `CoreTransaction` state transitions (no server), `CoreSessionHandle` dispose.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableTopologyContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **572**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver sessions and transactions for nullable reference types`.

---

### Task 4: Operations, wire protocol and authentication public types

**Files:** the 16 T4 files.

**Interfaces:** Consumes: Tasks 1–3. See Pass 1g decision 5.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableTopologyContractTests.cs` (state **and** behavior). Pin: `BulkUnmixedWriteOperationBase<TWriteRequest>` (abstract public: constructor/protected members), `BulkWriteOperationResult` (+ `Unacknowledged`, `Acknowledged`, `[Serializable]`), the three element-name validators (`IElementNameValidator` per the Bson decisions: `StartDocument(string)`/`ValidateElementName(string)` shapes; Bson interface annotations), `IBinaryCommandFieldEncryptor`/`IBinaryDocumentFieldDecryptor` (Encryption implements them), `LibgssapiException`/`Win32Exception`/`GssapiException` (platform `#if` structure intact; exception ctor conventions from 1e), `ISaslMechanism`/`ISaslMechanismRegistry`/`ISaslStep`/`SaslContext`/`SaslConversation`/`IOidcCallback`. Behavior: validators, `BulkWriteOperationResult`, `SaslConversation`/`SaslContext` over simple fakes (no server).
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableTopologyContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **588**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver operations, wire protocol and authentication public types for nullable reference types`.

---

### Task 5: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` (extend "Nullable annotations": Pass 1g status/decisions, release-note changes with warning codes, notes for later sub-passes (esp. the `ICoreSession` family and the Pass 2 `AsyncCursor`/`ChangeStreamCursor` `Current`, `ChannelPinningHelper`, `GetHostAndPort` callers), pre-existing issues), root `AGENTS.md` progress sentence; also fix any statement made stale by this pass (e.g. the 1e/1f notes about `Socks5ProxySettings.Create`, `ClientMetadata`).

- [ ] **Step 1:** write the docs from the task reports and ledger lines (every claim traceable; verify counts and file:line references by grep).
- [ ] **Step 2:** full verification: solution build (0 warnings), contract classes (Core/Infrastructure/Topology) on net6.0/net8.0/net10.0, guard (588), license, format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Driver topology and session nullable decisions`.
