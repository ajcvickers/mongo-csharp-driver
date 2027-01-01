# Nullable Reference Types — Pass 2c (Driver `Core/Connections`, `Core/Servers`, `Core/Clusters`) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `#nullable enable` to the **47** still-oblivious `.cs` files of sub-pass 2c and annotate them. The roadmap (`docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2-roadmap.md`, row 2c) estimated about 47, and the survey confirms exactly 47: 15 in `Core/Connections`, 15 in `Core/Servers` and 17 in `Core/Clusters` (14 at the top level plus 3 under `ServerSelectors/`), 8,334 lines in all. **Every one of the 47 declares only internal types.** The survey found no `public` or `protected` type at top level or nested. It ran the strict regex plus a read of every declaration: 62 type declarations, all `internal` or `private` nested. The public 1g siblings (`ServerDescription`, `ClusterDescription`, `ConnectionDescription`, `HelloResult`, `ICluster`, `IServerSelector`, the ids, `TopologyVersion`, `SslStreamFactory`, `IStreamFactory`, the `Socks5*Settings`) were annotated in 1g. So 2c changes no public signature, there is no release-note list, and the `api-stability-reviewer` only has to confirm that the public surface of `MongoDB.Driver.dll` is unchanged. The guard goes from **1,103 to 1,150**. Afterwards `Core/Connections`, `Core/Servers` and `Core/Clusters` are fully annotated, and 2d (`Core/Bindings`, `Core/WireProtocol`) is next.

**Architecture:** The same per-file opt-in as Passes 0–2b, inside `MongoDB.Driver.csproj`:
- four TFMs, `TreatWarningsAsErrors` and `LangVersion 14`;
- `src/MongoDB.Shared/NullableAttributes.cs` is visible through `InternalsVisibleTo` from `MongoDB.Bson`, so internal and private members may carry flow attributes on net472.

The tasks run in dependency order, leaf first:
1. the connection contracts (`IConnection`, `IConnectionFactory`, `IConnectionInitializer`) and the handshake helpers (`HelloHelper`, `ClientMetadata`, `ClientDocumentHelper`, `ConnectionInitializer`);
2. the stream factories, `CommandEventHelper` and `BinaryConnection`, which implement or consume 1;
3. server monitoring (`ServerMonitor`, `RoundTripTimeMonitor`, `HeartbeatDelay`), which consumes 1 and the connection factory from 2;
4. the server contracts, the servers and `ServerChannel`, which consume 3 and the 2b pools;
5. the cluster leaf types (DNS monitoring, selectors, `IClusterExtensions`), which consume 4;
6. the cluster implementations and `ClusterFactory`, which consume everything.

This keeps the requested coupling in the same or adjacent tasks: `IConnection` (T1) → `BinaryConnection` (T2) → `ServerMonitor` (T3) → `ServerChannel`/`Server` (T4) → `ClusterFactory` (T6). `IChannel`/`IChannelHandle` belong to 2d and stay oblivious.

The consumers are the oblivious 2d/2e code (bindings, `CommandWireProtocol`, operations) plus a handful of annotated files. **Two annotated consumers warn with the directive alone**, at 13 sites (see "Reverse dependencies"): `Core/Configuration/ClusterBuilder.cs` 11 and `Core/ConnectionPools/ExclusiveConnectionPool.Helpers.cs` 2. All 13 are expected to clear with no consumer edit once the 2c shapes are truthful. Each annotation task is one commit that builds all four TFMs with zero warnings and runs the contract tests on net6.0/net8.0/net10.0. After the six annotation tasks come:
- the final reviews;
- a **code fix wave placeholder (Task 7), only if the final reviews find something that needs a code change; it may be skipped**;
- the docs (Task 8, with the final-review triage list);
- a docs check;
- a docs-only fold into the docs commit with `--amend`.

**Spec / roadmap / templates:**
- Spec: `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`.
- Roadmap: the Pass 2 roadmap above (row 2c; "each sub-pass: survey → plan → per-task implementer + reviewers → docs task → final reviews → ONE fix wave").
- Template: the 2b plan `docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2b-driver-logging-events-connectionpools.md` (and 2a).
- Predecessors: Pass 0, 1a–1p, 2a, 2b (branch `CSHARP-0000`, HEAD `f0b0881747`, 1,103 annotated; 1o, 1p, 2a and 2b are not pushed). Tasks never push.

**Read first:**
- `.superpowers/HANDOFF-nullable-reference-types.md` §5–7 (process, rules, gotchas) and §15–16 (state after 2a/2b).
- `src/MongoDB.Driver/AGENTS.md` "Nullable annotations": the Pass 1e–2b decisions, especially:
  - the 1f `Ensure`/`EndPointHelper.GetHostAndPort` shapes;
  - row 54 (net472 `string.IsNullOrEmpty` does not narrow);
  - row 67 ("`?` without attributes when every caller stores into a nullable slot");
  - row 80 (unguarded-but-required);
  - 1l P3 (non-defaulted params whose bodies accept null → `?`);
  - row 160 (implementers copy interface shapes);
  - the 2a `!` table (`ToStringComparer` hybrid on a custom `EndPoint`; the `StreamExtensionMethods.cs:338` callback-state cast);
  - the 2b B3 (M.E.Logging oblivious), B4 (nullable logging receivers) and B8 (`ConnectionDescription?` on the pooled handles) rulings;
  - the 2b "Complete IL artifact list";
  - "Notes for later sub-passes": the 1f `GetHostAndPort`, settings-consumers and `ClusterBuilder`/`ConnectionString` notes, the 1g "topology and servers", "connections" and "unannotated implementers" notes, the 2a "for later sub-passes" list and the 2b "for later sub-passes" list.
- `src/MongoDB.Driver/Core/AGENTS.md` §1–3 (SDAM, servers, connections), §8 and "Common pitfalls" 2, 7, 8 and 9 (TLS/SNI, hello, streaming hello, CSOT).
- `.superpowers/DECISIONS-nullable-reference-types.md`: append a row for every difficult nullable-or-not call; **new rows start at 307**.
- The shared guides `.superpowers/sdd/driver-implementer-guide.md` and `driver-reviewer-guide.md`. Their "`Ensure.*` is oblivious" line is stale: `Ensure` has been annotated since 1f and narrows, also on net472.
- The 2b ledger `.superpowers/sdd/2026-12-26-nullable-reference-types-pass2b-driver-logging-events-connectionpools/progress.md` and `final-review.md` (IL normalizer, artifact list, the 2c notes D13/D15, the dropped `KillCursorsCollectionNamespace` note).

## Global Constraints

As in the 2b plan, for `MongoDB.Driver`:
- **Builds and format:** four TFMs (`net472`, `net6.0`, `net8.0`, `net10.0`), `TreatWarningsAsErrors`, and zero warnings for both `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` and `caffeinate -ims dotnet build CSharpDriver.sln`. `dotnet format CSharpDriver.sln --verify-no-changes` must be clean: check the real exit code and never pipe it through `tail`.
- **Bytes:** all 47 files are BOM-less, with LF endings, a final newline and the standard `/* Copyright 2010-present MongoDB Inc.` banner (surveyed). Preserve that per file with `.superpowers/scratch/verify-bytes.sh`. Five files use file-scoped namespaces (`SelectedServer`, `DeprioritizedServersServerSelector`, `ClientMetadata`, `Socks5Helper`, `Socks5ProxyStreamFactory`); `enable-nullable.py` still inserts the directive after the banner.
- **Git:** stay on `CSHARP-0000`; commit subjects `CSHARP-0000: ...`; nothing under `docs/superpowers/` or `.superpowers/` is committed; no worktrees.

**Annotation-only.** No runtime change except documented IL-identical rewrites. Never:
- add null checks, throws or `??`;
- add or remove parameter defaults, or rename parameters;
- touch `ConfigureAwait` (including the pre-existing `ConfigureAwait(true)` at `Socks5Helper.cs:162`; see the pre-existing candidates), `CancellationToken`/`OperationContext` flow or `WithTimeout` calls;
- touch the monitor and RTT threads, `CancellationTokenSource` lifecycles, `HeartbeatDelay`/rapid-heartbeat timers, locks (`_lock`, `_openLock`, `_connectionPoolLock`, `_serverSelectionWaitQueueLock`, `_updateClusterDescriptionLock`), `Interlocked`/`Volatile` operations, or `InterlockedInt32` state transitions;
- touch the SDAM state machine (`MultiServerCluster.Process*Change`, election-id/set-version comparison, `Invalidate`/`TopologyVersion` staleness), the streaming-hello protocol choice, the `CommandEventHelper` redaction (`ShouldRedactCommand`, `ShouldRedactReply`), the client-metadata 512-byte truncation, or the existing `#pragma warning disable CS0618`/`CA1416` pairs in `BinaryConnection.cs` and `TcpStreamFactory.cs`.

**`!` rules.** Every `!` carries a same-line `// invariant:` comment that is true on every path, using the hybrid `invariant …; exception …` and pass-through `none (deliberate, unchanged)` forms per `src/MongoDB.Driver/AGENTS.md`. It is verified by removal on all four TFMs, and the report records which TFMs it serves.

**TFM differences seen in the directive-only probe** (below):
- `EventHandler<T>` takes `object? sender` and `TimerCallback`/`ParameterizedThreadStart` take `object?` on net6.0+, so an `object` handler parameter gives CS8622 (11 sites).
- `AggregateException.InnerException` and `CustomAttributeExtensions.GetCustomAttribute<T>` return nullable on net6.0+.
- `ConcurrentDictionary.TryRemove`/`TryGetValue` `out` values are `[MaybeNullWhen(false)]` on net6.0+.
- `IComparer<T>.Compare(T? x, T? y)` applies on net6.0+ (CS8767 at `TcpStreamFactory.cs:354`).
- `Interlocked.CompareExchange` is oblivious on net472, so the read idiom also gives CS8603 there.
- `TcpStreamFactory.cs` has `#if NET472` / `#else` connect paths (lines 48–125 and 177–225), so its local warnings split by TFM (4 net472-only, 4 net6.0+-only).

**Third-party packages:**
- `Microsoft.Extensions.Logging.Abstractions` 2.0.0 is oblivious on all four TFMs (2b B3). `ILoggerFactory`, `ILogger<T>` and `CreateLogger<T>` never warn or narrow: do not add `!` for them.
- `DnsClient` 1.6.1 (through the 2a `IDnsResolver`/`DnsClientWrapper`, non-null in and out) is unannotated on the members used.
- `System.Net.Sockets`, `SslStream` and `Socket` are BCL, annotated on net6.0+ and oblivious on net472.
- `SharpCompress`, `ZstdSharp` and `Snappier` are reached only through the 2a compressors (non-null).

Re-check any surprise with `ilspycmd -il` on the asset resolved per TFM (`src/MongoDB.Driver/obj/project.assets.json`) and record it in the report.

**Internal-only.** `InternalsVisibleTo` (to `MongoDB.Driver.Tests`, `TestHelpers`, `Benchmarks`, `AtlasConnectivity.Tests`, `MongoDB.Analyzer.MQLGenerator`, `DynamicProxyGenAssembly2`) does not make anything public (root `AGENTS.md` versioning conventions). So no change here is a SemVer item and there are no release notes. Flow attributes on internal and private members are fine (the polyfills are visible). Neither separately compiled project (`MongoDB.Driver.Encryption`, AWS) references any of the 47 types; grep-verified, the `Cluster`/`Server` word hits there are property names and string literals.

**Contract tests: a new file, `tests/MongoDB.Driver.Tests/Core/NullableInternalTopologyContractTests.cs`.** Namespace `MongoDB.Driver.Tests.Core`. It is created in Task 1 with the banner, `#if NET6_0_OR_GREATER` plus the net472 comment, and the `Param`/`Return`/`Property`/`Field`/`Methods`/`AssertParameters`/`FlowAttributes`/`GenericArgumentStates`/`NullableFlag`/`NestedNotNotNull`/`CheckPosition`/`SweepAll`/`AssertInterfaceParity` helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableInternalEventsLoggingPoolsContractTests.cs`.

**Decision: a new file, not an extension of the 1g `NullableTopologyContractTests.cs`.** Reasons:
- the roadmap convention is one `Nullable<X>ContractTests.cs` per sub-pass;
- the 1g file (1,842 lines) pins the *public* topology types and its sweeps must not be disturbed;
- a separate class gives an independent filter. `--filter "FullyQualifiedName~NullableInternalTopologyContractTests"` does not match `NullableTopologyContractTests`, `NullableInternalInfrastructureContractTests` or `NullableInternalEventsLoggingPoolsContractTests`, nor the reverse (verified: neither name contains the other).

**Reaching the types.** Internal types are reached directly (the test project has the Driver's IVT). Private nested types are reached through `BindingFlags.NonPublic`: `BinaryConnection.OpenConnectionHelper`/`ReceiveMessageHelper`/`SendMessageHelper`, `CommandEventHelper.CommandState`, `Cluster.ServerSelectionWaitQueue`, `MultiServerCluster.ElectionInfo`, `TcpStreamFactory.PreferredAddressFamilyComparer` and the `State` classes. All 47 compile on every TFM, so there are no net472-only types.

**Reflection limits.** Reflection reports bare generic type-parameter element nullability as Unknown (TFM-variable): never assert it, and use the raw `NullableAttribute` flag instead. Prefer **reflection sweeps with explicit allow-lists and count assertions** over single pins.

**Behavior pins must be server-free and network-free:**
- no socket, and no `Open`/`OpenAsync` of a `BinaryConnection`;
- no `ServerMonitor.Initialize`, `RoundTripTimeMonitor.Start`, `Cluster.Initialize` or `DnsMonitor.Start` (they start threads);
- no `TcpStreamFactory.CreateStream`, no DNS;
- every created monitor, server, cluster, `HeartbeatDelay` (it owns a `Timer`) or connection is `Dispose`d in `finally`;
- `ClientDocumentHelper`'s static providers are never replaced. If a pin needs them, use the pure overloads (`CreateOSDocument(string, string, string?, string?)`, `CreateClientDocument(string?, BsonDocument, …)`). If a test must set them, restore with `ClientDocumentHelper.Initialize()` in `finally`, as `ClientDocumentHelperTests` does;
- no brittle values (no enum counts, no driver version strings).

**Scratch:** implementer `.superpowers/scratch/<tag>/`; clones and probes under `/private/tmp/nrt-scratch/<task>/` (fresh dirs; `rm -rf` is denied; the folder is wiped on reboot); never leave probe files in the repo root. Start every shell command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`. Use `bash -c` for globs **and for word-splitting a file list held in a variable**: zsh breaks `--include=*.cs` and does not split `$F`.

## Directive-only probe (plan-time, `/private/tmp/nrt-scratch/plan-2c/`)

**Setup.** A `git archive` copy of `f0b0881747` (`probe/`), with only the directive inserted into the 47 files by `enable-nullable.py`. It was built with `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj -p:TreatWarningsAsErrors=false` and bucketed with `bucket.py`.

**Result: 180 warning sites, 201 distinct warnings.**
- The CS8618 messages of one constructor share a site: 41 CS8618 messages over 21 constructor sites.
- By TFM: 149 sites on all TFMs, 24 on net6.0+ only, 7 on net472 only.
- By code: CS8600 34, CS8604 30, CS8625 24, CS8603 22, CS8618 21 sites, CS8601 16, CS8602 13, CS8622 11, CS8767 3, CS8766 2, CS8629 2, CS8765 1, CS8620 1.
- **167 sites are in 25 of the 47 files; 13 are in 2 annotated consumers.**

**Files.** The site list is `by-site.txt` (probe line numbers, +2 in the 47 files because of the directive and blank line) and `by-site-orig.txt` (original line numbers, used below). The per-file summary is `per-file.txt`. Recreate them the same way if the folder is gone.

**Per file (original line numbers):**

| Task | File | Sites |
|---|---|---|
| T1 | `ClientDocumentHelper.cs` | 23: CS8618 at `:63` for the 6 static fields set by `Initialize()` from the static constructor; CS8603 ×12 (`return null` of the env/agent/region helpers); `:529` CS8602 net6.0+ (`GetCustomAttribute`) |
| T1 | `HelloHelper.cs` | 3: `:45` `topologyVersion = null`; `:57`/`:58` inside the conditional-add lambdas |
| T1 | `ClientMetadata.cs` | 2 |
| T1 | `ConnectionInitializer.cs` | 1: `:182` `AuthenticatorFactory?.Create()` |
| T2 | `BinaryConnection.cs` | 15 |
| T2 | `CommandEventHelper.cs` | 12 |
| T2 | `TcpStreamFactory.cs` | 9: 4 net472, 4 net6.0+, `:354` CS8767 |
| T2 | `Socks5ProxyStreamFactory.cs` | 4 |
| T2 | `Socks5Helper.cs` | 2: `:120`/`:157`, the `GetHostAndPort` host |
| T3 | `ServerMonitor.cs` | 25 |
| T3 | `RoundTripTimeMonitor.cs` | 3 |
| T3 | `HeartbeatDelay.cs` | 1: CS8622 net6.0+ |
| T4 | `DefaultServer.cs` | 9 |
| T4 | `LoadBalancedServer.cs` | 3: `:54` the `Interlocked` read idiom; `:85` |
| T4 | `Server.cs` | 2: `:46` event; `:128` net6.0+ `InnerException` |
| T4 | `ClusterClock.cs` | 1 |
| T5 | `DnsMonitor.cs` | 5 |
| T5 | `IClusterExtensions.cs` | 2 |
| T5 | `DnsMonitorFactory.cs` | 1: the logger |
| T5 | `WritableServerSelector.cs` | 1 |
| T6 | `MultiServerCluster.cs` | 22 |
| T6 | `Cluster.cs` | 8: `:39` the 2a `ToServerVersion` note; `:239` CS8767 `StartSession` |
| T6 | `SingleServerCluster.cs` | 6 |
| T6 | `LoadBalancedCluster.cs` | 6: `:281` CS8767 + CS8625 |
| T6 | `ClusterFactory.cs` | 1: `:89`, the `GetHostAndPort` host |

**Silent with the directive alone (22 files).** Several still need a truthful `?` (see the rulings): `IConnection`, `IConnectionFactory`, `IConnectionInitializer`, `ConnectionDescriptionExtensions`, `KeepAliveValues`, `BinaryConnectionFactory`, `IServer`, `IClusterableServerFactory`, `IServerMonitor`, `IServerMonitorFactory`, `ServerMonitorSettings`, `SelectedServer`, `ServerChannel`, `ServerFactory`, `ServerMonitorFactory`, `IClusterClock`, `IClusterFactory`, `IDnsMonitor`, `IDnsMonitorFactory`, `IDnsMonitoringCluster`, `DeprioritizedServersServerSelector`, `OperationsCountServerSelector`.

**Shape probe (`probe2/`).** The directive plus `IConnection.Description` and `BinaryConnection._description`/`Description` declared `ConnectionDescription?` (C1).
- It **clears 4 sites**: the 2 `ExclusiveConnectionPool.Helpers.cs` CS8766 and `BinaryConnection.cs:284/330` CS8601.
- It **adds 7**: `ServerChannel.cs:47` CS8603, `ServerMonitor.cs:224/245/287/352` CS8602, `BinaryConnection.cs:815` CS8602 (`OpenedConnection`), and `ConnectionInitializer.cs:176` CS8604. That last one clears with `IsInitialized(this ConnectionDescription? description)`, which is the P3 shape: the body is `description?.ConnectionId?…`.
- The 2b note's other `ServerMonitor` readers (`:251/293/303/308/315`) do **not** warn, because flow narrows after the first dereference in each method. `LoadBalancedServer.cs:85` warns either way: the `?.` at `:79` makes `connection.Description` maybe-null for the rest of the method.

**Idiom probe (`idiom/`, net472 + net10.0):**
- a nullable field-like event that implements a non-null interface event gives **no** warning, and neither does a custom-accessor event forwarding to it;
- `Interlocked.CompareExchange(ref nonNullField, null, null)` gives CS8601 (all TFMs) plus CS8603 (net472). `CompareExchange(ref field, null!, null!)` and a nullable field are clean. The explicit `CompareExchange<T?>(ref nonNullField, …)` still gives CS8601;
- an `object sender` handler gives CS8622 on net10.0 only.

## Provisional rulings (USER MAY VETO; none blocks implementation)

The user reviews all decisions at the end and asked that work continue. Each ruling gets a decision-log row (from 307) and an entry in the "for the user's end-of-pass review" list in `src/MongoDB.Driver/AGENTS.md`, with its revert recipe. Everything is internal, so every revert is consumer-invisible. The recommended option comes first, with the alternative after it.

- **C1 (Tasks 1–4): `IConnection.Description` is `ConnectionDescription?`.** This confirms 2b B8.
  - **Shape.** `BinaryConnection._description`/`Description` follow (null until `Open` assigns it at `:271/284/318/330`). `PooledConnection`/`AcquiredConnection` already declare `?`, so the directive-only CS8766 pair at `Helpers.cs:364/606` disappears with no consumer edit. `ConnectionDescriptionExtensions.IsInitialized(this ConnectionDescription? description)` follows P3.
  - **Dereferencing readers.** They get real-invariant `!`: an opened connection has a description, and each reader runs only after `Open`.
    - `BinaryConnection.cs:815` (`OpenedConnection` runs after the handshake assigned `_description`), in T2;
    - `ServerMonitor.cs:224` (right after `connection.Open`), `:245`/`:287` (the monitor's `_connection` is stored only after `InitializeConnection` opened it) and `:352`, in T3;
    - `LoadBalancedServer.cs:85` (`HandleAfterHandshakeCompletesException`, only after the handshake completed; its `:88` is then narrowed) and `ServerChannel.cs:47` (C6), both in T4.

    That is **about 7 `!`**, all real.
  - **2d readers.** `CommandWireProtocol.cs:157/175/197/215/272/290` stay oblivious until 2d (note for 2d).
  - **Alternative:** revert B8. That means non-null `IConnection.Description`, non-null `PooledConnection`/`AcquiredConnection.Description`, and hybrid `!` in `BinaryConnection.Description` (a not-yet-opened connection returns null "as before") and in `AcquiredConnection.Description`. It trades about 7 real `!` for 2 hybrid `!` that misstate a reachable null (pooled connections exist before `Open`). Rejected as less truthful; the implementer records the chosen count.
- **C2 (Tasks 2–6): `loggerFactory` parameters become `ILoggerFactory?` and the loggers `ILogger<…>?`.**
  - **Factories:** `ClusterFactory` (constructor + field), `ServerFactory`, `ServerMonitorFactory`, `BinaryConnectionFactory`, `DnsMonitorFactory`.
  - **Clusters, monitors and connections:** the `Cluster` protected constructor, `SingleServerCluster`, `MultiServerCluster`, both `LoadBalancedCluster` constructors, both `ServerMonitor` constructors, and `BinaryConnection`.
  - **Loggers:** `DnsMonitor(…, ILogger<LogCategories.SDAM>? logger, …)` (the 2b note), `RoundTripTimeMonitor(…, ILogger<RoundTripTimeMonitor>? logger)` and its field (**not in the 2b note**: `ServerMonitor.cs:81` passes `_logger`, which is `loggerFactory?.CreateLogger<…>()`), and `ServerMonitor._logger`.
  - **Effect.** This clears `ClusterBuilder.cs:232/246/272/320` and `:310` (`loggerFactory: null`) with no consumer edit. Every body already uses `loggerFactory?.`/`_logger?.` or passes the factory into the null-tolerant 2b `CreateEventLogger` (`this ILoggerFactory?`). M.E.Logging is oblivious, so `_loggerFactory.CreateLogger<…>()` inside `ClusterFactory.LogIfExternalEnvironment` needs no `!`.
  - **Alternative:** non-null parameters with a hybrid `!` at the 5 `ClusterBuilder` sites. Rejected: `ToInternalLoggerFactory()` really returns null when logging is not configured.
- **C3 (Tasks 2, 4, 6): `GetHostAndPort` null host (the 1f note).**
  - **`Socks5Helper.cs:98/135`:** keep `CreateConnectRequest(byte[] buffer, string targetHost, int targetPort)` and put one hybrid `targetHost!` at each call (`:120`, `:157`, sync and async identical): `invariant: product endpoints are DnsEndPoint or IPEndPoint, which have a host; exception: a custom EndPoint gives a null host and throws inside the try as before (wrapped in MongoProxyConnectionException by Socks5ProxyStreamFactory)`.
  - **`ClusterFactory.cs:87`:** one hybrid `host!` at the first local-function call on `:89` (the second call on the same line is then narrowed), with the same wording; the exception half is a pre-existing NRE candidate (below).
  - **`DefaultServer.cs:166`:** already clean, because the host flows into the 2b B1 `object?` log parameter. Close it with no `!`.
  - **`GssapiSaslMechanism.cs:106`** stays open for 2f.
  - **Alternative:** `string? host`/`string? targetHost` parameters, with the `!` moved into `EncodeString`/the `EndsWith` lambda. That gives the same count and moves the hybrid away from the source of the null.
- **C4 (Task 6): `Cluster.cs:39` `MinSupportedServerVersion` stays `SemanticVersion`, with one real-invariant `!`.** `WireVersion.ToServerVersion(WireVersion.SupportedWireVersionRange.Min)!`, with `// invariant: the supported minimum (Server44) is a known wire version, so ToServerVersion returns non-null`. That closes the 2a note. Pin `Cluster.MinSupportedServerVersion != null`. The only consumer is `MongoIncompatibleDriverException.cs:53`, a string interpolation (clean either way). **Alternative:** a `SemanticVersion?` property.
- **C5 (Tasks 1, 3): `GetEnvironmentVariable` consumers.**
  - **`ClientDocumentHelper`:** the private env helpers (`GetName`, `GetRegion`, `GetAgent`, `GetNormalizedEnvironmentVariable`, `TruncateToUtf8ByteCount` if it returns null) return `string?`, `GetIntValue` reads `int.TryParse(string?)`, and `CreateEnvDocument`/`GetContainerDocument` return `BsonDocument?`. That clears 12 CS8603 with no `!`.
  - **`ServerMonitor.IsRunningInFaaS`:** already null-safe (`?.`, `!= null`), so the directive alone suffices. `ServerMonitor`'s `IEnvironmentVariableProvider environmentVariableProvider = null` becomes `?`.
  - **`ExceptionMapper`:** no 2c file consumes it. The 2a note's "2c/2e" is really **2d/2e** (`CommandWireProtocol.cs:530/536` in `WireProtocol`, `BulkWriteOperationResultConverter.cs:35/38` in `Operations`). Carry it forward unchanged.
- **C6 (Task 4): `ServerChannel.ConnectionDescription => _connection.Description!` is a real invariant, keeping `IChannel.ConnectionDescription` non-null for 2d/2e.** The comment: `// invariant: a ServerChannel wraps a handle from IConnectionPool.AcquireConnection(Async), which returns opened connections (or a Fork of one), and an opened connection has a description`. Creators: `Server.cs:144/162`, `SelectedServer.cs:55/61` (`channel.Connection` of an existing channel) and `ServerChannel.cs:172` (`Fork`). Verify every creator in the task. **Alternative:** `ConnectionDescription?` on `ServerChannel` and, in 2d, on `IChannel`. That would cascade into about 100 `channel.ConnectionDescription.X` reads in the 2e operations. Rejected.
- **C7 (Tasks 3, 4, 6): field-like `DescriptionChanged` events become `EventHandler<…>?`.** These are `Server.cs:71`, `ServerMonitor.cs:57`, `Cluster.cs:75` and `LoadBalancedCluster.cs:111`, each CS8618 otherwise: the backing field is null until someone subscribes, and every raise already uses `?.Invoke` or a local `handler != null`. The **interface** events stay non-null: `IServer.DescriptionChanged`, `IServerMonitor.DescriptionChanged` and the annotated `IClusterInternal.DescriptionChanged` (`ICluster.cs:62`, no edit). Subscribers pass non-null handlers, and the idiom probe shows no CS8612/CS8615 between a nullable implementation and a non-null interface event on either TFM. `SelectedServer`'s custom-accessor event stays non-null. Handlers subscribed to them take `object? sender` (CS8622 on net6.0+), at `DefaultServer.cs:183`, `MultiServerCluster.cs:200`, `SingleServerCluster.cs:125` and `LoadBalancedCluster.cs:330`. **Alternative:** `?` on the interface events too (the BCL `INotifyPropertyChanged` precedent), with an annotation-only edit of `ICluster.cs:62`.
- **C8 (Tasks 3, 4): the `Interlocked.CompareExchange(ref _currentDescription, null, null)` volatile-read idiom keeps a non-null field.** The sites are `ServerMonitor.cs:128/538` and `LoadBalancedServer.cs:54`. The arguments become `null!`, with one same-line comment per site: `// invariant: value and comparand are both null and the field is never null, so nothing is ever stored; this is a volatile read`. The real invariant holds because every write (`Interlocked.Exchange`/`CompareExchange` with `newDescription`, and the constructor) stores non-null. That is 2 `!` per line, 6 in all, IL identical. **Alternative:** declare the field `ServerDescription?` and add one `!` on each result. That spreads `?` to every other access of the field. `Volatile.Read` would change the IL (rejected).
- **C9 (Tasks 1–6): nullable optional collaborators (the 1f/1g notes).**
  - `ServerApi?` on every `serverApi` parameter and field: `ServerFactory`, `ServerMonitorFactory`, `BinaryConnectionFactory`, `ServerMonitor`, `RoundTripTimeMonitor`, `ConnectionInitializer`, `HelloHelper.CreateCommand`/`CreateProtocol`, `Server`/`DefaultServer`/`LoadBalancedServer`, and `IServer.ServerApi`. Null means "no Stable API declared", `ClusterSettings.ServerApi` is `ServerApi?`, and `HelloHelper` tests `serverApi != null`. This clears `ClusterBuilder.cs:244/271/308`; `:319` is masked by `:308`.
  - `TracingOptions?` on `BinaryConnectionFactory`, `BinaryConnection` and `CommandEventHelper(…, TracingOptions? tracingOptions = null)`, which clears `ClusterBuilder.cs:247`.
  - `ClientMetadata(string? applicationName, LibraryInfo? libraryInfo)`, which clears `ClusterBuilder.cs:224` ×2.
  - `TopologyVersion?` on `HelloHelper.CreateCommand(…, TopologyVersion? topologyVersion = null, …)`, `IClusterableServer.Invalidate(string, TopologyVersion?)` with its 3 implementers, and the `DefaultServer` `out TopologyVersion?` parameters. `ServerMonitor` gets `Optional<TopologyVersion?>` (`:428/430`, CS8604 + CS8620 otherwise).
  - `CoreSessionOptions?` on `Cluster.StartSession`/`LoadBalancedCluster.StartSession`, which clears the 2 CS8767 against the annotated `IClusterInternal`.
  - `string? srvAllowedHostsSuffix` on `IDnsMonitorFactory.CreateDnsMonitor`/`DnsMonitorFactory`/`DnsMonitor`, `string? _srvParentDomain`, and `string? _replicaSetName` in `SingleServerCluster`/`MultiServerCluster`.
  - `IAuthenticator?` on `ConnectionInitializerContext.Authenticator` (it is null when no credential).
  - `HelloHelper.cs:57/58`: 2 real `!` inside the conditional-add lambdas (`topologyVersion!`, `maxAwaitTime!.Value`; confirm that `!` silences CS8629 on a `Nullable<T>`). The `BsonDocument` conditional add invokes each lambda only when its condition is true.

  No alternative is proposed: each is the 1f/1g note's own prescription.
- **C10 (Task 1): `ClientDocumentHelper`'s six static fields stay non-null, with `[MemberNotNull(nameof(__driverDocument), nameof(__envDocument), nameof(__osDocument), nameof(__platformString), nameof(__environmentVariableProvider), nameof(__fileSystemProvider))]` on the internal static `Initialize()`.** The static constructor's only statement calls it, and it assigns all six. The attribute is a compiler-verified flow attribute on an internal member (an IL metadata artifact to document). `SetEnvironmentVariableProvider`/`SetFileSystemProvider` keep non-null parameters (test seams; row 80). **Alternative:** a scoped `#pragma warning disable CS8618` (the 2b B6 precedent; it would be the second nullable pragma in `src/`). Verify that `MemberNotNull` on a static method clears CS8618 for a static constructor on net472 with the polyfill; if not, fall back to the pragma and record a Ruling.
- **C11 (Task 6): `MultiServerCluster` SDAM reads.**
  - `ElectionInfo(int? setVersion, ElectionId? electionId)` and `Compare(int?, ElectionId?, int)` (the 1g note: `NewServerDescription.ElectionId` can be null when `setVersion` is set).
  - `ElectionInfo.Equals(object? obj)` (CS8765 on net6.0+).
  - The `NewServerDescription.ReplicaSetConfig` dereferences (`:296/299` and `:548/556` warn; the 1g note listed more, but flow narrows the rest) get real-invariant `!` at the first read per method: `// invariant: only replica-set members reach this branch, and HelloResult.GetReplicaSetConfig() is non-null exactly when IsReplicaSetMember`. Verify each branch condition. Prefer a typed local only if it is IL-identical (it is not, usually: rejected).
  - **Alternative:** hybrid wording, if any branch is reachable for a non-member.
- **C12 (Task 2): `Socks5ProxyStreamFactory` reads `_settings.Socks5ProxySettings` (`Socks5ProxySettings?`, 1g) with one hybrid `!` per method (`:43`, `:61`).** The comment: `// invariant: ClusterBuilder creates the factory only when Socks5ProxyStreamSettings is set; exception: ConfigureSocks5Proxy(s => s) leaves Socks5ProxySettings null and the NullReferenceException is wrapped in MongoProxyConnectionException as before`. This is the 1f pre-existing issue, which stays unfixed. The `.Authentication` reads on `:45`/`:63` are then narrowed. `Stream? stream = null` locals (the 1g note). **Alternative:** a real invariant, rejected because the exception path is reachable through the public `ClusterBuilder.ConfigureSocks5Proxy`.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson and 1e–2b:
- guard → non-null; null meaningful → `?`;
- unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required (rows 2/80);
- P3: non-defaulted parameters whose bodies accept null → `?`;
- `Equals(object?)`;
- `Try*` → `[NotNullWhen(true)] out T?`, for example the private `ClientDocumentHelper.TryGetType(string, [NotNullWhen(true)] out Type? type)`;
- **implementers copy their interface's exact shapes** (row 160):
  - `Cluster`/`LoadBalancedCluster : IClusterInternal` (1g; `StartSession(CoreSessionOptions? options = null)`);
  - the 3 selectors : `IServerSelector` (1g; non-null in and out, already true);
  - `TcpStreamFactory`/`Socks5ProxyStreamFactory : IStreamFactory` (1g; non-null);
  - `Server : IConnectionExceptionHandler` (2b, non-null, row 306);
  - `ServerChannel : IChannelHandle` (oblivious until 2d);
  - every 2c interface and its 2c implementers inside 2c: `IConnection`/`IConnectionHandle` (`BinaryConnection`, plus the 2b pooled handles), `IConnectionFactory`, `IConnectionInitializer`, `IServer`/`IClusterableServer`/`ISelectedServer`, `IServerMonitor`, `IServerMonitorFactory`, `IClusterableServerFactory`, `IRoundTripTimeMonitor`, `IClusterClock`, `IClusterFactory`, `IDnsMonitor`, `IDnsMonitorFactory`, `IDnsMonitoringCluster`;
- `T?` fields plus flow or a true `!`, never `null!`/`default!` to silence CS8618 (C8's `null!` arguments are not a CS8618 silencer: they carry a real invariant);
- flow attributes on private and internal members where they are true and compiler-verified, with no `[MemberNotNullWhen]` the compiler cannot verify (CS8775);
- the 1e exception rule;
- the row 54 net472 convention. `ClientDocumentHelper.cs:462/491` use `string.IsNullOrEmpty`, but both produce `string?` values, so nothing needs narrowing there; any new dependence on it gets a real-invariant `!`, not a flow rewrite;
- row 67 (`string?` with no `[return: NotNullIfNotNull]` when every result lands in a nullable slot);
- the 2a/2b callback-state wording for `ParameterizedThreadStart`/`TimerCallback` `object?` parameters. The `ServerMonitor.cs:198` `(CancellationToken)monitorCancellationToken` unbox of an `object?` gives CS8605 and needs a real-invariant `!`, as `MaintenanceHelper.cs:74` does.

## Reverse dependencies (survey at `f0b0881747`; verify in each task's build)

The annotated files that reference a 2c type were found with `grep -lw <Type>` over the `grep -rl '^#nullable enable'` set, false positives removed:
- `Core/Configuration/ClusterBuilder.cs` (the factories, `ClientMetadata`, `IServerMonitorFactory`, `ServerMonitorSettings`, the stream factories);
- `Core/ConnectionPools/ExclusiveConnectionPool.cs`/`.Helpers.cs`/`IConnectionPool.cs`/`ExclusiveConnectionPoolFactory.cs` (`IConnection`, `IConnectionHandle`, `IConnectionFactory`);
- `Core/Clusters/ICluster.cs` (`IClusterInternal` uses `IServer`/`IClusterableServer`);
- `Core/Bindings/CoreTransaction.cs` (`IServer? PinnedServer`);
- `Core/Bindings/CoreSession.cs` (`IClusterClock`/`ClusterClock`; already `BsonDocument? ClusterTime`);
- `GridFS/GridFSBucket.cs` (`WritableServerSelector.Instance`);
- `MongoTelemetry.cs` (`ClientDocumentHelper.GetAssemblyVersion` into a `string` field).

| Annotated consumer | 2c member | Directive-only result | Fix | Task |
|---|---|---|---|---|
| `ExclusiveConnectionPool.Helpers.cs:364/606` | `IConnection.Description` | CS8766 ×2 (4 TFMs) | C1 `ConnectionDescription?` | 1 |
| `ClusterBuilder.cs:224` ×2 | `ClientMetadata(string, LibraryInfo)` | CS8604 ×2 | C9 `string?`/`LibraryInfo?` | 1 |
| `ClusterBuilder.cs:244/246/247/308/310` | `BinaryConnectionFactory` `serverApi`/`loggerFactory`/`tracingOptions` | CS8604 ×4 + CS8625 | C2/C9 | 2 |
| `ClusterBuilder.cs:320` (+ `:319` masked by `:308`) | `ServerMonitorFactory` `loggerFactory` (`serverApi`) | CS8604 | C2/C9 | 3 |
| `ClusterBuilder.cs:271/272` | `ServerFactory` `serverApi`/`loggerFactory` | CS8604 ×2 | C2/C9 | 4 |
| `ClusterBuilder.cs:232` | `ClusterFactory` `loggerFactory` | CS8604 | C2 | 6 |
| `ICluster.cs:62/67-71` (`IClusterInternal`) | `Cluster`/`LoadBalancedCluster` implement it | CS8767 ×2 at the implementers (`StartSession`) | C9 `CoreSessionOptions?`; events C7 | 6 |
| `MongoTelemetry.cs:35` | `ClientDocumentHelper.GetAssemblyVersion` | clean only while the return stays `string` | keep `string`, hybrid `versionAttribute!` (net6.0+) | 1 |
| `CoreSession.cs:41/88/268`, `CoreTransaction.cs:31/83`, `GridFSBucket.cs`, `ExclusiveConnectionPool*.cs` (other members) | `IClusterClock`, `IServer`, `WritableServerSelector.Instance`, `IConnectionFactory.CreateConnection`, `IConnectionHandle.Fork` | clean | non-null shapes (`ClusterTime` `BsonDocument?` already matches) | 1, 4, 5 |

Any further annotated consumer that warns is a Ruling: fix it annotation-only in the consumer (or adjust the 2c shape if the consumer is right), and list the file in the report.

## Carry-forward decisions that land in 2c (from `src/MongoDB.Driver/AGENTS.md` "Notes for later sub-passes")

| Note | Placed in |
|---|---|
| 2b `IConnection.Description` → `ConnectionDescription?`, with its readers | C1 (T1 shape; T2 `BinaryConnection`; T3 `ServerMonitor`; T4 `ServerChannel`, `LoadBalancedServer`); `ConnectionInitializer.cs:176` by P3 on `IsInitialized` (T1); `CommandWireProtocol` → note for 2d |
| 2b `loggerFactory` → `ILoggerFactory?` (`ServerFactory`, `ClusterFactory`, `DnsMonitorFactory`, `Cluster`, `LoadBalancedCluster`, `ServerMonitor`, `BinaryConnection`, `DnsMonitor` logger) | C2 (T2–T6); plus `RoundTripTimeMonitor`'s logger and `ServerMonitorFactory`/`BinaryConnectionFactory` |
| 2b `EventContext.OperationName` readers clean (`Cluster.cs:263/293/311/478`, `LoadBalancedCluster.cs:210/232/252/273`) | T6: verify, directive only |
| 2b `IConnectionExceptionHandler`/`IConnectionPool` consumers in `Server`/`DefaultServer`/`LoadBalancedServer` keep non-null shapes | T4 |
| 2a `WireVersion.ToServerVersion` at `Cluster.cs:39` | C4 (T6) |
| 2a `GetEnvironmentVariable` consumers (`ClientDocumentHelper`, `ServerMonitor.cs:271-276`) | C5 (T1, T3); `FileOidcCallback`/`OidcCallbackAdapterFactory` stay for 2f |
| 2a `ExceptionMapper` consumers | **not 2c** (C5): carry forward to 2d/2e |
| 2a `DnsMonitor`/`DnsMonitorFactory` consume `IDnsResolver` (non-null) | T5 |
| 2a `ICompressorSource`/`ICompressor`/`StreamExtensionMethods` read by connection code (non-null) | T2 (`BinaryConnection`) |
| 1f `GetHostAndPort` null host: `Socks5Helper.cs:98/135`, `ClusterFactory.cs:87`, `DefaultServer.cs:166` | C3 (T2, T6; `DefaultServer` already clean, T4) |
| 1f settings consumers: `IDnsMonitorFactory` `string? srvAllowedHostsSuffix`; `Socks5ProxyStreamFactory.cs:43/45/61/63`; `MultiServerCluster.cs:59`/`SingleServerCluster.cs:41` `ReplicaSetName`; `ClusterBuilder.cs:244/271/308/319` `ServerApi` | C9 (T5, T6), C12 (T2), C9 (T2–T4) |
| 1f `ClusterBuilder`/`ConnectionString`: `ClientMetadata(string?, LibraryInfo?)`; `DnsMonitor.cs:59/68/138/160` `string? _srvParentDomain`; `BinaryConnectionFactory`/`CommandEventHelper` `tracingOptions`; `ServerFactory`/`ServerMonitorFactory`/`BinaryConnectionFactory` `serverApi`/`loggerFactory` | C9/C2 (T1, T2, T3, T4, T5) |
| 1g topology and servers: `ServerMonitor.cs:425` `Optional<TopologyVersion?>`; `HelloHelper.cs:45` `TopologyVersion?`; `Invalidate(…, TopologyVersion?)` in `IServer.cs:49`/`Server`/`DefaultServer`/`LoadBalancedServer`; `DefaultServer` `out TopologyVersion?`; `MultiServerCluster.ElectionInfo`/`Compare` `ElectionId?`; the `ReplicaSetConfig` dereferences; `StartSession(CoreSessionOptions?)` | C9 (T1, T3, T4, T6), C11 (T6) |
| 1g connections: `TcpStreamFactory` `Socket?`/`NetworkStream?` locals; `Socks5ProxyStreamFactory` `Stream?` local | T2 |
| 1g "unannotated implementers": `Cluster`/`LoadBalancedCluster`/`MultiServerCluster`/`SingleServerCluster`; `WritableServerSelector`/`OperationsCountServerSelector`/`DeprioritizedServersServerSelector`; `TcpStreamFactory`/`Socks5ProxyStreamFactory` | T2, T5, T6 (parity pinned with `AssertInterfaceParity`) |

**Not in 2c (stay open; do not touch):**
- the `IChannel`/`IChannelHandle`/binding notes (2d: `ChannelReadWriteBinding` `IServer?`, `ICoreSessionExtensions`, `CommandWireProtocol` `RecoveryToken`, `ReadConcernHelper`);
- `ExceptionMapper` consumers (2d/2e);
- the `AsyncCursor`/operation notes (2e);
- SASL/GSSAPI/OIDC notes, including `GssapiSaslMechanism.cs:106` `GetHostAndPort` and `IAuthenticator` implementers (2f);
- Linq3 notes (2g–2i);
- the 2a/2b `Optional`/M.E.Logging bump notes.

## Scope decisions

Survey at `f0b0881747`, with `bash -c` over `find` and `grep -L '^#nullable enable'`:
- `Core/Connections/` 22 files (7 annotated in 1g: `ConnectionDescription`, `ConnectionId`, `HelloResult`, `IStreamFactory`, `Socks5AuthenticationSettings`, `Socks5ProxySettings`, `SslStreamFactory`);
- `Core/Servers/` 22 (7 annotated in 1g);
- `Core/Clusters/` 25 including `ServerSelectors/` (15 annotated in 1g).

Unannotated: **15 + 15 + 17 = 47** (8,334 lines). All 47 declare only `internal` types. Judgment calls:
- **Six annotation tasks** (the requested 4–6, at the upper end because two files carry 47 directive-only sites between them and the cluster implementations are 1,894 lines). Each task has at most 10 files and leaf types come first. The contract-test file is created in T1.
- **`IConnection` (T1) and `BinaryConnection` (T2) are adjacent, not in the same task.** T1 fixes the contract shape C1, which is visible to the annotated pool at once. T2 brings the only product implementer to the same shape. While `BinaryConnection` is oblivious between T1 and T2, nothing warns.
- **`IServer`/`IClusterableServer`/`ISelectedServer` are in T4, with their implementers**, not with the monitors (T3). `IClusterClock`/`ClusterClock` ride in T4, because `IServer.ClusterClock` exposes them and `ServerChannel` reads them.
- **The cluster leaf types (T5) and the cluster implementations (T6) are split:** T6 alone is 1,894 lines with 44 directive-only sites.
- **Docs go into `src/MongoDB.Driver/AGENTS.md`** ("Nullable annotations": the intro sentence, a Status paragraph, "Pass 2c decisions", the release-note section "None: internal only", the review list, notes for later, pre-existing issues) plus the root `AGENTS.md` progress sentence. `Core/AGENTS.md` gets no nullable section (2a/2b precedent); fix a stale statement there only if a task finds one.

## The annotation audit

As in 1b–2b:
1. `python3 .superpowers/scratch/enable-nullable.py <files>`.
2. Grep null-relevant lines per file **with `bash -c`**: `= null`, `== null`, `!= null`, `is null`, `?.`, `??`, `??=`, ` as `, `Ensure.`, `return null`, `return default`, `TryGetValue`, `TryRemove`, `out `, `params`, `ToString()`, `GetCustomAttribute`, `InnerException`, `CompareExchange`, `Interlocked.Exchange`, `ParameterizedThreadStart`, `TimerCallback`, `new Timer(`, `new Thread(`, `event `, `+= `, `-= `, `object sender`, `GetHostAndPort`, `GetEnvironmentVariable`, `Optional<`, `override`, `can be null`, `or null`.
3. Decide every member (public, internal and private) from the body and its callers.
4. Build all four TFMs.
5. Fix annotations first, and use `!` only with a true (or hybrid) invariant.

**Expected directive-only files:** the 22 silent in the probe, minus those that need a truthful `?` with no warning. Expected to change are `IConnection` (C1), `IConnectionInitializer` (`IAuthenticator?`), `ConnectionDescriptionExtensions` (P3), `BinaryConnectionFactory` (C2/C9), `IServer` (C9 `ServerApi?`, `Invalidate`), `ServerFactory`, `ServerMonitorFactory`, `IDnsMonitorFactory` and `IClusterClock` (`ClusterTime` → `BsonDocument?`: null until the first advance, matching `CoreSession.ClusterTime`). Probably directive-only: `IConnectionFactory`, `KeepAliveValues`, `IClusterableServerFactory`, `IServerMonitor`, `IServerMonitorFactory`, `ServerMonitorSettings` (a positional record of value types; its synthesized `Equals(object?)`/`Equals(ServerMonitorSettings?)`/`PrintMembers` gain metadata only), `IClusterFactory`, `IDnsMonitor` (`UnhandledException` → `Exception?` if `DnsMonitor` returns null before failure: likely), `IDnsMonitoringCluster`, `DeprioritizedServersServerSelector`, `OperationsCountServerSelector`, `SelectedServer` (C7).

**Expected `!` sites (about 30; anything else is a finding to justify):**

| Task | Expected `!` | Form | Count |
|---|---|---|---|
| T1 | `HelloHelper.cs:57/58` | real, C9 | 2 |
| T1 | `ClientDocumentHelper.cs:529` `versionAttribute!` | hybrid, net6.0+: the driver assembly always carries `AssemblyInformationalVersionAttribute`, but the OData/EF assemblies probed by `TryGetType` might not | 1 |
| T2 | `BinaryConnection.cs:228/232` `taskCompletionSource!` | real: assigned exactly when `connecting` is set; check `OpenAsync` for the twin | 2 |
| T2 | `BinaryConnection.cs:713` `_sendCompressorType!.Value` | real if every caller checks `HasValue` first; CS8629 | 1 |
| T2 | `BinaryConnection.cs:815` | real, C1 | 1 |
| T2 | `Socks5Helper.cs:120/157` | hybrid, C3 | 2 |
| T2 | `Socks5ProxyStreamFactory.cs:43/61` | hybrid, C12 | 2 |
| T3 | `ServerMonitor.cs:128/538` | real, C8 `null!` ×2 per line | 4 |
| T3 | `ServerMonitor.cs:198` unbox | real | 1 |
| T3 | `ServerMonitor.cs:224/245/287/352` | real, C1 | 4 |
| T4 | `ServerChannel.cs:47` | real, C6 | 1 |
| T4 | `LoadBalancedServer.cs:54` | real, C8 ×2 | 2 |
| T4 | `LoadBalancedServer.cs:85` | real, C1 | 1 |
| T4 | `Server.cs:128` `aggregateException.InnerException!` | real, net6.0+: `InnerExceptions.Count == 1` | 1 |
| T5 | none expected (`DnsMonitor.cs:205` should clear with `ComputeRescanDelay(List<SrvRecord>? srvRecords)` if its body tolerates null, P3) | | 0 |
| T6 | `Cluster.cs:39` | real, C4 | 1 |
| T6 | `ClusterFactory.cs:89` | hybrid, C3 | 1 |
| T6 | `MultiServerCluster.cs:296/548` (`:299/556` narrowed) | real, C11 | 2 |
| T6 | `MultiServerCluster.cs:330` net6.0+ CS8602 | investigate | 0–1 |

`ExpirableClusterDescription.EnsureConnectedServersInitialized` (`Cluster.cs:~395`) takes `[MemberNotNull]` only for fields the compiler can verify on every return. The early `return` when `_connectedServers != null` cannot prove `_connectedServerDescriptions`, so expect CS8774 if both are listed: probe it, then pick `[MemberNotNull(nameof(_connectedServers))]` plus one real `!`, or nullable fields with flow.

## Standard task procedure

**Builds:** `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings).

**Contract tests:** the contract class on net6.0/net8.0/net10.0.

**Baseline diff of the existing tests.** Run at `BASE` in a clone under `/private/tmp/nrt-scratch/<task>/` and at head, on net10.0; the failing-test name sets must be identical:

```
dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "<2c baseline filter>"
```

The 2c baseline filter is:

```
FullyQualifiedName~Core.Servers|FullyQualifiedName~Core.Clusters|FullyQualifiedName~Core.Connections|FullyQualifiedName~Core.ConnectionPools|FullyQualifiedName~ClusterBuilderTests|FullyQualifiedName~CoreSessionTests|FullyQualifiedName~server_discovery_and_monitoring|FullyQualifiedName~server_selection|FullyQualifiedName~initial_dns_seedlist_discovery|FullyQualifiedName~socks5_support|FullyQualifiedName~ConnectionMonitoringAndPoolingTestRunner
```

- The `tests/…/Core/{Servers,Clusters,Connections}` classes live in the `MongoDB.Driver.Core.{Servers,Clusters,Connections}` and `MongoDB.Driver.Core.Tests.Core.*` namespaces, all matched. `Core.Connections` does not match `Core.ConnectionPools`, so both are listed.
- No `mongod` runs here, so server-backed tests (parts of the SDAM prose tests, `initial_dns_seedlist_discovery`, `socks5_support`, `MultiServerClusterHandshakeNetworkErrorTests`) fail identically at base and head.
- Wrap the run in `caffeinate -ims`.

**Repository checks:**
- guard `.github/scripts/check-nullable.sh --base main` (counts below);
- `.github/scripts/check-license-headers.sh`;
- `dotnet format CSharpDriver.sln --verify-no-changes` (real exit code);
- bytes: `.superpowers/scratch/verify-bytes.sh <BASE> <files>`, including any already-annotated consumer touched.

**IL comparison.** The whole `MongoDB.Driver.dll`, base vs head, on net10.0 + net472, with `ilspycmd -il` and a normalizer that strips the `Nullable*Attribute` blobs and blank lines, masks the `<PrivateImplementationDetails>` RVA labels, drops the `.param type`/`.param [n]` headers and **keeps the `.param constraint` and `.interfaceimpl` headers** (the 2b `/private/tmp/nrt-scratch/2b-final/tools/norm2.py`; recreate it from the 2b `final-review.md` if it is gone). The result must be identical except for documented artifacts:
- flow attributes on internal or private members (C10 `[MemberNotNull]`, `[NotNullWhen]` on `TryGetType`, any `[MemberNotNull]` in `Cluster`);
- `.interfaceimpl` `NullableAttribute(0)` carriers on every 2c type and compiler-generated async state machine that implements an interface (expect many: `BinaryConnection`, the servers, clusters, monitors, factories, the stream factories, and the `<…Async>d__N` state machines of `BinaryConnection`, `ConnectionInitializer`, `HelloHelper`, `Socks5Helper`, `Socks5ProxyStreamFactory`, `TcpStreamFactory`, `Server`, `Cluster`, `LoadBalancedCluster`, `IClusterExtensions`);
- the synthesized members of the `ServerMonitorSettings` record;
- the `#nullable enable` cached-delegate artifact of 1k/1n: confirm any lambda or method-group delegate surprise with a control build of the base file with only the directive.

**Every task report lists its complete artifact set** (counts per kind and per TFM), not a sample.

**Public surface dump** of `MongoDB.Driver.dll`, base vs head (reflection or `ilspycmd` over public/protected members, nullable attributes filtered): identical, since 2c has no public type. There is no idiom probe (nothing is public); record the annotated-consumer build result instead.

## Review Focus

1. **Reverse dependencies:** every annotated consumer in the table above builds clean on four TFMs with **no consumer edit** (expected: none). `ClusterBuilder.cs` is clean after T1/T2/T3/T4/T6 (each clears its own sites), `ExclusiveConnectionPool.Helpers.cs` after T1, and `ICluster.cs` implementers after T6.
2. **C1–C12** applied exactly where stated, with counts. C1's reader `!` really follow `Open`. C6's creator list is complete. C8's invariant holds for every write of each field.
3. **Every `!`** audited by removal on all four TFMs, with true or hybrid wording and the TFMs it serves (expected list above).
4. **Interface parity:**
   - `Cluster`/`LoadBalancedCluster : IClusterInternal` and the 3 selectors `: IServerSelector`;
   - `TcpStreamFactory`/`Socks5ProxyStreamFactory : IStreamFactory`;
   - `BinaryConnection : IConnection`, and `PooledConnection`/`AcquiredConnection : IConnectionHandle` (2b, through C1);
   - `Server : IClusterableServer, IConnectionExceptionHandler`, `SelectedServer : ISelectedServer`;
   - `ServerMonitor : IServerMonitor`, `RoundTripTimeMonitor : IRoundTripTimeMonitor`;
   - `ClusterClock : IClusterClock`, `DnsMonitor : IDnsMonitor`;
   - the factories against their interfaces;
   - `TcpStreamFactory.PreferredAddressFamilyComparer : IComparer<EndPoint>` (net6.0+ `T?`).

   No CS8764–CS8769, CS8612 or CS8615.
5. **Transport/SDAM semantics:** no change to any state transition, heartbeat/streaming choice, `Invalidate`/staleness comparison, election-id/set-version logic, server-selection loop or wait queue, DNS rescan, handshake command, compression negotiation or client-metadata truncation.
6. **Async/threading:** sync/async pairs annotated identically:
   - `Open`/`OpenAsync`, `Reauthenticate(Async)`, `ReceiveMessage(Async)`, `SendMessage(Async)`;
   - `CreateStream(Async)` on both stream factories, `PerformSocks5Handshake(Async)`;
   - `Authenticate(Async)`/`SendHello(Async)`, `GetResult(Async)`;
   - `GetChannel(Async)`, `SelectServer(Async)`, `SelectServerAndBindIfNeeded(Async)` in `IClusterExtensions`.

   No token, timeout, `WithTimeout`, lock, thread, timer, `CancellationTokenSource` or `OperationContext` expression changed. The `Socks5Helper.cs:162` `ConfigureAwait(true)` is untouched and reported as pre-existing.
7. **Security:**
   - annotation-only in `CommandEventHelper` (redaction and `ShouldRedactReply` unchanged), `Socks5Helper` (username/password encoding, error messages), `TcpStreamFactory` (socket options, keep-alive, address-family ordering), `ConnectionInitializer`/`HelloHelper` (speculative authentication, `CustomizeInitialHelloCommand`, the auth-failure mapping on code 11) and `ClientDocumentHelper` (no new data in the handshake document);
   - the C3/C12 hybrid `!` hide nothing security-relevant (the exceptions are wrapped as before).
8. **IL/public surface:** identical except the documented artifacts, which are listed completely. **Bytes:** no BOM added, LF preserved.

## File Structure (47 files)

| Task | Files | Lines | Probe sites |
|---|---|---|---|
| T1 Connection contracts, client metadata and handshake (+ contract-test file) | `Core/Connections/IConnection.cs` `Core/Connections/IConnectionFactory.cs` `Core/Connections/IConnectionInitializer.cs` `Core/Connections/ConnectionDescriptionExtensions.cs` `Core/Connections/KeepAliveValues.cs` `Core/Connections/ClientMetadata.cs` `Core/Connections/ClientDocumentHelper.cs` `Core/Connections/HelloHelper.cs` `Core/Connections/ConnectionInitializer.cs` (9) | 1,125 | 29 + 4 consumer |
| T2 Stream factories, command monitoring and `BinaryConnection` | `Core/Connections/Socks5Helper.cs` `Core/Connections/Socks5ProxyStreamFactory.cs` `Core/Connections/TcpStreamFactory.cs` `Core/Connections/CommandEventHelper.cs` `Core/Connections/BinaryConnection.cs` `Core/Connections/BinaryConnectionFactory.cs` (6) | 2,408 | 42 + 5 consumer |
| T3 Server monitoring | `Core/Servers/IServerMonitor.cs` `Core/Servers/IServerMonitorFactory.cs` `Core/Servers/ServerMonitorSettings.cs` `Core/Servers/HeartbeatDelay.cs` `Core/Servers/RoundTripTimeMonitor.cs` `Core/Servers/ServerMonitor.cs` `Core/Servers/ServerMonitorFactory.cs` (7) | 1,012 | 29 + 1 consumer |
| T4 Cluster clock, server contracts, servers and channels | `Core/Clusters/IClusterClock.cs` `Core/Clusters/ClusterClock.cs` `Core/Servers/IServer.cs` `Core/Servers/IClusterableServerFactory.cs` `Core/Servers/Server.cs` `Core/Servers/DefaultServer.cs` `Core/Servers/LoadBalancedServer.cs` `Core/Servers/SelectedServer.cs` `Core/Servers/ServerChannel.cs` `Core/Servers/ServerFactory.cs` (10) | 1,195 | 15 + 2 consumer |
| T5 DNS monitoring, server selectors and cluster extensions | `Core/Clusters/IClusterFactory.cs` `Core/Clusters/IDnsMonitor.cs` `Core/Clusters/IDnsMonitorFactory.cs` `Core/Clusters/IDnsMonitoringCluster.cs` `Core/Clusters/DnsMonitor.cs` `Core/Clusters/DnsMonitorFactory.cs` `Core/Clusters/IClusterExtensions.cs` `Core/Clusters/ServerSelectors/DeprioritizedServersServerSelector.cs` `Core/Clusters/ServerSelectors/OperationsCountServerSelector.cs` `Core/Clusters/ServerSelectors/WritableServerSelector.cs` (10) | 700 | 9 |
| T6 Cluster implementations and `ClusterFactory` | `Core/Clusters/Cluster.cs` `Core/Clusters/SingleServerCluster.cs` `Core/Clusters/MultiServerCluster.cs` `Core/Clusters/LoadBalancedCluster.cs` `Core/Clusters/ClusterFactory.cs` (5) | 1,894 | 43 + 1 consumer |
| T7 Final reviews, then the code fix wave (**may be skipped** if no finding needs a code change) | files named by the findings | | |
| T8 Docs and verification (+ final-review triage list) | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md` | | |

All paths are under `src/MongoDB.Driver/`. 9 + 6 + 7 + 10 + 10 + 5 = 47 files (8,334 lines). Probe sites: 167 in the 47 files + 13 in the 2 annotated consumers = 180.

**Guard counts (cumulative, from 1,103):**

| After | Guard |
|---|---|
| T1 | **1,112** |
| T2 | **1,118** |
| T3 | **1,125** |
| T4 | **1,135** |
| T5 | **1,145** |
| T6 | **1,150** |
| T7, T8 | **1,150** |

**Order:**
1. **T1–T6.** Each task: opus implementer → opus task reviewer + area reviewers in parallel → fix round via `SendMessage`. Amend with `--amend` while unpushed and before the next task commits; otherwise use a new commit.
   - The reviewers run on a `git archive` copy of the task's HEAD under `/private/tmp/nrt-scratch/2c-t<N>-review/`, **never building in the repo**, because the next task's implementer overlaps them in the repo. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git`, as the 2b final review did.
2. **T7: final reviews** over `BASE_T1..HEAD_T6`, in parallel; the list is in T7. **Then, only if a finding needs a code change, one code fix wave** (one NEW commit; Important findings + chosen Minors; guard unchanged). If nothing needs code, record "no fix wave" in the ledger and skip the commit (2b precedent).
3. **T8: docs.** They describe the final code and include the triage table of every final-review finding and deferred task-review Minor.
4. **Docs check.** The opus whole-pass reviewer and `transport-reviewer` re-read the docs against the code.
5. **Fold the docs fixes into the T8 commit with `--amend`** (docs only). A code finding at this stage gets its own commit and a re-verify, then the docs are amended to match.

**Ledger hygiene (2a/2b lesson):** save every reviewer's Minor texts **verbatim** into `progress.md`, including area reviewers and the final reviews (2a lost the T4 operations/linq Minor texts).

---

### Task 1: Connection contracts, client metadata and handshake (+ contract-test file)

**Files:** the 9 T1 files. Create `tests/MongoDB.Driver.Tests/Core/NullableInternalTopologyContractTests.cs`.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` + `auth-reviewer` (its scope names `ConnectionInitializer.cs`: speculative auth, `CustomizeInitialHelloCommand`, the code-11 mapping) + `security-reviewer` (handshake document and environment data).

**Interfaces.**
- *Consumes:* 1g `ConnectionDescription`/`ConnectionId`/`HelloResult`/`ServerId`, 1f `ConnectionSettings` (`AuthenticatorFactory?`, `LibraryInfo?`, `ApplicationName` `string?`), 1i `LibraryInfo`, 2a `IEnvironmentVariableProvider` (`string?`), `IFileSystemProvider`/`IFile`, `CompressorTypeMapper`, `ServerApi` (public, 1e), the oblivious `IAuthenticator`/`AuthenticationHelper` (2f) and `CommandWireProtocol<T>` (2d), Bson `BsonDocument` (conditional-add overloads, `TryGetValue` `[MaybeNullWhen(false)]`).
- *Produces:*
  - `IConnection`/`IConnectionHandle` (annotated 2b pool; oblivious `BinaryConnection`, `ServerMonitor`, `RoundTripTimeMonitor`, `ServerChannel`, `CommandWireProtocol`);
  - `IConnectionFactory` (annotated 2b pool factory; T2/T3);
  - `IConnectionInitializer`/`ConnectionInitializerContext` (T2);
  - `HelloHelper` (T3, T2);
  - `ClientMetadata` (annotated `ClusterBuilder`; T2/T6);
  - `ClientDocumentHelper.GetAssemblyVersion` (annotated `MongoTelemetry`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **C1** on `IConnection.Description`; the other `IConnection` members are non-null (`ConnectionId`, `EndPoint`, `Settings`; `CompleteCommandActivityWithException(Exception)` non-null by creator evidence); `IConnectionHandle.Fork()` is non-null. `ConnectionDescriptionExtensions.IsInitialized(this ConnectionDescription?)` follows P3.
2. **`IConnectionInitializer`:** `ConnectionInitializerContext(ConnectionDescription description, IAuthenticator? authenticator)` and `IAuthenticator? Authenticator`. The 4 interface methods are non-null in and out. `ConnectionInitializer`: `CreateAuthenticator` returns `IAuthenticator?` (`:182`), and `CreateInitialHelloCommand(…, IAuthenticator? authenticator, …)`/`HelloHelper.CustomizeCommand(…, IAuthenticator? authenticator)` follow (the body tests `!= null`). `serverApi` is `ServerApi?` (C9); `UpdateConnectionIdWithServerValue` is non-null.
3. **`HelloHelper`** (C9): `CreateCommand(ServerApi? serverApi, bool helloOk = false, TopologyVersion? topologyVersion = null, TimeSpan? maxAwaitTime = null, bool loadBalanced = false)` with the 2 real `!` (`:57/58`); `CreateProtocol(…, ServerApi? serverApi, …)`; `AddClientDocumentToCommand`/`AddCompressorsToCommand` non-null; `GetResult(Async)` non-null.
4. **`ClientMetadata`** (C9): `string? _applicationName`, `volatile BsonDocument? _clientDocument` (reset to null in `Append`; the `??=` under the lock narrows the return), `GetClientDocument()` non-null, and `Append(LibraryInfo)` guarded.
5. **`ClientDocumentHelper`:**
   - C10 for the 6 statics;
   - C5 for the env helpers;
   - `CreateClientDocument(string? applicationName, IReadOnlyList<LibraryInfo>? libraryInfos)` and the 6-argument overload (`BsonDocument? envDocument`; `applicationName != null`/`envDocument != null` are tested);
   - `CreateOSDocument(string osType, string osName, string? architecture, string? osVersion)` (`:294/335` pass nullable locals);
   - `RemoveOneOptionalField` returns `BsonDocument?` (`return null` at `:388`), and `RemoveOptionalFieldsUntilDocumentIsLessThan512Bytes(BsonDocument? …)` → `BsonDocument?`. Check what `CreateClientDocument` returns: if the loop can return null, `GetClientDocument` and `ClusterBuilder` see it. Decide by the body and record the Ruling; do **not** change the truncation;
   - `AppendLibraryInfosToDriverDocument`/`AppendLibraryPlatformsToPlatformString` take `IReadOnlyList<LibraryInfo>?` (they test for null);
   - `TryGetType(string, [NotNullWhen(true)] out Type? type)`;
   - `GetAssemblyVersion` stays `string` (MongoTelemetry), with one hybrid `!` (net6.0+);
   - the `TruncateToUtf8ByteCount`/`GetPlatformString` shapes from the bodies.

**Review focus (in addition to the header):** C1 shape, plus `ExclusiveConnectionPool.Helpers.cs` clean with no edit; C9/C10; `ClusterBuilder.cs:224` clean; no change to the handshake document or the 512-byte truncation (security/auth).

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)` (expect `f0b0881747` or a later docs-free HEAD); confirm the scratch scripts exist; guard 1103.
- [ ] **Step 2 (RED):** create the contract-test file (banner, gating, helpers copied from the 2b file), then add pins (state **and** behavior).
  - **Sweep:** the 9 files' types (`IConnection`, `IConnectionHandle`, `IConnectionFactory`, `IConnectionInitializer`, `ConnectionInitializerContext`, `ConnectionDescriptionExtensions`, `KeepAliveValues`, `ClientMetadata`, `ClientDocumentHelper` including private static helpers, `HelloHelper`, `ConnectionInitializer`). Cover all members with `BindingFlags.Public | NonPublic | Instance | Static | DeclaredOnly`, compiler-generated members excluded, with an allow-list of the `?` positions and a count. Expected `?`:
    - `IConnection.Description`;
    - `ConnectionInitializerContext.Authenticator` + its constructor parameter;
    - `IsInitialized` receiver;
    - `ClientMetadata` constructor parameters and `_applicationName`/`_clientDocument`;
    - the `ClientDocumentHelper` C5 returns and parameters;
    - `HelloHelper.CreateCommand` `serverApi`/`topologyVersion`, `CreateProtocol` `serverApi`, `CustomizeCommand` `authenticator`;
    - `ConnectionInitializer` `serverApi` and the private `IAuthenticator?` positions.

    Adjust to the code.
  - **Flow attribute:** `MemberNotNullAttribute` on `ClientDocumentHelper.Initialize` with its 6 member names.
  - **Behavior (all server-free):**
    - `((ConnectionDescription)null).IsInitialized()` is false;
    - `new ClientMetadata(null, null).GetClientDocument()` has no `application` element and has `driver`/`os`/`platform`;
    - `HelloHelper.CreateCommand(null)` uses the legacy hello name, while `CreateCommand(new ServerApi(ServerApiVersion.V1))` uses `hello`;
    - `CreateCommand(null, topologyVersion: tv, maxAwaitTime: TimeSpan.FromSeconds(1))` contains `topologyVersion` and `maxAwaitTimeMS`, and `CreateCommand(null)` contains neither;
    - `HelloHelper.CustomizeCommand(ctx, cmd, null)` returns `cmd` (same instance);
    - `new ConnectionInitializerContext(description, null).Authenticator` is null, and a null description throws `ArgumentNullException`;
    - `ClientDocumentHelper.CreateOSDocument("Linux", "n", null, null)` has neither `architecture` nor `version`;
    - `ClientDocumentHelper.GetAssemblyVersion(typeof(MongoClient).Assembly)` is non-null and non-empty;
    - `CreateClientDocument(null, driverDoc, osDoc, "p", null, null)` has no `application` and no `env`.
  - **Run** `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInternalTopologyContractTests"`: the state assertions FAIL and the behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate; append decision-log rows (from 307).
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings with no consumer edited (`ClusterBuilder.cs:224` and `ExclusiveConnectionPool.Helpers.cs:364/606` clean); contract tests pass on all three TFMs; public surface unchanged; guard **1112**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Connections contracts, client metadata and handshake helpers for nullable reference types`.

---

### Task 2: Stream factories, command monitoring and `BinaryConnection`

**Files:** the 6 T2 files.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` + `security-reviewer` (TCP/SOCKS5 stream factories, SOCKS5 credentials, command redaction) + `diagnostics-reviewer` (`CommandEventHelper` command events, logging and tracing) + `async-reviewer` (every async twin in the 6 files).

**Interfaces.**
- *Consumes:*
  - Task 1 (`IConnection`, `IConnectionInitializer`, `ConnectionInitializerContext`, `ClientMetadata`, `HelloHelper`);
  - 1g `IStreamFactory`, `Socks5ProxySettings`/`Socks5AuthenticationSettings`, `ConnectionDescription`;
  - 1f `TcpStreamSettings`, `Socks5ProxyStreamSettings` (`Socks5ProxySettings?`), `ConnectionSettings`, `EndPointHelper.GetHostAndPort` (`string?` host);
  - 2a `CompressorSource`/`ICompressor`/`StreamExtensionMethods`;
  - 2b `EventLogger<T>`, `CreateEventLogger(this ILoggerFactory?)`, `EventContext`;
  - 1i `MongoTelemetry.StartCommandActivity`/`TracingOptions`;
  - the oblivious WireProtocol messages and encoders (2d);
  - BCL `Socket`/`NetworkStream`/`Dns` (annotated on net6.0+).
- *Produces:*
  - `BinaryConnection` (2b `PooledConnection` wraps it; T3 monitor connections);
  - `BinaryConnectionFactory` (annotated `ClusterBuilder`);
  - the stream factories (annotated `ClusterBuilder`; `SslStreamFactory` wraps them);
  - `CommandEventHelper` (`BinaryConnection` only).

**Audit starting points (verify; the code wins, record Rulings):**
1. **`BinaryConnection`:**
   - C1 (`ConnectionDescription? _description`/`Description`, `:815` `!`) and C2/C9 (`ILoggerFactory? loggerFactory`, `TracingOptions? tracingOptions`).
   - CS8618 at `:61`: `Stream? _stream`, `ConnectionInitializerContext? _connectionInitializerContext`, `Task<bool>? _openTask` (null until `Open`; read sites narrow by state or use `?.`, as at `:364`).
   - `ConnectionDescription? handshakeDescription` locals (`:260/307`).
   - `TaskCompletionSource<bool>? taskCompletionSource` (`:209`, 2 real `!`); check `OpenAsync` for the same shape.
   - `MongoConnectionException? WrapExceptionIfRequired(…)` (`:750/760` `return null`; the `wrappedException ?? ex` callers are unchanged).
   - `:713` CS8629.
   - The helpers' `Stopwatch` fields (`:777/851/937` CS8618: assigned in a method, not the constructor; decide `Stopwatch?` + flow or `[MemberNotNull]` on the starting method, per helper).
   - `:948` `sentMessage = null`.
   - Sync/async twins identical.
2. **`CommandEventHelper`:**
   - `CommandEventHelper(EventLogger<LogCategories.Command> eventLogger, TracingOptions? tracingOptions = null)`;
   - `Activity? _currentCommandActivity` (`:47/90/99/455/460`);
   - `CompleteCommandActivityWithSuccess(BsonDocument? reply = null)`;
   - `CommandState? state` locals after `TryRemove`/`TryGetValue` (`:229` net6.0+, `:348`);
   - `BsonValue? ok` (`:442` `reply.TryGetValue`);
   - the private `CommandState` fields (`:506/508/509` CS8618: `string CommandName`, `Stopwatch Stopwatch`, `CollectionNamespace QueryNamespace`), decided by each creator: object-initializer creators that always set them → non-null by creator evidence is impossible for fields (CS8618 still fires), so either `?` with flow at the reads or a constructor. A constructor would change the IL (rejected). Expect `?` on fields that are not always set (`QueryNamespace`) and a decision for the others; record each.
   - `ShouldRedactCommand(BsonDocument)` stays non-null.
   - The `ServiceId` parameters are already `ObjectId?`.
3. **`TcpStreamFactory`:** the `Socket? socket = null; NetworkStream? stream = null;` locals in both `#if` branches (4 net472-only and 4 net6.0+-only sites: build all four TFMs), and `PreferredAddressFamilyComparer.Compare(EndPoint? x, EndPoint? y)` (CS8767 net6.0+; read the body for dereferences: if it dereferences, a hybrid `!` or a Ruling). `CreateStream(Async)` is non-null (`IStreamFactory`).
4. **`Socks5Helper`** (C3: 2 hybrid `targetHost!`), `CreateAuthenticationRequest`'s username and password (non-null when the settings type is `UsernamePasswordAuthenticationSettings`; 1g), and the private parsers. **`Socks5ProxyStreamFactory`** (C12; `Stream? stream` locals).
5. **`BinaryConnectionFactory`** (C2/C9: `ServerApi? serverApi`, `ILoggerFactory? loggerFactory`, `TracingOptions? tracingOptions` + fields). `CreateConnection` is non-null.

**Review focus (in addition to the header):**
- C1/C2/C3/C9/C12 with counts; `ClusterBuilder.cs:244/246/247/308/310` clean with no edit;
- redaction, monitoring events and tracing unchanged (security, diagnostics);
- every async twin annotated identically, with no `ConfigureAwait` change (the `Socks5Helper.cs:162` `ConfigureAwait(true)` is pre-existing and untouched);
- the TFM-split `TcpStreamFactory` locals.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 6 files' types, private nested helpers through `NonPublic`, with an allow-list (C1 positions, C2/C9 parameters and fields, `_stream`/`_openTask`/`_connectionInitializerContext`, `WrapExceptionIfRequired` return, `CommandEventHelper` `_currentCommandActivity`/`tracingOptions`/`reply`/`CommandState` fields, `Comparer.Compare` parameters) and a count.
  - **Interface parity:** `BinaryConnection : IConnection`, `BinaryConnectionFactory : IConnectionFactory`, `TcpStreamFactory`/`Socks5ProxyStreamFactory : IStreamFactory`, `PreferredAddressFamilyComparer : IComparer<EndPoint>`.
  - **Behavior (server-free, never opened):**
    - `new BinaryConnectionFactory(new ConnectionSettings(), streamFactory, new EventAggregator(), null, clientMetadata, null, null, TimeSpan.Zero, TimeSpan.Zero).CreateConnection(serverId, endPoint)` returns a connection whose `Description` is null (C1); dispose it;
    - `new CommandEventHelper(EventLogger<LogCategories.Command>.Empty, null)` constructs;
    - `CommandEventHelper.ShouldRedactCommand(new BsonDocument("saslStart", 1))` (reflection) is true;
    - `PreferredAddressFamilyComparer` orders as the existing `TcpStreamFactoryTests` expect, with no null input.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure. Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1118**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Connections stream factories, command event helper and BinaryConnection for nullable reference types`.

---

### Task 3: Server monitoring

**Files:** the 7 T3 files.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (SDAM monitoring, streaming hello, RTT) + `async-reviewer` (monitor and RTT threads, `CancellationTokenSource`s, the `HeartbeatDelay` timer, locks) + `diagnostics-reviewer` (heartbeat events and SDAM logging).

**Interfaces.**
- *Consumes:* Task 1 (`IConnection` C1, `IConnectionFactory`, `HelloHelper`), Task 2 (`BinaryConnectionFactory` through `IConnectionFactory`), 1g `ServerDescription` (`With(Optional<TopologyVersion?> …)`), `HelloResult` (`TopologyVersion?`), `TopologyVersion`, `ServerId`, 2a `IEnvironmentVariableProvider`, `OperationContext`, 1g `NoCoreSession.NewHandle()`, 2b `EventLogger<LogCategories.SDAM>`, the oblivious `CommandWireProtocol<BsonDocument>` (2d).
- *Produces:* `IServerMonitor`/`IServerMonitorFactory` (annotated `ClusterBuilder`; T4 `DefaultServer`), `ServerMonitorSettings` (annotated `ClusterBuilder`), `IRoundTripTimeMonitor`/`RoundTripTimeMonitor`, `HeartbeatDelay`.

**Audit starting points (verify; the code wins, record Rulings):**
1. **`ServerMonitor`:**
   - C2 (`ILoggerFactory? loggerFactory` on both constructors; `ILogger<IServerMonitor>? _logger`), C9 (`ServerApi? serverApi`), C5 (`IEnvironmentVariableProvider? environmentVariableProvider = null`; `IsRunningInFaaS` directive only), C7 (`DescriptionChanged` `?`), C8 (`:128/538`), C1 (`:224/245/287/352`).
   - CS8618 at `:88`: `IConnection? _connection`, `HeartbeatDelay? _heartbeatDelay` (already read with `?.`), `Thread? _serverMonitorThread`.
   - `ThreadStart(object? …)` with the unbox `!` (`:190` builds the delegate; `:196` local function; `:198` unbox).
   - `CommandWireProtocol<BsonDocument>? helloProtocol`, `HelloResult? heartbeatHelloResult` and `Exception? heartbeatException` locals (`:325-385`).
   - `IsUsingStreamingProtocol(HelloResult? helloResult)` (P3: `helloResult?.`).
   - `IsNetworkError(Exception? ex)` (`:447`, P3 if the body tolerates null).
   - `Optional<TopologyVersion?>` (`:428/430`, the 1g note).
   - `SetDescription`/`OnDescriptionChanged` non-null, and `:539` net472 CS8604 cleared by C8.
   - `CancelCurrentCheck`'s `IConnection? toDispose`.
2. **`RoundTripTimeMonitor`:** C2 (`ILogger<RoundTripTimeMonitor>? logger` + field), C9 (`ServerApi?`), CS8618 at `:54` (`Thread? _roundTripTimeMonitorThread`, `IConnection? _roundTripTimeConnection`), and `:155/156` locals (`CommandWireProtocol<BsonDocument>?`).
3. **`HeartbeatDelay`:** `TimerCallback(object? state)` (CS8622 net6.0+).
4. **`ServerMonitorFactory`** (C2/C9 + fields), **`IServerMonitor`/`IServerMonitorFactory`** (C7: interface event non-null; the members are non-null), **`ServerMonitorSettings`** (directive only; record-synthesized metadata is an IL artifact).

**Review focus (in addition to the header):**
- C1 reader `!` (each after `Open`), C8 (every write non-null), the unbox `!`;
- no change to the heartbeat loop, streaming detection, RTT sampling, cancellation, locks or thread start;
- `ClusterBuilder.cs:320` clean with no edit.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 7 files' types, with an allow-list (C2/C5/C9 parameters and fields, C7 event backing, `_connection`/`_heartbeatDelay`/`_serverMonitorThread`/RTT fields, `IsUsingStreamingProtocol`/`IsNetworkError` parameters) and a count.
  - **Interface parity:** `ServerMonitor : IServerMonitor`, `ServerMonitorFactory : IServerMonitorFactory`, `RoundTripTimeMonitor : IRoundTripTimeMonitor`.
  - **Behavior (server-free, never initialized, disposed in `finally`):**
    - `new ServerMonitorFactory(settings, Mock.Of<IConnectionFactory>(), new EventAggregator(), null, null).Create(serverId, endPoint)` returns a monitor whose `Description` is the initial non-null description (`Type == Unknown`);
    - `Dispose()` without `Initialize` does not throw;
    - a `RoundTripTimeMonitor` built with a null logger and null `serverApi` is not started, and `Dispose()` does not throw;
    - `new HeartbeatDelay(TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(500))` can `RequestHeartbeat()` and `Dispose()`.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `ServerMonitorTests`, `RoundTripTimeMonitorTests`, `HeartbeatDelayTests` and the SDAM runners). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1125**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Servers monitoring (server monitor, round-trip-time monitor, heartbeat delay) for nullable reference types`.

---

### Task 4: Cluster clock, server contracts, servers and channels

**Files:** the 10 T4 files.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (server lifecycle, error handling, pool clearing, invalidation) + `operations-reviewer` (`ServerChannel`/`IChannelHandle` and `IServer.GetChannel(Async)`, which the bindings and operations consume; `SelectedServer`) + `async-reviewer` (`GetChannel`/`GetChannelAsync`, `ServerChannel` command twins).

**Interfaces.**
- *Consumes:* Task 1 (`IConnection`/`IConnectionHandle` C1), Task 3 (`IServerMonitor`/`IServerMonitorFactory`), 2b `IConnectionPool`/`IConnectionPoolFactory`/`IConnectionExceptionHandler` (non-null, row 306), 1g `ServerDescription`/`TopologyVersion`/`ServerId`/`ClusterId`, 1e exceptions (`MongoConnectionException.Generation` `int?`), 1f `ServerSettings`, 2b `EventLogger<T>`/`LoggerExtensions.LogDebug(…, object? …)`, `EndPointHelper.GetHostAndPort`, the oblivious `IChannelHandle`/`CommandWireProtocol` (2d).
- *Produces:*
  - `IServer`/`IClusterableServer`/`ISelectedServer` (annotated `ICluster.cs`, `CoreTransaction.cs`; oblivious bindings);
  - `ServerChannel` (oblivious bindings and operations through `IChannelHandle`);
  - `ServerFactory`/`IClusterableServerFactory` (annotated `ClusterBuilder`; T6);
  - `IClusterClock`/`ClusterClock` (annotated `CoreSession`; T6 `Cluster`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **`IClusterClock`/`ClusterClock`:** `BsonDocument? ClusterTime` (CS8618 at `:46`: null until the first `AdvanceClusterTime`; `CoreSession.cs:88` already reads `BsonDocument?`), `AdvanceClusterTime(BsonDocument)` guarded, and `GreaterClusterTime(BsonDocument? x, BsonDocument? y)` (read the body: null-tolerant → `?` in and `[return: NotNullIfNotNull]` only if an annotated caller needs it; row 67). The `CompareExchange` loop is unchanged.
2. **`IServer`:** C9 `ServerApi? ServerApi`, C7 event non-null, the other members non-null; `IClusterableServer.Invalidate(string reasonInvalidated, TopologyVersion? responseTopologyVersion)` (C9, the 1g note); `ISelectedServer.DescriptionWhenSelected` non-null.
3. **`Server`:**
   - C7 (`EventHandler<ServerDescriptionChangedEventArgs>? DescriptionChanged`; `TriggerServerDescriptionChanged` reads a local `handler`);
   - C9 (`ServerApi?`), C2 (`ILoggerFactory?` if present);
   - `GetEffectiveException` (`:128`, the real net6.0+ `!`);
   - `Invalidate(…, TopologyVersion?)` overrides;
   - `HandleChannelException(IConnectionHandle, Exception)` and `HandleExceptionOnOpen(Exception)` non-null (2b row 306);
   - `ShouldInvalidateServer`/`IsStaleStateChangeError(BsonDocument? response, out TopologyVersion? nonStaleResponseTopologyVersion)` per the bodies (`DefaultServer.cs:268` passes a nullable response).
4. **`DefaultServer`:** C7 handler `OnMonitorDescriptionChanged(object? sender, …)` (CS8622 net6.0+ at `:83/155`), the `out TopologyVersion?` parameters (1g; `:248/254/272/280` CS8625), `:116` (`TopologyVersion? topologyVersion = null` style default), `:291`, and C3 (`:166` already clean).
5. **`LoadBalancedServer`:** C8 (`:54`), C1 (`:85`; `:88` narrowed), C9.
6. **`ServerChannel`:** C6 (`:47`). The `Command<TResult>` parameters follow the oblivious `IChannel` (non-null by creator evidence except the ones the body tests: `commandPayloads`, `postWriteAction` and `messageEncoderSettings` are passed straight to the oblivious `CommandWireProtocol`; decide by P3 against the 2d `IChannel` shape and record that 2d must match). `Fork()` is non-null.
7. **`SelectedServer`:** C7 custom-accessor event non-null. **`ServerFactory`:** C2/C9 + fields; `CreateServer` non-null.

**Review focus (in addition to the header):**
- C6 creator list;
- C1/C8 invariants;
- no change to pool clearing, invalidation, the staleness comparison, `_outstandingOperationsCount` or channel disposal;
- `ClusterBuilder.cs:271/272` clean with no edit;
- `ICluster.cs`/`CoreTransaction.cs`/`CoreSession.cs` clean.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 10 files' types (private `State`/`ChannelState` excluded or swept with zero positions), with an allow-list (`ClusterTime`, `GreaterClusterTime` parameters, `IServer.ServerApi`, `Invalidate` `responseTopologyVersion` on the interface and 3 implementers, the `out TopologyVersion?` parameters, C7 event backing fields, C9 parameters and fields) and a count.
  - **Interface parity:** `Server : IClusterableServer` and `: IConnectionExceptionHandler`, `SelectedServer : ISelectedServer`, `ServerFactory : IClusterableServerFactory`, `ClusterClock : IClusterClock`.
  - **Behavior (server-free; Moq `IConnectionPoolFactory`/`IServerMonitorFactory`; never initialized; disposed):**
    - `new ClusterClock().ClusterTime` is null, and after `AdvanceClusterTime(doc)` it is `doc`;
    - `ClusterClock.GreaterClusterTime(null, doc)` per the body;
    - `new ServerFactory(false, new ServerSettings(), poolFactory, monitorFactory, new EventAggregator(), null, null).CreateServer(ClusterType.Unknown, clusterId, clusterClock, endPoint)` returns a server whose `ServerApi` is null;
    - a `ServerChannel` over `Mock.Of<IConnectionHandle>(c => c.Description == description)` returns that description.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `ServerTests`, `LoadBalancedServerTests`, `ServerFactoryTests`, `ClusterClockTests`). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1135**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Servers servers and channels and the cluster clock for nullable reference types`.

---

### Task 5: DNS monitoring, server selectors and cluster extensions

**Files:** the 10 T5 files.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (DNS SRV polling, selectors) + `operations-reviewer` (`IClusterExtensions.SelectServerAndPinIfNeeded(Async)` and transaction pinning, consumed by the bindings).

**Interfaces.**
- *Consumes:* Task 4 (`IServer`, `IClusterableServer`), 1g `ICluster`/`IServerSelector`/`ServerDescription`/`ClusterDescription`/`ICoreSession` (`[MemberNotNullWhen]` on `IsInTransaction`)/`CoreTransaction.PinnedServer` (`IServer?`), 2a `IDnsResolver` (non-null)/`SrvRecord`, 2b `EventLogger`/`ToEventLogger(this ILogger<T>?, …)`, 1f `EndPointHelper`.
- *Produces:* `IClusterFactory` (annotated `ClusterBuilder`; T6), `IDnsMonitor`/`IDnsMonitorFactory`/`IDnsMonitoringCluster`/`DnsMonitor`/`DnsMonitorFactory` (T6 clusters), `IClusterExtensions` (oblivious operations and bindings), the 3 selectors (annotated `GridFSBucket`; oblivious operations and T6 `Cluster`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **`DnsMonitor`:**
   - C2 (`ILogger<LogCategories.SDAM>? logger`) and C9 (`string? srvAllowedHostsSuffix`, `string? _srvParentDomain`; the 1f note `:59/68/138/160`);
   - `Exception? _unhandledException`/`UnhandledException` (CS8618 at `:43`; null until a failure);
   - `List<SrvRecord>? srvRecords` (`:172`) and `ComputeRescanDelay(List<SrvRecord>? …)` (`:205`, P3 if the body tolerates null; else a Ruling);
   - `Start()` returns `Thread` non-null.
2. **`DnsMonitorFactory`:** C2 (`ILoggerFactory? loggerFactory` + field; `:38` passes `_loggerFactory?.CreateLogger<…>()`), C9.
3. **`IDnsMonitor`** (`Exception? UnhandledException`), **`IDnsMonitorFactory`** (C9), **`IDnsMonitoringCluster`**/**`IClusterFactory`** (directive only).
4. **`IClusterExtensions`:** `GetPinnedServerIfValid` returns `IServer?` (`:89/93`); the public-shaped extension methods are non-null in and out; `deprioritizedServers` is `IReadOnlyCollection<ServerDescription>?` if the body tests it (`:62`).
5. **Selectors:** `WritableServerSelector` (`IMayUseSecondaryCriteria? _mayUseSecondary`/`MayUseSecondary`: the parameterless constructor leaves it null; `:48`), `OperationsCountServerSelector`, `DeprioritizedServersServerSelector` (copy `IServerSelector`; already non-null in and out).

**Review focus (in addition to the header):** parity of the 3 selectors with the 1g interface; pinning flow unchanged (`IsInTransaction` narrowing, no `!` needed); DNS polling and the `srvMaxHosts`/`srvServiceName` logic unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 10 files' types, with an allow-list and a count.
  - **Interface parity:** the 3 selectors `: IServerSelector`, `DnsMonitor : IDnsMonitor`, `DnsMonitorFactory : IDnsMonitorFactory`.
  - **Behavior (server-free, no DNS):**
    - `new WritableServerSelector().MayUseSecondary` is null;
    - `WritableServerSelector.Instance` is non-null;
    - `new DnsMonitorFactory(new EventAggregator(), null).CreateDnsMonitor(Mock.Of<IDnsMonitoringCluster>(), "mongodb", "a.b.c", null, CancellationToken.None)` returns a monitor in `DnsMonitorState.Created` with a null `UnhandledException`, never started;
    - `IClusterExtensions` pinning returns the selected server when not in a transaction (Moq cluster/session; no network).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `DnsMonitorTests`, `DnsMonitorFactoryTests`, the selector tests). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1145**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Clusters DNS monitoring, internal server selectors and cluster extensions for nullable reference types`.

---

### Task 6: Cluster implementations and `ClusterFactory`

**Files:** the 5 T6 files.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (SDAM topology state machine, election ids, load-balanced mode, cluster creation) + `async-reviewer` (`SelectServer(Async)`, the wait queue, the rapid-heartbeat timer, DNS monitor threads) + `diagnostics-reviewer` (cluster, server-selection and SDAM events and logging; `EventContext.OperationName` readers).

**Interfaces.**
- *Consumes:* Tasks 1–5, the annotated 1g `IClusterInternal`/`ICluster`/`ClusterDescription`/`ReplicaSetConfig`/`ElectionId`, 1f `ClusterSettings` (`ServerApi?`, `ReplicaSetName` `string?`, `SrvMaxHosts`), 2a `WireVersion.ToServerVersion` (`SemanticVersion?`), 2b `EventLogger`/`EventContext`/`ClusterEnteredSelectionQueueEvent`, `LatencyLimitingServerSelector` (1g), the oblivious `CoreServerSessionPool` (2d).
- *Produces:* `Cluster`/`SingleServerCluster`/`MultiServerCluster`/`LoadBalancedCluster` (through `IClusterInternal`: `MongoClient`, `ClusterRegistry`, the oblivious bindings and operations) and `ClusterFactory` (annotated `ClusterBuilder`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **`Cluster`:**
   - C4 (`:39`), C7 (`:75`; handlers), C9 `StartSession(CoreSessionOptions? options = null)` (`:239` CS8767);
   - `IDisposable? serverSelectionWaitQueueDisposer` (`:171/209`);
   - the private selection helper's `default` return (`:334`; nullable tuple elements, callers test them);
   - `ExpirableClusterDescription` (CS8618 at `:363`; see the audit note on `[MemberNotNull]`);
   - `RapidHeartbeatTimerCallback(object? args)` (`:457` CS8622 net6.0+);
   - C2 (`ILoggerFactory?`; `loggerFactory?.CreateLogger` already).
2. **`SingleServerCluster`:** C9 `string? _replicaSetName`, `IClusterableServer? _server` (CS8618 at `:34`; null until `Initialize`; reads narrow or use `?.`), C7 handler (`:62/107`), `:155` CS8625.
3. **`MultiServerCluster`:**
   - C9 `string? _replicaSetName`, `Thread? _dnsMonitorThread`;
   - C11 (`ElectionInfo`/`Compare` `ElectionId?`, `Equals(object?)`, the `ReplicaSetConfig` `!` at `:296/548`);
   - `Invalidate(…, TopologyVersion?)` (`:330/401` clear with C9);
   - `:144` (C9 `srvAllowedHostsSuffix`);
   - the CS8600/CS8601 net6.0+ at `:573/598` (`TryGetValue`/`TryRemove` `out` locals → `?`);
   - `:642/654` `return null` (private helpers → `?`);
   - `:330` net6.0+ CS8602 (investigate).
4. **`LoadBalancedCluster`:**
   - C7 (`:111`; handler `:330`);
   - C9 `StartSession` (`:281` CS8767 + CS8625) and `srvAllowedHostsSuffix` (`:190`);
   - `IClusterableServer? _server` and `Thread? _dnsMonitorThread` (CS8618 at `:70`);
   - C2 (both constructors);
   - `EventContext.OperationName` readers (`:210/232/252/273`) clean.
5. **`ClusterFactory`:** C2 (`ILoggerFactory? loggerFactory` + field; `ProcessClusterEnvironment` already returns when it is null), C3 (`:89` hybrid `host!`), and `CreateCluster` non-null.

**Review focus (in addition to the header):**
- `IClusterInternal` parity (CS8767 gone, events C7);
- C4/C11 invariants against the branch conditions;
- no change to the SDAM state machine, server-selection loop/wait queue/timeouts, rapid heartbeat or DNS monitor start/stop;
- `ClusterBuilder.cs:232` clean with no edit;
- every remaining annotated consumer clean.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 5 files' types (nested `ExpirableClusterDescription`, `ServerSelectionWaitQueue`, `ElectionInfo` through `NonPublic`), with an allow-list (C2/C9 positions, `StartSession` `options`, event backing fields, `_server`/`_dnsMonitorThread`/`_replicaSetName`, `ElectionInfo` positions, `Equals(object?)`) and a count.
  - **Interface parity:** `Cluster`/`LoadBalancedCluster : IClusterInternal`, `ClusterFactory : IClusterFactory`, `MultiServerCluster`/`LoadBalancedCluster : IDnsMonitoringCluster`.
  - **Behavior (server-free; Moq `IClusterableServerFactory`; never initialized; disposed in `finally`):**
    - `Cluster.MinSupportedServerVersion` is non-null (C4);
    - `new ClusterFactory(new ClusterSettings(), serverFactory, new EventAggregator(), null, clientMetadata).CreateCluster()` returns an uninitialized cluster that disposes cleanly;
    - `StartSession(null)` on an uninitialized cluster follows the existing behavior (pin what it does today; do not initialize);
    - the private `ElectionInfo.Equals(null)` is false (reflection).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `ClusterTests`, `MultiServerClusterTests`, `SingleServerClusterTests`, `LoadBalancedClusterTests`, `ClusterFactoryTests` and the SDAM/server-selection runners). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1150**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Clusters cluster implementations and cluster factory for nullable reference types`.

---

### Task 7: Final reviews, then the code fix wave (before the docs; may be skipped)

**Run the final reviews first.** They run in parallel, each on its own `git archive` copy under `/private/tmp/nrt-scratch/2c-final-<reviewer>/`, over `BASE_T1..HEAD_T6`:
- **opus whole-pass reviewer:** IL base vs head on net10.0 + net472 for `MongoDB.Driver.dll` with the header-keeping normalizer, and the **complete** artifact list (counts per kind and per TFM, every `.interfaceimpl` carrier named); the strip-annotation diff; every `!` by removal on four TFMs; cross-task consistency of C1–C12 and of the directive-only claims; the reverse-dependency table re-checked; the deferred task-review Minors triaged;
- **`transport-reviewer`:** all 47 files (SDAM, monitoring, connections, streams, DNS);
- **`operations-reviewer`:** `ServerChannel`, `IServer`, `IClusterExtensions`, `SelectedServer` and the `IChannel` note for 2d;
- **`diagnostics-reviewer`:** `CommandEventHelper`, the monitors' and clusters' event and logging paths;
- **`security-reviewer`:** the stream factories, SOCKS5, `ConnectionInitializer`/`HelloHelper` handshake, `ClientDocumentHelper` and `CommandEventHelper` redaction; the C3/C12 hybrids;
- **`auth-reviewer`:** `ConnectionInitializer`/`HelloHelper` speculative auth and `IAuthenticator?`;
- **`async-reviewer`:** every async twin, thread, timer and `CancellationTokenSource` in the 47 files; nothing changed; the `Socks5Helper.cs:162` pre-existing item;
- **`api-stability-reviewer`:** the public surface dump of `MongoDB.Driver.dll` filtered of nullable attributes (expected identical); confirm that no type among the 47 is reachable as public.

Write `final-review.md` in the ledger folder with **every finding's full text**.

**Then, only if a finding needs a code change,** one opus (or sonnet) implementer applies every Important finding and the chosen Minors, annotation-only, in **one new commit** `CSHARP-0000: Address Pass 2c review feedback (…)`. Contract tests are updated with each change, the Standard task procedure runs, and the guard stays at **1150**. **If nothing needs a code change, record that in the ledger and skip the commit**: 2b had no fix wave.

---

### Task 8: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` ("Nullable annotations"):
- **Intro sentence:** the sentence that lists the covered sub-passes gains Pass 2c.
- **Status paragraph** after the Pass 2b one:
  - the 47 internal files in their groups, the total 1,150, and that `Core/Connections`, `Core/Servers` and `Core/Clusters` are fully annotated;
  - about 746 Driver files left oblivious (793 minus the 47);
  - the annotated consumers touched (expected: none);
  - IL identical except the documented artifacts; public surface unchanged;
  - the contract-test file and its fact count (923 before the pass).
- **Pass 2c decisions:**
  - C1–C12 with counts and file:line;
  - every `!` with its TFMs, in a table like 2b's;
  - the directive-only list;
  - the third-party findings per TFM;
  - the **complete IL artifact list** (every kind, counts per TFM, every `.interfaceimpl` carrier, the record-synthesized members, the flow attributes), from the whole-pass review.
- **Signature-level changes for the 4.0 release notes (Pass 2c):** one sentence, "None: every 2c type is internal (InternalsVisibleTo does not make anything public)".
- **The "for the user's end-of-pass review" list:** C1–C12 with revert recipes, all consumer-invisible.
- **Notes for later sub-passes** (new, each verified by grep at the 2c head):
  - **2d:** `CommandWireProtocol.cs:157/175/197/215/272/290` read `IConnection.Description` (now `ConnectionDescription?`; real-invariant `!` after `Open`, or flow).
  - **2d:** `IChannel.ConnectionDescription` stays non-null (C6) and `IChannel`/`IChannelHandle` must match `ServerChannel`'s `Command<TResult>` parameter shapes.
  - **2d/2e:** the `ExceptionMapper` consumers (moved from the 2a "2c/2e" note).
  - **2d:** `HelloHelper.CreateProtocol`/`CommandWireProtocol` take `ServerApi?`.
  - **2f:** `IAuthenticator?` from `ConnectionSettings.AuthenticatorFactory?.Create()` reaches `HelloHelper.CustomizeCommand` and `BinaryConnection`.
  - **2f:** `GssapiSaslMechanism.cs:106` `GetHostAndPort`.
  - Anything the tasks report.
- **Mark DONE** the carried notes in the carry-forward table, and fix stale current-state sentences: the "still oblivious" lists in the 1g/1m/1n Status paragraphs that name cluster/server/connection implementations, and the 2b notes. Leave historical per-pass statements, adding "now annotated in Pass 2c" pointers where a reader could be misled.
- **Pre-existing issues found (not fixed):** anything the tasks report. Plan-time candidates to confirm or drop:
  - `Socks5Helper.cs:162` uses `ConfigureAwait(true)` in library code (the async convention requires `false`);
  - `ClusterFactory.ProcessClusterEnvironment` dereferences a null host (`host.EndsWith`) for a custom `EndPoint` in `ClusterSettings.EndPoints` when logging is configured (C3); confirm reachability before listing;
  - `ClientDocumentHelper.GetAssemblyVersion` NREs for a probed OData/EF assembly without `AssemblyInformationalVersionAttribute` (low);
  - the 1f `Socks5ProxyStreamFactory` NRE (already listed; C12 keeps it).

Root `AGENTS.md` progress sentence: 1,150 annotated; Pass 2c done (`Core/Connections`, `Core/Servers`, `Core/Clusters`); next is 2d (`Core/Bindings`, `Core/WireProtocol`). The handoff (`.superpowers/HANDOFF-nullable-reference-types.md`) and the Pass 2 roadmap are updated by the controller and stay uncommitted.

**Final-review triage list.** The docs task works from it; fill it in from `final-review.md` and `progress.md`. It is a table with one row per final-review finding and per deferred task-review Minor: id, source (reviewer + task), **full text**, and disposition (`T7 fix wave` (commit sha) / `T8 docs` (section) / `dropped` (reason) / `pre-existing` / `note for 2d/2e/2f`). Every row must be resolved before Step 3; the docs check after T8 re-verifies the table against the final code.

- [ ] **Step 1:** write the docs from the task reports, `final-review.md`, the fix-wave report (if any) and the ledger. Every claim must be traceable; verify counts and file:line references by grep against the final code.
- [ ] **Step 2:** full verification: solution build (0 warnings); every Driver contract class (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net6.0/net8.0/net10.0 (expect 923 + the 2c facts); the 2c baseline diff; guard (1150); license; format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Pass 2c nullable decisions`.

**Docs check** (parallel, after Task 8): the opus whole-pass reviewer (docs spot-check against the code, the triage table, counts and file:line, the complete IL artifact list) and `transport-reviewer` (the Connections/Servers/Clusters docs). Fold docs-only fixes into the Task 8 commit with `git commit --amend` (re-run guard, license and format). A code finding at this stage gets its own commit, a re-verify and an amended docs commit that matches. Then ledger the pass complete (HEAD, 1,150) and update the handoff (controller).

## Known pitfalls (from 2a/2b and this survey)

- **zsh:** `--include=*.cs` globs break, and a `$F` holding a file list is not word-split (`File name too long`). Run such commands under `bash -c`. Start every command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`, because cwd drifts.
- **Concurrency: use `git archive` copies.** Reviewers, and any probe or base build that runs while the next task's implementer works in the repo, build only in `git archive` copies under `/private/tmp/nrt-scratch/<task>-review/`, never in the repo. A copy has no `.git`, so SourceLink/gpg warnings are noise; the real check is 0 CS/CA/IDE warnings. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git`. Implementers make their `BASE` clones the same way.
- **Save each reviewer Minor's full text into `progress.md`** (task and final reviews, opus and area reviewers alike), not a paraphrase. 2a lost Minor texts, and the 2b docs task had to reconstruct the IL list.
- **The IL normalizer must KEEP the `.interfaceimpl` (and `.param constraint`) lines.** The earlier normalizers dropped them, so the 2b task reports listed only part of the artifacts. 2c will produce many more carriers than 2b's 26/27 (every interface-implementing 2c type plus their async state machines). Every report, and then the docs, must list the **complete** IL artifact set, with counts per kind and per TFM.
- **net472 `string.IsNullOrEmpty` does not narrow** (row 54). `ClientDocumentHelper.cs:462/491` use it only to produce `string?` values, so nothing depends on narrowing; any new dependence gets a real-invariant `!`, not a flow rewrite.
- **Third-party nullability per TFM:**
  - M.E.Logging.Abstractions 2.0.0 is oblivious everywhere: do not add `!` for it and do not "fix" `ILoggerFactory` parity;
  - `DnsClient` 1.6.1 is unannotated on the members used;
  - `SharpCompress` is net472-only and non-null on the compressor members, `ZstdSharp` is oblivious, and `Snappier` is partly annotated (spans/ints only); they are reached only through the 2a compressors;
  - BCL members differ per TFM (`EventHandler`/`TimerCallback`/`ParameterizedThreadStart` `object?`, `AggregateException.InnerException`, `GetCustomAttribute<T>`, `ConcurrentDictionary` `out` values, `IComparer<T>`, `Interlocked.CompareExchange`, `Socket`/`Dns`), so record the TFMs each `!` serves. `TcpStreamFactory`'s `#if NET472` branches warn on different TFMs: build all four.
- **Events:** nullable field-like events against non-null interface events are warning-free (probed). Do not "fix" parity by editing `ICluster.cs` unless the user picks C7's alternative.
- **Threads, timers and the monitor loop:** annotation only. An `object?` callback parameter that is unboxed (`ServerMonitor.cs:198`) needs a real-invariant `!` (CS8605), not a pattern rewrite (IL change).
- **Contract tests:** reflection reports bare generic type-parameter nullability as Unknown; use the raw flag and sweeps with counts. Behavior pins never open sockets, start threads or replace `ClientDocumentHelper`'s static providers without restoring them.
- **`rm` is denied** (use fresh dirs only), and `/private/tmp/nrt-scratch` is wiped on reboot: recreate the probes from this plan's recipe (`probe/`, `probe2/` with the C1 edit, `idiom/`, `bucket.py`).
- **Never pipe `dotnet format … --verify-no-changes` through `tail`**: it hides the exit code.
