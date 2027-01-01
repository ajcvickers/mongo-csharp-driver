# Nullable Reference Types — Pass 1i (MongoDB.Driver root settings, credentials, URL, identity and session types) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` the 29 root `src/MongoDB.Driver/*.cs` files declaring the public settings, credential/identity, URL/address and client-session types (roadmap 1i; the roadmap says ~35, the survey found 29 — the rest of the root waits for 1j–1l). `MongoDBRef` (+ its serializer, same file), `MongoUtils`, `MongoDefaults`, `Setting<T>` ride along as small leaf types.

**Architecture:** Same per-file opt-in as Passes 0–1h. Bottom-up: leaf values → credentials/identities → URL → settings → sessions. One commit per task; each builds all four TFMs with zero warnings and runs the new contract tests on net6.0/net8.0/net10.0.

**Spec / roadmap:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`; `docs/superpowers/plans/2026-12-16-nullable-reference-types-driver-roadmap.md`. Predecessors: Pass 0, 1a–1h (branch `CSHARP-0000`, HEAD `678b4502ed`, pushed). User allows pushing the branch (no PR) but only when asked/authorized; tasks never push. Read `src/MongoDB.Bson/AGENTS.md` and `src/MongoDB.Driver/AGENTS.md` "Nullable annotations" (incl. "Notes for later sub-passes": several land here — `GetHostAndPort` callers, `Socks5ProxySettings.Create`, `ICoreSession`/`IClientSession` relations, `ClusterRegistry` SRV issue) first, then `.superpowers/DECISIONS-nullable-reference-types.md` (append a row for every difficult nullable-or-not call).

## Global Constraints

Identical to the Pass 1h plan's Global Constraints (`docs/superpowers/plans/2026-12-18-nullable-reference-types-pass1h-driver-geojson.md`) and the shared guides `.superpowers/sdd/driver-implementer-guide.md` and `.superpowers/sdd/driver-reviewer-guide.md`. Contract tests live in `tests/MongoDB.Driver.Tests/NullableRootSettingsContractTests.cs` (create in Task 1: banner, `#if NET6_0_OR_GREATER` + net472 comment, `Param`/`Return` helpers copied from `tests/MongoDB.Driver.Tests/GeoJsonObjectModel/NullableGeoJsonContractTests.cs`); run with `--filter "FullyQualifiedName~NullableRootSettingsContractTests"`. Reflection reports bare generic type-parameter element nullability as Unknown (TFM-variable): don't assert it.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson, 1e–1h: guard → non-null; null meaningful → `?`; unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and semantically required; `Optional<RefType?>`; `Equals(object?)`; `Try*` `[NotNullWhen(true)]`; `T?`-fields + `NonNull…`; `!` needs a true same-line `// invariant:` (hybrid/pass-through forms per AGENTS.md); fixed-type serializers `<T?>`; settings classes hold many optional members — decide each from getter bodies, the `Setting<T>`/`Optional` fields, `Freeze`/`Clone` and in-repo creators (`MongoClient`, `MongoUrl`, `ClusterRegistry`, `MongoClientSettings.FromUrl`). Consumers (`MongoClient`, builders, Encryption, Moq doubles in tests) stay oblivious: 0 warnings.

## The annotation audit

As in 1b–1h: `python3 .superpowers/scratch/enable-nullable.py <files>`; grep null-relevant lines per file; decide every public/protected member from the body; build; fix annotations first; `!` only with a true invariant. Behavior tests per family (no server).

## Standard task procedure

As in 1h: `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln`; contract class on net6.0/net8.0/net10.0; existing server-free tests for the changed types; guard `.github/scripts/check-nullable.sh --base main` (start 649; counts below); license; `dotnet format --verify-no-changes`; bytes; nullable-enabled consumer probe (record warnings for release notes).

## Review Focus

1. **Settings freeze/clone/equality** with unset optional members.
2. **URL parse/round-trip** of optional pieces; `MongoUrl`↔`MongoClientSettings` conversion.
3. **Credentials**: mechanism properties, evidence types, null password/username semantics.
4. **`IClientSession` implemented outside the Driver** (Moq doubles, tests) — member nullability matches implementers; no members added.
5. **Consumers** — full-solution build 0 warnings; nullable-enabled probe of everyday use (`new MongoClient(settings)`, `MongoClientSettings.FromConnectionString`, `MongoCredential.CreateCredential`, `settings.Credential` reads, `using var session = client.StartSession()`).
6. **Bytes** — BOM/line endings preserved.

## File Structure (29 files)

| Task | Files |
|---|---|
| T1 Value types and small statics | `Setting.cs` `ServerVersion.cs` `MongoServerAddress.cs` `MongoDBRef.cs` `MongoDefaults.cs` `MongoUtils.cs` `MongoTelemetry.cs` `SslSettings.cs` (8) |
| T2 Credentials, identities and evidence | `MongoIdentityEvidence.cs` `PasswordEvidence.cs` `ExternalEvidence.cs` `MongoIdentity.cs` `MongoInternalIdentity.cs` `MongoExternalIdentity.cs` `MongoExternalAwsIdentity.cs` `MongoOidcIdentity.cs` `MongoX509Identity.cs` `MongoCredential.cs` (10) |
| T3 URL, builder and type converter | `MongoUrl.cs` `MongoUrlBuilder.cs` `MongoUrlTypeConverter.cs` (3) |
| T4 Settings and cluster registry | `MongoClientSettings.cs` `MongoDatabaseSettings.cs` `MongoCollectionSettings.cs` `ClusterRegistry.cs` (4) |
| T5 Sessions | `ClientSessionOptions.cs` `IServerSession.cs` `IClientSession.cs` `IClientSessionExtensions.cs` (4) |
| T6 docs/verification | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md` |

8 + 10 + 3 + 4 + 4 = 29. Guard counts (from 649): T1 657, T2 667, T3 670, T4 674, T5 678.

---

### Task 1: Value types and small statics

**Files:** the 8 T1 files; create `tests/MongoDB.Driver.Tests/NullableRootSettingsContractTests.cs`.

**Interfaces:** Produces: annotated leaf types used by later tasks. See Pass 1i decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableRootSettingsContractTests.cs` (state **and** behavior). Pin: `Setting<T>` (struct: `Value`, `IsSet`/default handling — generic `T` carries its own nullability), `ServerVersion` (ctor/`Parse`/`TryParse` `[NotNullWhen(true)]`, `Equals(object?)`, `CompareTo(T?)`, `ToString`), `MongoServerAddress` (host guard, `Parse`/`TryParse`, `ToIPEndPoint`, `Equals`), `MongoDBRef` + `MongoDBRefSerializer` (`DatabaseName` null when absent, `Equals`, serializer null handling), `MongoDefaults` statics, `MongoUtils` (`ToCamelCase`, `Hash…`, `GenerateAuthenticationDigest`: guards/return values), `MongoTelemetry` (static `Configure`/`ActivitySource`-style members: read the body), `SslSettings` (`CheckCertificateRevocation`, `ClientCertificates` null?, `ClientCertificateSelectionCallback` null, `EnabledSslProtocols`, `ServerCertificateValidationCallback` null; freeze/clone/`Equals`). Behavior: construct, freeze, clone, equality with null members, parse/tryparse on bad input.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableRootSettingsContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **657**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver value types and small statics (+ contract-test file) for nullable reference types`.

---

### Task 2: Credentials, identities and evidence

**Files:** the 10 T2 files.

**Interfaces:** Consumes: earlier tasks' annotated types. See Pass 1i decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableRootSettingsContractTests.cs` (state **and** behavior). Pin: `MongoIdentityEvidence` family (`Equals(object?)`, `PasswordEvidence` ctors incl. `SecureString`/string guards, `ExternalEvidence`), `MongoIdentity` hierarchy (`Source`, `Username` guards, `Equals`), `MongoCredential` (`Mechanism`, `Source`, `Username`, `Evidence` null?, `GetMechanismProperty<T>(string, T)` generic nullability, `WithMechanismProperty`, factory methods `CreateCredential`, `CreateGssapiCredential`, `CreateMongoX509Credential`, `CreateOidcCredential` guards/optional params, `ToString`, `Equals`). Cross-check against the 1g authentication types (`ISaslMechanism`, `IOidcCallback`) and `MongoClientSettings.Credential` consumers. Behavior: construct each credential type, null/empty guards, mechanism-property round trips, equality.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableRootSettingsContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **667**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver credentials and identities for nullable reference types`.

---

### Task 3: URL, builder and type converter

**Files:** the 3 T3 files.

**Interfaces:** Consumes: earlier tasks' annotated types. See Pass 1i decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableRootSettingsContractTests.cs` (state **and** behavior). Pin: `MongoUrl` (the many optional string/int?/bool? properties: `DatabaseName`, `Username`, `Password`, `ReplicaSetName`, `AuthenticationSource`, `ApplicationName`, `LoadBalanced`, `SrvServiceName`…; `Create`/`GetServer`/`Servers`, `Equals`, `ToString`, `Clone`, `IsResolved`, `Resolve()` / `ResolveAsync`), `MongoUrlBuilder` (same members with setters; `ToMongoUrl`, `Parse`, `ToString`), `MongoUrlTypeConverter` (`ConvertFrom`/`ConvertTo` BCL `TypeConverter` precedent: `object?`). Read each property body for null handling; the 1f `ConnectionString` annotations are the precedent. Behavior: parse URLs with/without optional pieces, round-trip `ToString`, builder defaults, equality.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableRootSettingsContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **670**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver MongoUrl and MongoUrlBuilder for nullable reference types`.

---

### Task 4: Settings and cluster registry

**Files:** the 4 T4 files.

**Interfaces:** Consumes: earlier tasks' annotated types. See Pass 1i decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableRootSettingsContractTests.cs` (state **and** behavior). Pin: `MongoClientSettings` (~50 properties: optional `ApplicationName`, `Credential`, `ReplicaSetName`, `Scheme`, `Servers`, `SslSettings`, `LoggingSettings`, `AutoEncryptionOptions`, `ServerApi`, `Compressors`, `ClusterConfigurator`, `Socks5ProxySettings`, `ReadPreference`/concerns, `Freeze`/`FrozenCopy`/`Clone`/`Equals`/`ToString`/`FromUrl`/`FromConnectionString`), `MongoDatabaseSettings`/`MongoCollectionSettings` (`GuidRepresentation`, `ReadConcern`/`ReadPreference`/`WriteConcern` non-null after defaults, `SerializerRegistry`/`Equals`/`Clone`/`Freeze`), `ClusterRegistry` (`Instance`, `GetOrCreateCluster`; note the handoff-listed `SrvServiceName`/`SrvMaxHosts` pre-existing issue). Many properties use `Optional`/`Setting<T>`: decide from getters whether they can return null (e.g. unset `Credential` returns null?). Follow 1e–1g decisions for the concern/preference/event types. Behavior: defaults, freeze semantics, clone equality with unset members, `FromUrl` round trip.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableRootSettingsContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **674**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver client, database and collection settings for nullable reference types`.

---

### Task 5: Sessions

**Files:** the 4 T5 files.

**Interfaces:** Consumes: earlier tasks' annotated types. See Pass 1i decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableRootSettingsContractTests.cs` (state **and** behavior). Pin: `ClientSessionOptions` (`CausalConsistency?`, `DefaultTransactionOptions?` nullability, `Snapshot`, `ToString`/`Equals`), `IServerSession` (`Id` non-null BsonDocument?, `LastUsedAt`), `IClientSession` (public interface: `Cluster`, `Client`, `ClusterTime`/`OperationTime` null when none, `IsInTransaction`, `WrappedCoreSession`, `ServerSession`, `Options`; `AdvanceClusterTime`/`AdvanceOperationTime` guard), all implementers (`ClientSessionHandle`, `ClientSession`, `NoClientSession`-style test doubles incl. Moq `Mock<IClientSession>` usages: grep `IClientSession`), `IClientSessionExtensions` (`WithTransaction` callback delegates: `Func<IClientSessionHandle, CancellationToken, TResult>` null handling). Reuse the 1g `ICoreSession` decisions (`IsInTransaction` attribute precedent, `Options` nullable?). Behavior: `ClientSessionOptions` defaults/equality; interface surface through a fake.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableRootSettingsContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **678**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver client session types for nullable reference types`.

---

### Task 6: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` (extend "Nullable annotations": Pass 1i status/decisions, release-note changes with exact warning codes, notes for later sub-passes (1j–1l consumers; `AutoEncryptionOptions` (1m) as `MongoClientSettings` member type), pre-existing issues), root `AGENTS.md` progress sentence; fix anything made stale (e.g. 1f/1g notes on `GetHostAndPort` callers, `ClusterRegistry` SRV).

- [ ] **Step 1:** write the docs from the task reports and ledger lines (every claim traceable; verify counts and file:line references by grep).
- [ ] **Step 2:** full verification: solution build (0 warnings), contract classes (all `Nullable*ContractTests`) on net6.0/net8.0/net10.0, guard (678), license, format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Driver settings, credentials, URL and session nullable decisions`.
