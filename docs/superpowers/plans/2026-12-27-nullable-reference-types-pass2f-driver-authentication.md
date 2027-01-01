# Nullable Reference Types — Pass 2f (Driver `Authentication`) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `#nullable enable` to the **73** still-oblivious `.cs` files of `src/MongoDB.Driver/Authentication` and annotate them. The roadmap (`docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2-roadmap.md`, row 2f) said about 96 files and the handoff §19 said "Gssapi 33, Oidc 12, ScramSha 8, External 7, Plain 2 + root 17". The survey at `a6c0b2656b` (guard 1,286) finds **82** `.cs` files under `Authentication`, **9** of them already annotated in 1g (`ISaslMechanism`, `ISaslMechanismRegistry`, `ISaslStep`, `SaslContext`, `SaslConversation`, `GssapiException`, `Oidc/IOidcCallback`, `Gssapi/Libgssapi/LibgssapiException`, `Gssapi/Sspi/Win32Exception`), so **73 files, 6,745 lines**: root 11, `ScramSha` 8, `Plain` 2, `External` 7, `Oidc` 12, `Gssapi` 33 (6 top-level, `Libgssapi` 10, `Sspi` 17). `Properties/AssemblyInfo.cs` is not under `Authentication` and stays for Pass 3. **Every one of the 73 declares only internal types**: 84 internal type declarations and 2 private nested ones (`AzureAuthenticationCredentialsProvider.AzureHttpClientHelper`, `GcpAuthenticationCredentialsProvider.GcpHttpClientHelper`); the strict public/protected type regex finds nothing. In particular **`IAuthenticator` and `IAuthenticatorFactory` are `internal` and still oblivious** (the dispatch premise "public `IAuthenticator?`/`IAuthenticatorFactory?` annotated in 1g/1i" refers to their annotated *consumer positions*: `ConnectionInitializerContext.Authenticator`, `ConnectionSettings.AuthenticatorFactory`, `ConnectionSettings.WithInternal(Optional<IAuthenticatorFactory?>)`, `HelloHelper.CustomizeCommand(…, IAuthenticator?)`). So 2f changes no public signature, there is no release-note list, and the `api-stability-reviewer` only confirms that the public surface of `MongoDB.Driver.dll` is unchanged. The guard goes from **1,286 to 1,359**. Afterwards `Authentication` is fully annotated, and the only unannotated `src/MongoDB.Driver` files are the 536 in `Linq/Linq3Implementation` plus `Properties/AssemblyInfo.cs` (Pass 3); 2g is next.

**Architecture:** The same per-file opt-in as Passes 0–2e, inside `MongoDB.Driver.csproj`:
- four TFMs, `TreatWarningsAsErrors` and `LangVersion 14`;
- `src/MongoDB.Shared/NullableAttributes.cs` is visible through `InternalsVisibleTo` from `MongoDB.Bson`, so internal and private members may carry flow attributes on net472 (the AWS project needed its own polyfill link in 1p, A1; the Driver does not).

**Security-critical code: behavior must be byte-identical.** This pass touches the credential, SASL, Kerberos/SSPI and OIDC token code. The rule "annotation-only, IL identical except documented artifacts" is therefore restated as a hard requirement that **every reviewer must confirm explicitly** (task reviewers, `auth-reviewer` and `security-reviewer` in every task, and the final reviews):
- **SASL conversation payloads are byte-identical:** `saslStart`/`saslContinue` command shapes (`mechanism`, `payload`, `conversationId`, `options.skipEmptyExchange`, `db`), the `speculativeAuthenticate` document, the X.509 `authenticate` command (conditional `user`), the PLAIN `\0user\0password` payload, the OIDC `{ jwt: … }` payload, the GSSAPI security-layer bytes (`0x1 0x0 0x0 0x0` + authorization id);
- **SCRAM:** nonce generation (`IRandom.GenerateString(20, legalCharacters)`), username escaping (`=3D`, `=2C`), `gs2Header`, channel binding, `Hi` (PBKDF2 / `Rfc2898DeriveBytes`, the `#if NET6_0_OR_GREATER` branches), the SHA-1 `MongoPasswordDigest` (MD5) pre-hash, `ClientKey`/`ServerKey`/`StoredKey`/`ClientProof`/`ServerSignature`, the `ScramCache` key (SASLprepped `SecureString`, salt, iteration count) and the **constant-time** server-signature comparison; the nonce-prefix check;
- **secret handling:** `SecureString` lifetimes, `Marshal.SecureStringToGlobalAllocUnicode`/`ZeroFreeGlobalAllocUnicode`, pinned `GCHandle` buffers and every `Array.Clear` of password material (`AuthenticationHelper`, `ScramSha1/256Algorithm`, `AuthIdentity`), `UsernamePasswordCredential`'s eager-vs-lazy SASLprep (`Lazy<SecureString>`), `SaslPrepHelper` normalization, the PLAIN NUL check (`EnsureNoNulCharacters`, DRIVERS-3599);
- **OIDC:** token caching, expiry, invalidation, the `SemaphoreSlim` double-checked read, throttling (`MinTimeBetweenRequestsMs`), the speculative "cached and not expired" rule, the `TryHandleAuthenticationException` replay rule, the file/env/Azure/GCP callbacks and their HTTP requests;
- **GSSAPI:** host canonicalization (`Dns.GetHostEntry`), the SPN forms (`service/host[@realm]` for SSPI, `service@host[@realm]` for libgssapi), credential acquisition with or without a password, every P/Invoke signature and its marshaling (`[DllImport]` `CharSet`/`SetLastError`, `[MarshalAs]`, `in`/`ref`/`out`, `[StructLayout(LayoutKind.Sequential)]` field order), the `NET472` `ReliabilityContract`/`PrepareConstrainedRegions`, every `SafeHandle` `ReleaseHandle`/`Dispose` and `DangerousAddRef`/`DangerousRelease`;
- **External credentials (KMS):** the Azure IMDS/GCP metadata requests, the caching rule (`Expiration.HasValue`), the `ShouldBeRefreshed` window.

Nullable annotations add only `NullableAttribute`/`NullableContextAttribute` metadata (and flow attributes); they do not change P/Invoke marshaling or struct layout. The IL comparison proves it per task; the reviewers additionally diff the `pinvokeimpl(…)`, `marshal(…)` and `.class … sequential` lines base vs head (they must be identical).

**Five annotation tasks, dependency-ordered** (leaf first; the SASL framework and the SCRAM/PLAIN mechanisms are adjacent, and each GSSAPI half is reviewable on its own):
1. the root authenticator framework (`IAuthenticator`, `IAuthenticatorFactory`, `AuthenticatorFactory`, `AuthenticationHelper`, `SaslAuthenticator`, `SaslMechanismRegistry`, `DefaultAuthenticator`, `MongoDBX509Authenticator`) and the root helpers SCRAM/PLAIN consume (`UsernamePasswordCredential`, `SaslPrepHelper`, `SaslMapParser`) plus the contract-test file — **all 14 annotated-consumer sites of the directive-only probe land here or in T2**;
2. SCRAM-SHA-1/256 and PLAIN (algorithms, cache, steps, mechanisms);
3. OIDC (configuration, callbacks, adapter, steps, mechanism) and the `External` cloud credential providers used by the Azure/GCP KMS providers;
4. the Windows SSPI interop (`Gssapi/Sspi`, 17 files) with `ISecurityContext`;
5. the libgssapi interop (`Gssapi/Libgssapi`, 10 files), `SecurityContextFactory` and the GSSAPI mechanism and steps.

Each annotation task is one commit that builds all four TFMs with zero warnings and runs the contract tests on net6.0/net8.0/net10.0. After the five annotation tasks come:
- the final reviews;
- a **code fix wave placeholder (Task 6), only if the final reviews find something that needs a code change; it may be skipped**;
- the docs (Task 7, with the final-review triage list);
- a docs check;
- a docs-only fold into the docs commit with `--amend`.

**Spec / roadmap / templates:**
- Spec: `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`.
- Roadmap: the Pass 2 roadmap above (row 2f; "each sub-pass: survey → plan → per-task implementer + reviewers → docs task → final reviews → ONE fix wave").
- Templates: the 2e plan `docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2e-driver-operations.md` and the 2d/2c plans.
- Predecessors: Pass 0, 1a–1p, 2a–2e (branch `CSHARP-0000`, HEAD `a6c0b2656b`, 1,286 annotated; origin at `6c5ce8e8d3`, the 10 commits of 2e are not pushed). Tasks never push.

**Read first:**
- `.superpowers/HANDOFF-nullable-reference-types.md` §5–7 (process, rules, gotchas) and §15–19 (state after 2a–2e; §19 lists the 2f carry-forwards and the 2e pre-existing bug A).
- `src/MongoDB.Driver/AGENTS.md` "Nullable annotations", especially:
  - the general rules: row 54 (net472 `string.IsNullOrEmpty` does not narrow), row 67, row 80 (unguarded-but-required), 1l P3 (non-defaulted parameters whose bodies accept null → `?`), 1l P4 (no private non-null accessors; a `!` only where the compiler flags a read), row 160 (implementers copy interface shapes);
  - **Pass 1g decisions** (`SaslContext` all six properties nullable; `ISaslStep.Execute(Async)(SaslConversation?, byte[]?)` → `(byte[]?, ISaslStep?)`; `ISaslMechanism.CreateSpeculativeAuthenticationStep` → `ISaslStep?`; `[NotNullWhen(true)] out` on `TryHandleAuthenticationException` and `ISaslMechanismRegistry.TryCreate`; OIDC: `IOidcCallback` non-null, `OidcAccessToken.AccessToken` non-null, `OidcCallbackParameters.UserName` `string?`; GSSAPI exception `message` `string?`);
  - **Pass 1i decisions** (`MongoIdentity.Username`/`MongoCredential.Username` `string?`; `MongoCredential.Evidence`/`Identity`/`Source` non-null; the OIDC factories' unguarded callback/environment);
  - the 2c/2d/2e **Lessons** paragraphs and complete IL artifact lists;
  - "Notes for later sub-passes": the 1g "authentication and encryption" note, the "Pass 2: unannotated implementers of the annotated 1g interfaces" note, the "Pass 2, authentication consumers of the 1i credential types" note, the 2a/2c `GetEnvironmentVariable` note, the 1f/2c `GetHostAndPort` note and **the 2c/2d/2e "2f" notes** (every item is placed below);
  - "Pre-existing issues found (not fixed)": the 1g `SaslContext.EndPoint`/missing-`payload` items, the 1i GSSAPI `CANONICALIZE_HOST_NAME` and `ClusterBuilderExtensions.cs:159` items, the 2e item A.
- `src/MongoDB.Driver/Authentication/AGENTS.md` (flow, mechanisms, speculative auth, connection-time integration, pitfalls) and `src/MongoDB.Driver.Authentication.AWS/AGENTS.md` "Nullable annotations" (A1–A5: the AWS steps and mechanism copy the 1g shapes; **A2/A4 are the wording precedents for the Driver mechanisms and steps**).
- `src/MongoDB.Driver/Core/AGENTS.md` (connection establishment; `ConnectionInitializer` ↔ authenticator boundary).
- `.superpowers/DECISIONS-nullable-reference-types.md`: append a row for every difficult nullable-or-not call; **new rows start at 430**.
- The shared guides `.superpowers/sdd/driver-implementer-guide.md` and `driver-reviewer-guide.md`. Their "`Ensure.*` is oblivious" line is stale: `Ensure` has been annotated since 1f and narrows, also on net472 (`IsNotNullOrEmpty([NotNull] string?)`, `IsNullOrNotEmpty(string?) : string?`).
- The 2e ledger `.superpowers/sdd/2026-12-26-nullable-reference-types-pass2e-driver-operations/progress.md` and `final-review.md` (IL normalizer, complete artifact list format, `AssertAsyncTwinParity`, `AssertInterfaceParityWithNarrowedResults`).

## Global Constraints

As in the 2e plan, for `MongoDB.Driver`:
- **Builds and format:** four TFMs (`net472`, `net6.0`, `net8.0`, `net10.0`), `TreatWarningsAsErrors`, and zero warnings for both `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` and `caffeinate -ims dotnet build CSharpDriver.sln` (the solution build also covers the AWS and Encryption projects). `dotnet format CSharpDriver.sln --verify-no-changes` must be clean: check the real exit code and never pipe it through `tail`.
- **Bytes:** all 73 files are BOM-less, with LF endings, a final newline and block-scoped namespaces (surveyed). 72 carry the standard `/* Copyright 2010-present MongoDB Inc.` banner; **`SaslPrepHelper.cs` has a dual "Original work: Tom Bentley / Modified work: MongoDB" Apache banner containing a UTF-8 en dash (`2018–present`)**; `enable-nullable.py` handles it (verified in the probe), but preserve the bytes. Check per file with `.superpowers/scratch/verify-bytes.sh`, including every annotated consumer touched.
- **Git:** stay on `CSHARP-0000`; commit subjects `CSHARP-0000: ...`; nothing under `docs/superpowers/` or `.superpowers/` is committed; no worktrees.
  - **Only the task implementer runs mutating git commands, and only its own final `git add <files>` and `git commit`** (and `--amend` in a fix round while the commit is the HEAD and unpushed). Reviewers, probes and every concurrently running agent never run `checkout`, `switch`, `reset`, `stash`, `commit`, `rebase`, `clean`, `restore`, `worktree` or `branch -f`.
  - **Nobody creates files in the repo root** (or anywhere in the repo outside the task's files, the contract-test file and `.superpowers/`). Use `/private/tmp/nrt-scratch/<task>/` or `.superpowers/scratch/<tag>/`.

**Annotation-only.** No runtime change except documented IL-identical rewrites. Never:
- add null checks, throws, guards or `??`, or remove a defensive `?.` (`OidcSaslMechanism.Dispose` `_oidcCallback?.Dispose()`, `GssapiSecurityContext.Dispose` `_servicePrincipalName?.Dispose()`/`_credential?.Dispose()`, `SspiSecurityContext.Dispose` `_credential?.Dispose()`, `SecurityContextFactory`'s `credential?.Dispose()` in the catch blocks), or the dead `entry != null` after `Dns.GetHostEntry`;
- add or remove parameter defaults, or rename parameters;
- touch `ConfigureAwait` (all 20 awaits in the 73 files already use `ConfigureAwait(false)`), `CancellationToken`/`OperationContext` flow (`operationContext.ThrowIfTimedOutOrCanceled()`, `CombinedCancellationToken`), or the two pre-existing sync-over-async calls `CreateCredentialsFromExternalSourceAsync(…).GetAwaiter().GetResult()` (`AzureAuthenticationCredentialsProvider.cs:51`, `GcpAuthenticationCredentialsProvider.cs:45`);
- touch anything listed under "Security-critical code" above, including the **known-buggy casts**: `bool.Parse((string)pair.Value)` (`GssapiSaslMechanism.cs:66`, the GSSAPI `CANONICALIZE_HOST_NAME` `InvalidCastException`), `(string)pair.Value` for `SERVICE_NAME`/`REALM` (`:59/:63`), and the `MongoAuthenticationException(connectionId, message)` throws without an inner exception (`ScramShaSecondSaslStep.cs:52`, `ScramShaLastSaslStep.cs:43`, `GssapiSaslMechanism.cs:109`);
- touch the existing `#pragma warning disable CS0618` pairs (`SaslAuthenticator.cs:94/160/211`) or the `SYSLIB0014` pair (`HttpRequestOidcCallback.cs:53`), or the `[SuppressMessage("…CA1049…")]` attributes on `SecurityBuffer`/`SecurityBufferDescriptor`.

**`!` rules.** Every `!` carries a same-line `// invariant:` comment that is true on every path, using the hybrid `invariant …; exception …` and pass-through `none (deliberate, unchanged)` forms per `src/MongoDB.Driver/AGENTS.md`. It is verified by removal on all four TFMs, and the report records which TFMs it serves.
- **Prefer no pragma.** 2b and 2c each added a nullable pragma and the user flagged them. A new one needs a Ruling with the probed `!`-count alternative. None is expected in 2f.
- **Parenthesize a `!` meant for a whole null-conditional chain:** `a?.B!` applies the `!` to `B`; write `(a?.B)!` (IL-identical). None is expected in 2f.
- **No `null!`/`default!` to silence CS8618** (and no `= null!` on the SSPI/OIDC fields nulled at dispose or before first use).

**TFM differences** (directive-only and shape probes):
- **net472 only:** `GssapiSaslMechanism.cs:121` (`hostName` after `string.IsNullOrEmpty` at `:107`) and, once `AuthIdentity` takes `string? username`, `AuthIdentity.cs:45` (`username.Length` after `!string.IsNullOrEmpty(username)` at `:42`): row 54, a real-invariant `!` that serves net472 only.
- **net6.0+ only:** `Gss.cs:39/54` (`Marshal.PtrToStringAnsi` returns `string?` on net6.0+; resolved by `List<string?>`, no `!`), `OidcConfiguration.cs:82` and `ScramCache.cs:76` (`Equals(object)` CS8765), and, once the steps copy `ISaslStep`, `ScramShaSecondSaslStep.cs:46` and `ScramShaLastSaslStep.cs:38` (`Encoding.GetString(byte[])` is oblivious on net472).
- Line numbers in this plan are **original** line numbers (the probe's minus 2 in the 73 files).
- **`#if` branches:** `#if NET472` only around `using System.Runtime.ConstrainedExecution;`/`System.Runtime.CompilerServices`, `[ReliabilityContract]` and `RuntimeHelpers.PrepareConstrainedRegions()` (`Sspi/NativeMethods.cs`, `SspiHandle.cs`, `SspiSecurityContext.cs`, `SspiSecurityCredential.cs`), and `#if NET6_0_OR_GREATER` around the PBKDF2/HMAC calls (`ScramSha1Algorithm.cs:36/49`, `ScramSha256Algorithm.cs:68`). Every branch compiles on macOS for its TFM, so all four builds cover them.

**Windows-only and Linux-only code paths cannot be executed on macOS.** `SecurityContextFactory` dispatches on `OperatingSystemHelper.CurrentOperatingSystem`: SSPI (`Gssapi/Sspi`, T4) runs only on Windows and libgssapi (`Gssapi/Libgssapi`, T5) only on Linux; on macOS GSSAPI throws `NotSupportedException`. These files are **reviewed by IL comparison (net10.0 + net472) and the four-TFM build only**; their behavior pins are limited to pure managed helpers that do not call native code (no `DllImport` is ever invoked by a contract test). The existing Windows/Linux GSSAPI tests (`Authentication/Gssapi/Sspi/NativeMethodsTests`, `Authentication/Libgssapi/GssapiSecurityCredentialTests`) skip here and stay unrun.

**Third-party / BCL nullability:** the BSON types are annotated (Pass 1): `BsonDocument.TryParse` has a `[NotNullWhen(true)] out`, `GetValue(string, BsonValue?)` returns `BsonValue?` with a null default, `BsonDocument.Add(string, BsonValue)` throws `ArgumentNullException` for a null value and `Add(string, BsonValue?, bool)` accepts one. `Encoding.GetString`, `Marshal.PtrToStringAnsi`, `object.Equals` and `string.IsNullOrEmpty` differ by TFM (above). `HttpClient`/`HttpWebRequest`/`Dns` are annotated on net6.0+ and oblivious on net472. Re-check any surprise with `ilspycmd -il` and record it.

**Internal-only.** `InternalsVisibleTo` (to `MongoDB.Driver.Tests`, `TestHelpers`, `Benchmarks`, `AtlasConnectivity.Tests`, `MongoDB.Analyzer.MQLGenerator`, `DynamicProxyGenAssembly2`) does not make anything public (root `AGENTS.md` versioning conventions). No change here is a SemVer item and there are no release notes. Flow attributes on internal and private members are fine. **The AWS project gets no `InternalsVisibleTo` from the Driver** (1p A1), so no 2f shape reaches it: its only references to 2f names are in `// invariant:` comments (`AWSSaslMechanism.cs:44`, `AWSLastSaslStep.cs:48/58`, which name `SaslAuthenticator`; still true after 2f). `MongoDB.Driver.Encryption` references no 2f type (grep-verified).

**Contract tests: a new file, `tests/MongoDB.Driver.Tests/Authentication/NullableInternalAuthenticationContractTests.cs`.** Namespace `MongoDB.Driver.Tests.Authentication` (next to the 1p `NullableAwsAuthenticationContractTests.cs`). Task 1 creates it with:
- the banner and `#if NET6_0_OR_GREATER` plus the net472 comment;
- the helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableInternalOperationsContractTests.cs` (the newest copy): `Param`/`Return`/`Property`/`Field`/`Methods`/`AssertParameters`/`FlowAttributes`/`GenericArgumentStates`/`NullableFlag`/`NestedNotNotNull`/`CheckPosition`/`SweepAll`/`AssertInterfaceParity(…, params string[] widenedParameters)`/`AssertInterfaceParityWithNarrowedResults`/`AssertAsyncTwinParity`/`Nested`. **Extend `AssertAsyncTwinParity` to `ValueTask<T>`** (`IOidcCallbackAdapter.GetCredentialsAsync` returns `ValueTask<OidcCredentials>`), and to the `Task<(byte[]?, ISaslStep?)>` tuple element states of the steps.

**Decision: a new file, not an extension of the AWS file.** Reasons: the roadmap convention is one `Nullable<X>ContractTests.cs` per sub-pass; the AWS file pins a separately compiled assembly with its own sweep counts; a separate class gives an independent filter. `--filter "FullyQualifiedName~NullableInternalAuthenticationContractTests"` matches no other class, and no other contract class name is a substring of it (verified against the 19 existing `Nullable*ContractTests.cs`/`Nullable*Tests.cs` names). The only allowed edits to existing contract files are updates forced by a 2f shape (none expected: the 1g `NullableTopologyContractTests` pins `SaslAuthenticator.CustomizeInitialHelloCommand` behavior through public types, which 2f does not change; re-run it).

**Contract-test policy** (as 2e):
1. **one reflection sweep per task** over that task's types (`BindingFlags.Public | NonPublic | Instance | Static | DeclaredOnly`, compiler-generated members excluded; fields, properties (read and write), constructor and method parameters and returns), asserting that the set of `?` positions **equals** an explicit sorted allow-list and asserting the visited-position count;
2. **raw `NullableAttribute` flags** for generic positions (`CacheableCredentialsProvider<TCredentials>`'s `TCredentials?` field/property, `IExternalAuthenticationCredentialsProvider<T>` bare `TCredentials`), because reflection reports bare type-parameter nullability as Unknown and TFM-variable;
3. **flow attributes** pinned by name and argument (`NotNullWhenAttribute(true)`);
4. **parity:** `AssertInterfaceParity` for every implementer of the annotated 1g interfaces (`ISaslStep`, `ISaslMechanism`, `ISaslMechanismRegistry`, `IOidcCallback`) and of every 2f interface (`IAuthenticator`, `IAuthenticatorFactory`, `IScramShaAlgorithm`, `IOidcCallbackAdapter`, `IOidcCallbackAdapterFactory`, `IExternalCredentials`, `IExternalAuthenticationCredentialsProvider<T>`, `ICredentialsCache<T>`, `IHttpClientWrapper`, `ISecurityContext`), with `widenedParameters`/`narrowedResults` only where a Ruling says so; `AssertAsyncTwinParity` for every type with sync/async pairs;
5. **server-free, network-free, native-free behavior pins:** no server, no socket, no `HttpClient`/`HttpWebRequest` send, no metadata endpoint, no `DllImport` call, no real environment variables or files (use the existing `IEnvironmentVariableProvider`/`IFileSystemProvider`/`IHttpClientWrapper`/`IClock` test doubles or Moq), no global state (never register into `MongoClientSettings.Extensions.SaslMechanisms`; build a private `SaslMechanismRegistry`; call `OidcCallbackAdapterCachingFactory.Instance.Reset()` only if a test touched it), every `SaslConversation`, adapter and handle disposed in `finally`. **No pin may print, log or assert on a real secret**; use obviously fake passwords and tokens.

**Scratch:** implementer `.superpowers/scratch/<tag>/`; clones and probes under `/private/tmp/nrt-scratch/2f-t<N>/` (fresh dirs; `rm` is denied; the folder is wiped on reboot); never leave probe files in the repo root. Start every shell command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`. Use `bash -c` for globs **and for word-splitting a file list held in a variable**: zsh breaks `--include=*.cs` and does not split `$F`. Put long multi-pattern `grep` surveys in a script file under the scratch folder and run it with `bash <script>` (a `bash -c` string with many regex metacharacters tripped a sandbox safety check at plan time).

## Directive-only probe (plan-time, `/private/tmp/nrt-scratch/plan-2f/`)

**Setup.** A `git archive` copy of `a6c0b2656b` (`probe/`), with only the directive inserted into the 73 files by `enable-nullable.py`. The copy's guard shows 1,359 files with the directive. It was built with `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj -p:TreatWarningsAsErrors=false` (four TFMs, 0 errors) and bucketed with `bucket.py` (copied from `plan-2e`).

**Result: 107 warning sites.**
- By TFM: 102 on all TFMs, 4 on net6.0+ only (`Gss.cs:39/54`, `OidcConfiguration.cs:82`, `ScramCache.cs:76`), 1 on net472 only (`GssapiSaslMechanism.cs:121`).
- By code: CS8625 27, CS8604 27, CS8600 10, CS8618 9, CS8767 9, CS8613 9, CS8603 5, CS8619 4, CS8602 4, CS8765 2, CS8601 1.
- **93 sites are in 33 of the 73 files** (40 are silent). **14 are in 3 annotated consumers, all CS8604:**
  - `Core/Configuration/ClusterBuilderExtensions.cs` 7: `:277` ×2 (`new MongoDBX509Authenticator(connectionString.Username, serverApi)`: `string?` username, `ServerApi?`), `:290` ×2 (`new DefaultAuthenticator(identity, evidence, …, serverApi)`: `MongoIdentityEvidence?`, `ServerApi?`), `:297/:298/:299` (`SaslAuthenticator.TryCreate(…, evidence, AuthMechanismProperties?.Select(…), serverApi, …)`);
  - `MongoCredential.cs` 5: `:363` ×2 (X.509 `_identity.Username` `string?`, `ServerApi?`), `:368` and `:371` (`ServerApi?`), `:493` (`PlainSaslMechanism.EnsureNoNulCharacters(username, …)`, `string?`);
  - `Core/Connections/ConnectionInitializer.cs` 2: `:56/:92` (`AuthenticationHelper.Authenticate(Async)(…, connectionInitializerContext.Authenticator)`, `IAuthenticator?`).
- The CS8767/CS8613/CS8619 sites are the 9 Driver `ISaslStep` implementers whose oblivious signatures do not match the 1g interface (the compiler reports only the first mismatch per member; the 1g release note's "hidden later warnings" effect).

**Shape probe 1 (`probe2/`, `shapes.py`, `by-site2.txt`).** The directive plus the interface-parity shapes (F1/F2: the 9 steps copy `ISaslStep`, the 4 mechanisms copy `ISaslMechanism`, SCRAM's `Initialize` widened; F4 the registry `out`) and the P3 consumer-facing shapes (F5–F8, F11: `IAuthenticator?` on `AuthenticationHelper`, `string?`/`ServerApi?` on `MongoDBX509Authenticator`, `MongoIdentityEvidence?`/`ServerApi?` on `DefaultAuthenticator` and `SaslAuthenticator.TryCreate` with `[NotNullWhen(true)] out IAuthenticator?`, nullable `mechanismProperties`, `string?` on `EnsureNoNulCharacters`). Result 64 sites. **All 14 consumer sites clear with no consumer edit.** New sites appear inside the steps, where the bodies dereference the now-nullable `conversation`/`bytesReceivedFromServer` (12 sites; F1).

**Shape probe 2 (`probe3/`, `shapes3.py`, `by-site3-orig.txt`).** Probe 1 plus the GSSAPI native-layer, OIDC and cache shapes recommended below (F3, F10, F12–F18), with the four `context.Identity!` applied. **Result: 33 residual sites in 18 files**, each matching one expected `!` (one `ScramCache` CS8762 is the expected `_cachedEntry!`; the two SSPI CS8600+CS8603 pairs are one `ToByteArray()!` each). That is the expected-`!` table below (35 `!` with the four `Identity!`).

**Files** (recreate them the same way if the folder is gone):
- `files.txt`: the 73 files; `lines.txt`: BOM, CRLF, final byte and banner per file; `types.txt`/`typenames.txt`: the 86 type declarations / 85 names;
- `by-site.txt`/`by-site-orig.txt`: directive-only sites (probe and original line numbers);
- `by-site2.txt`, `by-site3.txt`/`by-site3-orig.txt`: the two shape probes;
- `revdeps.txt`: annotated files referencing each 2f type name;
- `shapes.py`, `shapes3.py`: the mechanical probe edits; `tasks.py`: the task partition, line and site counts (asserts disjoint and equal to `files.txt`); `survey.sh`: async/await/`IsNullOrEmpty`/lock survey.

**Hidden sites (counts are lower bounds).** A warned argument hides later sites in the same method, and a non-null parameter hides every dereference until the parameter becomes nullable (the 12 step sites only appeared in probe 1). Expect the implementers to find a few more.

## Provisional rulings (USER MAY VETO; none blocks implementation)

The user reviews all decisions at the end and asked that work continue. Each ruling gets a decision-log row (from 430) and an entry in the "for the user's end-of-pass review" list in `src/MongoDB.Driver/AGENTS.md`, with its revert recipe. Everything is internal, so every revert is consumer-invisible. The recommended option comes first, with the alternative after it.

- **F0 (all tasks): the general auth policy.** Guard wins (`Ensure.IsNotNull`/`IsNotNullOrEmpty`, `ArgumentNullException`); a body that tolerates or returns null means `?` (P3); unguarded inputs are non-null only on product-creator evidence (row 80); implementers copy their interface's exact shapes (row 160). **Reuse, do not re-decide:** the 1i credential/identity/evidence shapes (`MongoIdentity.Username` `string?`; `MongoCredential.Identity`/`Evidence`/`Source` non-null; `PasswordEvidence`/`ExternalEvidence` as annotated), the 1g `SaslContext` all-nullable shape, the 1g/1p `Try*` + `[NotNullWhen(true)] out T?` SASL shapes, the 2a `SecureStringHelper.ToInsecureString(SecureString?)` (non-null result) and `IEnvironmentVariableProvider.GetEnvironmentVariable` (`string?`), the 2c `ConnectionInitializerContext.Authenticator` (`IAuthenticator?`). **No new guard, no new `??`, no new throw** anywhere, even where a null would be a misconfiguration.
- **F1 (T2, T3, T5): the 9 Driver `ISaslStep` implementers copy the 1g shape exactly** (`Execute(Async)(SaslConversation? conversation, byte[]? bytesReceivedFromServer, CancellationToken)` → `(byte[]? BytesToSendToServer, ISaslStep? NextStep)`, sync and async annotated identically), as the AWS steps did in 1p. The steps that dereference an input get **hybrid `!` with the 1p A4 wording**: `// invariant: SaslAuthenticator passes its conversation and the previous reply's payload to every step after the first; exception: a null throws as before` (adapt per site: `bytes!` into `Encoding.GetString`/`ISecurityContext.DecryptMessage`, `conversation!` before `RegisterItemForDisposal`/`ConnectionId`). Measured: **11 `!`** (T2 4: `ScramShaSecondSaslStep.cs:46/52`, `ScramShaLastSaslStep.cs:38/43`; T5 7: `GssapiFirstSaslStep.cs:48/57/60`, `GssapiInitializeSaslStep.cs:45`, `GssapiNegotiateSaslStep.cs:42/46/74`). The `catch` blocks re-read `conversation` because the state at a `catch` is the `try` entry state: one `!` per catch read is expected, not a mistake. `ScramShaFirstSaslStep`, `PlainSaslStep` and both OIDC steps ignore their inputs and need none.
  - Evidence: `SaslAuthenticator` always passes its `using` conversation; it passes `result?["payload"]?.AsByteArray`, null only before the first server reply; a reply without `payload` throws `KeyNotFoundException` and a `BsonNull` payload throws `InvalidCastException` before `Execute`; only first steps (`ScramShaFirst`, `OidcCachedCredentials`) run speculatively with `(null, null)`; only OIDC restarts after `TryHandleAuthenticationException`, with `OidcObtainCredentialsSaslStep` (ignores both).
  - **Alternative:** a real-invariant wording (the evidence above is in-repo complete, since the steps are internal and only `SaslAuthenticator` invokes them). Rejected for consistency with 1p A4 (the user reviews both together); switching all 11 + 4 AWS comments to real wording is a comment-only revert.
- **F2 (T2, T3, T5): the 4 Driver mechanisms copy the 1g `ISaslMechanism`:** `ISaslStep? CreateSpeculativeAuthenticationStep()` (PLAIN, GSSAPI and OIDC return null; SCRAM returns `Initialize(null, null)`), `[NotNullWhen(true)] out ISaslStep? nextStep` (OIDC returns true only after assigning a new step; the others `nextStep = null; return false`). `Initialize`'s parameters stay non-null **except SCRAM: `Initialize(SaslConversation? conversation, ConnectionDescription? description)`**, widened because its own `CreateSpeculativeAuthenticationStep` calls `Initialize(null, null)` (the 1g note) and the body ignores both; parity pinned with `widenedParameters`. **Alternative:** `Initialize(null!, null!)`, banned.
- **F3 (T2, T3, T5): mechanism factories reading the all-nullable `SaslContext`.**
  - **4 hybrid `context.Identity!`** (1p A2 wording: `// invariant: SaslAuthenticator always sets Identity; exception: a SaslContext without one (ISaslMechanismRegistry.TryCreate) throws NullReferenceException as before`) at the first dereference: `ScramShaSaslMechanism.cs:57`, `PlainSaslMechanism.cs:40`, `OidcSaslMechanism.cs:41`, `GssapiSaslMechanism.cs:75`. Later reads narrow through the member path (`nameof(context.Identity.Source)` does not dereference).
  - **2 hybrid `context.Identity.Username!`** into the guarded `UsernamePasswordCredential(string source, string username, …)` (`ScramShaSaslMechanism.cs:58`, `PlainSaslMechanism.cs:44`), with the 1i-note wording (a plain `// invariant` is forbidden there): `// invariant: SCRAM and PLAIN credentials from the MongoCredential factories and connection strings always have a username; exception: a username-less identity (the public MongoCredential constructor with an X.509 or OIDC identity) throws ArgumentNullException("username") from UsernamePasswordCredential as before`.
  - **GSSAPI and OIDC take the username as `string?` throughout** (no `!`): GSSAPI tolerates a null authorization id (`GssapiNegotiateSaslStep` tests `_authorizationId != null`; SSPI's `AuthIdentity` tests it), and OIDC's `PrincipalName` is `string?` (the 1g note; `OidcCallbackParameters(int, string? userName)`).
  - **2 hybrid `!` at `new OidcConfiguration(context.ClusterEndPoints!, …, context.MechanismProperties!)` (`OidcSaslMechanism.cs:51`)**, whose parameters stay non-null because the constructor guards both (`Ensure.IsNotNullOrEmpty`, `Ensure.IsNotNull`): `// invariant: SaslAuthenticator.TryCreate always passes the cluster end points, and OIDC credentials always carry mechanism properties; exception: a connection string without authMechanismProperties (or a registry caller without them) throws ArgumentNullException from the OidcConfiguration guard as before`.
  - **Alternative:** guards in the factories. A runtime change (`ArgumentNullException` instead of `NullReferenceException` for a public-registry caller); rejected, as in 1p A2.
- **F4 (T1): `SaslMechanismRegistry`.** `TryCreate(SaslContext context, [NotNullWhen(true)] out ISaslMechanism? mechanism)` copies the 1g interface. **1 hybrid `context.Mechanism!`** at `_registry.TryGetValue(context.Mechanism!, …)` (`:57`): `// invariant: SaslAuthenticator.TryCreate always sets Mechanism (every caller passes a non-null mechanism name); exception: a registry caller with a null Mechanism throws ArgumentNullException from ConcurrentDictionary as before` (the 1g "null-name `ArgumentNullException` needs a decision" note). `Register` stays non-null (guarded). **Alternative:** none annotation-only.
- **F5 (T1): `SaslAuthenticator`.**
  - `TryCreate(string mechanism, IEnumerable<EndPoint> endPoints, MongoIdentity identity, MongoIdentityEvidence? identityEvidence, IEnumerable<KeyValuePair<string, object>>? mechanismProperties, ServerApi? serverApi, [NotNullWhen(true)] out IAuthenticator? authenticator)` (clears `ClusterBuilderExtensions.cs:297-299`, `MongoCredential.cs:371`; every body tolerates null by storing into the nullable `SaslContext`). `mechanism`, `endPoints` and `identity` stay non-null (every product creator checks or guards: `MongoCredential.ToAuthenticator` returns early when `_mechanism == null`, `ClusterBuilderExtensions.CreateAuthenticator` when `AuthMechanism == null`, `DefaultAuthenticator` passes constants; identities are guarded upstream).
  - The constructor's `ServerApi? serverApi` (`// can be null`); `ISaslStep? _speculativeContinueStep`.
  - **`result` is `BsonDocument?` and needs no `!` at `:114/:180`** (the 2c/2d/2e note): `TryUseSpeculativeAuthentication(ConnectionDescription description, [NotNullWhen(true)] out BsonDocument? result, out ISaslStep? step)` (it returns true only with the non-null `SpeculativeAuthenticate` document, so `result.GetValue("conversationId")` at `:81/:145` narrows; `step` can be null even when true, `_speculativeContinueStep` unset), and the loop reads `result` only through `?.`/`?[`.
  - **`CreateStartCommand(byte[] bytesToSendToServer)` stays non-null, with 1 hybrid `bytesToSend!` at `CustomizeInitialHelloCommand` (`:214`):** `// invariant: the in-repo speculative steps (ScramShaFirstSaslStep, OidcCachedCredentialsSaslStep) always return bytes; exception: a custom mechanism's speculative step returning null bytes throws ArgumentNullException from BsonDocument.Add as before` (the 1g note). **Alternative:** `CreateStartCommand(byte[]?)`, untrue (`Add(string, BsonValue)` throws for null).
- **F6 (T1): `AuthenticationHelper.Authenticate(Async)(…, IAuthenticator? authenticator)`** (the 2c/2d/2e note; the bodies return early on null; clears `ConnectionInitializer.cs:56/92`). `MongoPasswordDigest(string username, SecureString password)` stays non-null (its only caller, `ScramSha1Algorithm.Hi`, passes the guarded credential members).
- **F7 (T1): `DefaultAuthenticator`.** `MongoIdentityEvidence? identityEvidence` (`ClusterBuilderExtensions.cs:290` passes a null evidence when the connection string has no password; stored and forwarded into F5), `ServerApi? serverApi`, `IAuthenticator? _speculativeAuthenticator` (null until `CustomizeInitialHelloCommand`). **1 real `!` at `GetOrCreateAuthenticator` (`:163`)**: `return canUseSpeculativeAuthenticator ? _speculativeAuthenticator! : …` with `// invariant: canUseSpeculativeAuthenticator includes _speculativeAuthenticator != null` (a bool local does not narrow; the authenticator is per connection, so there is no concurrent writer). `endPoints` non-null. **Alternative:** inline the condition, an IL change; rejected.
- **F8 (T1): `MongoDBX509Authenticator(string? username, ServerApi? serverApi)`.** `Ensure.IsNullOrNotEmpty` accepts null and the command adds `user` only when non-null (`Add(string, BsonValue?, bool)`), so `string? _username`; clears `ClusterBuilderExtensions.cs:277` (the last 1f "NOTE FOR LATER" site) and `MongoCredential.cs:363` (the 1i note). **It discards the `CommandWireProtocol` result (`:60/:81`): no `!`** (the 2d note). The empty-username `ArgumentException` (1i pre-existing) is unchanged.
- **F9 (T1): root helpers are directive-only.** `UsernamePasswordCredential` is non-null everywhere (all three members guarded; `Lazy<SecureString>`); `SaslPrepHelper` and `SaslMapParser` take and return non-null strings (callers pass decoded server messages and passwords). `IAuthenticator`/`IAuthenticatorFactory`/`AuthenticatorFactory` stay non-null in and out (every implementer returns non-null; `AuthenticatorFactory`'s delegate is guarded).
- **F10 (T2): `ScramCache`.** `ScramCacheKey? _cacheKey`, `ScramCacheEntry? _cachedEntry` (null until the first `Add`), `TryGet(ScramCacheKey key, [NotNullWhen(true)] out ScramCacheEntry? entry)` with **1 real `!`** at `entry = _cachedEntry!;` (`:42`, CS8762 without it): `// invariant: key.Equals(_cacheKey) is true only after Add, which assigns _cacheKey and a non-null _cachedEntry together`. `ScramCacheKey.Equals(object? obj)` (CS8765 on net6.0+); its private `Equals(SecureString, SecureString)` overload takes `SecureString?` only if P3 applies (it tests null; overload resolution is unchanged either way; record the choice). **Alternative:** no flow attribute and 1 real `!` at the consumer (`ScramShaSecondSaslStep` `cacheEntry!.ClientKey`). Rejected: the `Try*` convention.
- **F11 (T2): PLAIN `EnsureNoNulCharacters(string? username, string? password)`** (P3: `StringUtilities.ContainsNul(string?)` returns false for null; clears `MongoCredential.cs:493`, the 1i note). The NUL check and its message are byte-identical.
- **F12 (T3): OIDC configuration and callback creation.**
  - `OidcConfiguration(IEnumerable<EndPoint> endPoints, string? principalName, IEnumerable<KeyValuePair<string, object>> authMechanismProperties)`; `string? PrincipalName`, `IOidcCallback? Callback`, `string? Environment`, `string? TokenResource` (each null unless its property is present); `Equals(object? obj)`. `ValidateOptions` unchanged.
  - **3 real `!` in `OidcCallbackAdapterCachingFactory.CreateCallbackAdapter`:** `configuration.TokenResource!` into `new AzureOidcCallback(…)`/`new GcpOidcCallback(…)` (`:60/:61`; `// invariant: OidcConfiguration.ValidateOptions requires a non-empty TOKEN_RESOURCE for the azure and gcp environments`) and `callback!` into `new OidcCallbackAdapter(…)` (`:75`; `// invariant: ValidateOptions requires exactly one of ENVIRONMENT and OIDC_CALLBACK, and a supported non-empty ENVIRONMENT replaces the callback above`). The callback constructors stay non-null (`Uri.EscapeDataString` throws for null; `OidcCallbackAdapter` dereferences).
  - **`FileOidcCallback`:** `CreateFromEnvironmentVariable(…, string? defaultPath = null)`, a `string? filePath` local (the 2a/2c `GetEnvironmentVariable` note, `FileOidcCallback.cs:38/41`), and **1 hybrid `filePath!`** into the guarded `FileOidcCallback(IFileSystemProvider, string filePath)` (`:49`): `// invariant: the k8s environment passes a default path; exception: the test environment without OIDC_TOKEN_FILE passes null, and the constructor throws ArgumentNullException as before`.
  - **Alternative for the factory:** `string? tokenResource` on the callbacks and `IOidcCallback?` on the adapter constructor: untrue (both dereference).
- **F13 (T3): OIDC adapter and steps.**
  - `IOidcCallbackAdapter.CachedCredentials` → `OidcCredentials?`; `InvalidateCachedCredentials(OidcCredentials? credentials = null)` (the 1g note; null means "invalidate whatever is cached"); `GetCredentials`/`GetCredentialsAsync` stay non-null (`ValueTask<OidcCredentials>`; both throw `InvalidOperationException` on a null callback response). `OidcCallbackAdapter._cachedCredentials` → `OidcCredentials?`. The double-checked read outside the lock, the `SemaphoreSlim`, the throttle and the expiry checks are untouched (the in-method field narrowing after `_cachedCredentials?.IsExpired == false` needs no `!`: probe-verified).
  - `OidcSaslStep.UsedCredentials` → `OidcCredentials?` (null until `PreparePayload`; flows into `InvalidateCachedCredentials(OidcCredentials?)`, clearing `OidcSaslMechanism.cs:118`); `PreparePayload(OidcCredentials? oidcCredentials)` (P3: it tests `oidcCredentials?.AccessToken == null`) returns `(byte[], ISaslStep?)`.
  - **`OidcCachedCredentialsSaslStep.ExecuteAsync` writes `Task.FromResult<(byte[]?, ISaslStep?)>(PreparePayload(_credentials))`** (the explicit type argument carries no nullability in IL, so it is IL-identical; it clears the CS8619 of `Task<T>` invariance). `OidcObtainCredentialsSaslStep(IOidcCallbackAdapter, string? principalName)`. `OidcCredentials` stays non-null (guarded token). **Alternatives:** widen `PreparePayload`'s return to `(byte[]?, ISaslStep?)` (states a null payload that never occurs) or a pass-through `!`; rejected.
- **F14 (T3): `External` credential providers.** `CacheableCredentialsProvider<TCredentials>`: `TCredentials? _cachedCredentials` and `TCredentials? Credentials` (null until a cacheable credential is fetched; `CacheableCredentialsProviderTests` asserts null), private `IsValidCache([NotNullWhen(true)] TCredentials? credentials)` (compiler-verified on `credentials != null && …`; no `!`), `Clear() => _cachedCredentials = default;` unchanged. `IExternalAuthenticationCredentialsProvider<TCredentials>` keeps a bare `TCredentials` (every implementer returns non-null or throws). `HttpClientWrapper`: `string? content` local. `AzureCredentials`/`GcpCredentials` non-null (guard / `?? throw`). The Encryption consumers `AzureKmsProvider.cs:33`/`GcpKmsProvider.cs:33` stay clean. **Alternative:** `[MaybeNull] TCredentials` on the property; rejected (`T?` is the 2e precedent for an unconstrained/interface-constrained generic that is default until set).
- **F15 (T5): the GSSAPI managed chain.** `string? realm`, `string? username`/`authorizationId`, `SecureString? password` through `GssapiSaslMechanism` (constructor, `string? Realm`, private fields), `GssapiFirstSaslStep`, `GssapiInitializeSaslStep`, `GssapiNegotiateSaslStep` and `SecurityContextFactory.InitializeSecurityContext`; `serviceName`/`hostname` non-null; `SecureString? password`/`string? realm` locals in `Create`. **1 real net472-only `hostName!`** at `new GssapiFirstSaslStep(ServiceName, hostName!, …)` (`:121`; row 54: `// invariant: string.IsNullOrEmpty(hostName) returned false above; net472's string.IsNullOrEmpty does not narrow`; the `GetHostAndPort().Host` `string?` of the 1f/2c note is handled by the existing check at `:107`). **1 hybrid `authorizationId!`** into the libgssapi `GssapiSecurityCredential.Acquire(string username, SecureString? password)` (`SecurityContextFactory.cs:57`; `GssInputBuffer(string)` dereferences): `// invariant: GSSAPI credentials from the MongoCredential factories and connection strings always have a username; exception: a username-less identity throws NullReferenceException on Linux as before`. The SSPI path takes `string?` (F17). `SecurityContextFactory`'s `credential`/`servicePrincipalName` locals become `?` (they are null until assigned and disposed with `?.` in the catch blocks).
- **F16 (T4/T5): `ISecurityContext` and buffers.** `byte[]? Next(byte[]? challenge)` (`GssapiFirstSaslStep` passes null, both callers already write `?? Array.Empty<byte>()`, and SSPI returns null for an empty output token); `DecryptMessage(int, byte[] encryptedBytes)` stays non-null (SSPI dereferences; F1's hybrid at `GssapiNegotiateSaslStep.cs:42`); `EncryptMessage(byte[])` stays non-null in and out. `SecurityBufferDescriptor.ToByteArray()` → `byte[]?` (single-buffer branch returns null for an empty buffer) with **2 real `!`** at `SspiSecurityContext.DecryptMessage`/`EncryptMessage` (`:115/:212`: `// invariant: the descriptor holds two (decrypt) or three (encrypt) buffers, and ToByteArray's multi-buffer branch always allocates`). libgssapi's `GssapiSecurityContext.Next(byte[]? challenge)` keeps a non-null return (a narrower return; `AssertInterfaceParityWithNarrowedResults`); `GssInputBuffer(byte[]? inputBytes)` (tests null). `SecurityBuffer(byte[] bytes, SecurityBufferType)` takes `byte[]?` only if P3 applies (it tests null; callers pass arrays; record the choice). **Alternative for the SSPI results:** `byte[]?` on `ISecurityContext.EncryptMessage`/`DecryptMessage` (no `!`, but states a null the multi-buffer path never produces); rejected (2e E12 precedent).
- **F17 (T4): SSPI native interop (Windows only; review by IL/net472 build).**
  - The two `AcquireCredentialsHandle` `[DllImport]` declarations take `string? principal` (both call sites pass null). Every other P/Invoke parameter is unchanged.
  - Marshaled `[StructLayout(LayoutKind.Sequential)]` fields: `AuthIdentity.Username`/`Domain` → `string?` (assigned null), `SecurityPackageInfo.Name`/`Comment` → `string?` (read from native memory; `GetMaxTokenSize` tests `Name != null`). Annotations do not change marshaling or layout (IL `marshal(lpwstr)` and field order identical).
  - `AuthIdentity(string? username, SecureString? password)` (both tested) with **1 real net472-only `username!`** at `UsernameLength = username!.Length` (`:45`; row 54). `SspiSecurityCredential.Acquire(SspiPackage, string? username, SecureString? password)`.
  - **`SspiSecurityContext._credential` → `SspiSecurityCredential?`** (nulled in `Dispose`) with **3 hybrid `!`** in `Next` (`:237/:244/:266`): `// invariant: Next runs only on an undisposed context; exception: after Dispose it throws NullReferenceException as before`. **Alternatives:** keep non-null with `_credential = null!` in `Dispose` (banned); a private non-null accessor (adds IL, P4); rejected.
- **F18 (T5): libgssapi interop (Linux only; review by IL/net472 build).** `new List<string?>()` for the two `Marshal.PtrToStringAnsi` result lists in `Gss.ThrowIfError` (IL-identical type argument; clears the net6.0+ CS8604 with no `!`; `string.Join` accepts `string?` elements). `GssapiServicePrincipalName.Create(string service, string host, string? realm)`; `GssapiSecurityCredential.Acquire(string username)` forwards `null` to the `SecureString?` overload. The `out GssapiSecurityCredential` P/Invoke results stay non-null (the marshaler always creates the handle). `Oid`, `GssOutputBuffer`, `GssapiSafeHandle`, `NativeMethods` and `GssEnums` are directive-only.
- **F19 (T1–T5): `Try*` and flow attributes.** Expected `[NotNullWhen(true)]` (9 positions): the 4 mechanisms' `TryHandleAuthenticationException` `nextStep` (copy, F2), `SaslMechanismRegistry.TryCreate` (copy, F4), `SaslAuthenticator.TryCreate` `authenticator` and `TryUseSpeculativeAuthentication` `result` (F5), `ScramCache.TryGet` `entry` (F10), `CacheableCredentialsProvider.IsValidCache` (F14). Every other attribute is a Ruling (verify by removal; no CS8762/CS8774/CS8775; one attribute per member, no `params string[]` `[MemberNotNull]`, CS3016).
- **F20 (all tasks): sync/async twins are annotated identically.** Pairs: `IAuthenticator.Authenticate`/`AuthenticateAsync` (3 implementers) and `AuthenticationHelper`; the 9 steps' `Execute`/`ExecuteAsync`; `IOidcCallback.GetOidcAccessToken(Async)` (`FileOidcCallback`, `HttpRequestOidcCallback`); `IOidcCallbackAdapter.GetCredentials(Async)` and `Throttle(Async)`; `IExternalAuthenticationCredentialsProvider.CreateCredentialsFromExternalSource(Async)` (3 implementers). A `!` on one twin has its counterpart on the other with the same wording unless a TFM-specific API differs. Most step `!` live in `Execute` only, because the async twins delegate (`Task.FromResult(Execute(…))`). `AssertAsyncTwinParity` pins it.
- **F21 (known pre-existing bugs): do NOT fix, record.** Annotation preserves each exactly; the docs task lists them under "Pre-existing issues found (not fixed)" (existing entries are updated, not duplicated):
  - GSSAPI `CANONICALIZE_HOST_NAME` via `MongoClientSettings.FromUrl` → `InvalidCastException` on every connection open (`GssapiSaslMechanism.cs:66`, 1i, high, run-verified);
  - `ClusterBuilderExtensions.cs:159` skips authentication setup when `Username == null` (X.509 without user, AWS environment credentials, OIDC through `ConfigureWithConnectionString`, 1i);
  - a null `SERVICE_NAME` is accepted silently by GSSAPI (`:59`, 1i);
  - `MongoAuthenticationException` without an inner exception thrown by the SCRAM steps (`ScramShaSecondSaslStep.cs:52`, `ScramShaLastSaslStep.cs:43`) and GSSAPI (`GssapiSaslMechanism.cs:109`), the trigger of the 2e issue A (retry executors throw `NullReferenceException`);
  - `MongoDBX509Authenticator` rejects an empty username (`Ensure.IsNullOrNotEmpty`) that `CreateMongoX509Credential("")` accepts (1i);
  - `SaslContext.EndPoint` is never set (1g); a reply without `payload` throws from the steps (1g, theoretical).
  - **Plan-time candidates to confirm or drop** (found while surveying; Windows/Linux paths are read-only findings):
    - `ScramCacheKey.Equals` compares `obj.GetType() != obj.GetType()` (always false), so a non-`ScramCacheKey` argument throws `InvalidCastException` instead of returning false (unreachable in-repo);
    - `GssapiSecurityCredential.ReleaseHandle` returns `majorStatus != 0 && minorStatus != 0` (inverted against the other two libgssapi handles), so a successful release reports failure (Linux);
    - `SspiSecurityContext.DecryptMessage` takes a `DangerousAddRef` and never releases it, and `EncryptMessage` calls `DangerousRelease` after `QueryContextAttributes` even when the add-ref failed (Windows; handle-lifetime leak/imbalance);
    - `HttpClientWrapper.GetHttpContentAsync` echoes the metadata endpoint's response body into the `MongoClientException` message on failure (security-reviewer to judge whether a failure body can carry secret material).

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson and 1e–2e:
- guard → non-null; null meaningful → `?`;
- unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required (rows 2/80);
- P3: non-defaulted parameters whose bodies accept null → `?`;
- `Equals(object?)` (`OidcConfiguration`, `ScramCacheKey`);
- `Try*` → `[NotNullWhen(true)] out T?`; a `Try*` string input → `[NotNullWhen(true)] string?`;
- **implementers copy their interface's exact shapes** (row 160): the 1g `ISaslStep`/`ISaslMechanism`/`ISaslMechanismRegistry`/`IOidcCallback`, and every 2f interface once annotated;
- `T?` fields plus flow or a true `!`, never `null!`/`default!` to silence CS8618;
- flow attributes on private and internal members where they are true and compiler-verified;
- the 1e exception rule (exception `message` parameters as annotated in 1g);
- the row 54 net472 convention: `string.IsNullOrEmpty` does not narrow on net472 (11 uses in the 73 files; two need a `!`, F15/F17);
- row 67 (`?` with no `[return: NotNullIfNotNull]` when every result lands in a nullable slot);
- **2c/2d/2e lessons:**
  - `x!` as an argument or as an extension-method receiver suppresses the warning but does **not** narrow `x`; put the `!` on the first `x!.Member` read (F1 `conversation!.RegisterItemForDisposal`, F3 `context.Identity!.Source`);
  - an earlier `?.` on a value makes later dereferences warn (22 `?.` in the 73 files);
  - the state at a `catch` is the `try` entry state (F1's per-catch `!`);
  - a warned argument hides later sites in the same method; counts are lower bounds;
  - a comment stating a null-state invariant must be checked against every reader that tests the value for null;
  - a test's reflection read of a closed interface's type argument is TFM-variable: pin raw `InterfaceImpl` flags.

## Reverse dependencies (survey at `a6c0b2656b`; verify in each task's build)

The annotated files that reference a 2f type were found with `grep -lw <Type>` over the `grep -rl '^#nullable enable' src` set (`revdeps.txt`):
- **Core/Connections:** `ConnectionInitializer.cs` (`AuthenticationHelper` `:56/:92`, `IAuthenticator?` `:168/:176`, `AuthenticatorFactory?.Create()` `:184`), `IConnectionInitializer.cs` (`ConnectionInitializerContext(…, IAuthenticator?)`), `HelloHelper.cs` (`CustomizeCommand(…, IAuthenticator?)`), `BinaryConnection.cs:367` (`Authenticator is SaslAuthenticator`, then `Mechanism.OnReAuthenticationRequired`);
- **Core/Configuration:** `ConnectionSettings.cs` (`IAuthenticatorFactory?` field, property, constructor and `WithInternal(Optional<IAuthenticatorFactory?>)`), `ClusterBuilderExtensions.cs` (`AuthenticatorFactory`, `MongoDBX509Authenticator`, `DefaultAuthenticator`, `SaslAuthenticator.TryCreate`, the mechanism-name constants);
- **root:** `MongoCredential.cs` (`ToAuthenticator`: X.509, default, SASL; `OidcConfiguration` property-name constants; `PlainSaslMechanism.EnsureNoNulCharacters`), `ClusterRegistry.cs:116/120` (`IAuthenticatorFactory?`, `new AuthenticatorFactory(…)`), `ExtensionManager.cs:27` (`SaslMechanismRegistry.CreateDefaultInstance()`);
- **Core/Operations:** `RetryabilityHelper.cs:102/103` (`SaslAuthenticator.SaslStartCommand`/`SaslContinueCommand` constants);
- **Encryption (Driver assembly):** `Encryption/AzureKmsProvider.cs:33`, `Encryption/GcpKmsProvider.cs:33` (`ExternalCredentialsAuthenticators.Instance.Azure/Gcp.CreateCredentialsFromExternalSourceAsync`);
- **AWS project:** comment-only mentions of `SaslAuthenticator` (`AWSSaslMechanism.cs:44`, `AWSLastSaslStep.cs:48/58`); no compile-time reference (no IVT).

| Annotated consumer | 2f member | Directive-only result | Fix | Task |
|---|---|---|---|---|
| `ConnectionInitializer.cs:56/92` | `AuthenticationHelper.Authenticate(Async)` `authenticator` | CS8604 ×2 | F6 `IAuthenticator?` | 1 |
| `ClusterBuilderExtensions.cs:277` | `MongoDBX509Authenticator(username, serverApi)` | CS8604 ×2 | F8 `string?`, `ServerApi?` | 1 |
| `ClusterBuilderExtensions.cs:290` | `DefaultAuthenticator(…, identityEvidence, …, serverApi)` | CS8604 ×2 | F7 `MongoIdentityEvidence?`, `ServerApi?` | 1 |
| `ClusterBuilderExtensions.cs:297-299` | `SaslAuthenticator.TryCreate` | CS8604 ×3 | F5 | 1 |
| `MongoCredential.cs:363/368/371` | X.509/default/SASL authenticator creation | CS8604 ×4 | F8/F7/F5 | 1 |
| `MongoCredential.cs:493` | `PlainSaslMechanism.EnsureNoNulCharacters` | CS8604 | F11 `string?` | 2 |
| `ConnectionSettings.cs`, `ClusterRegistry.cs`, `IConnectionInitializer.cs`, `HelloHelper.cs`, `BinaryConnection.cs`, `RetryabilityHelper.cs`, `ExtensionManager.cs`, `AzureKmsProvider.cs`, `GcpKmsProvider.cs` | factory, authenticator, constants, registry, external providers | clean | non-null shapes re-checked | 1, 3 |

Directive-only consumer sites by task: T1 13, T2 1, T3–T5 0 = 14. **Expected consumer edits: none.** The shape probe clears all 14 through truthful 2f shapes. Any annotated consumer that warns after a task is a Ruling: fix it annotation-only in the 2f file (or in the consumer if the consumer is wrong) and list the file in the report.

**Annotated-callee / oblivious-caller silence:** between tasks, an annotated file that references a not-yet-annotated 2f type stays silent. T1 makes `SaslAuthenticator`/`DefaultAuthenticator` annotated before the SCRAM/PLAIN mechanisms (T2) and GSSAPI/OIDC (T3, T5); they meet only the public 1g interfaces, so nothing new appears. T4 annotates `SspiSecurityCredential`/`ISecurityContext` before their T5 callers; T5 re-checks `SecurityContextFactory` against them.

## Carry-forward decisions that land in 2f (from `src/MongoDB.Driver/AGENTS.md` "Notes for later sub-passes")

| Note | Placed in |
|---|---|
| 2c/2d/2e: `AuthenticationHelper.cs:30/48` `IAuthenticator?` | F6 (T1) |
| 2d/2e: `SaslAuthenticator.cs:114/180` need **no** `!` (`result` `BsonDocument?`, `TryUseSpeculativeAuthentication` `out`) | F5 (T1) |
| 2d/2e: `MongoDBX509Authenticator.cs:60/81` discard the result (no `!`); short `CommandWireProtocol` constructors with null settings/API (D4) | F8 (T1) |
| 1g: `SaslMechanismRegistry.TryCreate` `[NotNullWhen(true)] out ISaslMechanism?`; `context.Mechanism` `string?` null-name decision | F4 (T1) |
| 1g: `SaslAuthenticator.TryCreate` `MongoIdentityEvidence?`, nullable `mechanismProperties`; `CustomizeInitialHelloCommand` `byte[]?` into `CreateStartCommand`; `_speculativeContinueStep` `ISaslStep?` | F5 (T1) |
| 1i/1f: `MongoDBX509Authenticator(string? username)`, `ClusterBuilderExtensions.cs:277` | F8 (T1) |
| 1g/2c "Pass 2: unannotated implementers": the 9 Driver steps, the 4 Driver mechanisms, `SaslMechanismRegistry`, `FileOidcCallback`/`HttpRequestOidcCallback` | F1/F2/F4 (T1–T3, T5), parity pins |
| 1g: `ScramShaSaslMechanism.Initialize` nullable parameters (`Initialize(null, null)`) | F2 (T2) |
| 1g/1i: mechanism factories dereference `context.Identity` and read `Username` (`string?`); hybrid wording required | F3 (T2, T3, T5) |
| 1i: `PlainSaslMechanism.EnsureNoNulCharacters(string? username, …)` (`MongoCredential.cs:493`) | F11 (T2) |
| 1i: `UsernamePasswordCredential` (guarded; `ArgumentNullException("username")` for a username-less identity) | F9 (T1), F3 hybrid wording |
| 1g: `OidcObtainCredentialsSaslStep._principalName`/`OidcConfiguration.PrincipalName` `string?`; `IOidcCallbackAdapter.InvalidateCachedCredentials(OidcCredentials? credentials = null)`; `new OidcConfiguration(context.ClusterEndPoints, …, context.MechanismProperties)` CS8604 | F12/F13 (T3), F3 |
| 2a/2c: `FileOidcCallback.cs:38` `string filePath = null` (the AGENTS.md note says `:41`, the `GetEnvironmentVariable` assignment) and `OidcCallbackAdapterFactory` `GetEnvironmentVariable` consumers | F12 (T3) |
| 1f/2c: `GssapiSaslMechanism.cs:106` `GetHostAndPort().Host` null host | F15 (T5): the existing `:107` check handles it; one net472-only real `!` at `:121` |
| 2e: SASL steps throwing `MongoAuthenticationException` without an inner exception (`ScramShaSecondSaslStep.cs:52`, `ScramShaLastSaslStep.cs:43`, `GssapiSaslMechanism.cs:109`) | F21: annotation changes nothing; recorded, not fixed |

**The "`GssapiSaslMechanism.cs:106/109`" pair of the dispatch:** `:106` is the null-host read (F15) and `:109` the inner-exception-less throw (F21).

## Scope decisions

Survey at `a6c0b2656b`, with `bash -c` over `find` and `grep -q '^#nullable enable'`:
- `Authentication/` has 82 `.cs` files; 9 were annotated in 1g (listed in Goal). Unannotated: **73** (6,745 lines), all internal.
- Outside `Authentication` and `Linq3Implementation`, the only unannotated `src/MongoDB.Driver` file is `Properties/AssemblyInfo.cs` (Pass 3). So the handoff's "610 remaining" = 536 + 73 + 1.

Judgment calls:
- **Five annotation tasks** (requested 4–6, at most about 20 files each): T1 11, T2 10, T3 19, T4 18, T5 15; lines 875–1,841 per task.
- **T1 groups the root framework with the helpers SCRAM/PLAIN consume.** All 13 T1 consumer sites (`ConnectionInitializer`, `ClusterBuilderExtensions`, `MongoCredential`) are fixed by T1 shapes, and `transport-reviewer` reviews the connection-initialization hooks in one place. `SaslPrepHelper` (796 lines of code-point tables) is directive-only and rides along with `UsernamePasswordCredential`, its only consumer.
- **T2 (SCRAM + PLAIN) is adjacent to T1** (the dispatch asked to keep `SaslAuthenticator`/steps/mechanisms together or adjacent): both use `UsernamePasswordCredential` and share F1–F3.
- **T3 pairs OIDC with `External`.** They do not depend on each other, but both fetch tokens from cloud metadata/file sources and share the security lens (token caching, HTTP). `External` is the auth half of the 1o/1m KMS providers, so `encryption-reviewer` joins T3.
- **GSSAPI is split by platform:** T4 is the Windows SSPI layer plus `ISecurityContext` (its interface; SSPI is the richer implementer), T5 is the Linux libgssapi layer plus the managed GSSAPI mechanism, steps and `SecurityContextFactory`, which consume both. Each native layer is reviewable by IL alone.
- **Docs go into `src/MongoDB.Driver/AGENTS.md`** ("Nullable annotations": the intro sentence, a Status paragraph, "Pass 2f decisions", the release-note section "None: internal only", the review list, notes for later, pre-existing issues) plus the root `AGENTS.md` progress sentence. `src/MongoDB.Driver/Authentication/AGENTS.md` gets one factual fix: its "Common abstractions" sentence states the oblivious tuple `(byte[] BytesToSendToServer, ISaslStep NextStep)`; it becomes `(byte[]? BytesToSendToServer, ISaslStep? NextStep)` with a pointer to the Driver "Nullable annotations" section (2a–2e precedent: no area-level nullable section).

## Plan-premise doubts (verify; the code wins)

1. **File count:** the roadmap's ~96 and the handoff's "root 17" are wrong; the folder has 82 files, 73 unannotated (root 11, because 6 root files were annotated in 1g).
2. **`IAuthenticator`/`IAuthenticatorFactory` are internal and oblivious**, not public annotated types; 1g/1i/2c annotated only their consumer positions (`IAuthenticator?`/`IAuthenticatorFactory?`). `MongoCredential` is public and annotated (1i); its `ToAuthenticator` is internal.
3. **The handoff's `GssapiSaslMechanism.cs:106/109`:** `:106` needs no `!` on net6.0+ (the existing `IsNullOrEmpty` check narrows); the only `!` is the net472-only one at `:121`.
4. **"OIDC `GetEnvironmentVariable` consumers"** are only `FileOidcCallback` (`OidcCallbackAdapterFactory` passes the provider through; `GcpAuthenticationCredentialsProvider.cs:62` calls `Environment.GetEnvironmentVariable` directly under `??`, clean).
5. **No logging or events** in the 73 files (`survey.sh`): `diagnostics-reviewer` is not needed.
6. **Counts are probe-based lower bounds** (hidden sites behind warned arguments and non-null parameters).
7. **The AWS project is unaffected** (no IVT); the dispatch's "AWS project's SASL steps and registration" interplay reduces to the comment-level references and the shared 1g interfaces, which 2f does not change.

## The annotation audit

As in 1b–2e:
1. `python3 .superpowers/scratch/enable-nullable.py <files>`.
2. Grep null-relevant lines per file **with `bash -c`** (or a script file): `= null`, `== null`, `!= null`, `is null`, `is not null`, `?.`, `??`, `??=`, ` as `, `Ensure.`, `return null`, `return default`, `default(`, `TryGetValue`, `TryParse`, `GetValue(`, `out `, `HasValue`, `.Value`, `() =>`, `IsNullOrEmpty`, `context.Identity`, `context.Mechanism`, `context.MechanismProperties`, `context.ClusterEndPoints`, `context.IdentityEvidence`, `conversation.`, `bytesReceivedFromServer`, `Username`, `Password`, `SecureString`, `ServerApi`, `PrincipalName`, `TokenResource`, `Callback`, `Environment`, `_cachedCredentials`, `Dispose`, `override`, `DllImport`, `MarshalAs`, `StructLayout`, `GetEnvironmentVariable`, `GetHostAndPort`, `ToByteArray`, `Next(`.
3. Decide every member (public, internal and private) from the body, its guard, its initializer, every constructor and every product creator (F0).
4. Build all four TFMs.
5. Fix annotations first, and use `!` only with a true (or hybrid) invariant.

**Expected directive-only files** (silent in the probe and expected to stay shape-free): `IAuthenticator`, `IAuthenticatorFactory`, `AuthenticatorFactory`, `UsernamePasswordCredential`, `SaslPrepHelper`, `SaslMapParser`, `IScramShaAlgorithm`, `ScramSha1Algorithm`, `ScramSha256Algorithm`, `IExternalCredentials`, `IExternalAuthenticationCredentialsProvider`, `AzureAuthenticationCredentialsProvider`, `GcpAuthenticationCredentialsProvider`, `ExternalCredentialsAuthenticators`, `OidcCredentials`, `HttpRequestOidcCallback`, `AzureOidcCallback`, `GcpOidcCallback`, the 10 enums (`GssEnums` ×4 in one file, `AuthIdentityFlag`, `DataRepresentation`, `EncryptQualityOfProtection`, `QueryContextAttribute`, `SecurityBufferType`, `SecurityCredentialUse`, `SspiContextFlags`, `SspiPackage`), the structs `SecurityPackageContextSizes`, `SspiHandle`, `Oid`, and `GssOutputBuffer`, `GssapiSafeHandle`, `Libgssapi/NativeMethods`. **Expected to change although silent:** `AuthenticationHelper` (F6), `MongoDBX509Authenticator` (F8), `ISecurityContext` (F16), `OidcCallbackAdapterFactory` (F12, 3 `!`), `OidcObtainCredentialsSaslStep` (F13), `Sspi/NativeMethods` (F17), `SecurityPackageInfo` (F17), `GssInputBuffer`/`GssapiSecurityContext`/`GssapiServicePrincipalName` (F16/F18), `SecurityBuffer` (F16, if P3).

**Expected `!` sites (35 measured by shape probe 2; anything else is a finding to justify):**

| Task | Expected `!` | Form | Count |
|---|---|---|---|
| T1 | `DefaultAuthenticator.cs:163` `_speculativeAuthenticator!` | real, F7 | 1 |
| T1 | `SaslAuthenticator.cs:214` `bytesToSend!` | hybrid, F5 | 1 |
| T1 | `SaslMechanismRegistry.cs:57` `context.Mechanism!` | hybrid, F4 | 1 |
| T2 | `ScramCache.cs:42` `_cachedEntry!` | real, F10 | 1 |
| T2 | `ScramShaSecondSaslStep.cs:46` `bytesReceivedFromServer!` (net6.0+), `:52` `conversation!` | hybrid, F1 | 2 |
| T2 | `ScramShaLastSaslStep.cs:38` `bytesReceivedFromServer!` (net6.0+), `:43` `conversation!` | hybrid, F1 | 2 |
| T2 | `ScramShaSaslMechanism.cs:57` `context.Identity!`, `:58` `Username!` | hybrid, F3 | 2 |
| T2 | `PlainSaslMechanism.cs:40` `context.Identity!`, `:44` `Username!` | hybrid, F3 | 2 |
| T3 | `OidcSaslMechanism.cs:41` `context.Identity!`; `:51` `ClusterEndPoints!`, `MechanismProperties!` | hybrid, F3 | 3 |
| T3 | `OidcCallbackAdapterFactory.cs:60/61` `TokenResource!`, `:75` `callback!` | real, F12 | 3 |
| T3 | `FileOidcCallback.cs:49` `filePath!` | hybrid, F12 | 1 |
| T4 | `SspiSecurityContext.cs:115/212` `descriptor.ToByteArray()!` | real, F16 | 2 |
| T4 | `SspiSecurityContext.cs:237/244/266` `_credential!` | hybrid, F17 | 3 |
| T4 | `AuthIdentity.cs:45` `username!` (net472 only) | real, F17 | 1 |
| T5 | `GssapiSaslMechanism.cs:75` `context.Identity!` | hybrid, F3 | 1 |
| T5 | `GssapiSaslMechanism.cs:121` `hostName!` (net472 only) | real, F15 | 1 |
| T5 | `SecurityContextFactory.cs:57` `authorizationId!` | hybrid, F15 | 1 |
| T5 | `GssapiFirstSaslStep.cs:48/57/60`, `GssapiInitializeSaslStep.cs:45`, `GssapiNegotiateSaslStep.cs:46/74` `conversation!`; `GssapiNegotiateSaslStep.cs:42` `bytesReceivedFromServer!` | hybrid, F1 | 7 |

Totals: **35** (9 real, 26 hybrid, 0 pass-through); by task T1 3, T2 9, T3 7, T4 6, T5 10. TFM-specific: 2 net472-only, 2 net6.0+-only; all others serve all four TFMs.

**Expected flow attributes:** the 9 `[NotNullWhen(true)]` of F19. Any other is a Ruling.

## Standard task procedure

**Builds:** `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings; covers the AWS and Encryption projects).

**Contract tests:** the 2f contract class on net6.0/net8.0/net10.0, plus every other contract class that pins a file the task edits or consumes:
- `NullableTopologyContractTests` (1g: `SaslAuthenticator` speculative-step behavior, `IOidcCallback`, GSSAPI exceptions) for T1, T3, T5;
- `NullableRootSettingsContractTests` (1i: `MongoCredential`) for T1 and T2;
- `NullableInternalTopologyContractTests` (2c: `ConnectionInitializer`, `ClusterBuilderExtensions`) and `NullableInfrastructureContractTests` (1f: `ConnectionSettings`) for T1;
- `NullableRootGridFsSearchEncryptionContractTests` (1m: KMS providers) for T3;
- `NullableAwsAuthenticationContractTests` (1p: the AWS steps against the unchanged 1g interfaces) for T1.

At the end of each task, run the whole set (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net10.0; **1,071 facts before the pass**.

**Baseline diff of the existing tests.** Run at `BASE` in a `git archive` copy under `/private/tmp/nrt-scratch/2f-t<N>/` and at head, on net10.0; the failing-test name sets must be identical:

```
dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "<2f baseline filter>"
```

The 2f baseline filter is:

```
FullyQualifiedName~Authentication|FullyQualifiedName~Specifications.auth|FullyQualifiedName~MongoCredentialTests|FullyQualifiedName~ConnectionInitializerTests|FullyQualifiedName~BinaryConnectionTests|FullyQualifiedName~ClusterBuilderTests|FullyQualifiedName~MongoClientSettingsTests|FullyQualifiedName~ConnectionStringTests|FullyQualifiedName~KmsProvider
```

- The auth unit tests live in `tests/MongoDB.Driver.Tests/Authentication/` (`AuthenticationHelperTests`, `AuthenticatorFactoryTests`, `CacheableCredentialsProviderTests`, `MongoDBX509AuthenticatorTests`, `PlainAuthenticatorTests`, `SaslMechanismRegistryTests`, `SaslPrepHelperTests`, `ScramSha1AuthenticatorTests`, `ScramSha256AuthenticatorTests`, `Oidc/FileOidcCallbackTests`, `Oidc/OidcConfigurationTests`, `Libgssapi/GssapiSecurityCredentialTests`, `Gssapi/Sspi/NativeMethodsTests`); the SCRAM/PLAIN/X.509 authenticator tests run server-free against mocked connections and are the main behavioral regression net for T1/T2 (they assert exact SASL payload bytes).
- **No `mongod` runs here** (the root `AGENTS.md` "connection always available" is false on this machine), so server-backed tests fail identically at base and head. **The per-mechanism live auth tests need environment variables that are not set** (`GSSAPI_TESTS_ENABLED`/`AUTH_HOST`/`AUTH_GSSAPI`, `OIDC_ENV`, `MONGO_X509_CLIENT_CERTIFICATE_PATH`/`_PASSWORD`, `PLAIN_AUTH_TESTS_ENABLED`, `AWS_TESTS_ENABLED`). Per the repo rule, do not work around them: they skip identically at base and head, and the docs task records that they **must be run against a live deployment before merge** (handoff §7). The Windows-only and Linux-only GSSAPI tests skip on macOS.
- Wrap the run in `caffeinate -ims`.

**Repository checks:**
- guard `.github/scripts/check-nullable.sh --base main` (counts below);
- `.github/scripts/check-license-headers.sh` (it must still accept `SaslPrepHelper.cs`'s dual banner);
- `dotnet format CSharpDriver.sln --verify-no-changes` (real exit code);
- bytes: `.superpowers/scratch/verify-bytes.sh <BASE> <files>`, including every annotated consumer touched (none expected).

**IL comparison.** Compare the whole `MongoDB.Driver.dll`, base vs head, on net10.0 + net472, with `ilspycmd -il` and the 2c normalizer `/private/tmp/nrt-scratch/2c-final/tools/norm2.py`, mode `mid` (copy it into the task folder, or recreate it from the 2c/2d/2e `final-review.md` if it is gone). It:
- strips the `Nullable*Attribute` blobs and blank lines;
- masks the `<PrivateImplementationDetails>` RVA labels;
- drops the `.param type`/`.param [n]` headers;
- **keeps the `.param constraint` and `.interfaceimpl` headers**;
- **must not strip `pinvokeimpl(…)`, `marshal(…)`, `.pack`/`.size` or field-order lines** (T4/T5: additionally diff those lines alone and report "identical").

The result must be identical except for documented artifacts:
- the flow attributes of F19 (and any Ruling);
- `.interfaceimpl` `NullableAttribute` carriers on every 2f type and compiler-generated async state machine that implements an interface. Expected carriers include: the 9 steps (`ISaslStep`), the 4 mechanisms (`ISaslMechanism`), `SaslMechanismRegistry`, the 3 authenticators (`IAuthenticator`), `AuthenticatorFactory`, `ScramSha1/256Algorithm`, `OidcCallbackAdapter` (and `IOidcCallbackAdapter : IDisposable`), `OidcCallbackAdapterCachingFactory`, `FileOidcCallback`/`HttpRequestOidcCallback` (`IOidcCallback`), `AzureCredentials`/`GcpCredentials`, the 3 external providers, `HttpClientWrapper`, `ISecurityContext : IDisposable`, `SspiSecurityContext`/`GssapiSecurityContext` (`ISecurityContext`), `AuthIdentity`/`GssInputBuffer`/`GssOutputBuffer` (`IDisposable`), and the state machines of the 15 `async` methods. **List separately the carriers with a non-zero type-argument flag** (expected: `AzureAuthenticationCredentialsProvider : IExternalAuthenticationCredentialsProvider<AzureCredentials>`, `GcpAuthenticationCredentialsProvider : …<GcpCredentials>`, `CacheableCredentialsProvider<TCredentials> : IExternalAuthenticationCredentialsProvider<TCredentials>, ICredentialsCache<TCredentials>`, and any other the implementer finds);
- informational `.param type`/`.param [0]` headers on generic positions (F14), and the `SetStateMachine` `.param [1]` swap of every async state machine (-N on net10.0, +N on net472, as 2c–2e documented);
- the `#nullable enable` cached-delegate artifact of 1k/1n (81 `=>` in the 73 files; confirm any delegate surprise with a control build of the base file with only the directive);
- explicit generic type arguments that are IL-identical (F13 `Task.FromResult<(byte[]?, ISaslStep?)>`, F18 `List<string?>`).

**Every task report lists its complete artifact set**, not a sample: counts per kind and per TFM, every carrier named, the non-zero blobs, and the informational `.param` +/- counts per TFM. **Every task report also states, method by method, that the security-critical bodies listed in the header are IL-identical** (name the methods compared).

**Public surface dump** of `MongoDB.Driver.dll`, base vs head (reflection or `ilspycmd` over public/protected members, nullable attributes filtered): identical, since 2f has no public type. There is no idiom probe (nothing is public); record the annotated-consumer build result instead.

## Review Focus

1. **Byte-identical behavior (auth-reviewer + security-reviewer, every task):** confirm in writing that the SASL payloads, nonce generation, SCRAM key derivation, iteration counts, `SaltedPassword`, signature checks (constant-time), cache keys, `SecureString` handling and zeroing, OIDC caching/locking/throttling/refresh, GSSAPI canonicalization/SPN/credential acquisition and every P/Invoke/marshaling detail are unchanged (IL-identical method bodies, named).
2. **Reverse dependencies:** every annotated consumer in the table builds clean on four TFMs with **no consumer edit**.
3. **F0–F21** applied exactly where stated, with counts; every non-null unguarded input has its creator evidence written down; every `?` has its null-producing or null-tolerating path cited.
4. **Every `!`** audited by removal on all four TFMs, with true (or hybrid) wording and the TFMs it serves (expected list above). Hybrid exception halves describe the real present-day failure (exception type and thrower). No `a?.B!` mistakes; no `null!`.
5. **Interface parity** (no CS8764–CS8769, CS8612, CS8613, CS8615, CS8619): the 9 steps vs `ISaslStep`, the 4 mechanisms vs `ISaslMechanism` (SCRAM's widened `Initialize`), `SaslMechanismRegistry` vs `ISaslMechanismRegistry`, the OIDC callbacks vs `IOidcCallback`, every 2f interface implementer; the AWS steps/mechanism still pass their 1p parity pins.
6. **Connection-time integration (transport-reviewer, T1 and final):** `ConnectionInitializer.SendHello`/`Authenticate`, `HelloHelper.CustomizeCommand`, `BinaryConnection` re-authentication (`OnReAuthenticationRequired`), speculative authentication (`CustomizeInitialHelloCommand`, `TryUseSpeculativeAuthentication`, `DefaultAuthenticator.GetOrCreateAuthenticator`), arbiter skip, `ServerApi` propagation into the auth `CommandWireProtocol`s — unchanged.
7. **Async/threading (async-reviewer):** twins annotated identically (F20, `AssertAsyncTwinParity` incl. `ValueTask`); no token, `OperationContext` or `ConfigureAwait` expression changed; the OIDC `SemaphoreSlim` use and the two pre-existing sync-over-async calls untouched.
8. **Windows/Linux native code (T4/T5):** reviewed by IL + net472 build only; `pinvokeimpl`/`marshal`/layout lines identical; `SafeHandle` release logic untouched (including the pre-existing candidates of F21).
9. **KMS (encryption-reviewer, T3 and final):** `AzureKmsProvider`/`GcpKmsProvider` and the `External` providers unchanged in behavior and caching.
10. **IL/public surface:** identical except the documented artifacts, listed completely. **Bytes:** no BOM added, LF preserved, the `SaslPrepHelper.cs` banner untouched.

## File Structure (73 files)

All paths are under `src/MongoDB.Driver/Authentication/`. Lines / directive-only sites per file in parentheses.

| Task | Files | Lines | Probe sites |
|---|---|---|---|
| T1 Root authenticator framework and helpers (+ contract-test file) | `IAuthenticator.cs` (32/0) `IAuthenticatorFactory.cs` (22/0) `AuthenticatorFactory.cs` (35/0) `AuthenticationHelper.cs` (138/0) `UsernamePasswordCredential.cs` (91/0) `SaslPrepHelper.cs` (796/0) `SaslMapParser.cs` (88/0) `SaslAuthenticator.cs` (280/8) `SaslMechanismRegistry.cs` (67/2) `DefaultAuthenticator.cs` (166/4) `MongoDBX509Authenticator.cs` (126/0) (11) | 1,841 | 14 + 13 consumer |
| T2 SCRAM-SHA-1/256 and PLAIN | `ScramSha/IScramShaAlgorithm.cs` (48/0) `ScramSha/ScramSha1Algorithm.cs` (59/0) `ScramSha/ScramSha256Algorithm.cs` (93/0) `ScramSha/ScramCache.cs` (161/4) `ScramSha/ScramShaFirstSaslStep.cs` (74/2) `ScramSha/ScramShaSecondSaslStep.cs` (110/2) `ScramSha/ScramShaLastSaslStep.cs` (66/3) `ScramSha/ScramShaSaslMechanism.cs` (119/5) `Plain/PlainSaslStep.cs` (49/3) `Plain/PlainSaslMechanism.cs` (96/4) (10) | 875 | 23 + 1 consumer |
| T3 OIDC and External cloud credentials | `External/IExternalCredentials.cs` (25/0) `External/IExternalAuthenticationCredentialsProvider.cs` (26/0) `External/HttpClientWrapper.cs` (66/1) `External/CacheableCredentialsProvider.cs` (97/2) `External/AzureAuthenticationCredentialsProvider.cs` (108/0) `External/GcpAuthenticationCredentialsProvider.cs` (81/0) `External/ExternalCredentialsAuthenticators.cs` (48/0) `Oidc/OidcCredentials.cs` (36/0) `Oidc/OidcConfiguration.cs` (137/2) `Oidc/HttpRequestOidcCallback.cs` (83/0) `Oidc/AzureOidcCallback.cs` (56/0) `Oidc/GcpOidcCallback.cs` (43/0) `Oidc/FileOidcCallback.cs` (73/3) `Oidc/OidcCallbackAdapter.cs` (177/5) `Oidc/OidcCallbackAdapterFactory.cs` (78/0) `Oidc/OidcSaslStep.cs` (37/2) `Oidc/OidcCachedCredentialsSaslStep.cs` (43/2) `Oidc/OidcObtainCredentialsSaslStep.cs` (50/2) `Oidc/OidcSaslMechanism.cs` (133/6) (19) | 1,397 | 25 |
| T4 Windows SSPI interop and `ISecurityContext` | `Gssapi/ISecurityContext.cs` (30/0) `Gssapi/Sspi/AuthIdentity.cs` (83/3) `Gssapi/Sspi/AuthIdentityFlag.cs` (32/0) `Gssapi/Sspi/DataRepresentation.cs` (36/0) `Gssapi/Sspi/EncryptQualityOfProtection.cs` (32/0) `Gssapi/Sspi/NativeMethods.cs` (355/0) `Gssapi/Sspi/QueryContextAttribute.cs` (32/0) `Gssapi/Sspi/SecurityBuffer.cs` (77/0) `Gssapi/Sspi/SecurityBufferDescriptor.cs` (158/2) `Gssapi/Sspi/SecurityBufferType.cs` (48/0) `Gssapi/Sspi/SecurityCredentialUse.cs` (31/0) `Gssapi/Sspi/SecurityPackageContextSizes.cs` (34/0) `Gssapi/Sspi/SecurityPackageInfo.cs` (38/0) `Gssapi/Sspi/SspiContextFlags.cs` (44/0) `Gssapi/Sspi/SspiHandle.cs` (69/0) `Gssapi/Sspi/SspiPackage.cs` (28/0) `Gssapi/Sspi/SspiSecurityContext.cs` (386/1) `Gssapi/Sspi/SspiSecurityCredential.cs` (105/2) (18) | 1,618 | 8 |
| T5 libgssapi interop and the GSSAPI mechanism | `Gssapi/Libgssapi/GssEnums.cs` (45/0) `Gssapi/Libgssapi/Oid.cs` (41/0) `Gssapi/Libgssapi/GssInputBuffer.cs` (73/0) `Gssapi/Libgssapi/GssOutputBuffer.cs` (66/0) `Gssapi/Libgssapi/GssapiSafeHandle.cs` (29/0) `Gssapi/Libgssapi/NativeMethods.cs` (64/0) `Gssapi/Libgssapi/Gss.cs` (65/2) `Gssapi/Libgssapi/GssapiServicePrincipalName.cs` (51/0) `Gssapi/Libgssapi/GssapiSecurityCredential.cs` (75/1) `Gssapi/Libgssapi/GssapiSecurityContext.cs` (80/0) `Gssapi/SecurityContextFactory.cs` (72/3) `Gssapi/GssapiFirstSaslStep.cs` (70/3) `Gssapi/GssapiInitializeSaslStep.cs` (58/2) `Gssapi/GssapiNegotiateSaslStep.cs` (86/3) `Gssapi/GssapiSaslMechanism.cs` (139/9) (15) | 1,014 | 23 |
| T6 Final reviews, then the code fix wave (**may be skipped** if no finding needs a code change) | files named by the findings | | |
| T7 Docs and verification (+ final-review triage list) | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md`, one stale sentence in `src/MongoDB.Driver/Authentication/AGENTS.md` | | |

11 + 10 + 19 + 18 + 15 = 73 files (6,745 lines), disjoint and equal to the survey (script-verified by `tasks.py`). Probe sites: 93 in the 73 files + 14 in the 3 annotated consumers = 107.

**Guard counts (cumulative, from 1,286):**

| After | Guard |
|---|---|
| T1 | **1,297** |
| T2 | **1,307** |
| T3 | **1,326** |
| T4 | **1,344** |
| T5 | **1,359** |
| T6, T7 | **1,359** |

**Order:**
1. **T1–T5.** Each task: opus implementer → opus task reviewer + area reviewers in parallel → fix round via `SendMessage`. Amend with `--amend` while unpushed and before the next task commits; otherwise use a new commit.
   - The reviewers run on a `git archive` copy of the task's HEAD under `/private/tmp/nrt-scratch/2f-t<N>-review/`, **never building in the repo**, because the next task's implementer overlaps them in the repo. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only use). Reviewers never run a mutating git command and never create files in the repo.
2. **T6: final reviews** over `BASE_T1..HEAD_T5`, in parallel; the list is in T6. **Then, only if a finding needs a code change, one code fix wave** (one NEW commit; Important findings + chosen Minors; guard unchanged). If nothing needs code, record "no fix wave" in the ledger and skip the commit (2b precedent).
3. **T7: docs.** They describe the final code and include the triage table of every final-review finding and deferred task-review Minor.
4. **Docs check.** The opus whole-pass reviewer, `auth-reviewer` and `security-reviewer` re-read the docs against the code.
5. **Fold the docs fixes into the T7 commit with `--amend`** (docs only). A code finding at this stage gets its own commit and a re-verify, then the docs are amended to match.

**Ledger hygiene (2a–2e lesson):** save **every reviewer Minor's full text verbatim** into `progress.md` (task reviewers, area reviewers and final reviewers alike), not a paraphrase.

---

### Task 1: Root authenticator framework and helpers (+ contract-test file)

**Files:** the 11 T1 files. Create `tests/MongoDB.Driver.Tests/Authentication/NullableInternalAuthenticationContractTests.cs`. Consumer edits: none expected.

**Per-task review (parallel):** opus task reviewer + `auth-reviewer` (SASL framework, speculative auth, default negotiation, X.509) + `security-reviewer` (`UsernamePasswordCredential`, `SaslPrepHelper`, `MongoPasswordDigest` buffers, no secret in exception messages) + `transport-reviewer` (`ConnectionInitializer`/`HelloHelper`/`BinaryConnection` hooks, `AuthenticationHelper`) + `async-reviewer` (the four `Authenticate`/`AuthenticateAsync` pairs).

**Interfaces.**
- *Consumes:* 1g `ISaslMechanism`/`ISaslMechanismRegistry`/`ISaslStep`/`SaslContext`/`SaslConversation`, 1i `MongoIdentity`/`MongoIdentityEvidence`/`PasswordEvidence`, 2c `ConnectionDescription`/`HelloResult`/`IConnection`/`HelloHelper`, 2d `CommandWireProtocol<T>` (`TResult?` results), 2a `OperationContext`/`SecureStringHelper`/`StringUtilities`, `MongoClientSettings.Extensions` (1j/1m `IExtensionManager.SaslMechanisms`), Bson.
- *Produces:* `IAuthenticator`/`IAuthenticatorFactory`/`AuthenticatorFactory` (annotated `ConnectionSettings`, `ClusterRegistry`, `ClusterBuilderExtensions`, `ConnectionInitializer`, `HelloHelper`, `MongoCredential`), `AuthenticationHelper` (annotated `ConnectionInitializer`), `SaslAuthenticator` (annotated `BinaryConnection`, `RetryabilityHelper`, `MongoCredential`, `ClusterBuilderExtensions`; T2/T3/T5 mechanisms are driven by it), `SaslMechanismRegistry` (annotated `ExtensionManager`), `DefaultAuthenticator`, `MongoDBX509Authenticator`, `UsernamePasswordCredential`/`SaslPrepHelper`/`SaslMapParser` (T2).

**Audit starting points (verify; the code wins, record Rulings):**
1. **F4/F5:** registry `out` + hybrid; `TryCreate` parameters and `out`; `_speculativeContinueStep`; `TryUseSpeculativeAuthentication` flow attribute; `result` locals (no `!` at `:114/:180`); the `:214` hybrid.
2. **F6/F7/F8:** `IAuthenticator?` ×2 twins; `DefaultAuthenticator` shapes and the real `!` at `:163`; X.509 `string?`/`ServerApi?`, no `!` at `:60/:81`.
3. **F9:** `UsernamePasswordCredential`, `SaslPrepHelper`, `SaslMapParser`, `IAuthenticator`, `IAuthenticatorFactory`, `AuthenticatorFactory`: directive only expected.

**Review focus (in addition to the header):** the 13 T1 consumer sites (`ConnectionInitializer.cs:56/92`, `ClusterBuilderExtensions.cs:277/290/297-299`, `MongoCredential.cs:363/368/371`) clean with **no** consumer edit; speculative-auth flow unchanged; `NullableTopologyContractTests` and `NullableAwsAuthenticationContractTests` still pass.

- [ ] **Step 1:** `git branch --show-current` is `CSHARP-0000`; record `BASE=$(git rev-parse HEAD)` (expect `a6c0b2656b` or a later docs-free HEAD); confirm the scratch scripts exist; guard 1286.
- [ ] **Step 2 (RED):** create the contract-test file (banner, gating, helpers copied from the 2e file, `AssertAsyncTwinParity` extended to `ValueTask<T>` and tuple elements), then add pins (state **and** behavior).
  - **Sweep:** the 11 files' types, with an allow-list of the `?` positions and a count. Expected: `AuthenticationHelper.Authenticate(Async)(authenticator)`, `SaslAuthenticator.TryCreate(identityEvidence, mechanismProperties, serverApi, authenticator)`, its constructor `serverApi`, `_serverApi`, `_speculativeContinueStep`, `TryUseSpeculativeAuthentication(result, step)`, `SaslMechanismRegistry.TryCreate(mechanism)`, `DefaultAuthenticator(identityEvidence, serverApi)` and its three fields, `MongoDBX509Authenticator(username, serverApi)` and its two fields. Adjust to the code.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on `SaslMechanismRegistry.TryCreate`'s `mechanism`, `SaslAuthenticator.TryCreate`'s `authenticator`, `TryUseSpeculativeAuthentication`'s `result`.
  - **Parity/twins:** `SaslMechanismRegistry : ISaslMechanismRegistry`; `SaslAuthenticator`/`DefaultAuthenticator`/`MongoDBX509Authenticator : IAuthenticator`; `AuthenticatorFactory : IAuthenticatorFactory`; `AssertAsyncTwinParity` for the three authenticators and `AuthenticationHelper`.
  - **Behavior (server-free):**
    - `AuthenticationHelper.Authenticate(context, connection, description, null)` and `AuthenticateAsync(…, null)` return without touching a Moq `IConnection` (`Verify` no calls);
    - a private `new SaslMechanismRegistry()` with no registration: `TryCreate(new SaslContext { Mechanism = "X" }, out var m)` is false with `m` null; `SaslMechanismRegistry.CreateDefaultInstance().TryCreate(new SaslContext { Mechanism = "PLAIN", Identity = new MongoExternalIdentity("$external", "u"), IdentityEvidence = new PasswordEvidence("fake") }, out var plain)` is true;
    - `new MongoDBX509Authenticator(null, null).CustomizeInitialHelloCommand(context, new BsonDocument("hello", 1))` adds `speculativeAuthenticate: { authenticate: 1, mechanism: "MONGODB-X509" }` with no `user` element;
    - `new SaslAuthenticator(mechanismWithNullSpeculativeStep, serverApi: null).CustomizeInitialHelloCommand(…)` leaves the hello unchanged.
  - **Run** `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInternalAuthenticationContractTests"`: the state assertions FAIL and the behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate; append decision-log rows (from 430).
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract classes: the new one, `NullableTopologyContractTests`, `NullableRootSettingsContractTests`, `NullableInternalTopologyContractTests`, `NullableInfrastructureContractTests`, `NullableAwsAuthenticationContractTests`). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1297**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the Authentication root framework and helpers for nullable reference types`.

---

### Task 2: SCRAM-SHA-1/256 and PLAIN

**Files:** the 10 T2 files. Consumer edits: none expected (`MongoCredential.cs:493` clears through F11).

**Per-task review (parallel):** opus task reviewer + `auth-reviewer` (RFC 5802/7677 conversation, default negotiation, PLAIN RFC 4616) + `security-reviewer` (nonce RNG, PBKDF2/HMAC, constant-time compare, `ScramCache` keyed by `SecureString`, password zeroing, PLAIN NUL smuggling check) + `async-reviewer` (the step twins).

**Interfaces.**
- *Consumes:* Task 1 (`UsernamePasswordCredential`, `SaslMapParser`, `AuthenticationHelper.MongoPasswordDigest`), 1g `ISaslStep`/`ISaslMechanism`/`SaslContext`, 1i `PasswordEvidence`, 2a `IRandom`/`DefaultRandom`, `StringUtilities.ContainsNul(string?)`.
- *Produces:* the SCRAM/PLAIN mechanisms (registered by T1's `SaslMechanismRegistry`; driven by T1's `SaslAuthenticator`/`DefaultAuthenticator`), `PlainSaslMechanism.EnsureNoNulCharacters` (annotated `MongoCredential`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **F1:** the 5 steps copy `ISaslStep`; 4 hybrid `!` in Second/Last (2 net6.0+-only).
2. **F2:** both mechanisms' `CreateSpeculativeAuthenticationStep`/`TryHandleAuthenticationException`; SCRAM's widened `Initialize`.
3. **F3:** 2 `context.Identity!` + 2 `Username!` hybrids with the 1i-note wording.
4. **F10:** `ScramCache` fields, `TryGet` flow attribute + real `!`, `Equals(object?)`.
5. **F11:** `EnsureNoNulCharacters(string?, string?)`. `IScramShaAlgorithm`/`ScramSha1/256Algorithm`: directive only expected (the `#if` branches compile on every TFM).

**Review focus (in addition to the header):** the SCRAM conversation and key derivation are IL-identical (name `ScramShaFirstSaslStep.Execute`/`GenerateRandomString`/`PrepUsername`, `ScramShaSecondSaslStep.Execute`/`XOR`, `ScramShaLastSaslStep.Execute`/`ConstantTimeEquals`, `ScramSha1Algorithm.*`, `ScramSha256Algorithm.*`/`Hi256`, `ScramCache.*`, `PlainSaslStep.PreparePayload`, `EnsureNoNulCharacters`); `MongoCredential.cs:493` clean with no edit; the existing SCRAM/PLAIN authenticator tests (exact payload bytes) still pass.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 10 files' types, with an allow-list and a count.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on both mechanisms' `nextStep` and on `ScramCache.TryGet`'s `entry`.
  - **Parity/twins:** the 5 steps vs `ISaslStep` (tuple element states included); both mechanisms vs `ISaslMechanism` (SCRAM with `widenedParameters` for `Initialize`'s two parameters); `ScramSha1/256Algorithm : IScramShaAlgorithm`; `AssertAsyncTwinParity` for the steps.
  - **Behavior (server-free; fake credentials only):**
    - `ScramShaSaslMechanism.CreateScramSha256Mechanism(context, fixedRandom).CreateSpeculativeAuthenticationStep()` is non-null and its `Execute(null, null, default)` returns `n,,n=user,r=<fixed nonce>` bytes and a second step (the existing test helpers' fixed `IRandom`);
    - `new ScramCache().TryGet(key, out var e)` is false with `e` null; after `Add(key, entry)`, `TryGet(equalKey, out e)` returns the same entry;
    - `new ScramShaLastSaslStep(signature).Execute(conversation, wrongSignatureBytes, default)` throws `MongoAuthenticationException` (message unchanged), and with the right bytes returns an empty payload and a null next step;
    - `PlainSaslMechanism.EnsureNoNulCharacters(null, null)` does not throw; `("a\0b", "p")` throws `ArgumentException` with the spec message;
    - PLAIN `CreateSpeculativeAuthenticationStep()` is null.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootSettingsContractTests`; baseline diff including `ScramSha1AuthenticatorTests`, `ScramSha256AuthenticatorTests`, `PlainAuthenticatorTests`, `SaslPrepHelperTests`, `MongoCredentialTests`). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1307**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the SCRAM-SHA and PLAIN authentication mechanisms for nullable reference types`.

---

### Task 3: OIDC and External cloud credentials

**Files:** the 19 T3 files. Consumer edits: none expected.

**Per-task review (parallel):** opus task reviewer + `auth-reviewer` (OIDC callback/environment flows, speculative cached token, re-authentication) + `security-reviewer` (token caching/expiry/invalidation, the double-checked read, HTTP metadata requests, file token reads, exception messages) + `async-reviewer` (`SemaphoreSlim`, `ValueTask`, throttle twins, the two sync-over-async calls left untouched) + `encryption-reviewer` (the `External` providers behind the Azure/GCP KMS providers).

**Interfaces.**
- *Consumes:* Task 1 (`SaslAuthenticator`), 1g `IOidcCallback`/`OidcAccessToken`/`OidcCallbackParameters`, 2a `IClock`/`SystemClock`, `IEnvironmentVariableProvider` (`string?`), `IFileSystemProvider`, Bson (`TryParse`, `GetValue(…, null)`).
- *Produces:* `OidcSaslMechanism` (registered by T1's registry), `OidcConfiguration` constants (annotated `MongoCredential`), `ExternalCredentialsAuthenticators` and providers (annotated `AzureKmsProvider`, `GcpKmsProvider`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **F12:** `OidcConfiguration` shapes; the 3 real `!` in the factory; `FileOidcCallback` `string?` and hybrid.
2. **F13:** adapter interface and field; `UsedCredentials`/`PreparePayload`; the explicit `Task.FromResult<…>` type argument; `principalName`.
3. **F1/F2/F3:** the 2 OIDC steps (no `!`), the mechanism's `CreateSpeculativeAuthenticationStep`/`TryHandleAuthenticationException`, the 3 `OidcSaslMechanism` hybrids.
4. **F14:** `CacheableCredentialsProvider` `TCredentials?` + `IsValidCache` attribute; `HttpClientWrapper` local; the other `External` files and `OidcCredentials`/`HttpRequestOidcCallback`/`AzureOidcCallback`/`GcpOidcCallback`: directive only expected.

**Review focus (in addition to the header):** OIDC caching, locking, throttle and the replay rule IL-identical (name `OidcCallbackAdapter.*`, `OidcSaslMechanism.CreateSpeculativeAuthenticationStep`/`Initialize`/`TryHandleAuthenticationException`, `OidcSaslStep.PreparePayload`, `FileOidcCallback.*`, `HttpRequestOidcCallback.*`, `CacheableCredentialsProvider.*`, `HttpClientWrapper.GetHttpContentAsync`, both metadata helpers); `AzureKmsProvider.cs:33`/`GcpKmsProvider.cs:33` clean.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 19 files' types (the private `AzureHttpClientHelper`/`GcpHttpClientHelper` through `NonPublic`), with an allow-list and a count.
  - **Raw flags:** `CacheableCredentialsProvider<T>._cachedCredentials`/`Credentials` carry the nullable flag; `IExternalAuthenticationCredentialsProvider<T>.CreateCredentialsFromExternalSource` returns bare `TCredentials`.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on `OidcSaslMechanism.TryHandleAuthenticationException`'s `nextStep` and on `CacheableCredentialsProvider.IsValidCache`'s parameter.
  - **Parity/twins:** the 2 OIDC steps vs `ISaslStep`; `OidcSaslMechanism` vs `ISaslMechanism`; `FileOidcCallback`/`HttpRequestOidcCallback` vs `IOidcCallback`; `OidcCallbackAdapter : IOidcCallbackAdapter`; `OidcCallbackAdapterCachingFactory : IOidcCallbackAdapterFactory`; the 3 providers vs `IExternalAuthenticationCredentialsProvider<T>`; `HttpClientWrapper : IHttpClientWrapper`; `AssertAsyncTwinParity` (incl. `ValueTask<OidcCredentials>`).
  - **Behavior (server-free, network-free; fake tokens):**
    - `new OidcConfiguration(endPoints, null, new[] { KeyValuePair.Create<string, object>("ENVIRONMENT", "test") })` has null `PrincipalName`/`Callback`/`TokenResource`;
    - an `OidcCallbackAdapter` over a fake `IOidcCallback` and a fake `IClock`: `CachedCredentials` is null initially; after `GetCredentials`, it is cached; `InvalidateCachedCredentials(null)` clears it; `InvalidateCachedCredentials(otherCredentials)` keeps it; a callback returning null throws `InvalidOperationException`; dispose the adapter;
    - `FileOidcCallback.CreateFromEnvironmentVariable(fakeEnv(no variables), fakeFs, new[] { "OIDC_TOKEN_FILE" })` throws `ArgumentNullException` (the hybrid's exception half), and with a default path returns a callback whose `FilePath` is the default;
    - `new CacheableCredentialsProvider<AzureCredentials>(fakeProvider).Credentials` is null; after a fetch of a credential with an expiration, it is cached;
    - OIDC `CreateSpeculativeAuthenticationStep()` is null with no cached token.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableTopologyContractTests`, `NullableRootGridFsSearchEncryptionContractTests`; baseline diff including `Oidc/*Tests`, `CacheableCredentialsProviderTests`, `OidcAuthenticationProseTests` (skips without `OIDC_ENV`), the KMS provider tests). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1326**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the OIDC mechanism and external cloud credential providers for nullable reference types`.

---

### Task 4: Windows SSPI interop and `ISecurityContext`

**Files:** the 18 T4 files. Consumer edits: none (the T5 caller `SecurityContextFactory` stays oblivious until T5).

**Per-task review (parallel):** opus task reviewer + `auth-reviewer` (Kerberos via SSPI) + `security-reviewer` (credential handles, `AuthIdentity` password marshaling and zeroing, P/Invoke signatures, `SafeHandle` lifetime). **Windows-only: review by IL comparison (net10.0 + net472) and the four-TFM build; no native call is executed.**

**Interfaces.**
- *Consumes:* 1g `Win32Exception`/`GssapiException`, BCL `SafeHandle`/`Marshal`.
- *Produces:* `ISecurityContext` (T5 steps and `SecurityContextFactory`; libgssapi `GssapiSecurityContext` copies it in T5), `SspiSecurityCredential.Acquire`/`SspiSecurityContext` (T5 `SecurityContextFactory`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **F16:** `ISecurityContext` (`byte[]? Next(byte[]? challenge)`; `DecryptMessage`/`EncryptMessage` non-null); `SecurityBufferDescriptor.ToByteArray()` `byte[]?` + the 2 real `!`; `SecurityBuffer(byte[]?, …)` if P3.
2. **F17:** `string? principal` ×2; `AuthIdentity`/`SecurityPackageInfo` fields; `AuthIdentity`/`Acquire` parameters and the net472 real `!`; `_credential` `?` + 3 hybrids.
3. The enums and `SspiHandle`/`SecurityPackageContextSizes`: directive only expected.

**Review focus (in addition to the header):** `pinvokeimpl`/`marshal`/`.class … sequential` lines identical base vs head (report the diff of those lines alone); `ReleaseHandle`/`Dispose`/`DangerousAddRef`/`DangerousRelease` untouched; the `#if NET472` CER code unchanged; F21's SSPI candidates recorded, not fixed.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 18 files' types (fields included: `AuthIdentity`, `SecurityPackageInfo`, the extern parameters), with an allow-list and a count.
  - **Parity:** `SspiSecurityContext : ISecurityContext` (exact).
  - **Behavior (managed only; no `DllImport` call):**
    - `new SecurityBuffer(null, SecurityBufferType.Data)` has `Count == 0` and `Token == IntPtr.Zero` (if F16's P3 applies);
    - `new AuthIdentity(null, null)` has null `Username`/`Domain`, zero lengths and `Password == IntPtr.Zero`, and disposes cleanly;
    - `new SecurityBufferDescriptor(new[] { new SecurityBuffer(new byte[] { 1, 2 }, SecurityBufferType.Data), new SecurityBuffer(new byte[] { 3 }, SecurityBufferType.Stream) }).ToByteArray()` returns `{ 1, 2, 3 }` (multi-buffer branch; `Free` in `finally`), and a one-buffer descriptor over an empty buffer returns null.
    (These use only `Marshal.AllocHGlobal`/`Copy`/`FreeHGlobal`, which run on macOS.)
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (baseline diff; `Gssapi/Sspi/NativeMethodsTests` skips on macOS). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; P/Invoke/marshal lines identical; guard **1344**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the GSSAPI SSPI interop for nullable reference types`.

---

### Task 5: libgssapi interop and the GSSAPI mechanism

**Files:** the 15 T5 files. Consumer edits: none expected.

**Per-task review (parallel):** opus task reviewer + `auth-reviewer` (GSSAPI mechanism properties, canonicalization, SPN, the 3-step conversation) + `security-reviewer` (Kerberos credential acquisition with/without password, libgssapi buffers, the security-layer message) + `async-reviewer` (the 3 step twins). **Linux-only native layer: review by IL comparison and the four-TFM build.**

**Interfaces.**
- *Consumes:* Task 4 (`ISecurityContext`, `SspiSecurityCredential.Acquire`, `SspiSecurityContext`), 1g `ISaslStep`/`ISaslMechanism`/`SaslContext`/`SaslConversation`/`LibgssapiException`, 1f/2c `EndPointHelper.GetHostAndPort` (`string?` host), 2a `OperatingSystemHelper`/`SecureStringHelper`.
- *Produces:* `GssapiSaslMechanism` (registered by T1's registry; its name constant read by annotated `ClusterBuilderExtensions`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **F15:** the `string?`/`SecureString?` chain; the net472 real `hostName!`; the `authorizationId!` hybrid; `SecurityContextFactory` locals.
2. **F1/F2/F3:** the 3 steps (7 hybrids), the mechanism's `ISaslMechanism` shapes, `context.Identity!`.
3. **F16/F18:** `GssapiSecurityContext.Next(byte[]?)` with a narrower non-null return; `GssInputBuffer(byte[]?)`; `List<string?>`; `GssapiServicePrincipalName.Create(…, string? realm)`; `GssapiSecurityCredential.Acquire` overloads.
4. **F21:** the `CANONICALIZE_HOST_NAME` cast, the `SERVICE_NAME` cast and the `:109` throw are untouched.

**Review focus (in addition to the header):** GSSAPI canonicalization and SPN formation IL-identical (name `GssapiSaslMechanism.Create`/`Initialize`, the 3 steps' `Execute`, `SecurityContextFactory.InitializeSecurityContext`, `GssapiServicePrincipalName.Create`, `GssapiSecurityCredential.Acquire`, `GssapiSecurityContext.*`, `Gss.ThrowIfError`, `GssInputBuffer`/`GssOutputBuffer`); `pinvokeimpl`/`marshal` lines identical; `ISecurityContext` parity for both implementers.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 15 files' types, with an allow-list and a count.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on `GssapiSaslMechanism.TryHandleAuthenticationException`'s `nextStep`.
  - **Parity/twins:** the 3 steps vs `ISaslStep`; `GssapiSaslMechanism` vs `ISaslMechanism`; `GssapiSecurityContext : ISecurityContext` (`AssertInterfaceParityWithNarrowedResults` for `Next`); `AssertAsyncTwinParity` for the steps.
  - **Behavior (managed only; no native call):**
    - `GssapiSaslMechanism.Create(new SaslContext { Mechanism = "GSSAPI", Identity = new MongoExternalIdentity("u"), MechanismProperties = null })` has `ServiceName == "mongodb"`, null `Realm`, `CanonicalizeHostName == false`, and `CreateSpeculativeAuthenticationStep()` null;
    - `Initialize` with a conversation over an unsupported `EndPoint` type throws `MongoAuthenticationException` with the unchanged message (the null-host path, F15/F21) and calls no native code;
    - `new GssInputBuffer((byte[])null)` disposes cleanly.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableTopologyContractTests`; baseline diff; `Libgssapi/GssapiSecurityCredentialTests` skips without `GSSAPI_TESTS_ENABLED`). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1359**; `Authentication` fully annotated (the `comm` survey of the folder is empty).
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the GSSAPI mechanism and libgssapi interop for nullable reference types`.

---

### Task 6: Final reviews, then the code fix wave (before the docs; may be skipped)

**Run the final reviews first.** They run in parallel, each on its own `git archive` copy under `/private/tmp/nrt-scratch/2f-final-<reviewer>/`, over `BASE_T1..HEAD_T5`, and never run a mutating git command or create files in the repo:
- **opus whole-pass reviewer:**
  - IL base vs head on net10.0 + net472 for `MongoDB.Driver.dll` with the header-keeping normalizer, and the **complete** artifact list: counts per kind and per TFM, every `.interfaceimpl` carrier named, the non-zero type-argument blobs, the flow attributes, and the informational `.param` +/- per TFM including the `SetStateMachine` swap; the `pinvokeimpl`/`marshal`/layout lines identical;
  - the strip-annotation diff;
  - every `!` by removal on four TFMs (expected list of 35; wording; no `a?.B!`; no `null!`);
  - cross-task consistency of F0–F21 and of the directive-only claims;
  - the reverse-dependency table re-checked (no consumer edit);
  - the deferred task-review Minors triaged;
- **`auth-reviewer`:** all 73 files' mechanism, conversation and speculative-auth behavior; F1–F15 and F21; the AWS steps and mechanism unaffected; **explicit confirmation of byte-identical SASL payloads, nonce generation, SCRAM iterations/`SaltedPassword`/signature checks and GSSAPI canonicalization**;
- **`security-reviewer`:** credentials, `SecureString` handling and zeroing, token handling and OIDC caching/locking, Kerberos/SSPI/libgssapi interop, KMS external credentials, exception messages (no secret echoed by a new path; F21's `HttpClientWrapper` candidate judged); **explicit confirmation that no secret-handling body changed**;
- **`transport-reviewer`:** `ConnectionInitializer`, `HelloHelper`, `BinaryConnection` re-authentication, `ConnectionSettings`/`ClusterRegistry`/`ClusterBuilderExtensions` authenticator-factory plumbing (F5–F8);
- **`async-reviewer`:** every async twin in the 73 files (F20), the OIDC `SemaphoreSlim`/`ValueTask` code, the untouched sync-over-async calls; nothing changed;
- **`encryption-reviewer`:** the `External` providers and the `AzureKmsProvider`/`GcpKmsProvider` consumers (F14);
- **`api-stability-reviewer`:** the public surface dump of `MongoDB.Driver.dll` filtered of nullable attributes (expected identical); confirm that no type among the 73 is reachable as public (`IAuthenticator`/`IAuthenticatorFactory` included).

`diagnostics-reviewer` is not run: the 73 files contain no logging or event code (`survey.sh`).

Write `final-review.md` in the ledger folder with **every finding's full text**.

**Then, only if a finding needs a code change,** one opus (or sonnet) implementer applies every Important finding and the chosen Minors, annotation-only, in **one new commit** `CSHARP-0000: Address Pass 2f review feedback (…)`. Contract tests are updated with each change, the Standard task procedure runs, and the guard stays at **1359**. **If nothing needs a code change, record that in the ledger and skip the commit** (2b precedent). A finding that would change behavior (for example fixing an F21 bug) is **not** applied: it is recorded as pre-existing for the user.

---

### Task 7: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` ("Nullable annotations"):
- **Intro sentence:** the sentence that lists the covered sub-passes gains Pass 2f.
- **Status paragraph** after the Pass 2e one:
  - the 73 internal files in their five groups, the total 1,359, and that `Authentication` is fully annotated (all 82 `.cs` files);
  - 537 Driver files left oblivious (536 in `Linq/Linq3Implementation` plus `Properties/AssemblyInfo.cs`);
  - the annotated consumers touched (expected: none) and the contract-test file and its fact count (1,071 before the pass);
  - IL identical except the documented artifacts; public surface unchanged; the security-critical bodies confirmed identical by `auth-reviewer` and `security-reviewer`.
- **Pass 2f decisions:**
  - F0–F21 with counts and file:line, marking **code vs plan** deviations;
  - every `!` with its TFMs, in a table like 2e's;
  - the flow attributes;
  - the directive-only list;
  - the **complete IL artifact list** (every kind, counts per TFM, every `.interfaceimpl` carrier, the non-zero blobs, the informational `.param` counts), from the whole-pass review.
- **Signature-level changes for the 4.0 release notes (Pass 2f):** one sentence, "None: every 2f type is internal (InternalsVisibleTo does not make anything public)".
- **The "for the user's end-of-pass review" list:** F1–F21 with revert recipes. Call out F1 (hybrid vs real wording, shared with 1p A4), F3 (the `Identity!`/`Username!`/OIDC hybrids), F5 (the speculative-payload hybrid), F13 (the explicit `Task.FromResult` type argument), F16/F17 (the SSPI `!` and `_credential?`).
- **Notes for later sub-passes** (new, each verified by grep at the 2f head): 2g–2i (`Linq3Implementation`) reference no 2f type (expected; verify with `grep -w` of the 85 type names over the remaining oblivious files); anything the tasks report.
- **Mark DONE** the carried notes in the carry-forward table (the 2c/2d/2e "2f" items, the 1g "authentication and encryption" SASL items, the 1g/2c "unannotated implementers" SASL/OIDC items, the 1i "authentication consumers of the 1i credential types" items, the 2a/2c `GetEnvironmentVariable` 2f half, the 1f/2c `GetHostAndPort` GSSAPI item). Fix stale current-state sentences that call `Authentication` oblivious (for example the Pass 2e Status "72 in `Authentication`": the survey says 73). Leave historical per-pass statements, adding "now annotated in Pass 2f" pointers where a reader could be misled.
- **Pre-existing issues found (not fixed):** update the existing F21 entries (no duplicates) and add the confirmed plan-time candidates and anything the tasks report. **Record again that the per-mechanism live auth tests (GSSAPI, OIDC, X.509, PLAIN, AWS) and the Windows/Linux GSSAPI paths have not been run and must be run before merge.**
- **Stale area-doc fix:** `src/MongoDB.Driver/Authentication/AGENTS.md` "Common abstractions": the `ISaslStep` tuple becomes `(byte[]? BytesToSendToServer, ISaslStep? NextStep)`, with a pointer to the Driver "Nullable annotations" section; any other sentence the tasks find wrong, one sentence each, factual only.

Root `AGENTS.md` progress sentence: 1,359 annotated; Pass 2f done (`Authentication`); next is 2g (`Linq3Implementation`). The controller updates the handoff (`.superpowers/HANDOFF-nullable-reference-types.md`) and the Pass 2 roadmap, including the row 2f correction (73 files, not ~96); both stay uncommitted.

**Final-review triage list.** The docs task works from it; fill it in from `final-review.md` and `progress.md`. It is a table with one row per final-review finding and per deferred task-review Minor: id, source (reviewer + task), **full text**, and disposition (`T6 fix wave` (commit sha) / `T7 docs` (section) / `dropped` (reason) / `pre-existing` / `note for 2g+`). Every row must be resolved before Step 3; the docs check after T7 re-verifies the table against the final code.

- [ ] **Step 1:** write the docs from the task reports, `final-review.md`, the fix-wave report (if any) and the ledger. Every claim must be traceable; verify counts and file:line references by grep against the final code.
- [ ] **Step 2:** full verification:
  - solution build (0 warnings);
  - every Driver contract class (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net6.0/net8.0/net10.0 (expect 1,071 + the 2f facts);
  - the 2f baseline diff;
  - guard (1359);
  - license;
  - format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Pass 2f nullable decisions`.

**Docs check** (parallel, after Task 7): the opus whole-pass reviewer (docs spot-check against the code, the triage table, counts and file:line, the complete IL artifact list), `auth-reviewer` (the mechanism decisions and the Authentication area-doc fix) and `security-reviewer` (the byte-identity statement and the pre-existing-issue entries). Fold docs-only fixes into the Task 7 commit with `git commit --amend` (re-run guard, license and format). A code finding at this stage gets its own commit, a re-verify and an amended docs commit that matches. Then ledger the pass complete (HEAD, 1,359) and update the handoff (controller).

## Known pitfalls (from 2a–2e and this survey)

- **zsh:** `--include=*.cs` globs break, and a `$F` holding a file list is not word-split (`File name too long`). Run such commands under `bash -c`, or put long surveys in a script file under the scratch folder and run `bash <script>`. Start every command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`, because cwd drifts. `echo ===` fails in zsh (`=` expansion): quote it.
- **Concurrency: use `git archive` copies, and never mutate git state.**
  - Reviewers, and any probe or base build that runs while the next task's implementer works in the repo, build only in `git archive` copies under `/private/tmp/nrt-scratch/<task>-review/`, never in the repo.
  - A copy has no `.git`, so SourceLink/gpg warnings are noise; the real check is 0 CS/CA/IDE warnings. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only).
  - No reviewer or concurrent agent runs `git checkout`/`switch`/`reset`/`stash`/`restore`/`clean`/`commit`/`rebase`/`worktree`. Implementers make their `BASE` copies with `git archive` and run only their own final `git add <files>` + `git commit`.
- **Never create files in the repo root** (or anywhere in the repo outside the task's files, the contract-test file and `.superpowers/`).
- **Save each reviewer Minor's full text into `progress.md`** (task and final reviews, opus and area reviewers alike), not a paraphrase.
- **The IL normalizer must KEEP the `.interfaceimpl` and `.param constraint` lines** (and must not drop `pinvokeimpl`/`marshal`/layout lines). Every report (and then the docs) lists the **complete** artifact set: flow attributes, every carrier, **the non-zero type-argument blobs** and the informational `.param` +/- counts per TFM, plus any blob-only change outside the pass files; never sample it.
- **Security-critical code:** behavior must be byte-identical; every report names the security-critical methods whose IL was compared. A tempting "fix" of a known bug (F21) is out of scope even if trivial.
- **Windows-only and Linux-only paths** (SSPI, libgssapi) cannot be run on macOS: review them by IL comparison and the net472/four-TFM build; never execute a `DllImport` from a test.
- **Sync/async twin parity (F20):** annotate both twins in the same edit, give a `!` on one twin its counterpart on the other, and let `AssertAsyncTwinParity` (extended to `ValueTask<T>`) catch drift.
- **net472 `string.IsNullOrEmpty` does not narrow** (row 54): 11 uses in the 73 files; `GssapiSaslMechanism.cs:121` and `AuthIdentity.cs:45` need a net472-only real-invariant `!`, not a flow rewrite.
- **`x!` does not narrow `x` when it is an argument or an extension-method receiver:** put the `!` on the first member access (`conversation!.RegisterItemForDisposal`, `context.Identity!.Source`) so later reads narrow, and expect one `!` per `catch` read (the `catch` state is the `try` entry state).
- **An earlier `?.` makes later reads warn** (22 `?.` in the 73 files); fields are not narrowed across methods.
- **A warned argument or a non-null parameter hides later sites**: re-build after each shape change; the probe counts are lower bounds.
- **`Task<T>` is invariant:** a `Task.FromResult(x)` whose inferred tuple element nullability differs from the declared return gives CS8619; use an explicit, IL-identical type argument (F13), not a `!`.
- **Prefer no pragma** (two nullable pragmas exist, both flagged by the user); probe and record the `!` count instead.
- **`Try*` outputs take `[NotNullWhen(true)]`** (F19); a `[MemberNotNullWhen]` on a method that returns false for unrelated reasons gives CS8775.
- **Generic results:** reflection reports bare `TCredentials` positions as Unknown; pin them with the raw `NullableAttribute` flag.
- **Contract tests:** reflection sweeps with set-equality allow-lists and counts; behavior pins never touch a server, the network, the real environment/file system, `MongoClientSettings.Extensions` or native code, and never contain a real secret.
- **Live auth tests need environment variables that are not set** (GSSAPI, OIDC, X.509, PLAIN, AWS): do not work around them (repo rule); record them as unrun.
- **`rm` is denied** (use fresh dirs only), and `/private/tmp/nrt-scratch` is wiped on reboot. Recreate the probes from this plan's recipe: `probe/` directive only (`git archive` + `enable-nullable.py` over `files.txt`); `probe2/` = `shapes.py` on a copy of it; `probe3/` = `shapes3.py` on a copy of `probe2/`; `bucket.py` from `plan-2e`; `tasks.py`.
- **Never pipe `dotnet format … --verify-no-changes` through `tail`**: it hides the exit code.
