# Nullable Reference Types — Pass 2d (Driver `Core/Bindings`, `Core/WireProtocol`) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `#nullable enable` to the **53** still-oblivious `.cs` files of sub-pass 2d and annotate them. The roadmap (`docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2-roadmap.md`, row 2d) estimated about 53, and the survey at `2462dd4beb` confirms exactly 53: **25 in `Core/Bindings`** (34 files, 9 annotated in 1g: the `ICoreSession` family) and **28 in `Core/WireProtocol`** (30 files, 2 annotated in 1g: `IBinaryCommandFieldEncryptor`, `IBinaryDocumentFieldDecryptor`), of which 6 are top-level, 7 in `Messages/`, 6 in `Messages/Encoders/` and 9 in `Messages/Encoders/BinaryEncoders/`. 5,199 lines in all (Bindings 2,218, WireProtocol 2,981). **Every one of the 53 declares only internal types**: the strict public/protected regex finds nothing, and a read of all 73 type declarations finds only `internal` types plus two private nested ones (`CommandMessageBinaryEncoder.PostProcessor`, and the internal nested `CoreServerSessionPool.ReleaseOnDisposeCoreServerSession`). So 2d changes no public signature, there is no release-note list, and the `api-stability-reviewer` only confirms that the public surface of `MongoDB.Driver.dll` is unchanged. The guard goes from **1,150 to 1,203**. Afterwards `Core/Bindings` and `Core/WireProtocol` are fully annotated, and 2e (`Core/Operations`, 83 files, split in two) is next.

**Architecture:** The same per-file opt-in as Passes 0–2c, inside `MongoDB.Driver.csproj`:
- four TFMs, `TreatWarningsAsErrors` and `LangVersion 14`;
- `src/MongoDB.Shared/NullableAttributes.cs` is visible through `InternalsVisibleTo` from `MongoDB.Bson`, so internal and private members may carry flow attributes on net472.

The tasks run in dependency order, leaf first:
1. the wire message model and encoder contracts (messages, sections, `MessageEncoderSettings`, the encoder interfaces, the enums, `CursorBatch`);
2. the binary encoders, the section formatters (including `ClientBulkWriteOpsSectionFormatter`) and the CSFLE field encryptor/decryptor, which consume 1;
3. the command wire protocol and the channel contracts (`IWireProtocol`, `CommandWireProtocol`, `IChannel`/`IChannelHandle`), which consume 1–2;
4. the channel sources and bindings (`IBinding` family, `IChannelSource` family, every binding and binding handle), which consume 3;
5. the server sessions and the core-session plumbing (`ICoreServerSessionPool`, the server sessions, `CoreServerSessionPool`, `ICoreSessionInternal`, `ICoreSessionExtensions`, the session handles, `TransactionActivityScope`), which consume 3.

The requested coupling sits in the same or adjacent tasks: `CommandWireProtocol` and `IChannel` are in T3 together (same four nullable inputs, the I1/C6 shapes), and `IChannelSource`/`IReadBinding`/`IWriteBinding`/the binding handles follow in T4. `CommandUsingCommandMessageWireProtocol` **does not exist** at HEAD (merged into `CommandWireProtocol` by CSHARP-5865, `c0ee376346`/`2e470b2152`); see "Plan-premise doubts".

The consumers are the oblivious 2e/2f code (50 `Core/Operations` files and `Authentication/SaslAuthenticator.cs`, `MongoDBX509Authenticator.cs`) plus **12 annotated files that warn with the directive alone, at 43 sites** (see "Reverse dependencies"). A shape probe shows that **41 of the 43 clear with no consumer edit** once the 2d shapes are truthful; the other 2 (`ChannelPinningHelper.cs:37/61`) need one real-invariant `!` each (D12), and the truthful D6 shape adds 3 sites in `CommandEventHelper.cs` that one real `!` clears. Each annotation task is one commit that builds all four TFMs with zero warnings and runs the contract tests on net6.0/net8.0/net10.0. After the five annotation tasks come:
- the final reviews;
- a **code fix wave placeholder (Task 6), only if the final reviews find something that needs a code change; it may be skipped**;
- the docs (Task 7, with the final-review triage list);
- a docs check;
- a docs-only fold into the docs commit with `--amend`.

**Spec / roadmap / templates:**
- Spec: `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`.
- Roadmap: the Pass 2 roadmap above (row 2d; "each sub-pass: survey → plan → per-task implementer + reviewers → docs task → final reviews → ONE fix wave").
- Template: the 2c plan `docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2c-driver-servers-clusters-connections.md` (and 2b).
- Predecessors: Pass 0, 1a–1p, 2a, 2b, 2c (branch `CSHARP-0000`, HEAD `2462dd4beb`, 1,150 annotated; 1o, 1p, 2a, 2b and 2c are not pushed). Tasks never push.

**Read first:**
- `.superpowers/HANDOFF-nullable-reference-types.md` §5–7 (process, rules, gotchas) and §15–17 (state after 2a/2b/2c).
- `src/MongoDB.Driver/AGENTS.md` "Nullable annotations": the Pass 1e–2c decisions, especially:
  - row 54 (net472 `string.IsNullOrEmpty` does not narrow), row 67, row 80 (unguarded-but-required), 1l P3 (non-defaulted params whose bodies accept null → `?`), 1l P4 (no private non-null accessors), row 160 (implementers copy interface shapes);
  - the 2c decisions C1 (`ConnectionDescription? IConnection.Description`), C2 (`ILoggerFactory?`/`ILogger<…>?`), C6 (`IChannel.ConnectionDescription` stays non-null), C9, I1 (`MessageEncoderSettings?` chain), the "Other rulings" (`ServerChannel.Command(Async)` four nullable inputs; the second pragma), the 2c `!` table, the complete IL artifact list and the **Lessons** paragraph;
  - "Notes for later sub-passes": the 1g "sessions" note, the 1l "Pass 2" session-plumbing and `ClientBulkWriteOpsSectionFormatter` notes, the 2a `ExceptionMapper`/`ICompressorSource` notes and the **2c "for later sub-passes" list** (every 2d item is placed below).
- `src/MongoDB.Driver/Core/AGENTS.md` §5 (WireProtocol/OP_MSG, `moreToCome`, compression) and §6 (compression); `src/MongoDB.Driver/Core/Operations/AGENTS.md` (bindings, pinning, sessions, transactions, recovery token, CSOT propagation, "Common pitfalls").
- `.superpowers/DECISIONS-nullable-reference-types.md`: append a row for every difficult nullable-or-not call; **new rows start at 359**.
- The shared guides `.superpowers/sdd/driver-implementer-guide.md` and `driver-reviewer-guide.md`. Their "`Ensure.*` is oblivious" line is stale: `Ensure` has been annotated since 1f and narrows, also on net472.
- The 2c ledger `.superpowers/sdd/2026-12-26-nullable-reference-types-pass2c-driver-servers-clusters-connections/progress.md` and `final-review.md` (IL normalizer, complete artifact list with informational `.param` counts, the 2d notes).

## Global Constraints

As in the 2c plan, for `MongoDB.Driver`:
- **Builds and format:** four TFMs (`net472`, `net6.0`, `net8.0`, `net10.0`), `TreatWarningsAsErrors`, and zero warnings for both `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` and `caffeinate -ims dotnet build CSharpDriver.sln`. `dotnet format CSharpDriver.sln --verify-no-changes` must be clean: check the real exit code and never pipe it through `tail`.
- **Bytes:** all 53 files are BOM-less, with LF endings, a final newline and the standard `/* Copyright 20xx-present MongoDB Inc.` banner (surveyed). Preserve that per file with `.superpowers/scratch/verify-bytes.sh`. Two files use file-scoped namespaces (`Bindings/ICoreServerSessionPool.cs`, `Bindings/ICoreSessionInternal.cs`); `enable-nullable.py` still inserts the directive after the banner.
- **Git:** stay on `CSHARP-0000`; commit subjects `CSHARP-0000: ...`; nothing under `docs/superpowers/` or `.superpowers/` is committed; no worktrees. **Reviewers and any concurrently running agent never run a mutating git command** (`checkout`, `switch`, `reset`, `stash`, `commit`, `rebase`, `clean`, `restore`, `worktree`, `branch -f`): a 2c security reviewer tried `git checkout --detach` and was denied.

**Annotation-only.** No runtime change except documented IL-identical rewrites. Never:
- add null checks, throws or `??`, or remove a defensive `?.` (it changes the IL; see the 2c lesson about `ServerMonitor.cs:449`);
- add or remove parameter defaults, or rename parameters;
- touch `ConfigureAwait` (all 16 awaits in the 53 files already use `ConfigureAwait(false)`), `CancellationToken`/`OperationContext` flow, `ThrowIfTimedOutOrCanceled`, `ThrowIfRemainingTimeoutLessThenRoundTripTime`, `RemainingTimeout`/`maxTimeMS` computation or `WithTimeout`;
- touch the OP_MSG encoding (flags, section kinds, `moreToCome`/`ExhaustAllowed`, `_previousRequestId`/`ResetStreamableStateIfConnectionChanged`, size/batch limits, `ChangeWriteConcernFromW0ToW1`), compression negotiation (`MayBeCompressed`, `__messagesNotToBeCompressed`), the CSFLE hooks (`AutoEncryptFieldsIfNecessary(Async)`, `AutoDecryptFieldsIfNecessary(Async)`, the 4.2 wire-version check), session attachment (`lsid`, `txnNumber`, `startTransaction`, `autocommit`, `$clusterTime`, `readConcern`, `$readPreference`, `apiVersion`), `MessageWasProbablySent`, the transaction pinning (`PinChannel`, `PinnedServer`, `UnpinAll`, `UnpinServerIfNeededOnCommandException`), `RecoveryToken` handling, the session-pool expiry and `endSessions` batching, the reference counting of handles, `Interlocked` operations, or the existing `#pragma warning disable CA2213` pairs (4 binding files) and the `[SuppressMessage("…CA2202…")]` on `CommandWireProtocol.ProcessResponse`.

**`!` rules.** Every `!` carries a same-line `// invariant:` comment that is true on every path, using the hybrid `invariant …; exception …` and pass-through `none (deliberate, unchanged)` forms per `src/MongoDB.Driver/AGENTS.md`. It is verified by removal on all four TFMs, and the report records which TFMs it serves. Prefer no pragma (2c already added a second nullable pragma and the user flagged it); a third needs a Ruling with the probed `!`-count alternative.

**TFM differences seen in the directive-only probe** (below): only 2 of the 129 sites are TFM-specific, both net6.0+ only: `CoreServerSessionPool.cs:54` (`ConcurrentStack.TryPop` `out` is `[MaybeNullWhen(false)]` on net6.0+) and `MessageEncoderSettings.cs:77` (`Dictionary.TryGetValue` `out`, same). Everything else warns on all four TFMs. There is no `#if` in the 53 files. Still build all four: flow results differ by TFM once shapes change.

**Third-party packages:** none of the 53 files uses M.E.Logging except `CoreServerSessionPool` (`ILogger<LogCategories.Client>`, oblivious 2.0.0: never `!` for it; 2b B3). The BSON types (`BsonDocument.TryGetValue` `[MaybeNullWhen(false)]`, `RawBsonDocument`, `BsonBinaryReader/Writer`, `IBsonSerializer<T>`) are annotated (Pass 1). The compressors are reached only through the 2a `ICompressorSource`/`ICompressor` (non-null in and out). `System.Diagnostics.Activity.Current` is `Activity?` on net6.0+ and on net472 (System.Diagnostics.DiagnosticSource package, annotated). Re-check any surprise with `ilspycmd -il` on the asset resolved per TFM (`src/MongoDB.Driver/obj/project.assets.json`) and record it in the report.

**Internal-only.** `InternalsVisibleTo` (to `MongoDB.Driver.Tests`, `TestHelpers`, `Benchmarks`, `AtlasConnectivity.Tests`, `MongoDB.Analyzer.MQLGenerator`, `DynamicProxyGenAssembly2`) does not make anything public (root `AGENTS.md` versioning conventions). So no change here is a SemVer item and there are no release notes. Flow attributes on internal and private members are fine. Neither separately compiled project (`MongoDB.Driver.Encryption`, AWS) references any of the 53 types (grep-verified: the Encryption project implements the 1g encryptor/decryptor interfaces only through `MongoDB.Driver`'s annotated files).

**Contract tests: a new file, `tests/MongoDB.Driver.Tests/Core/NullableInternalBindingsWireProtocolContractTests.cs`.** Namespace `MongoDB.Driver.Tests.Core`. It is created in Task 1 with the banner, `#if NET6_0_OR_GREATER` plus the net472 comment, and the `Param`/`Return`/`Property`/`Field`/`Methods`/`AssertParameters`/`FlowAttributes`/`GenericArgumentStates`/`NullableFlag`/`NestedNotNotNull`/`CheckPosition`/`SweepAll`/`AssertInterfaceParity(…, params string[] widenedParameters)`/`Nested` helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableInternalTopologyContractTests.cs` (the newest copy, with the C7 `widenedParameters` exemption).

**Decision: a new file, not an extension of `NullableInternalTopologyContractTests.cs`.** Reasons:
- the roadmap convention is one `Nullable<X>ContractTests.cs` per sub-pass (2a, 2b, 2c each have their own);
- the 2c file is already 1,658 lines and pins the topology types; its sweeps and counts must not be disturbed (the only edit to it allowed is D3's, if the `ServerChannel` return shape changes: see T3);
- a separate class gives an independent filter. `--filter "FullyQualifiedName~NullableInternalBindingsWireProtocolContractTests"` matches no other class, and no other contract class name is a substring of it (verified against the six existing `Core/Nullable*ContractTests.cs` names).

**Reaching the types.** Internal types are reached directly (the test project has the Driver's IVT). The private nested `CommandMessageBinaryEncoder.PostProcessor` is reached through `BindingFlags.NonPublic`. All 53 compile on every TFM, so there are no net472-only types.

**Reflection limits.** Reflection reports bare generic type-parameter element nullability as Unknown (TFM-variable): never assert it, and use the raw `NullableAttribute` flag instead (`CommandWireProtocol<TCommandResult>` results under D3, `Type0CommandMessageSection<TDocument>.Document`, `CursorBatch<TDocument>.Documents`, `MessageEncoderSettings.GetOrDefault<T>`). Prefer **reflection sweeps with explicit allow-lists and count assertions** over single pins.

**Behavior pins must be server-free and network-free:**
- no `IServer.GetChannel`, no `ICluster.SelectServer` against a real cluster, no `BinaryConnection`; use Moq (`IConnection`, `IClusterInternal`, `IServer`, `IChannelHandle`, `ICoreSession`) and in-memory streams (`ByteBufferStream`/`MemoryStream`);
- a `CommandWireProtocol` pin may `Execute` against a Moq `IConnection` whose `ReceiveMessage` returns a hand-built `ResponseCommandMessage` (a `Type0CommandMessageSection<RawBsonDocument>` with `{ ok: 1 }`); never against a socket;
- `CoreServerSessionPool` pins never call `CloseAndDispose` with a server that would open a channel (pass a pool with no pooled sessions, or a Moq `IServer` whose `GetChannel` is never reached);
- every created binding, handle, channel source, session, pool session and formatter is `Dispose`d in `finally`;
- no global state (`Activity.Current` restored in `finally` if a `TransactionActivityScope` pin sets it);
- no brittle values (no request ids, no enum counts).

**Scratch:** implementer `.superpowers/scratch/<tag>/`; clones and probes under `/private/tmp/nrt-scratch/<task>/` (fresh dirs; `rm -rf` is denied; the folder is wiped on reboot); never leave probe files in the repo root. Start every shell command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`. Use `bash -c` for globs **and for word-splitting a file list held in a variable**: zsh breaks `--include=*.cs` and does not split `$F`.

## Directive-only probe (plan-time, `/private/tmp/nrt-scratch/plan-2d/`)

**Setup.** A `git archive` copy of `2462dd4beb` (`probe/`), with only the directive inserted into the 53 files by `enable-nullable.py` (guard in the copy: 1,203 files with the directive). It was built with `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj -p:TreatWarningsAsErrors=false` and bucketed with `bucket.py` (copied from `plan-2c`).

**Result: 129 warning sites** (554 warnings over four TFMs; the CS8618 messages of one constructor share a site: 9 CS8618 messages over 5 sites).
- By TFM: 127 sites on all TFMs, 2 on net6.0+ only.
- By code: CS8604 61, CS8625 35, CS8600 10, CS8602 9, CS8618 5 sites, CS8603 5, CS8601 3, CS8620 1.
- **86 sites are in 18 of the 53 files; 43 are in 12 annotated consumers** (CS8604 36, CS8625 7).

**Files.** `files.txt` (the 53), `by-site.txt` (probe line numbers, +2 in the 53 files because of the directive and blank line), `by-site-orig.txt` (original line numbers, used below), `revdeps.txt` (annotated files referencing each 2d type). Recreate them the same way if the folder is gone.

**Per file (original line numbers):**

| Task | File | Sites |
|---|---|---|
| T1 | `Messages/CommandMessageSection.cs` | 5: `:41/:42/:66/:67` CS8625 (`DatabaseNamespace databaseNamespace = null`, `BsonDocument sessionId = null` on both `Type0CommandMessageSection` constructors); `:69` CS8604 (the generic constructor passes a bare `TDocument document` to the base's `object document`, D10) |
| T1 | `Messages/Encoders/MessageEncoderSettings.cs` | 2: `:50` CS8604 (`Add<T>` stores a possibly-null `T` in `Dictionary<string, object>`), `:77` CS8600 net6.0+ (`object value` from `TryGetValue`) |
| T1 | `Messages/RequestCommandMessage.cs` | 1: `:32` CS8618 (`PostWriteAction`; never set by most creators) |
| T1 | `CursorBatch.cs` | 1: `:39` CS8625 (`this(cursorId, null, documents)`) |
| T2 | `ClientBulkWriteOpsSectionFormatter.cs` | 18: `:38` CS8618 (`_idsMap`, `_serializerRegistry`, set in `FormatSection`); `:54/:56` CS8625 (`Dispose` nulls `_nsInfoMemoryStream`/`_nsInfoWriter`); 14 CS8604 passing the nullable 1j model parts (`Hint`, `Collation`, `Sort`, `ArrayFilters`) to the private `Write*` helpers that test null (P3); `:153` CS8601 (`_idsMap[_currentIndex] = documentId`, `object?`) |
| T2 | `MessageBinaryEncoderBase.cs` | 1: `:54` CS8625 (`GetOrDefault<IBinaryCommandFieldEncryptor>(…, null)`, D7) |
| T2 | `CompressedMessageBinaryEncoder.cs` | 1: `:72` CS8625 (`new CompressedMessage(originalMessage, null, compressorType)`, D6) |
| T2 | `BinaryMessageEncoderFactory.cs` | 1: `:31` CS8625 (`ICompressorSource compressorSource = null`, D8) |
| T2 | `CommandMessageFieldEncryptor.cs` | 1: `:177` CS8625 (`compressorSource: null`) |
| T3 | `CommandWireProtocol.cs` | 29: `:85/:89/:90` CS8625 (the second constructor passes `null` clock, payloads and post-write action); `:99` CS8618 ×4 (`_commandPayloads`, `_documentFieldDecryptor`, `_documentFieldEncryptor`, `_lastConnectionId`); `:125` CS8601 (`commandPayloads?.ToList()`); `:135/:136` CS8625 (`GetOrDefault<…>(…, null)`); `:149/:189` CS8600 (`RequestCommandMessage message = null`); `:157/:197` and `:175/:215` CS8604 (`connection.Description`, C1, into `CreateCommandMessage`/`AddErrorLabelIfRequired`); `:165/:170/:205/:210` CS8604 (the null `message` on the `_moreToCome` path); `:272/:290` CS8602 (`connection.Description.HelloResult` in the CSFLE paths); `:330` CS8600; `:345` CS8602 (`connectionDescription.HelloResult` after the `?.` at `:335`); `:437` CS8604 (`sessionId`); `:464` CS8602 (`exception.Result`, `BsonDocument?` since 1e); `:504/:512/:544` CS8600 (`BsonValue` locals from `TryGetValue`); `:522` CS8602 (`_session.CurrentTransaction.RecoveryToken`, the 1g note); `:652/:701` CS8603 (`return default;` for a bare `TCommandResult`, D3) |
| T4 | `WritableServerBinding.cs` | 6: CS8625, the `null` `deprioritizedServers` passed by the short overloads (`:45/:50/:69/:81/:103/:115`) |
| T4 | `ReadPreferenceBinding.cs` | 2: same (`:49/:54`) |
| T4 | `EndTransactionReadWriteBinding.cs` | 2: `:35` CS8618 (`_innerBinding`), `:47` CS8625 (`RebuildInnerBinding` nulls it) |
| T5 | `CoreServerSessionPool.cs` | 7: `:53` CS8600, `:54` CS8600 net6.0+ (`TryPop`), `:59` CS8600 (the `session` local); `:127` CS8620 (`new BsonArray(batch.Select(s => s.Id))`: `IEnumerable<BsonDocument?>`, the 1g note); `:136/:137/:140` CS8625 (the null `commandPayloads`/`postWriteAction`/`messageEncoderSettings` into `IChannel.Command`, D1) |
| T5 | `ICoreSessionExtensions.cs` | 4: `:27/:38/:48/:59` CS8602 (`session.Options.DefaultTransactionOptions`: `ICoreSession.Options` is `CoreSessionOptions?` since 1g; the 1g pre-existing `NoCoreSession` NRE note) |
| T5 | `TransactionActivityScope.cs` | 3: `:30` CS8618 (`_originalActivity`), `:32` CS8601 (`Activity.Current`), `:39` CS8603 (`return … : null`) |
| T5 | `NoCoreServerSession.cs` | 1: `:29` CS8603 (`Id => null`) |
| T5 | `WrappingCoreServerSession.cs` | 1: `:39` CS8603 (forwards the nullable `Id`) |

**Silent with the directive alone (35 files).** Several still need a truthful `?` (see the rulings): Bindings `ChannelChannelSource`, `ChannelReadBinding`, `ChannelReadWriteBinding`, `ChannelSourceHandle`, `CoreServerSession`, `IBinding` (D11), `IChannel` (D1), `IChannelSource`, `ICoreServerSessionPool`, `ICoreSessionInternal` (D14), `NonDisposingCoreSessionHandle`, `ReadBindingHandle`, `ReadWriteBindingHandle`, `ReferenceCountedCoreSession`, `ServerChannelSource`, `SingleServerReadBinding`, `SingleServerReadWriteBinding`; WireProtocol `CommandMessageFieldDecryptor`, `CommandResponseHandling`, `IWireProtocol` (D3), `Messages/CommandMessage`, `CommandMessageDisposer` (D6), `CompressedMessage` (D6), `MongoDBMessage`, `ResponseCommandMessage`, `BinaryEncoders/CommandMessageBinaryEncoder` (D8), `OpMsgFlags`, `Opcode`, `Type0SectionFormatter`, `Type1SectionFormatter`, `Encoders/ICommandMessageSectionFormatter`, `IEncodableMessage`, `IMessageEncoder`, `IMessageEncoderFactory`, `IMessageEncoderPostProcessor`.

**Shape probe (`probe2/`, then `by-site2.txt`).** The directive plus the main recommended shapes: D1 (`IChannel` four `?`), D4 (`CommandWireProtocol` constructors and fields), D2 (`ConnectionDescription?` on the private helpers), D6 (`Type0CommandMessageSection` `DatabaseNamespace?`/`BsonDocument? SessionId`, `RequestCommandMessage.PostWriteAction?`, `IdsMap` `Dictionary<int, object?>`), D7 (`object?` values, `<X?>` type arguments), D8 (`MessageEncoderSettings?` on the encoders, `ICompressorSource?` on the factory), D11 (`deprioritizedServers?` on `IBinding` and two implementers), D14 (`ICoreSessionInternal`/`ICoreSessionExtensions` options `?`, `TransactionActivityScope`), D15 (`ILogger<…>?` on the pool).
- **It clears all 41 consumer sites it targets** (`OperationExecutor` 4, `CoreSession` 7, `WrappingCoreSession` 5, `ClientSessionHandle` 4, `Cluster`/`LoadBalancedCluster` 1+1, `BinaryConnection` 4, `CommandEventHelper.cs:116`, `ConnectionInitializer` 2, `HelloHelper` 2, `ServerChannel` 10) with **no consumer edit**.
- **Remaining consumer sites:** `ChannelPinningHelper.cs:37/61` CS8604 (D12) and **3 new** `CommandEventHelper.cs:289/319/333` CS8604 (the request section's `DatabaseNamespace?` reaches `CommandStartedEvent(…, DatabaseNamespace databaseNamespace, …)` and `new CollectionNamespace(databaseNamespace, …)`), which one real `!` on the `:259` local clears (D6).
- Remaining 2d sites: the `!`-candidates listed in "Expected `!` sites", the 30 CS8767 of the not-yet-edited binding implementers (T4 edits them with the interface), and the formatter's 19.

**Result-shape probe (`by-site3.txt`): `TResult?` on `IWireProtocol<TResult>.Execute(Async)` and the `CommandWireProtocol` result path (D3 option B).** It clears `CommandWireProtocol.cs:652/701` and **adds 6 consumer sites**: `ServerChannel.cs:146/160` CS8603 (`return protocol.Execute(…)` into the bare `TResult`) and `HelloHelper.cs:96/115`, `ConnectionInitializer.cs:73/111` CS8604 (the result into `new HelloResult(BsonDocument)` and `UpdateConnectionIdWithServerValue(…, BsonDocument getLastErrorResult)`).

## Provisional rulings (USER MAY VETO; none blocks implementation)

The user reviews all decisions at the end and asked that work continue. Each ruling gets a decision-log row (from 359) and an entry in the "for the user's end-of-pass review" list in `src/MongoDB.Driver/AGENTS.md`, with its revert recipe. Everything is internal, so every revert is consumer-invisible. The recommended option comes first, with the alternative after it.

- **D1 (Task 3): `IChannel`/`IChannelHandle.Command(Async)` take the same four nullable inputs as `ServerChannel` (the 2c note).** `ReadPreference? readPreference`, `IEnumerable<BatchableCommandMessageSection>? commandPayloads`, `Action<IMessageEncoderPostProcessor>? postWriteAction`, `MessageEncoderSettings? messageEncoderSettings`. `Connection` (`IConnectionHandle`), `ConnectionDescription` (C6: real `!` in `ServerChannel.cs:49`), `Fork()`, `databaseNamespace`, `command`, `resultSerializer` stay non-null. Null callers: `CoreServerSessionPool.cs:136-140` (T5, annotated in 2d), `AsyncCursor.cs:302/319`, `CommandOperationBase.cs:62/63/86/87` and `RetryableWriteCommandOperationBase` (2e, oblivious). `ServerChannel` needs no edit for D1 (already wider). **Alternative:** none; this is the 2c note's prescription.
- **D2 (Task 3): `CommandWireProtocol` carries `ConnectionDescription?` through its private helpers by P3, not a `!` "after `Open`".** **Code vs the 2c note:** the note offered "a real-invariant `!` after `Open`, or flow", but the `!` would be untrue at `:157/:197`: `BinaryConnection.OpenHelper(Async)` runs the handshake `hello` (`HelloHelper.CreateProtocol`), the speculative/SASL authentication (`SaslAuthenticator`, `MongoDBX509Authenticator`) and `getLastError` (`ConnectionInitializer.CreateGetLastErrorProtocol`) through `CommandWireProtocol` **before** `_description` is assigned (2c C1: null until `Open` assigns it). The body already tolerates it (`connectionDescription?.HelloResult` at `:335`, `connectionDescription != null` at `:231`). So: `CreateCommandMessage(OperationContext, ConnectionDescription?)`, `CreateSections(…, ConnectionDescription?)`, `CreateType0Section(…, ConnectionDescription?)`, `AddErrorLabelIfRequired(Exception, ConnectionDescription?)`; `:157/:175/:197/:215` clear with no `!`. Two kinds of read still dereference:
  - `:345` `connectionDescription!.HelloResult.LogicalSessionTimeout`, inside `if (_session.Id != null)`: one `!` (`// invariant: a session with an Id reaches CommandWireProtocol only through ServerChannel, whose connection is opened (C6); the handshake and auth protocols use NoCoreSession, whose Id is null`). Verify every constructor caller (the two short constructors pass `NoCoreSession.Instance`; `ServerChannel.cs:73/112` is the only caller of the long one). If any product path can combine a session Id with an unopened connection, use the hybrid form.
  - `:272/:290` `connection.Description!.HelloResult.MaxWireVersion` in `AutoEncryptFieldsIfNecessary(Async)`: two real `!` (`// invariant: an encryptor exists only when the caller passed MessageEncoderSettings carrying one; only operations (through ServerChannel, on an opened connection) do, while the handshake/auth protocols pass null settings`).

  `ReadConcernHelper.GetReadConcernForSnapshotSession/GetReadConcernForFirstCommandInTransaction` (`Core/Operations`, oblivious) then receive a `ConnectionDescription?`: note for 2e (they must take `ConnectionDescription?` or be shown unreachable with null). **Alternative:** non-null helper parameters with hybrid `connection.Description!` at `:157/:197` (exception: the handshake/auth protocols pass null and the body's `?.` handles it): rejected, because it states the opposite of the common handshake path.
- **D3 (Task 3): the command result is `TResult?` (option B), because `CommandResponseHandling.NoResponseExpected` really returns `default`.** `SendMessageAndProcessResponse(Async)` return `default` when no response is expected (`:652/:701`); the only requester is `RetryableWriteCommandOperationBase.cs:213` for unacknowledged (w:0) writes, and that null flows on into the bulk-write batch results. Shapes: `IWireProtocol<TResult>.Execute` → `TResult?`, `ExecuteAsync` → `Task<TResult?>`; `CommandWireProtocol<TCommandResult>.Execute(Async)` and the two private helpers follow; **`IChannel.Command<TResult>` → `TResult?`, `CommandAsync<TResult>` → `Task<TResult?>`** with `ServerChannel.Command(Async)`/`ExecuteProtocol(Async)` copying them (annotation-only consumer edit of the 2c file; NullableAttribute blobs only, no IL instruction change). The 4 annotated callers get one real `!` each: `HelloHelper.cs:96/115` and `ConnectionInitializer.cs:73/111` (`// invariant: only CommandResponseHandling.NoResponseExpected yields default; the hello and getLastError protocols use Return or ExhaustAllowed, which always deserialize the reply document`; verify: `HelloHelper.CreateProtocol` defaults to `Return`, `ServerMonitor.cs:246-260` passes `Return`/`ExhaustAllowed`, `ConnectionInitializer.CreateGetLastErrorProtocol` uses the `Return` constructor). Update the 2c contract file only where it pins the `ServerChannel` return (raw flag; adjust the count). 2e/2f then see `TResult?` at `CommandOperationBase.cs:57/81` (and its two other `ExecuteProtocol(Async)` overloads), `AsyncCursor.cs:300/317`, `RetryableWriteCommandOperationBase` and `SaslAuthenticator.cs:114/180` (note for 2e/2f: real `!` for `Return` callers, `?` for the w:0 chain). **Alternative (A):** keep bare `TResult` end to end with two hybrid `return default!;` at `CommandWireProtocol.cs:652/701` (`invariant: only NoResponseExpected (unacknowledged w:0 writes) reaches this branch; exception: default (null for reference types) is returned as before and that caller handles it`): consumer-invisible and no 2c edit, but it misstates a reachable null (the C1 precedent rejected that trade). The probe measured both; the implementer records the chosen count.
- **D4 (Task 3): `CommandWireProtocol` optional collaborators (the 2c `ServerApi?`/`MessageEncoderSettings?` notes).** On all three constructors and their fields: `MessageEncoderSettings? messageEncoderSettings` (I1; `:44/62/81/109`), `ServerApi? serverApi` (`HelloHelper.CreateProtocol` already declares it; `// can be null`), and on the long constructor `IClusterClock? clusterClock` (the middle constructor passes `null`; the body uses `_clusterClock?.`), `ReadPreference? readPreference` (tested `!= null` at `:336`), `IEnumerable<BatchableCommandMessageSection>? commandPayloads`, `Action<IMessageEncoderPostProcessor>? postWriteAction` (`// can be null`). Fields: `List<BatchableCommandMessageSection>? _commandPayloads`, `IBinaryDocumentFieldDecryptor? _documentFieldDecryptor`, `IBinaryCommandFieldEncryptor? _documentFieldEncryptor` (set only when settings are non-null), `ConnectionId? _lastConnectionId` (null before the first execution). Locals: `RequestCommandMessage? message` (`:149/:189`) with `SendMessageAndProcessResponse(Async)(…, RequestCommandMessage? message, …)` (P3: the `_moreToCome` path passes null and the body tests `message != null`); `BsonDocument? sessionId`; `BsonValue?` for the three `TryGetValue` locals. `ServerChannel`'s `_server.ClusterClock == null` guards (`ServerChannel.cs:68/:107`) stay untouched (2c note). **Alternative:** none; each is the body's own null handling.
- **D5 (Task 3): `CommandWireProtocol` response reads.**
  - `:522` `_session.CurrentTransaction!.RecoveryToken = recoveryToken;` **hybrid** (the 1g note): `// invariant: mongos returns recoveryToken only in replies to commands inside a transaction; exception: a reply carrying one outside a transaction throws NullReferenceException as before`. **Alternative:** real wording (rejected: it depends on server behavior).
  - `:464` `exception.Result!` **real**: `IsRetryableWriteExceptionAndDeploymentDoesNotSupportRetryableWrites` has one caller (`:557`), which passes the `MongoCommandException` it just built from the non-null `materializedDocument`; `:466` is then narrowed. **Alternative:** a `MongoCommandException`-typed local is not IL-identical.
  - The `ExceptionMapper` results (`:530/:536`, `Exception?` locals tested `!= null`) are **clean with the directive alone**: the 2d half of the 2a/2c `ExceptionMapper` note is DONE with no `!`; `BulkWriteOperationResultConverter.cs:35/38` stays for 2e.
- **D6 (Tasks 1, 2): the optional parts of the message model.**
  - `Type0CommandMessageSection` (both constructors and the base properties): `DatabaseNamespace? databaseNamespace = null`, `BsonDocument? sessionId = null`, `DatabaseNamespace? DatabaseNamespace`, `BsonDocument? SessionId`. Response sections (`CommandMessageBinaryEncoder.ReadType0Section`) and the decrypted reply (`CommandMessageFieldDecryptor.cs:52`) carry neither; requests built by `CommandWireProtocol.CreateType0Section` always pass `_databaseNamespace`, and `CommandMessageFieldEncryptor.cs:153-155` copies them. **Consumer edit (T1):** one real `!` in the annotated `CommandEventHelper.cs:259` (`var databaseNamespace = originalType0Section.DatabaseNamespace!; // invariant: request messages are built by CommandWireProtocol.CreateType0Section (which always passes the database namespace) or copied from one by CommandMessageFieldEncryptor`), which clears the 3 new sites at `:289/:319/:333`. Verify that `ProcessCommandRequestMessage` sees only request messages.
  - `RequestCommandMessage.PostWriteAction` → `Action<IMessageEncoderPostProcessor>?` (most creators never set it; `CommandMessageBinaryEncoder.cs:82` reads it with `?.Invoke`).
  - `CompressedMessage(MongoDBMessage originalMessage, BsonStream? originalMessageStream, CompressorType)` and `BsonStream? OriginalMessageStream` (the read side passes null, `CompressedMessageBinaryEncoder.cs:72`; `// not owned by this class`). `CompressedMessageBinaryEncoder.WriteMessage` then needs one real `!` (T2): write-side compressed messages are created only by `BinaryConnection.CompressMessage` with the uncompressed stream.
  - `CursorBatch<TDocument>(long, BsonDocument? postBatchResumeToken, IReadOnlyList<TDocument>)` and `BsonDocument? PostBatchResumeToken` (the short constructor passes null).
  - `CommandMessageDisposer(CommandMessage? message)` and its field (P3: the body tests `is not null`; `default(CommandMessageDisposer)` has a null field).
  - `ClientBulkWriteOpsCommandMessageSection(…, Dictionary<int, object?> idsMap, …)` and `Dictionary<int, object?> IdsMap` (the formatter stores `SetDocumentIdIfMissing`'s `object?` result, row 140; `ClientBulkWriteOperation`, 2e, creates the dictionary: note for 2e). `RenderArgs<BsonDocument>` stays non-null.

  **Alternative:** non-null `DatabaseNamespace`/`SessionId` with hybrid `!` at the response-section creators (untrue: replies have no namespace).
- **D7 (Task 1): `MessageEncoderSettings` values are `object?`.** `Dictionary<string, object?> _settings`, `IEnumerable<KeyValuePair<string, object?>>` (and its `GetEnumerator`), `object? value` local. `Add<T>(string name, T value)` stays unconstrained (`MongoClient.cs:124/126` add the `IAutoEncryptionLibMongoCryptController?`-typed controller; the 1l note). `T GetOrDefault<T>(string name, T defaultValue)` stays bare; its `return (T)value` then needs one `!` (probe: CS8600 + CS8603 at `:79`): wording `// invariant: none (deliberate, unchanged): the value stored under name was added as the caller's T, null only when that T is nullable` unless the implementer finds a `!`-free IL-identical shape. The null-default callers write the nullable type argument explicitly, which is IL-identical: `GetOrDefault<IBinaryDocumentFieldDecryptor?>`/`GetOrDefault<IBinaryCommandFieldEncryptor?>` at `CommandWireProtocol.cs:135/136` (T3) and `MessageBinaryEncoderBase.cs:54` (T2). Every product producer adds a non-null value today (`ReadEncoding`/`WriteEncoding` with `?? Utf8Encodings.Strict`, the three max sizes, the controller), but the type admits null and the `IEnumerable` is public to the assembly. **Alternative:** keep `object` values with one `!` in `Add` (`_settings.Add(name, value!)`, invariant by creator evidence, row 80): same count, but it declares a non-null bag that `Add<T>` cannot guarantee.
- **D8 (Task 2): encoder settings and the compressor source.** `MessageEncoderSettings? encoderSettings` on `MessageBinaryEncoderBase`, `CommandMessageBinaryEncoder`, `CompressedMessageBinaryEncoder` and `BinaryMessageEncoderFactory` and their fields (I1: every reader tests `_encoderSettings == null` or uses `?.`; `// can be null`). This clears `BinaryConnection.cs:717/873/959` and `CommandEventHelper.cs:116` with no consumer edit. `BinaryMessageEncoderFactory(Stream, MessageEncoderSettings?, ICompressorSource? compressorSource = null)` and `ICompressorSource? _compressorSource` (`BinaryConnection.cs:959` and `CommandMessageFieldEncryptor.cs:177` pass null); `GetCompressedMessageEncoder()` passes it to the **guarded** `CompressedMessageBinaryEncoder(…, ICompressorSource compressorSource, …)` (stays non-null) with one `_compressorSource!`: real if every null-source creator only ever requests the command encoder (`BinaryConnection.SendMessageHelper.EncodeMessage` and `CommandMessageFieldEncryptor.WriteUnencryptedRequestMessageToStream` encode `RequestCommandMessage`s; `CompressedMessageBinaryEncoder.cs:68` passes its own non-null source), else hybrid (`exception: ArgumentNullException from the encoder's guard, as before`). **Alternative:** `ICompressorSource?` on `CompressedMessageBinaryEncoder` too (violates guard-wins).
- **D9 (Task 2): `ClientBulkWriteOpsSectionFormatter` fields, with no third pragma.** The private `WriteHint(…, BsonValue? hint)`, `WriteCollation(…, Collation? collation)`, `WriteSort<TDocument>(…, SortDefinition<TDocument>? sortDefinition, …)`, `WriteArrayFilters(…, IEnumerable<ArrayFilterDefinition>? arrayFilters)` (P3; each tests null) clear 14 sites (the 1j/1l notes). `MemoryStream? _nsInfoMemoryStream`, `BsonBinaryWriter? _nsInfoWriter` (`Dispose` nulls them), `IBsonSerializerRegistry? _serializerRegistry` and `Dictionary<int, object?>? _idsMap` (assigned in `FormatSection`, read in the `IBulkWriteModelRenderer` callbacks that `model.Render` invokes from inside `FormatSection`). Each first read per method gets a `!`: `_nsInfoWriter` at `:79` (narrows `:93/:115/:116`) and `:221` (hybrid: use after `Dispose` NREs as before), `_serializerRegistry` in the six `Render*` methods and possibly `:241`, `_idsMap` at `:153` (real: `// invariant: the Render* callbacks run only from FormatSection's model.Render, after FormatSection assigned it`). **Expect about 10 `!`**, counted by removal. `[MemberNotNull]` cannot express callback ordering. **Alternative:** a third nullable `#pragma warning disable CS8618` around `_serializerRegistry`/`_idsMap` (would remove about 7 `!`; rejected by default because the user flagged 2c's second pragma). Record the probed counts for both.
- **D10 (Task 1): `Type0CommandMessageSection<TDocument>` base call.** The base constructor keeps `object document` (guarded: guard-wins); the derived constructor passes `document!` at `:69` (`// invariant: none needed for flow: a null document is rejected by the base constructor's Ensure.IsNotNull (ArgumentNullException), as before`); `TDocument` stays unconstrained and `Document` bare. **Alternative:** `where TDocument : notnull` on the class (no `!`, but adds generic-parameter nullable metadata, an IL artifact to document, and CS8714 for any future annotated caller with a nullable type argument).
- **D11 (Task 4): binding inputs.**
  - `IReadOnlyCollection<ServerDescription>? deprioritizedServers` on the 2 `IReadBinding` and 4 `IWriteBinding` overloads and every implementer (the 2c note: `IClusterExtensions` already takes `?`; `WritableServerBinding`/`ReadPreferenceBinding` pass null, 8 sites; the `Channel*`/`SingleServer*` bindings ignore it). This also clears the 30 CS8767 the probe shows once the interface changes.
  - `IMayUseSecondaryCriteria mayUseSecondary` stays **non-null** on `IWriteBinding` (row 80: the only product caller, `RetryableWriteContext.cs:78/96`, calls those overloads only when `_mayUseSecondaryCriteria != null`), although `WritableServerSelector` accepts null (row 347).
  - `IMayUseSecondaryCriteria.ReadPreference` and `EffectiveReadPreference` stay **non-null** (the 2c note): the only implementer, `AggregateToCollectionOperation.MayUseSecondary(ReadPreference readPreference)` (2e), is constructed with the operation's `ReadPreference`, which the facades set; `WritableServerSelector.cs:80/81` therefore need no `!`. Note for 2e: if `AggregateToCollectionOperation.ReadPreference` becomes nullable, revisit (then `ReadPreference?` here plus real `!` at `WritableServerSelector.cs:80/81`, because `[MemberNotNullWhen]` on `CanUseSecondaries` cannot narrow an interface property).
  - `IChannelSource.Server`/`ServerDescription`/`GetChannel(Async)` and every `Fork()` are non-null.

  **Alternative:** `IMayUseSecondaryCriteria? mayUseSecondary` (matching the selector); rejected by creator evidence.
- **D12 (Task 4): `ChannelReadWriteBinding(IServer server, IChannelHandle channel)` stays guarded non-null; two real `PinnedServer!` in the annotated `Core/ChannelPinningHelper.cs:37/61`** (the 1g note; consumer edit). `// invariant: IsChannelPinned(...) returned true, and PinChannellIfRequired (the only PinChannel caller) sets PinnedServer from channelSource.Server right after pinning; UnpinAll clears both`. Verify every writer (`ChannelPinningHelper.cs:112/113`, `IClusterExtensions.cs:81`, `CoreTransaction.UnpinAll`). **Alternative:** `IServer? server` on the constructor (violates guard-wins).
- **D13 (Task 4): `EndTransactionReadWriteBinding._innerBinding` is `IReadWriteBindingHandle?` with `[MemberNotNull(nameof(_innerBinding))]` on the private `EnsureInnerBinding`** (compiler-verified: it assigns inside `if (_innerBinding == null)`; precedents row 302, 2c `EnsureConnectedServersInitialized`), so the 12 delegating reads need no `!`. One flow attribute (IL artifact). **Alternative:** 12 real `!` and no attribute.
- **D14 (Task 5): core-session plumbing (the 1l and 1g notes).**
  - `ICoreSessionInternal`: `AbortTransactionOptions? options`, `CommitTransactionOptions? options` (4 methods), `TransactionOptions? transactionOptions` (copying the annotated `CoreSession`/`NoCoreSession`/`WrappingCoreSession` explicit implementations, row 160).
  - `ICoreSessionExtensions`: the 4 `options` parameters `?` (each body tests `options == null`). This clears `CoreSession.cs:146/191/285/320/391`, `WrappingCoreSession.cs:193/207/249/263/290` and `ClientSessionHandle.cs:104/112/132/140` with no consumer edit.
  - `ICoreSessionExtensions.cs:27/38/48/59` `session.Options!.DefaultTransactionOptions`: 4 **hybrid** `!` (`// invariant: product transaction calls reach here with a CoreSession-backed session, whose Options is non-null; exception: a NoCoreSession (Options null) with non-null options throws NullReferenceException before its NotSupportedException, as before`). This is the 1g pre-existing issue, unchanged. **Alternative:** none IL-identical (`?.` changes behavior).
  - `TransactionActivityScope.CreateIfNeeded(CoreTransaction? transaction)` returns `TransactionActivityScope?` (`return … : null`; `using var` with null is fine), `Activity? _originalActivity`; the private constructor keeps `Activity transactionActivity` (only called with a non-null activity). This clears `OperationExecutor.cs:54/82/108/134` and `CoreSession.cs:548/561`.
- **D15 (Task 5): server sessions.**
  - `NoCoreServerSession.Id` and `WrappingCoreServerSession.Id` are `BsonDocument?` (copying 1g `ICoreServerSession.Id`). `CoreServerSession.Id` also copies `BsonDocument?` (row 160; it is never null, but every reader goes through the interface). **Alternative for `CoreServerSession` only:** non-null (narrower return, no warning).
  - `CoreServerSessionPool(ICluster cluster, ILogger<LogCategories.Client>? logger)` and its field (C2 precedent; the body uses `_logger?.`); clears `Cluster.cs:73` and `LoadBalancedCluster.cs:97`. `ICoreServerSession? session` local (`TryPop`).
  - `CoreServerSessionPool.cs:127` `batch.Take(batchSize).Select(s => s.Id!)`: one real `!` (`// invariant: the pool holds only CoreServerSessions created by AcquireSession and returned through ReleaseOnDisposeCoreServerSession; their Id is generated in the constructor`; the 1g note). An explicit `Select<ICoreServerSession, BsonValue>` would change the IL (rejected).
  - The endSessions `channel.Command(…, null, null, …, null)` is clean after D1.
- **D16 (all tasks): `Try*` inputs.** Any private `Try*` added or found takes `[NotNullWhen(true)]` on its `out`, and a `Try*` input parameter takes `[NotNullWhen(true)] string?` per the BCL precedent. None is expected in the 53 files (grep found no `Try*` declaration); record it if the implementer finds one.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson and 1e–2c:
- guard → non-null; null meaningful → `?`;
- unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required (rows 2/80);
- P3: non-defaulted parameters whose bodies accept null → `?`;
- `Equals(object?)` (none expected in 2d);
- `Try*` → `[NotNullWhen(true)] out T?`; a `Try*` string input → `[NotNullWhen(true)] string?`;
- **implementers copy their interface's exact shapes** (row 160):
  - `ServerChannel : IChannelHandle` (2c) ↔ `IChannel` (D1, and D3 if B);
  - every binding against `IReadBinding`/`IWriteBinding`/`IReadWriteBinding` and the handle interfaces;
  - `ServerChannelSource`/`ChannelChannelSource`/`ChannelSourceHandle` against `IChannelSource(Handle)`;
  - the server sessions against 1g `ICoreServerSession`; `NonDisposingCoreSessionHandle`/`ReferenceCountedCoreSession` against 1g `WrappingCoreSession`/`ICoreSessionHandle` (directive only expected);
  - `CoreServerSessionPool : ICoreServerSessionPool`;
  - `CommandWireProtocol<T> : IWireProtocol<T>`;
  - the encoders against `IMessageEncoder`/`IMessageEncoderFactory`, the formatters against `ICommandMessageSectionFormatter<TSection>`, `ClientBulkWriteOpsSectionFormatter : IBulkWriteModelRenderer` (1l, directive only there), `PostProcessor : IMessageEncoderPostProcessor`;
- `T?` fields plus flow or a true `!`, never `null!`/`default!` to silence CS8618;
- flow attributes on private and internal members where they are true and compiler-verified, with no `[MemberNotNullWhen]` the compiler cannot verify (CS8775), no `[MemberNotNull(params string[])]` (CS3016 in the CLS-compliant assembly: one attribute per member), and override copies of base flow attributes (CS8765);
- the 1e exception rule;
- the row 54 net472 convention: `string.IsNullOrEmpty` does not narrow on net472, so any dependence on it gets a real-invariant `!`, not a flow rewrite (none found in the 53 files);
- row 67 (`?` with no `[return: NotNullIfNotNull]` when every result lands in a nullable slot);
- **2c lessons:** `x!` as an argument or as an extension-method receiver suppresses the warning but does **not** narrow `x` (each later use needs its own `!`, or put the `!` on a `x!.Member` read or on the local's initializer); an earlier `?.` on a value makes later dereferences of it warn (`CommandWireProtocol.cs:335` → `:345`); `[MemberNotNull]` on an early-return path proves only what the early return tested.

## Reverse dependencies (survey at `2462dd4beb`; verify in each task's build)

The annotated files that reference a 2d type were found with `grep -lw <Type>` over the `grep -rl '^#nullable enable'` set (`revdeps.txt`):
- `Core/Connections/` `BinaryConnection.cs` (encoders, messages, `Opcode`), `CommandEventHelper.cs` (sections, `CommandMessageBinaryEncoder`, `CommandMessageDisposer`, `MessageEncoderSettings`), `ConnectionInitializer.cs`/`HelloHelper.cs` (`CommandWireProtocol`, `CommandResponseHandling`), `IConnection.cs` (messages, settings);
- `Core/Servers/` `ServerChannel.cs` (implements `IChannelHandle`; `CommandWireProtocol`, `IWireProtocol`, sections), `ServerMonitor.cs` (`CommandWireProtocol`), `IServer.cs`/`Server.cs`/`SelectedServer.cs` (`IChannelHandle`);
- `Core/ConnectionPools/ExclusiveConnectionPool.Helpers.cs` (messages, settings; I1);
- `Core/Clusters/` `Cluster.cs`/`LoadBalancedCluster.cs` (`CoreServerSessionPool`), `ServerSelectors/WritableServerSelector.cs` (`IMayUseSecondaryCriteria`);
- `Core/Bindings/` 1g files `CoreSession.cs`, `CoreSessionHandle.cs`, `CoreTransaction.cs`, `NoCoreSession.cs`, `WrappingCoreSession.cs`;
- `Core/ChannelPinningHelper.cs`, `Core/Misc/Feature.cs`, `Core/Operations/BulkUnmixedWriteOperationBase.cs` (1g);
- root `ClientSessionHandle.cs`, `OperationExecutor.cs`, `ServerSession.cs`, `MongoClient.cs`, `MongoCollectionImpl.cs`, `MongoDatabase.cs`, `ChangeStreamHelper.cs`; `GridFS/GridFSBucket.cs`, `GridFSDownloadStreamBase.cs`, `GridFSForwardOnlyDownloadStream.cs`, `GridFSSeekableDownloadStream.cs`, `GridFSForwardOnlyUploadStream.cs`, `IGridFSBucketExtensions.cs`.

| Annotated consumer | 2d member | Directive-only result | Fix | Task |
|---|---|---|---|---|
| `CommandEventHelper.cs:289/319/333` | `Type0CommandMessageSection.DatabaseNamespace` | clean now; CS8604 ×3 after D6 | one real `!` at `:259` (consumer edit) | 1 |
| `BinaryConnection.cs:717/873/959` (+ `:959` compressor) | encoder-factory `encoderSettings`/`compressorSource` | CS8604 ×3 + CS8625 | D8 | 2 |
| `CommandEventHelper.cs:116` | `CommandMessageBinaryEncoder(Stream, MessageEncoderSettings)` | CS8604 | D8 | 2 |
| `ServerChannel.cs:76/79/80/83/84/115/118/119/122/123` | `CommandWireProtocol` long constructor | CS8604 ×10 | D4 | 3 |
| `HelloHelper.cs:84/85`, `ConnectionInitializer.cs:163/164` | `CommandWireProtocol` short constructors | CS8625 + CS8604, ×2 | D4 | 3 |
| `ServerChannel.cs:146/160`, `HelloHelper.cs:96/115`, `ConnectionInitializer.cs:73/111` | `IWireProtocol<T>.Execute(Async)` result | clean now; 6 sites under D3 (B) | `TResult?` on `ServerChannel` (annotation-only) + 4 real `!` | 3 |
| `ChannelPinningHelper.cs:37/61` | `ChannelReadWriteBinding(IServer, …)` | CS8604 ×2 | D12: 2 real `PinnedServer!` (consumer edit) | 4 |
| `CoreSession.cs:146/191/285/320/391`, `WrappingCoreSession.cs:193/207/249/263/290`, `ClientSessionHandle.cs:104/112/132/140` | `ICoreSessionInternal`/`ICoreSessionExtensions` options | CS8625 ×4 + CS8604 ×10 | D14 | 5 |
| `CoreSession.cs:548/561`, `OperationExecutor.cs:54/82/108/134` | `TransactionActivityScope.CreateIfNeeded` | CS8604 ×6 | D14 | 5 |
| `Cluster.cs:73`, `LoadBalancedCluster.cs:97` | `CoreServerSessionPool` logger | CS8604 ×2 | D15 | 5 |
| `IConnection.cs`, `ExclusiveConnectionPool.Helpers.cs`, `IServer.cs`, `Server.cs`, `SelectedServer.cs`, `ServerMonitor.cs`, `WritableServerSelector.cs`, `CoreTransaction.cs`, `NoCoreSession.cs`, `CoreSessionHandle.cs`, `Feature.cs`, `BulkUnmixedWriteOperationBase.cs`, `ServerSession.cs`, `MongoClient.cs`, `MongoCollectionImpl.cs`, `MongoDatabase.cs`, `ChangeStreamHelper.cs`, the GridFS files | messages, settings, `IChannelHandle`, bindings, handles, `IMayUseSecondaryCriteria`, `NoCoreServerSession`, `MessageEncoderSettingsName` | clean | non-null shapes (and D7 `Add<T>` stays generic) | 1–5 |

Any further annotated consumer that warns is a Ruling: fix it annotation-only in the consumer (or adjust the 2d shape if the consumer is right), and list the file in the report.

**Annotated-callee / oblivious-caller silence (2e/2f will see these; record them as notes):** the 50 oblivious `Core/Operations` files and the 2 `Authentication` files compile clean against the new shapes, but when annotated they meet: `IChannel.Command` `TResult?` (D3 B: `CommandOperationBase`, `AsyncCursor`, `RetryableWriteCommandOperationBase`, `SaslAuthenticator`); `ReadConcernHelper` receiving `ConnectionDescription?` (D2); `IReadBinding`/`IWriteBinding` `deprioritizedServers?` (`RetryableReadContext`/`RetryableWriteContext`); `AggregateToCollectionOperation.MayUseSecondary` (D11); `RetryableWriteCommandOperationBase.GetPostWriteAction` returning null into `Action<…>?` and its `MessageEncoderSettings.Add` calls; `CursorBatchDeserializationHelper` (`GetOrDefault`); `ClientBulkWriteOperation` creating the `IdsMap` (D6: `Dictionary<int, object?>`); `BulkWriteOperationResultConverter` (`ExceptionMapper`); `CommandOperationBase.cs:62/63/86/87` and `AsyncCursor.cs:302/319` null arguments (clean under D1).

## Carry-forward decisions that land in 2d (from `src/MongoDB.Driver/AGENTS.md` "Notes for later sub-passes")

| Note | Placed in |
|---|---|
| 2c `CommandWireProtocol.cs:157/175/197/215/272/290` read `IConnection.Description` (`ConnectionDescription?`) | D2 (T3): flow by P3 for `:157/:175/:197/:215` (**code vs note**: no `!` "after Open", the handshake runs before `_description` is set); 2 real `!` at `:272/:290`; plus `:345` |
| 2c `MessageEncoderSettings?` (I1) on `CommandWireProtocol` `:44/62/81/109` | D4 (T3); encoders D8 (T2) |
| 2c `IChannel`/`IChannelHandle.Command(Async)` four `?`, `ConnectionDescription` non-null | D1 (T3) |
| 2c `ServerApi?` on `HelloHelper.CreateProtocol`/`CommandWireProtocol` | D4 (T3) |
| 2c `IMayUseSecondaryCriteria.ReadPreference` (`WritableServerSelector.cs:80/81`) | D11 (T4): stays non-null, no `!`; note for 2e |
| 2c null `deprioritizedServers` from `ReadPreferenceBinding`/`WritableServerBinding`; `WritableServerBinding.cs:91/125` possibly-null criteria (row 347) | D11 (T4) |
| 2c keep `ServerChannel.cs:68/:107` `ClusterClock == null` guards | D4 (T3): untouched |
| 2a/2c `ExceptionMapper` consumers `CommandWireProtocol.cs:530/536` | D5 (T3): clean, directive only (2d half DONE); `BulkWriteOperationResultConverter` stays 2e |
| 2a `ICompressorSource`/`ICompressor`/`StreamExtensionMethods` read by the wire-protocol code (non-null) | D8 (T2): `ICompressorSource?` only where null is passed; `Get` stays non-null |
| 1g sessions: `ICoreSessionExtensions.cs:27/38/48/59` `session.Options` | D14 (T5): 4 hybrid `!` |
| 1g sessions: `CommandWireProtocol.cs:522` `RecoveryToken` | D5 (T3): hybrid `!` |
| 1g sessions: `ReadConcernHelper.cs:48` (2e) and the `IsInTransaction` narrowing sites `CommandWireProtocol.cs:389/707`, `WritableServerBinding.cs:150` | T3/T4: verify clean (the probe shows no warning there) |
| 1g sessions: `CoreServerSessionPool.cs:127` `s.Id` | D15 (T5): real `!` |
| 1g sessions: `NoCoreServerSession`/`WrappingCoreServerSession`/`ReleaseOnDisposeCoreServerSession` `BsonDocument? Id`; `ICoreSessionInternal` `?` options; `TransactionActivityScope.CreateIfNeeded(CoreTransaction?)`; `ChannelReadWriteBinding` receives `IServer?` `PinnedServer` | D15, D14, D12 |
| 1g "unannotated implementers": `CoreServerSession`/`NoCoreServerSession`/`WrappingCoreServerSession`/`NonDisposingCoreSessionHandle` | T5 (parity pinned with `AssertInterfaceParity`) |
| 1l session plumbing (`TransactionActivityScope`, `ICoreSessionInternal`, `ICoreSessionExtensions`) | D14 (T5) |
| 1l/1j `ClientBulkWriteOpsSectionFormatter` (`WriteHint`/`WriteCollation`/`WriteSort`/`WriteArrayFilters` read nullable model parts; `SetDocumentIdIfMissing(…, object? container, …)` result stored) | D9, D6 (T2); **the roadmap's 2e row lists it, but the file is in `Core/WireProtocol`, so it lands here** |
| 1l `MessageEncoderSettings.Add<T>` stays generic | D7 (T1) |

**Not in 2d (stay open; do not touch):** the `AsyncCursor`/operation notes and `ReadConcernHelper` (2e); `FindAndModifyValueDeserializer`, `CreateSearchIndexRequest`, `ClientBulkWriteOperation.cs:382`, `BulkWriteOperationResultConverter` (2e); SASL/GSSAPI/OIDC notes including `AuthenticationHelper.cs:30/48` `IAuthenticator?`, `GssapiSaslMechanism.cs:106` and the `SaslAuthenticator`/`MongoDBX509Authenticator` `CommandWireProtocol` callers (2f); Linq3 (2g–2i); the 2a/2b `Optional`/M.E.Logging bump notes.

## Scope decisions

Survey at `2462dd4beb`, with `bash -c` over `find` and `grep -q '^#nullable enable'`:
- `Core/Bindings/` 34 files (9 annotated in 1g: `CoreSession`, `CoreSessionHandle`, `CoreSessionOptions`, `CoreTransaction`, `CoreTransactionState`, `ICoreServerSesssion` (sic), `ICoreSession`, `NoCoreSession`, `WrappingCoreSession`);
- `Core/WireProtocol/` 30 files including `Messages/` and `Messages/Encoders/` (2 annotated in 1g).

Unannotated: **25 + 28 = 53** (5,199 lines). All 53 declare only `internal` types. Judgment calls:
- **Five annotation tasks** (within the requested 4–6; each at most 17 files, well under 25). T3 has only 3 files but carries `CommandWireProtocol` (743 lines, 29 directive-only sites) and 14 consumer sites; it stays alone so its review can focus on session attachment, CSFLE and the D3 cascade.
- **`IChannel` rides with `CommandWireProtocol` (T3), not with the bindings (T4).** Both carry the same four nullable inputs, and D3 changes both results together with `ServerChannel`. `IChannelSource` and the bindings follow in T4, so the coupling is adjacent.
- **The message model (T1) and the encoders (T2) are split.** T1 fixes the shapes the 2c consumers (`CommandEventHelper`, `BinaryConnection`, pooled handles, `IConnection`) see; T2's encoders and formatters are the only readers of most of them. While the encoders are oblivious between T1 and T2, nothing warns.
- **Sessions (T5) come after the bindings (T4).** `CoreServerSessionPool` calls `IChannel.Command` (T3); the bindings do not depend on the session files. T4 → T5 order only keeps the larger consumer-clearing task (22 consumer sites) last.
- **Docs go into `src/MongoDB.Driver/AGENTS.md`** ("Nullable annotations": the intro sentence, a Status paragraph, "Pass 2d decisions", the release-note section "None: internal only", the review list, notes for later, pre-existing issues) plus the root `AGENTS.md` progress sentence. `Core/AGENTS.md` and `Core/Operations/AGENTS.md` get no nullable section (2a–2c precedent), but the docs task fixes their stale statements found by this survey (see "Plan-premise doubts").

## Plan-premise doubts (verify; the code wins)

1. **`CommandUsingCommandMessageWireProtocol` does not exist.** CSHARP-5865 (`c0ee376346`, `2e470b2152`, 2026-07) folded it into `CommandWireProtocol`; there is a single command protocol class. The dispatch's coupling request is satisfied by `CommandWireProtocol` + `IChannel` (T3).
2. **The 2c note's "real-invariant `!` after `Open`" for `CommandWireProtocol` is wrong for the handshake** (D2): the hello, the speculative/SASL authentication and `getLastError` run through `CommandWireProtocol` inside `Open`, before `ConnectionDescription` exists.
3. **The roadmap's 2e row lists `ClientBulkWriteOpsSectionFormatter` as a 2e carry-forward**, but the file is `Core/WireProtocol/Messages/Encoders/BinaryEncoders/ClientBulkWriteOpsSectionFormatter.cs` and lands in 2d (T2). The docs task corrects the roadmap row (controller; uncommitted).
4. **Stale area docs:** `src/MongoDB.Driver/Core/AGENTS.md` §5 (`:173/:206`) names a `WireProtocolMessageEncoders/` folder; the encoders live in `WireProtocol/Messages/Encoders/`. `src/MongoDB.Driver/Core/Operations/AGENTS.md` `:49` says "A binding holds an `ICoreSessionHandle`" and `:118` says `OperationContext` "does **not** carry the binding or session"; at HEAD no binding stores a session and `OperationContext.Session` (`OperationContext.cs:80`, guarded non-null) is how bindings reach it (`operationContext.Session` in `WritableServerBinding`, `EndTransactionReadWriteBinding`). Fix in T7 (docs), one sentence each.
5. **D3 is a real choice with a measured cost**: B touches three 2c files (`ServerChannel`, `HelloHelper`, `ConnectionInitializer`) and possibly the 2c contract file; A touches none. The plan recommends B for truthfulness; the user may prefer A.
6. **Counts are probe-based.** The directive-only probe does not see warnings that appear only after shapes change (for example `CompressedMessageBinaryEncoder.WriteMessage` after D6, `ClientBulkWriteOpsSectionFormatter` reads after D9). The expected `!` table below includes the ones the shape probe and code reading predict.

## The annotation audit

As in 1b–2c:
1. `python3 .superpowers/scratch/enable-nullable.py <files>`.
2. Grep null-relevant lines per file **with `bash -c`**: `= null`, `== null`, `!= null`, `is null`, `is not null`, `?.`, `??`, `??=`, ` as `, `Ensure.`, `return null`, `return default`, `TryGetValue`, `TryPop`, `TryPopRange`, `out `, `GetOrDefault`, `Activity.Current`, `CurrentTransaction`, `IsInTransaction`, `PinnedServer`, `PinnedChannel`, `Description`, `HelloResult`, `Result.`, `RecoveryToken`, `can be null`, `or null`, `Dispose`, `Interlocked`, `override`, `new `, `default(`.
3. Decide every member (public, internal and private) from the body and its callers.
4. Build all four TFMs.
5. Fix annotations first, and use `!` only with a true (or hybrid) invariant.

**Expected directive-only files:** of the 35 silent files, expected to change are `IChannel` (D1, D3), `IWireProtocol` (D3), `IBinding` (D11), `ICoreSessionInternal` (D14), `CommandMessageDisposer` (D6), `CompressedMessage` (D6), `CommandMessageBinaryEncoder` (D8), `CoreServerSession` (D15), and the binding implementers that copy `deprioritizedServers?` (`ChannelReadBinding`, `ChannelReadWriteBinding`, `SingleServerReadBinding`, `SingleServerReadWriteBinding`, `ReadBindingHandle`, `ReadWriteBindingHandle`). Probably directive only: `ChannelChannelSource`, `ChannelSourceHandle`, `IChannelSource`, `ICoreServerSessionPool`, `NonDisposingCoreSessionHandle`, `ReferenceCountedCoreSession`, `ServerChannelSource`, `CommandMessageFieldDecryptor`, `CommandResponseHandling`, `CommandMessage`, `MongoDBMessage`, `ResponseCommandMessage`, `OpMsgFlags`, `Opcode`, `Type0SectionFormatter`, `Type1SectionFormatter`, `ICommandMessageSectionFormatter`, `IEncodableMessage`, `IMessageEncoder`, `IMessageEncoderFactory`, `IMessageEncoderPostProcessor`.

**Expected `!` sites (about 30–34; anything else is a finding to justify):**

| Task | Expected `!` | Form | Count |
|---|---|---|---|
| T1 | `CommandMessageSection.cs:69` `document!` | D10 (guard-backed wording) | 1 |
| T1 | `MessageEncoderSettings.cs:79` `(T)value!` | D7 (pass-through unless a `!`-free shape exists) | 1 |
| T1 | `CommandEventHelper.cs:259` `DatabaseNamespace!` (consumer) | real, D6 | 1 |
| T2 | `CompressedMessageBinaryEncoder.WriteMessage` `OriginalMessageStream!` | real, D6 | 1 |
| T2 | `BinaryMessageEncoderFactory.GetCompressedMessageEncoder` `_compressorSource!` | real or hybrid, D8 | 1 |
| T2 | `ClientBulkWriteOpsSectionFormatter` (`_nsInfoWriter` ×2, `_serializerRegistry` ×6–7, `_idsMap` ×1) | real (+1 hybrid after `Dispose`), D9 | ~10 |
| T3 | `CommandWireProtocol.cs:272/290` `connection.Description!` | real, D2 | 2 |
| T3 | `CommandWireProtocol.cs:277/295` `_messageEncoderSettings!` into the guard-free `CommandMessageFieldEncryptor(IBinaryCommandFieldEncryptor, MessageEncoderSettings)` | real (an encryptor exists only when the settings do, `:133-137`); **alternative:** `MessageEncoderSettings?` on the encryptor's constructor and one `!` at its `Clone()` | 2 (or 1) |
| T3 | `CommandWireProtocol.cs:345` `connectionDescription!` | real (or hybrid), D2 | 1 |
| T3 | `CommandWireProtocol.cs:464` `exception.Result!` | real, D5 | 1 |
| T3 | `CommandWireProtocol.cs:522` `CurrentTransaction!` | hybrid, D5 | 1 |
| T3 | `HelloHelper.cs:96/115`, `ConnectionInitializer.cs:73/111` (consumers) | real, D3 (B only; 0 under A, which instead has 2 hybrid `default!`) | 4 |
| T4 | `ChannelPinningHelper.cs:37/61` `PinnedServer!` (consumer) | real, D12 | 2 |
| T5 | `CoreServerSessionPool.cs:127` `s.Id!` | real, D15 | 1 |
| T5 | `ICoreSessionExtensions.cs:27/38/48/59` `session.Options!` | hybrid, D14 | 4 |

**Expected flow attributes:** `[MemberNotNull(nameof(_innerBinding))]` on `EndTransactionReadWriteBinding.EnsureInnerBinding` (D13). Any other is a Ruling (verify by removal; no CS8774/CS8775).

## Standard task procedure

**Builds:** `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings).

**Contract tests:** the contract class on net6.0/net8.0/net10.0, plus (T1, T3) the 2c class `NullableInternalTopologyContractTests` and (T1, T2) the 2b class `NullableInternalEventsLoggingPoolsContractTests` when a task edits a file they pin (`CommandEventHelper`, `ServerChannel`, `HelloHelper`, `ConnectionInitializer`).

**Baseline diff of the existing tests.** Run at `BASE` in a `git archive` copy under `/private/tmp/nrt-scratch/<task>/` and at head, on net10.0; the failing-test name sets must be identical:

```
dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "<2d baseline filter>"
```

The 2d baseline filter is:

```
FullyQualifiedName~Core.Bindings|FullyQualifiedName~Core.WireProtocol|FullyQualifiedName~CoreServerSession|FullyQualifiedName~Core.Operations|FullyQualifiedName~Core.Connections|FullyQualifiedName~Core.Servers|FullyQualifiedName~ClientSessionHandleTests|FullyQualifiedName~OperationExecutorTests|FullyQualifiedName~ClientBulkWrite|FullyQualifiedName~LoadBalancingIntegrationTests|FullyQualifiedName~Specifications.sessions|FullyQualifiedName~Specifications.transactions|FullyQualifiedName~retryable_writes
```

- The binding tests live in `MongoDB.Driver.Core.Bindings`; the wire-protocol tests in `MongoDB.Driver.Core.WireProtocol.Messages(.Encoders.BinaryEncoders)` and `MongoDB.Driver.Core.Tests.Core.WireProtocol.Messages`; `CoreServerSessionTests`, `CoreServerSessionPoolTests` and `WrappingCoreServerSessionTests` are in `MongoDB.Driver.Tests` (matched by `CoreServerSession`).
- No `mongod` runs here, so server-backed tests (most of `Core.Operations`, the sessions/transactions/retryable-writes spec runners, `LoadBalancingIntegrationTests`) fail identically at base and head. CSFLE prose tests need `CRYPT_SHARED_LIB_PATH` and are not in the filter; the field encryptor/decryptor are covered by contract pins.
- Wrap the run in `caffeinate -ims`.

**Repository checks:**
- guard `.github/scripts/check-nullable.sh --base main` (counts below);
- `.github/scripts/check-license-headers.sh`;
- `dotnet format CSharpDriver.sln --verify-no-changes` (real exit code);
- bytes: `.superpowers/scratch/verify-bytes.sh <BASE> <files>`, including every already-annotated consumer touched.

**IL comparison.** The whole `MongoDB.Driver.dll`, base vs head, on net10.0 + net472, with `ilspycmd -il` and a normalizer that strips the `Nullable*Attribute` blobs and blank lines, masks the `<PrivateImplementationDetails>` RVA labels, drops the `.param type`/`.param [n]` headers and **keeps the `.param constraint` and `.interfaceimpl` headers** (the 2c `/private/tmp/nrt-scratch/2c-final/tools/norm2.py`, mode `mid`; copy it into the task folder; recreate it from the 2c `final-review.md` if it is gone). The result must be identical except for documented artifacts:
- flow attributes on internal or private members (D13, and any Ruling);
- `.interfaceimpl` `NullableAttribute` carriers on every 2d type and compiler-generated async state machine that implements an interface. Expect many (roughly 60–90): every binding, channel source, handle, server session, the pool, `TransactionActivityScope`, the encoders/factory/formatters, `PostProcessor`, `CommandMessageDisposer`, `MongoDBMessage : IEncodableMessage`, `CommandWireProtocol<T> : IWireProtocol<T>`, the 2d interfaces that inherit an interface (`IBinding : IDisposable`, `IChannel : IDisposable`, `IChannelHandle : IChannel`, `IChannelSource : IDisposable`, …), and the state machines of `WritableServerBinding` (3), `ReadPreferenceBinding`, `SingleServerReadBinding`, `CommandWireProtocol` (4: `ExecuteAsync`, `SendMessageAndProcessResponseAsync`, `AutoEncryptFieldsIfNecessaryAsync`, `AutoDecryptFieldsIfNecessaryAsync`), `CommandMessageFieldEncryptor`, `CommandMessageFieldDecryptor`. **`MessageEncoderSettings : IEnumerable<KeyValuePair<string, object?>>`** (D7) carries a non-zero nullable flag on its interfaceimpl (the type argument changed), not just `NullableAttribute(0)`: list it separately;
- informational `.param type` headers: `Type1CommandMessageSection<TDocument> where TDocument : class` gains a generic-parameter nullable flag in an enabled context; D3 (B) adds `.param type`/`.param [0]` headers on the generic results (2c precedent: the `ServerChannel` `TResult` headers);
- the `#nullable enable` cached-delegate artifact of 1k/1n: confirm any lambda or method-group delegate surprise (`CommandMessage`'s `Count(s => …)`, `CoreServerSessionPool`'s `Select(s => s.Id)`, the formatter's `PushSettings` lambdas) with a control build of the base file with only the directive.

**Every task report lists its complete artifact set** (counts per kind and per TFM, every carrier named, and the informational `.param` +/- counts per TFM, including the `SetStateMachine` `.param [1]` swap of every async state machine that 2c documented: -N on net10.0, +N on net472), not a sample.

**Public surface dump** of `MongoDB.Driver.dll`, base vs head (reflection or `ilspycmd` over public/protected members, nullable attributes filtered): identical, since 2d has no public type. There is no idiom probe (nothing is public); record the annotated-consumer build result instead.

## Review Focus

1. **Reverse dependencies:** every annotated consumer in the table builds clean on four TFMs. The only consumer edits are `CommandEventHelper.cs:259` (T1, D6), `ServerChannel`/`HelloHelper`/`ConnectionInitializer` (T3, D3 B only) and `ChannelPinningHelper.cs:37/61` (T4, D12). `BinaryConnection`/`CommandEventHelper:116` clear after T2, `ServerChannel`/`HelloHelper`/`ConnectionInitializer` after T3, `CoreSession`/`WrappingCoreSession`/`ClientSessionHandle`/`OperationExecutor`/`Cluster`/`LoadBalancedCluster` after T5.
2. **D1–D16** applied exactly where stated, with counts. D2's `!` sites really cannot see a null description; D12's writer list is complete; D15's pool contents are only `CoreServerSession`s.
3. **Every `!`** audited by removal on all four TFMs, with true or hybrid wording and the TFMs it serves (expected list above).
4. **Interface parity:**
   - `ServerChannel : IChannelHandle` against D1 (and D3);
   - `CommandWireProtocol<T> : IWireProtocol<T>`;
   - the 7 bindings against `IReadBinding`/`IWriteBinding`/`IReadWriteBinding`, `ReadBindingHandle : IReadBindingHandle`, `ReadWriteBindingHandle : IReadWriteBindingHandle`;
   - `ServerChannelSource`/`ChannelChannelSource : IChannelSource`, `ChannelSourceHandle : IChannelSourceHandle`;
   - `CoreServerSession`/`NoCoreServerSession`/`WrappingCoreServerSession : ICoreServerSession` (1g), `CoreServerSessionPool : ICoreServerSessionPool`;
   - `CommandMessageBinaryEncoder`/`CompressedMessageBinaryEncoder : IMessageEncoder`, `BinaryMessageEncoderFactory : IMessageEncoderFactory`, the three formatters against `ICommandMessageSectionFormatter<T>`, `ClientBulkWriteOpsSectionFormatter : IBulkWriteModelRenderer` (1l);
   - `ICoreSessionInternal` against its 1g implementers (`CoreSession`, `NoCoreSession`, `WrappingCoreSession`).

   No CS8764–CS8769, CS8612 or CS8615.
5. **Wire-protocol semantics (transport):** no change to OP_MSG flags or sections, `moreToCome`/exhaust state, compression choice or the compressed envelope, the encoders' size limits and batch splitting, the w:0 → w:1 post-write rewrite, or `ResetStreamableStateIfConnectionChanged`.
6. **Operations semantics:** no change to session attachment (`lsid` only when acknowledged/supported, implicit-session skips), `txnNumber`/`startTransaction`/`autocommit`, causal-consistency `$clusterTime`/`readConcern`, `MessageWasProbablySent`, pinning/unpinning, `EndTransactionReadWriteBinding` rebuild, binding/handle reference counting and disposal, the session pool's expiry check and `endSessions` batching, `TransactionActivityScope`'s `Activity.Current` swap.
7. **Async/threading:** sync/async pairs annotated identically: `Execute`/`ExecuteAsync`, `SendMessageAndProcessResponse(Async)`, `AutoEncrypt/AutoDecryptFieldsIfNecessary(Async)`, `EncryptFields(Async)`/`DecryptFields(Async)`, `Command`/`CommandAsync`, every `Get*ChannelSource`/`Get*ChannelSourceAsync` overload, `GetChannel(Async)`, the session `Abort/CommitTransaction(Async)` extensions. No token, timeout, `OperationContext` or `ConfigureAwait` expression changed.
8. **Security:** annotation-only in `CommandMessageFieldEncryptor`/`Decryptor` and the CSFLE hooks (encryption still required for 4.2+, no new path skips encryption or decryption), `CompressedMessageBinaryEncoder` (no change to which messages are compressed; `__messagesNotToBeCompressed` keeps auth and user-management commands uncompressed), the SASL/hello commands routed through `CommandWireProtocol`, and the `CommandEventHelper` edit (redaction untouched). The D5/D14 hybrids hide nothing security-relevant.
9. **BSON:** `MessageEncoderSettings` encoding/`MaxDocumentSize`/`MaxSerializationDepth` reads unchanged; `Type0`/`Type1` section serializers and `ElementAppendingSerializer` usage unchanged; `RawBsonDocument` disposal in `CommandMessageDisposer` unchanged.
10. **IL/public surface:** identical except the documented artifacts, which are listed completely. **Bytes:** no BOM added, LF preserved.

## File Structure (53 files)

| Task | Files | Lines | Probe sites |
|---|---|---|---|
| T1 Wire message model and encoder contracts (+ contract-test file) | `Core/WireProtocol/CommandResponseHandling.cs` `Core/WireProtocol/CursorBatch.cs` `Core/WireProtocol/Messages/MongoDBMessage.cs` `Core/WireProtocol/Messages/CommandMessage.cs` `Core/WireProtocol/Messages/CommandMessageSection.cs` `Core/WireProtocol/Messages/RequestCommandMessage.cs` `Core/WireProtocol/Messages/ResponseCommandMessage.cs` `Core/WireProtocol/Messages/CompressedMessage.cs` `Core/WireProtocol/Messages/CommandMessageDisposer.cs` `Core/WireProtocol/Messages/Encoders/IEncodableMessage.cs` `Core/WireProtocol/Messages/Encoders/IMessageEncoder.cs` `Core/WireProtocol/Messages/Encoders/IMessageEncoderFactory.cs` `Core/WireProtocol/Messages/Encoders/IMessageEncoderPostProcessor.cs` `Core/WireProtocol/Messages/Encoders/ICommandMessageSectionFormatter.cs` `Core/WireProtocol/Messages/Encoders/MessageEncoderSettings.cs` `Core/WireProtocol/Messages/Encoders/BinaryEncoders/Opcode.cs` `Core/WireProtocol/Messages/Encoders/BinaryEncoders/OpMsgFlags.cs` (17) | 821 | 9 + 3 new consumer (D6) |
| T2 Binary encoders, section formatters and CSFLE field cryptors | `Core/WireProtocol/Messages/Encoders/BinaryEncoders/MessageBinaryEncoderBase.cs` `…/BinaryEncoders/Type0SectionFormatter.cs` `…/BinaryEncoders/Type1SectionFormatter.cs` `…/BinaryEncoders/ClientBulkWriteOpsSectionFormatter.cs` `…/BinaryEncoders/CommandMessageBinaryEncoder.cs` `…/BinaryEncoders/CompressedMessageBinaryEncoder.cs` `…/BinaryEncoders/BinaryMessageEncoderFactory.cs` `Core/WireProtocol/CommandMessageFieldEncryptor.cs` `Core/WireProtocol/CommandMessageFieldDecryptor.cs` (9) | 1,383 | 22 + 5 consumer |
| T3 Command wire protocol and channel contracts | `Core/WireProtocol/IWireProtocol.cs` `Core/WireProtocol/CommandWireProtocol.cs` `Core/Bindings/IChannel.cs` (3) | 837 | 29 + 14 consumer (+6 under D3 B) |
| T4 Channel sources and bindings | `Core/Bindings/IBinding.cs` `Core/Bindings/IChannelSource.cs` `Core/Bindings/ServerChannelSource.cs` `Core/Bindings/ChannelChannelSource.cs` `Core/Bindings/ChannelSourceHandle.cs` `Core/Bindings/ChannelReadBinding.cs` `Core/Bindings/ChannelReadWriteBinding.cs` `Core/Bindings/SingleServerReadBinding.cs` `Core/Bindings/SingleServerReadWriteBinding.cs` `Core/Bindings/ReadPreferenceBinding.cs` `Core/Bindings/WritableServerBinding.cs` `Core/Bindings/EndTransactionReadWriteBinding.cs` `Core/Bindings/ReadBindingHandle.cs` `Core/Bindings/ReadWriteBindingHandle.cs` (14) | 1,408 | 10 + 2 consumer |
| T5 Server sessions and core-session plumbing | `Core/Bindings/ICoreServerSessionPool.cs` `Core/Bindings/CoreServerSession.cs` `Core/Bindings/NoCoreServerSession.cs` `Core/Bindings/WrappingCoreServerSession.cs` `Core/Bindings/CoreServerSessionPool.cs` `Core/Bindings/ICoreSessionInternal.cs` `Core/Bindings/ICoreSessionExtensions.cs` `Core/Bindings/NonDisposingCoreSessionHandle.cs` `Core/Bindings/ReferenceCountedCoreSession.cs` `Core/Bindings/TransactionActivityScope.cs` (10) | 750 | 16 + 22 consumer |
| T6 Final reviews, then the code fix wave (**may be skipped** if no finding needs a code change) | files named by the findings | | |
| T7 Docs and verification (+ final-review triage list) | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md`, the stale sentences in `Core/AGENTS.md` and `Core/Operations/AGENTS.md` | | |

All paths are under `src/MongoDB.Driver/` (`…/BinaryEncoders/` = `Core/WireProtocol/Messages/Encoders/BinaryEncoders/`). 17 + 9 + 3 + 14 + 10 = 53 files (5,199 lines), disjoint and equal to the survey (script-verified). Probe sites: 86 in the 53 files + 43 in the 12 annotated consumers = 129.

**Guard counts (cumulative, from 1,150):**

| After | Guard |
|---|---|
| T1 | **1,167** |
| T2 | **1,176** |
| T3 | **1,179** |
| T4 | **1,193** |
| T5 | **1,203** |
| T6, T7 | **1,203** |

**Order:**
1. **T1–T5.** Each task: opus implementer → opus task reviewer + area reviewers in parallel → fix round via `SendMessage`. Amend with `--amend` while unpushed and before the next task commits; otherwise use a new commit.
   - The reviewers run on a `git archive` copy of the task's HEAD under `/private/tmp/nrt-scratch/2d-t<N>-review/`, **never building in the repo**, because the next task's implementer overlaps them in the repo. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only use). Reviewers never run a mutating git command.
2. **T6: final reviews** over `BASE_T1..HEAD_T5`, in parallel; the list is in T6. **Then, only if a finding needs a code change, one code fix wave** (one NEW commit; Important findings + chosen Minors; guard unchanged). If nothing needs code, record "no fix wave" in the ledger and skip the commit (2b precedent).
3. **T7: docs.** They describe the final code and include the triage table of every final-review finding and deferred task-review Minor.
4. **Docs check.** The opus whole-pass reviewer, `operations-reviewer` and `transport-reviewer` re-read the docs against the code.
5. **Fold the docs fixes into the T7 commit with `--amend`** (docs only). A code finding at this stage gets its own commit and a re-verify, then the docs are amended to match.

**Ledger hygiene (2a/2b/2c lesson):** save **every reviewer Minor's full text verbatim** into `progress.md` (task reviewers, area reviewers and final reviewers alike), not a paraphrase.

---

### Task 1: Wire message model and encoder contracts (+ contract-test file)

**Files:** the 17 T1 files. Create `tests/MongoDB.Driver.Tests/Core/NullableInternalBindingsWireProtocolContractTests.cs`. Consumer edit: `Core/Connections/CommandEventHelper.cs:259` (D6).

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (OP_MSG message model, compression envelope) + `bson-reviewer` (sections, `MessageEncoderSettings` encoding keys, `RawBsonDocument` disposal) + `diagnostics-reviewer` (the `CommandEventHelper` edit feeds `CommandStartedEvent`).

**Interfaces.**
- *Consumes:* 1e `DatabaseNamespace`, Bson `BsonDocument`/`RawBsonDocument`/`IBsonSerializer(<T>)`/`BsonStream`, 1g `CompressorType`, `IBatchableSource<T>` (2a, non-null), `IElementNameValidator`, 1j/1k `BulkWriteModel`/`RenderArgs<BsonDocument>`, 2a `ICompressorSource` (via encoders, T2).
- *Produces:* the sections and messages (annotated `CommandEventHelper`, `BinaryConnection`, `IConnection`, the pooled handles, `ServerChannel`; oblivious T2/T3 and 2e), `MessageEncoderSettings` (annotated `MongoClient`/`MongoCollectionImpl`/`MongoDatabase`/`IGridFSBucketExtensions`/`ChangeStreamHelper`/`GridFSBucket`/`BulkUnmixedWriteOperationBase`/`IConnection`), `CursorBatch<T>` (2e), the encoder interfaces (T2).

**Audit starting points (verify; the code wins, record Rulings):**
1. **`CommandMessageSection.cs`:** D6 (`DatabaseNamespace?`, `BsonDocument? SessionId` on both constructors and the base properties), D10 (`:69` `document!`; base `object document` guarded), D6 `IdsMap` `Dictionary<int, object?>`. `Type1CommandMessageSection<TDocument> where TDocument : class` keeps its constraint (note the generic-parameter metadata artifact). `BatchableCommandMessageSection` (`IBatchableSource<object>` guarded; `int?` limits). `Type1CommandMessageSection` `Identifier`/`DocumentSerializer`/`ElementNameValidator` guarded.
2. **`RequestCommandMessage`:** D6 `Action<IMessageEncoderPostProcessor>? PostWriteAction`. `CommandMessage`: `sections` guarded; `MayBeCompressed` casts `type0Section.Document` to `BsonDocument` (non-null by the base guard; no `!` expected). `ResponseCommandMessage`/`MongoDBMessage`: directive only.
3. **`CompressedMessage`:** D6 `BsonStream? originalMessageStream`/`OriginalMessageStream`; `originalMessage` guarded.
4. **`CommandMessageDisposer`:** D6 `CommandMessage? message` and field.
5. **`MessageEncoderSettings`:** D7 (values `object?`; `GetOrDefault<T>` one `!` or a `!`-free shape; record the probe). `MessageEncoderSettingsName`: constants only.
6. **`CursorBatch<TDocument>`:** D6 `BsonDocument? postBatchResumeToken`; `documents` guarded.
7. **`CommandEventHelper.cs:259`** (consumer): D6, one real `!`; confirm with the 2b/2c contract classes still passing.

**Review focus (in addition to the header):** D6/D7/D10 shapes; the `CommandEventHelper` edit is annotation-only and its invariant holds for every request-message creator; no change to section kinds, the compression exclusion list or disposal.

- [ ] **Step 1:** `git branch --show-current` is `CSHARP-0000`; record `BASE=$(git rev-parse HEAD)` (expect `2462dd4beb` or a later docs-free HEAD); confirm the scratch scripts exist; guard 1150.
- [ ] **Step 2 (RED):** create the contract-test file (banner, gating, helpers copied from the 2c file), then add pins (state **and** behavior).
  - **Sweep:** the 17 files' types with `BindingFlags.Public | NonPublic | Instance | Static | DeclaredOnly`, compiler-generated members excluded, an allow-list of the `?` positions and a count. Expected `?`: `Type0CommandMessageSection` constructor `databaseNamespace`/`sessionId` (both classes), `DatabaseNamespace`, `SessionId`; `RequestCommandMessage.PostWriteAction`; `CompressedMessage` constructor `originalMessageStream` and `OriginalMessageStream`; `CommandMessageDisposer` constructor `message` (and field); `CursorBatch` constructor `postBatchResumeToken`, `PostBatchResumeToken` (and field); `IdsMap` value type argument (nested state); `MessageEncoderSettings` enumerator/dictionary value type arguments. Adjust to the code.
  - **Raw flags:** `Type0CommandMessageSection<TDocument>.Document`, `CursorBatch<TDocument>.Documents` element, `GetOrDefault<T>` return stay bare.
  - **Behavior (server-free):**
    - `new Type0CommandMessageSection<BsonDocument>(new BsonDocument("ping", 1), BsonDocumentSerializer.Instance)` has null `DatabaseNamespace` and `SessionId`; a null document throws `ArgumentNullException`;
    - a `RequestCommandMessage` with one type-0 section has a null `PostWriteAction`;
    - `new CompressedMessage(message, null, CompressorType.Zlib).OriginalMessageStream` is null;
    - `new CursorBatch<BsonDocument>(0, new List<BsonDocument>()).PostBatchResumeToken` is null;
    - `default(CommandMessageDisposer).Dispose()` does not throw;
    - `new MessageEncoderSettings().GetOrDefault<IBinaryCommandFieldEncryptor?>(MessageEncoderSettingsName.BinaryDocumentFieldEncryptor, null)` is null; after `Add<object?>("k", null)`, `GetOrDefault<object?>("k", "d")` is null and `Clone()` preserves the entry.
  - **Run** `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInternalBindingsWireProtocolContractTests"`: the state assertions FAIL and the behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate; edit `CommandEventHelper.cs:259`; append decision-log rows (from 359).
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract classes: the new one, plus 2b and 2c). Expected: zero warnings; the only consumer edit is `CommandEventHelper.cs:259`; contract tests pass on all three TFMs; public surface unchanged; guard **1167**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/WireProtocol message model and encoder contracts for nullable reference types`.

---

### Task 2: Binary encoders, section formatters and CSFLE field cryptors

**Files:** the 9 T2 files.

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (encoders, compression, size limits) + `bson-reviewer` (binary readers/writers, section formatters, `ClientBulkWriteOpsSectionFormatter` rendering) + `security-reviewer` (compression envelope, CSFLE field encryption/decryption) + `encryption-reviewer` (`CommandMessageFieldEncryptor`/`Decryptor`, the auto-encrypt hooks in the command pipeline) + `async-reviewer` (`EncryptFieldsAsync`/`DecryptFieldsAsync`).

**Interfaces.**
- *Consumes:* Task 1 (messages, sections, `MessageEncoderSettings`, encoder interfaces, `Opcode`, `OpMsgFlags`), 1g `IBinaryCommandFieldEncryptor`/`IBinaryDocumentFieldDecryptor`, 2a `ICompressorSource`/`ICompressor`/`StreamExtensionMethods`/`Utf8Encodings`, Bson binary IO (annotated), 1l `IBulkWriteModelRenderer`, 1j bulk-write models (nullable `Hint`/`Collation`/`Sort`/`ArrayFilters`), 1k `ArrayFilterDefinition.Render(IBsonSerializer?, …)`, 1l `BsonSerializerExtensions.SetDocumentIdIfMissing(…, object? container, …)`.
- *Produces:* the encoders and factory (annotated `BinaryConnection`, `CommandEventHelper`; oblivious T3), the formatters (`CommandMessageBinaryEncoder` only), the field cryptors (T3 `CommandWireProtocol`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **D8** on `MessageBinaryEncoderBase`, `CommandMessageBinaryEncoder`, `CompressedMessageBinaryEncoder`, `BinaryMessageEncoderFactory`; `MessageBinaryEncoderBase.cs:54` `GetOrDefault<IBinaryCommandFieldEncryptor?>` (D7); the `_compressorSource!` (D8) wording after checking every null-source creator.
2. **`CompressedMessageBinaryEncoder`:** `compressorSource` guarded (non-null); `WriteMessage` `OriginalMessageStream!` (D6, real); `ReadMessage` creates the null-stream message.
3. **`CommandMessageBinaryEncoder`:** `ReadMessage`/`WriteMessage` non-null; `request.PostWriteAction?.Invoke` already null-safe; `ReadSection`/`ReadType0Section`/`ReadType1Section` non-null; the private `PostProcessor` fields non-null; `EnsureExactlyOneType0SectionIsPresent` etc. directive only. Expect no `!`.
4. **`ClientBulkWriteOpsSectionFormatter`:** D9 (P3 on the four `Write*` helpers; nullable fields; about 10 `!` counted by removal; no pragma unless the user's alternative is chosen); D6 `_idsMap` value type; `maxSize` `long?`.
5. **`Type0SectionFormatter`/`Type1SectionFormatter`:** directive only expected.
6. **`CommandMessageFieldEncryptor`:** constructor `MessageEncoderSettings messageEncoderSettings` non-null (an encryptor exists only with settings; T3 adds the 2 real `!` at the call sites) or the alternative (`?` plus one `!` at `Clone()`): record the chosen shape; `compressorSource: null` clean after D8. **`CommandMessageFieldDecryptor`:** directive only expected.

**Review focus (in addition to the header):** D8/D9 with counts; `BinaryConnection.cs:717/873/959` and `CommandEventHelper.cs:116` clean with no edit; no change to compression, size limits, batch splitting, the W0→W1 post-processor or CSFLE byte handling; async twins identical.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 9 files' types (`PostProcessor` through `NonPublic`), with an allow-list (D8 parameters and fields, D9 parameters and fields) and a count.
  - **Interface parity:** `CommandMessageBinaryEncoder`/`CompressedMessageBinaryEncoder : IMessageEncoder`, `BinaryMessageEncoderFactory : IMessageEncoderFactory`, the three formatters `: ICommandMessageSectionFormatter<…>`, `ClientBulkWriteOpsSectionFormatter : IBulkWriteModelRenderer`, `PostProcessor : IMessageEncoderPostProcessor`.
  - **Behavior (server-free, in-memory streams):**
    - a `RequestCommandMessage` written by `new BinaryMessageEncoderFactory(stream, null).GetCommandMessageEncoder()` and read back by a second command encoder over the same bytes round-trips its type-0 document;
    - `new BinaryMessageEncoderFactory(stream, null).GetCompressedMessageEncoder()` throws `ArgumentNullException` (pins the D8 exception half);
    - `new ClientBulkWriteOpsSectionFormatter(null)` constructs and `Dispose()` twice does not throw;
    - `CommandMessageFieldDecryptor` over a Moq `IBinaryDocumentFieldDecryptor` that returns fixed bytes yields a response whose single type-0 document is those bytes.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `CommandMessageBinaryEncoderTests`, `BinaryMessageEncoderFactoryTests`, `MessageBinaryEncoderBaseTests`, `CompressedMessageTests`, the client bulk write tests). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1176**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/WireProtocol binary encoders, section formatters and field cryptors for nullable reference types`.

---

### Task 3: Command wire protocol and channel contracts

**Files:** the 3 T3 files. Consumer edits under D3 (B) only: `Core/Servers/ServerChannel.cs` (return types), `Core/Connections/HelloHelper.cs:96/115`, `Core/Connections/ConnectionInitializer.cs:73/111` (and the 2c contract file if it pins the `ServerChannel` return).

**Per-task review (parallel):** opus task reviewer + `transport-reviewer` (OP_MSG, `moreToCome`/exhaust, handshake through `CommandWireProtocol`) + `operations-reviewer` (session attachment, transactions, recovery token, pinning, `IChannel`) + `security-reviewer` (CSFLE hooks, SASL/hello commands, `ExceptionMapper`) + `encryption-reviewer` (`AutoEncrypt/AutoDecryptFieldsIfNecessary(Async)`) + `async-reviewer` (every async twin).

**Interfaces.**
- *Consumes:* Tasks 1–2, 2c `IConnection` (`ConnectionDescription? Description`, `MessageEncoderSettings?` on send/receive), 1g `ICoreSession` (`[MemberNotNullWhen]` on `IsInTransaction`, nullable `Id`/`ClusterTime`/`CurrentTransaction`), 2c `IClusterClock` (`BsonDocument? ClusterTime`, `GreaterClusterTime(BsonDocument?, BsonDocument?)`), 1e `ServerApi`, `ReadPreference`, `MongoCommandException.Result` (`BsonDocument?`), 2a `ExceptionMapper` (`Exception?`), the annotated `TransactionHelper`, the oblivious `ReadConcernHelper`/`RetryabilityHelper`/`QueryHelper` (2e).
- *Produces:* `CommandWireProtocol<T>` (annotated `HelloHelper`, `ConnectionInitializer`, `ServerMonitor`, `ServerChannel`; oblivious `SaslAuthenticator`, `MongoDBX509Authenticator`), `IWireProtocol<T>`, `IChannel`/`IChannelHandle` (annotated `ServerChannel`, `IServer`, `Server`, `SelectedServer`, `CoreTransaction`, `ChannelPinningHelper`, `BulkUnmixedWriteOperationBase`; T4/T5; oblivious 2e).

**Audit starting points (verify; the code wins, record Rulings):**
1. **D4** on the three constructors and fields; `:135/:136` `GetOrDefault<…?>` (D7).
2. **D2:** the four private helpers take `ConnectionDescription?`; the `!` at `:272/:290/:345` (verify each wording against every constructor caller); `ReadConcernHelper` note for 2e.
3. **D3:** option B shapes on `IWireProtocol<T>`, `CommandWireProtocol<T>` and `IChannel`, the `ServerChannel` copy, and the 4 consumer `!` (or option A's 2 hybrid `default!`): record the chosen option and the measured counts.
4. **D5:** `:464` real, `:522` hybrid; `ExceptionMapper` locals clean.
5. **`:439`** `sessionId` into `Type0CommandMessageSection<BsonDocument>(…, BsonDocument? sessionId, …)` clean after T1. `MessageWasProbablySent(RequestCommandMessage message)` non-null (called only inside `if (message != null)`). `ProcessResponse(ConnectionId, ResponseCommandMessage)` non-null; `ShouldAddTransientTransactionError`, `ThrowIfRemainingTimeoutLessThenRoundTripTime`, `SaveResponseInfo`, `WrapNotSupportedRetryableWriteException` directive only. `IsSessionAcknowledged` `TryGetValue` local narrows inside the `if`.
6. **The 2d `CommandWireProtocol.cs:389/707` `IsInTransaction` narrowings** (1g note): clean, no `!`.
7. **`IChannel`:** D1 (+ D3). `IWireProtocol` (non-generic): no implementer; directive only.

**Review focus (in addition to the header):** D1–D5 with counts; `ServerChannel`, `HelloHelper` and `ConnectionInitializer` clean (edited only under D3 B, annotation-only); `ServerMonitor` clean with no edit; the handshake-null path really reaches `CreateType0Section` with a null description and is unchanged; session attachment, recovery token, encryption and exhaust/`moreToCome` unchanged.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 3 files' types, with an allow-list (D1 parameters; D4 constructor parameters and fields; D2 private helper parameters; `message` parameters of the two private send helpers; D3 results by raw flag) and a count.
  - **Interface parity:** `CommandWireProtocol<BsonDocument> : IWireProtocol<BsonDocument>`, `ServerChannel : IChannelHandle` (and `: IChannel`).
  - **Behavior (server-free; Moq `IConnection` with a null `Description`):**
    - `new CommandWireProtocol<BsonDocument>(DatabaseNamespace.Admin, new BsonDocument("ping", 1), false, BsonDocumentSerializer.Instance, null, null).Execute(context, connection)` sends one message (captured) and returns the `{ ok: 1 }` reply from a hand-built `ResponseCommandMessage` (pins D2's handshake-null path and D4's null settings/API);
    - the same protocol with `CommandResponseHandling.NoResponseExpected` (middle constructor) returns null without calling `ReceiveMessage` (pins D3);
    - the captured request's type-0 section has `DatabaseNamespace == DatabaseNamespace.Admin` and a null `SessionId` (no session with `NoCoreSession`).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, edit the consumers (D3), log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one and the 2c one; baseline diff including `CommandWriteProtocolTests`, `ServerChannelTests`, `HelloHelperTests`, `ConnectionInitializerTests`, `ServerMonitorTests`). Expected: zero warnings; consumers edited only per D3; contract tests pass on all three TFMs; public surface unchanged; guard **1179**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/WireProtocol command wire protocol and the IChannel contracts for nullable reference types`.

---

### Task 4: Channel sources and bindings

**Files:** the 14 T4 files. Consumer edit: `Core/ChannelPinningHelper.cs:37/61` (D12).

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (bindings, pinning, `EndTransactionReadWriteBinding`, retryable-context consumers) + `async-reviewer` (every `Get*ChannelSourceAsync`, `GetChannelAsync`).

**Interfaces.**
- *Consumes:* Task 3 (`IChannelHandle`), 2c `IServer`/`IClusterInternal`/`IClusterExtensions` (`deprioritizedServers?`, `GetPinnedServerIfValid` `IServer?`), the selectors (`WritableServerSelector(IMayUseSecondaryCriteria?)`, `ReadPreferenceServerSelector`, `EndPointServerSelector`, `DeprioritizedServersServerSelector`), 2a `ReferenceCounted<T>`, 2a `OperationContext.Session` (non-null), the annotated `ChannelPinningHelper`, 1g `CoreTransaction` (`PinnedServer`/`PinnedChannel` nullable).
- *Produces:* `IBinding` family (annotated `CoreSession`, `ChannelPinningHelper`, `OperationExecutor`, `Feature`, GridFS, `BulkUnmixedWriteOperationBase`; oblivious 2e), `IChannelSource` family (annotated `ChannelPinningHelper`; oblivious `AsyncCursor` etc.), `IMayUseSecondaryCriteria` (annotated `WritableServerSelector`; oblivious `AggregateToCollectionOperation`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **D11** on `IBinding.cs` and every implementer (`deprioritizedServers?`); `mayUseSecondary` non-null; `IMayUseSecondaryCriteria` non-null members.
2. **D12:** `ChannelReadWriteBinding` guarded; 2 real `!` in `ChannelPinningHelper` with the writer list verified.
3. **D13:** `EndTransactionReadWriteBinding` nullable field + `[MemberNotNull]`; `RebuildInnerBinding` assigns null; `Dispose` uses `?.`.
4. **`WritableServerBinding`:** the 6 null `deprioritizedServers` clear with D11; `IsSessionPinnedToServer` narrows through `[MemberNotNullWhen]` (no `!`); `CreateServerChannelSource(IServer)` non-null.
5. **`ReadPreferenceBinding`/`SingleServerReadBinding`/`SingleServerReadWriteBinding`/`ChannelReadBinding`/`ChannelChannelSource`/`ServerChannelSource`/`ChannelSourceHandle`/`ReadBindingHandle`/`ReadWriteBindingHandle`:** guarded constructors (non-null), non-null results; the handles' `ReferenceCounted<T>` reads directive only.

**Review focus (in addition to the header):** D11–D13; pinning and reference counting unchanged; `WritableServerSelector.cs:80/81` needs no `!`; `ChannelPinningHelper`'s invariant holds on every path.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 14 files' types, with an allow-list (`deprioritizedServers` on 6 interface overloads × every implementer; `_innerBinding`) and a count. **Flow attribute:** `MemberNotNullAttribute("_innerBinding")` on `EnsureInnerBinding`.
  - **Interface parity:** every binding against its interfaces, the handles, the channel sources.
  - **Behavior (server-free; Moq `IClusterInternal`/`IServer`/`IChannelHandle`; everything disposed):**
    - `new ChannelReadWriteBinding(null, channel)` throws `ArgumentNullException` (D12 guard);
    - `new ReadPreferenceBinding(cluster, ReadPreference.Secondary).ReadPreference` is `Secondary`; `new WritableServerBinding(cluster).ReadPreference` is `Primary`;
    - `new EndTransactionReadWriteBinding(cluster)`: `RebuildInnerBinding()` before any use and `Dispose()` twice do not throw;
    - `new ChannelReadWriteBinding(server, channel).GetReadChannelSource(context, null)` returns a source whose `Server` is `server` (no network: the channel is a Moq handle whose `Fork` returns itself).
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, edit `ChannelPinningHelper`, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including the `Core.Bindings` binding/handle tests and `WritableServerBindingTests`). Expected: zero warnings; the only consumer edit is `ChannelPinningHelper.cs:37/61`; contract tests pass on all three TFMs; public surface unchanged; guard **1193**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Bindings channel sources, bindings and binding handles for nullable reference types`.

---

### Task 5: Server sessions and core-session plumbing

**Files:** the 10 T5 files.

**Per-task review (parallel):** opus task reviewer + `operations-reviewer` (server-session pool, session handles, transactions) + `diagnostics-reviewer` (`TransactionActivityScope`'s `Activity.Current`, the pool's logging) + `async-reviewer` (`Abort/CommitTransactionAsync` extensions).

**Interfaces.**
- *Consumes:* Task 3 (`IChannel.Command`), 1g `ICoreServerSession`/`ICoreSession`/`ICoreSessionHandle`/`WrappingCoreSession`/`CoreTransaction` (`Activity? TransactionActivity`), 1l `AbortTransactionOptions`/`CommitTransactionOptions`, 1e `TransactionOptions`, 2c `IServer.GetChannel`, `ICluster.Description` (1g), M.E.Logging (oblivious).
- *Produces:* `CoreServerSessionPool`/`ICoreServerSessionPool` (annotated `Cluster`, `LoadBalancedCluster`, `CoreSession`), the server sessions (annotated `NoCoreSession`, `ServerSession`), `ICoreSessionInternal`/`ICoreSessionExtensions` (annotated `CoreSession`, `WrappingCoreSession`, `NoCoreSession`, `ClientSessionHandle`), `NonDisposingCoreSessionHandle`/`ReferenceCountedCoreSession` (annotated `CoreSession`, `CoreSessionHandle`), `TransactionActivityScope` (annotated `CoreSession`, `OperationExecutor`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **D14** (`ICoreSessionInternal`, `ICoreSessionExtensions`, the 4 hybrid `!`, `TransactionActivityScope`).
2. **D15** (server-session `Id` shapes; pool logger; `session` local; `s.Id!`).
3. **`ReleaseOnDisposeCoreServerSession`:** `pool` guarded; `Wrapped` non-null.
4. **`NonDisposingCoreSessionHandle`/`ReferenceCountedCoreSession`:** override shapes copy `WrappingCoreSession` (1g); directive only expected.
5. **`CoreServerSession`:** `LastUsedAt` `DateTime?`; `Id` per D15.

**Review focus (in addition to the header):** D14/D15; every consumer in the table clean with no edit (`CoreSession`, `WrappingCoreSession`, `ClientSessionHandle`, `OperationExecutor`, `Cluster`, `LoadBalancedCluster`, `ServerSession`, `NoCoreSession`, `CoreSessionHandle`); pool expiry and `endSessions` unchanged; the hybrid wording matches the 1g pre-existing issue.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 10 files' types (`ReleaseOnDisposeCoreServerSession` nested), with an allow-list (D14 parameters and `CreateIfNeeded` parameter/return, `_originalActivity`; D15 `Id` returns, pool `logger` parameter and field) and a count.
  - **Interface parity:** the server sessions `: ICoreServerSession`, `CoreServerSessionPool : ICoreServerSessionPool`, `CoreSession`/`NoCoreSession`/`WrappingCoreSession : ICoreSessionInternal` (through the explicit implementations).
  - **Behavior (server-free; Moq `ICluster` with a `ClusterDescription`; `Activity.Current` restored):**
    - `TransactionActivityScope.CreateIfNeeded(null)` is null;
    - `new NoCoreServerSession().Id` is null; `new CoreServerSession().Id` is non-null;
    - `new CoreServerSessionPool(cluster, null)`: `AcquireSession()` returns a session with a non-null `Id`, disposing it returns it to the pool, and a second `AcquireSession()` reuses it (when not about to expire);
    - `ICoreSessionExtensions.AbortTransaction(session, null)` on a Moq `ICoreSession` calls `session.AbortTransaction(token)` exactly once.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff including `CoreServerSessionPoolTests`, `CoreServerSessionTests`, `WrappingCoreServerSessionTests`, `NoCoreServerSessionTests`, `NonDisposingCoreSessionHandleTests`, `ReferenceCountedCoreSessionTests`, `CoreSessionTests`, `ClientSessionHandleTests`, the sessions/transactions runners). Expected: zero warnings with no consumer edited; contract tests pass on all three TFMs; public surface unchanged; guard **1203**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Core/Bindings server sessions, session pool and core-session plumbing for nullable reference types`.

---

### Task 6: Final reviews, then the code fix wave (before the docs; may be skipped)

**Run the final reviews first.** They run in parallel, each on its own `git archive` copy under `/private/tmp/nrt-scratch/2d-final-<reviewer>/`, over `BASE_T1..HEAD_T5`, and never run a mutating git command:
- **opus whole-pass reviewer:** IL base vs head on net10.0 + net472 for `MongoDB.Driver.dll` with the header-keeping normalizer, and the **complete** artifact list (counts per kind and per TFM, every `.interfaceimpl` carrier named, the `MessageEncoderSettings` interfaceimpl flag, the flow attributes, and the informational `.param` +/- per TFM including the `SetStateMachine` swap); the strip-annotation diff; every `!` by removal on four TFMs; cross-task consistency of D1–D16 and of the directive-only claims; the reverse-dependency table re-checked; the deferred task-review Minors triaged;
- **`operations-reviewer`:** all 25 Bindings files, `CommandWireProtocol` session/transaction attachment, `IChannel`, `ChannelPinningHelper`, the D3/D11/D12/D14/D15 rulings and the 2e notes;
- **`transport-reviewer`:** all 28 WireProtocol files (OP_MSG, compression, encoders, `moreToCome`), the handshake path (D2) and the 2c consumer edits;
- **`security-reviewer`:** CSFLE cryptors and hooks, compression envelope and exclusion list, the SASL/hello commands through `CommandWireProtocol`, the `CommandEventHelper` edit, the D5/D14 hybrids;
- **`bson-reviewer`:** the encoders, section formatters, `MessageEncoderSettings` (D7) and `Type0`/`Type1` sections (D10);
- **`encryption-reviewer`:** `CommandMessageFieldEncryptor`/`Decryptor` and the auto-encrypt/decrypt hooks;
- **`diagnostics-reviewer`:** `TransactionActivityScope`, the pool's logging, the `CommandEventHelper` edit;
- **`async-reviewer`:** every async twin in the 53 files and the consumer edits; nothing changed;
- **`api-stability-reviewer`:** the public surface dump of `MongoDB.Driver.dll` filtered of nullable attributes (expected identical); confirm that no type among the 53 is reachable as public.

Write `final-review.md` in the ledger folder with **every finding's full text**.

**Then, only if a finding needs a code change,** one opus (or sonnet) implementer applies every Important finding and the chosen Minors, annotation-only, in **one new commit** `CSHARP-0000: Address Pass 2d review feedback (…)`. Contract tests are updated with each change, the Standard task procedure runs, and the guard stays at **1203**. **If nothing needs a code change, record that in the ledger and skip the commit** (2b precedent).

---

### Task 7: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` ("Nullable annotations"):
- **Intro sentence:** the sentence that lists the covered sub-passes gains Pass 2d.
- **Status paragraph** after the Pass 2c one:
  - the 53 internal files in their groups, the total 1,203, and that `Core/Bindings` and `Core/WireProtocol` are fully annotated;
  - about 693 Driver files left oblivious (746 minus the 53);
  - the annotated consumers touched (expected: `CommandEventHelper.cs`, `ChannelPinningHelper.cs`, and under D3 B `ServerChannel.cs`, `HelloHelper.cs`, `ConnectionInitializer.cs`);
  - IL identical except the documented artifacts; public surface unchanged;
  - the contract-test file and its fact count (966 before the pass).
- **Pass 2d decisions:**
  - D1–D16 with counts and file:line, marking **code vs plan** deviations;
  - every `!` with its TFMs, in a table like 2c's;
  - the flow attributes;
  - the directive-only list;
  - the **complete IL artifact list** (every kind, counts per TFM, every `.interfaceimpl` carrier, the informational `.param` counts), from the whole-pass review.
- **Signature-level changes for the 4.0 release notes (Pass 2d):** one sentence, "None: every 2d type is internal (InternalsVisibleTo does not make anything public)".
- **The "for the user's end-of-pass review" list:** D1–D16 with revert recipes, all consumer-invisible.
- **Notes for later sub-passes** (new, each verified by grep at the 2d head):
  - **2e:** `IChannel.Command` results (D3) at `CommandOperationBase`, `AsyncCursor`, `RetryableWriteCommandOperationBase` (and the w:0 null into the batch results);
  - **2e:** `ReadConcernHelper` receives `ConnectionDescription?` (D2);
  - **2e:** `RetryableReadContext`/`RetryableWriteContext` pass `deprioritizedServers` (now `?`); `AggregateToCollectionOperation.MayUseSecondary` and `IMayUseSecondaryCriteria.ReadPreference` (D11);
  - **2e:** `ClientBulkWriteOperation` creates the `Dictionary<int, object?>` `IdsMap` (D6); `RetryableWriteCommandOperationBase.GetPostWriteAction` returns null into `Action<…>?`; `CursorBatchDeserializationHelper` `GetOrDefault`;
  - **2e:** `BulkWriteOperationResultConverter.cs:35/38` `ExceptionMapper` (the remaining half);
  - **2f:** `SaslAuthenticator.cs:114/180` and `MongoDBX509Authenticator.cs:60/81` call `CommandWireProtocol` (`TResult?` under D3 B; null settings/API are fine);
  - anything the tasks report.
- **Mark DONE** the carried notes in the carry-forward table (the 2c 2d-list, the 1g sessions items, the 1l session-plumbing and formatter notes, the 2a `ExceptionMapper` 2d half, the 1g "unannotated implementers" sessions half), and fix stale current-state sentences that call `Core/Bindings`/`Core/WireProtocol` internals oblivious. Leave historical per-pass statements, adding "now annotated in Pass 2d" pointers where a reader could be misled.
- **Pre-existing issues found (not fixed):** anything the tasks report. Plan-time candidates to confirm or drop:
  - `ICoreSessionExtensions` NRE for a `NoCoreSession` with explicit options (already listed in 1g; D14 keeps it);
  - `CommandWireProtocol.cs:522` NRE if a server returns `recoveryToken` outside a transaction (D5; confirm reachability before listing);
  - `ClientBulkWriteOpsSectionFormatter` use after `Dispose` NREs (D9; low).
- **Stale area-doc fixes** (plan-premise doubt 4): `src/MongoDB.Driver/Core/AGENTS.md` §5 `WireProtocolMessageEncoders/` → `WireProtocol/Messages/Encoders/` (`:173/:206`); `src/MongoDB.Driver/Core/Operations/AGENTS.md` `:49` (bindings do not hold a session) and `:118` (`OperationContext` carries the session as `Session`). One sentence each, factual only.

Root `AGENTS.md` progress sentence: 1,203 annotated; Pass 2d done (`Core/Bindings`, `Core/WireProtocol`); next is 2e (`Core/Operations`, in two halves). The handoff (`.superpowers/HANDOFF-nullable-reference-types.md`) and the Pass 2 roadmap (including the `ClientBulkWriteOpsSectionFormatter` row correction) are updated by the controller and stay uncommitted.

**Final-review triage list.** The docs task works from it; fill it in from `final-review.md` and `progress.md`. It is a table with one row per final-review finding and per deferred task-review Minor: id, source (reviewer + task), **full text**, and disposition (`T6 fix wave` (commit sha) / `T7 docs` (section) / `dropped` (reason) / `pre-existing` / `note for 2e/2f`). Every row must be resolved before Step 3; the docs check after T7 re-verifies the table against the final code.

- [ ] **Step 1:** write the docs from the task reports, `final-review.md`, the fix-wave report (if any) and the ledger. Every claim must be traceable; verify counts and file:line references by grep against the final code.
- [ ] **Step 2:** full verification: solution build (0 warnings); every Driver contract class (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net6.0/net8.0/net10.0 (expect 966 + the 2d facts); the 2d baseline diff; guard (1203); license; format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Pass 2d nullable decisions`.

**Docs check** (parallel, after Task 7): the opus whole-pass reviewer (docs spot-check against the code, the triage table, counts and file:line, the complete IL artifact list), `operations-reviewer` (the Bindings docs and the `Core/Operations/AGENTS.md` fixes) and `transport-reviewer` (the WireProtocol docs and the `Core/AGENTS.md` fix). Fold docs-only fixes into the Task 7 commit with `git commit --amend` (re-run guard, license and format). A code finding at this stage gets its own commit, a re-verify and an amended docs commit that matches. Then ledger the pass complete (HEAD, 1,203) and update the handoff (controller).

## Known pitfalls (from 2a–2c and this survey)

- **zsh:** `--include=*.cs` globs break, and a `$F` holding a file list is not word-split (`File name too long`). Run such commands under `bash -c`. Start every command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`, because cwd drifts.
- **Concurrency: use `git archive` copies, and never mutate git state.** Reviewers, and any probe or base build that runs while the next task's implementer works in the repo, build only in `git archive` copies under `/private/tmp/nrt-scratch/<task>-review/`, never in the repo. A copy has no `.git`, so SourceLink/gpg warnings are noise; the real check is 0 CS/CA/IDE warnings. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only). No reviewer or concurrent agent runs `git checkout`/`switch`/`reset`/`stash`/`restore`/`clean`/`commit`/`rebase`/`worktree`; implementers make their `BASE` clones with `git archive`.
- **Save each reviewer Minor's full text into `progress.md`** (task and final reviews, opus and area reviewers alike), not a paraphrase.
- **The IL normalizer must KEEP the `.interfaceimpl` and `.param constraint` lines**, and every report (and then the docs) lists the **complete** artifact set: flow attributes, every carrier, and the informational `.param` +/- counts per TFM (the 2c T1/T2 reports omitted them and the whole-pass review had to reconstruct them). D7 makes one carrier carry a real type-argument flag; list it separately.
- **net472 `string.IsNullOrEmpty` does not narrow** (row 54). None of the 53 files uses it today; any new dependence gets a real-invariant `!`, not a flow rewrite.
- **`x!` does not narrow `x` when it is an argument or an extension-method receiver** (2c `BinaryConnection.cs:385/417`, `ClusterFactory.cs:91`): put the `!` on the first member access (`x!.Member`) or on a local's initializer where IL-identical, or expect a `!` per use. Relevant to `_serializerRegistry` (D9, passed as an argument at `:241`) and `PinnedServer` (D12, an argument).
- **An earlier `?.` makes later reads warn:** `CommandWireProtocol.cs:335` (`connectionDescription?.HelloResult`) is why `:345` warns; `ClientBulkWriteOpsSectionFormatter.Dispose`'s `?.` does not affect other methods (fields are not narrowed across methods).
- **Prefer no pragma.** 2c's second nullable pragma was flagged for the user; D9's alternative would be a third. Probe and record the `!` count instead.
- **`Try*` inputs take `[NotNullWhen(true)]`** (BCL precedent; none expected in 2d).
- **Third-party nullability:** M.E.Logging.Abstractions 2.0.0 is oblivious everywhere (the pool's `ILogger<…>`: no `!`, no parity fix); `Activity.Current` is `Activity?`; `ConcurrentStack.TryPop`/`Dictionary.TryGetValue` `out` values are `[MaybeNullWhen(false)]` on net6.0+ only (2 of the 129 sites), so record the TFMs each `!` serves.
- **Generic results:** reflection reports bare `TResult`/`TCommandResult`/`TDocument` positions as Unknown; pin them with the raw `NullableAttribute` flag (D3, D10). `Task<TResult?>` on an unconstrained type parameter is legal in this internal code (LangVersion 14).
- **Contract tests:** reflection sweeps with counts; behavior pins never open a socket, select a server on a real cluster, or leave `Activity.Current` changed.
- **`rm` is denied** (use fresh dirs only), and `/private/tmp/nrt-scratch` is wiped on reboot: recreate the probes from this plan's recipe (`probe/` directive only, `probe2/` with the D1/D2/D4/D6/D7/D8/D11/D14/D15 shapes, then D3 B on top, `bucket.py`/`bucket2.py`).
- **Never pipe `dotnet format … --verify-no-changes` through `tail`**: it hides the exit code.
