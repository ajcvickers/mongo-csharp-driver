---
area: Client-Side Encryption (libmongocrypt wrapper)
scope: ["src/MongoDB.Driver.Encryption/**/*.cs"]
reviewer-agent: encryption-reviewer
adjacent-areas: [Driver/Encryption (in-driver glue), Driver/Core/WireProtocol, Bson/Serialization]
---

# MongoDB.Driver.Encryption — AGENTS.md

This project wraps **libmongocrypt** (the C library that implements CSFLE and Queryable Encryption) and exposes both an explicit-encryption API (`ClientEncryption`) and the auto-encryption hook used by the main driver. Anything cryptographic happens here. The driver's user-facing `AutoEncryptionOptions` and provider registry live one layer up under `src/MongoDB.Driver/Encryption/` (see that AGENTS.md).

## Public API

- `ClientEncryption` — explicit encryption surface, incl. `CreateDataKey`, `RewrapManyDataKey`, `Encrypt`, `EncryptExpression`, `Decrypt`, `GetKey`, `GetKeyByAlternateKeyName`, `AddAlternateKeyName`, `RemoveAlternateKeyName`, `DeleteKey`, `GetKeys`, `CreateEncryptedCollection`. All have sync + async pairs and accept a `CancellationToken`. Backed by `ExplicitEncryptionLibMongoCryptController`.
- `ClientEncryptionOptions` — `KeyVaultClient` (typically a separate `IMongoClient` for the key vault), `KeyVaultNamespace`, `KmsProviders` (per-provider credentials), `TlsOptions`, `KeyExpiration` (DEK cache TTL; the C# property defaults to `null`, which causes libmongocrypt to apply its 60-second default; `Zero` = never expire). Validates KMS option values are `byte[]` or `string`; rejects per-provider TLS settings that supply a `ServerCertificateValidationCallback` (insecure-by-construction). Other `SslSettings` knobs (custom CAs via the standard validation callback chain, client certificates, etc.) are not blocked.
- `EncryptOptions`, `EncryptionAlgorithm`, `DataKeyOptions`, `RewrapManyDataKeyOptions`, `RangeOptions`, `StringOptions` (with `PrefixOptions`, `SubstringOptions`, `SuffixOptions` for the QE String surface), `CsfleSchemaBuilder` (a fluent builder for **CSFLE** `$jsonSchema`-style schemas suitable for `AutoEncryptionOptions.SchemaMap`; QE encrypted-field schemas are configured via `AutoEncryptionOptions.EncryptedFieldsMap`, not via this builder).

## Controllers

- `LibMongoCryptControllerBase` — shared state-machine driver. Owns the `CryptClient`, lazy `_keyVaultCollection`, KMS credentials, TLS config, and HTTP/socket factories. Implements the loop: feed input → check `CryptContext` state → handle `NEED_MONGO_KEYS` / `NEED_MONGO_COLLINFO` / `NEED_MONGO_MARKINGS` / `NEED_KMS` / `NEED_KMS_CREDENTIALS` → produce result on `READY`/`DONE`.
- `ExplicitEncryptionLibMongoCryptController` — small surface; backs `ClientEncryption`. Drives the contexts for explicit `Encrypt` / `Decrypt`, `CreateDataKey`, and `RewrapManyDataKey`, all of which still talk to KMS via `NEED_KMS` / `NEED_KMS_CREDENTIALS`. The difference from auto-encryption is that there is **no auto-analysis** (no mongocryptd / crypt_shared involvement) — the application chooses what to encrypt and which key to use, rather than libmongocrypt extracting markings from a schema.
- `AutoEncryptionLibMongoCryptController` — the heavy one. Hooks into the driver's command pipeline; encrypts outbound, decrypts inbound. Owns lazy-initialized auxiliary clients (`_keyVaultClient`, `_metadataClient`, optional `_mongocryptdClient`).

## libmongocrypt P/Invoke layer

- `Library` — declares P/Invoke delegates for every libmongocrypt C function. Loads the native library lazily through `LibraryLoader`.
- `LibraryLoader` + `OperatingSystemHelper` — platform-specific load. Tries assembly directory, `LIBMONGOCRYPT_PATH` (override for the libmongocrypt shared library), then OS defaults. Mismatch between the assembly RID and the bundled binary is the canonical "encryption doesn't work in production" failure. Note: `LIBMONGOCRYPT_PATH` points to libmongocrypt itself; `CRYPT_SHARED_LIB_PATH` (a separate env var) points to the `crypt_shared` library loaded *by* libmongocrypt for query analysis — the two serve different purposes.
- `CryptClient` / `CryptClientFactory` — `mongocrypt_t` lifecycle. One `CryptClient` per `MongoClient` (or per `ClientEncryption`). Methods: `StartEncryptionContext`, `StartDecryptionContext`, `StartCreateDataKeyContext`, plus the explicit-encryption variants `StartExplicitEncryptionContext`, `StartExplicitDecryptionContext`, and `StartRewrapMultipleDataKeysContext` (rewraps every DEK matching the filter). Property: `CryptSharedLibraryVersion` (null means crypt_shared not loaded → mongocryptd fallback). KMS providers and other configuration values are serialized into the underlying `mongocrypt_t` via `CryptOptions` (see `CryptOptions.cs`) before `CryptClientFactory.Create` is called.
- `CryptContext` — per-operation `mongocrypt_ctx_t`. State machine with values from the `StateCode` enum, each prefixed `MONGOCRYPT_CTX_` in the underlying C enum (e.g. `MONGOCRYPT_CTX_READY` ↔ C# `StateCode.Ready`): `ERROR`, `NEED_MONGO_COLLINFO`, `NEED_MONGO_MARKINGS`, `NEED_MONGO_KEYS`, `NEED_KMS`, `NEED_KMS_CREDENTIALS`, `READY`, `DONE`. **Single use** — never reuse.
- SafeHandles: `MongoCryptSafeHandle` (`mongocrypt_t`), `ContextSafeHandle` (`mongocrypt_ctx_t`), `BinarySafeHandle` (`mongocrypt_binary_t`), `StatusSafeHandle` (`mongocrypt_status_t`). Finalizer order matters — see pitfalls.

## KMS abstraction

- `KmsCredentials`, `KmsKeyId` — provider-specific credentials & key references. `KmsKeyId.SetCredentials` registers credentials with the libmongocrypt context before encryption/DEK creation.
- `KmsRequest`, `KmsRequestCollection` — when the context enters `MONGOCRYPT_CTX_NEED_KMS`, the controller iterates the requests in `KmsRequestCollection` and issues HTTP to each provider's endpoint over a TLS socket, feeding replies back into the context. Not a recurring polling loop — it's per-state-step iteration.
- Providers: AWS KMS, Azure Key Vault, GCP Cloud KMS, KMIP, local. Each has its own URL, auth flow, and credential refresh story.

## Crypto callbacks

libmongocrypt asks managed code for AES / HMAC / random / RSA signing via callbacks. The bundled libmongocrypt build the .NET driver ships routes crypto through these managed callbacks rather than depending on OpenSSL on the host — relevant when reading libmongocrypt upstream docs that describe a default OpenSSL link:

- `CipherCallbacks` — AES-CBC and AES-ECB (in `CipherMode.CBC` / `CipherMode.ECB`) via `System.Security.Cryptography.Aes`. Both modes are required by the libmongocrypt callback contract regardless of what the host's platform crypto offers, because libmongocrypt asks for ECB and CBC primitives separately and composes them into the higher-level key-derivation / key-wrap constructions. ECB is only used by libmongocrypt internally for key wrap / derivation primitives — never to encrypt user data records. See the upstream libmongocrypt sources for the exact constructions.
- `HmacShaCallbacks` — HMAC-SHA-256 / HMAC-SHA-512.
- `SecureRandomCallback` — `RandomNumberGenerator.GetBytes`.
- `SigningRSAESPKCSCallback` — RSASSA-PKCS1-v1_5 with SHA-256 (`RSACryptoServiceProvider.SignData`), used by KMIP and Azure key wrapping. The name contains "PKCS" which correctly reflects the signing scheme (not RSA-OAEP, which is an encryption/key-wrap scheme). The PKCS#8 private-key import path requires .NET Core / .NET 5+; on .NET Framework the callback throws `PlatformNotSupportedException`.

## Schema & algorithms

- `CsfleSchemaBuilder` — fluent builder for **CSFLE** `$jsonSchema`-style schemas (composes with `AutoEncryptionOptions.SchemaMap`). The duplicate-namespace check is incidental: `Encrypt<T>(CollectionNamespace, Action<EncryptedCollectionBuilder<T>>)` calls `_schemas.Add(...)` on the underlying `Dictionary<string, BsonDocument>`, which throws `ArgumentException` on a duplicate key — there is no explicit validation step beyond that. **Not** the entry point for Queryable Encryption — QE schemas are configured via `AutoEncryptionOptions.EncryptedFieldsMap`.
- `EncryptionAlgorithm` is a single flat enum — values are not partitioned in the type system, only by usage convention:
  - **CSFLE-only by convention** — `AEAD_AES_256_CBC_HMAC_SHA_512_Deterministic` (equality-queryable, same plaintext → same ciphertext), `AEAD_AES_256_CBC_HMAC_SHA_512_Random` (no queries possible).
  - **QE-only by convention** — `Indexed` (equality with contention), `Range` (range queries), `String` (prefix / substring / suffix queries — see `ValidStringQueryTypes` in `EncryptOptions.cs`), `Unindexed`. Server-version availability for each algorithm is a server-side concern; consult the MongoDB server release notes rather than relying on driver-side enum metadata. `EncryptionAlgorithm` is a **public enum**, so renaming or removing a member is SemVer-covered and needs an `[Obsolete]` cycle followed by removal in a major version, not an in-place rename. The integers are **not** part of the wire contract — `ConvertEnumAlgorithmToString` sends the member name as a string, and the enum declares no explicit values — so members may be removed without pinning the remaining ordinals. Contrast `CompressorType` in `Compression/CompressorType.cs` (`src/MongoDB.Driver/`), which does pin its values because there the integers are wire protocol IDs.
  Server-side enforcement decides which value is valid in a given context. Confusing CSFLE and QE algorithms is a recurring bug.

## Mongocryptd vs crypt_shared

- `MongocryptdFactory` — spawns a local `mongocryptd` process if needed. Default URI `mongodb://localhost:27020`. Controlled by `extraOptions["mongocryptdURI"]`, `mongocryptdSpawnArgs`. Skipped if `BypassQueryAnalysis = true`.
- **`crypt_shared` is preferred** — it's a shared library loaded by libmongocrypt, no separate process. Set `CRYPT_SHARED_LIB_PATH` to point libmongocrypt at it. **QE (Indexed/Range/String) requires `crypt_shared`**; mongocryptd does not implement QE.

## Threading & lifecycle

- `CryptClient` (wrapping `mongocrypt_t`) is shareable across threads; `CryptContext` (wrapping `mongocrypt_ctx_t`) is **not** — see libmongocrypt's threading docs for the authoritative contract.
- `CryptContext` is **not** reusable. New context per operation.
- SafeHandles: parent (`MongoCryptSafeHandle`) must outlive children (`ContextSafeHandle`). The codebase uses `GC.KeepAlive` and explicit ordering — preserve those when refactoring.
- KMS HTTP is synchronous within the state-machine loop. There's no pipelining; one provider at a time per context.

## Common pitfalls

- **Wrong-RID native library.** Project ships libmongocrypt for several RIDs; cross-RID deployments fail at runtime with `DllNotFound` (or worse, load and silently misbehave). CI must run on macOS, Linux, and Windows.
- **State-machine misuse.** Calling `Encrypt` / `Decrypt` before `InitContext`, or feeding wrong-shape input, corrupts the context. Always drive contexts to `DONE`.
- **KMS credential expiry mid-operation.** AWS STS, Azure IMDS, GCP service tokens can expire. libmongocrypt asks for fresh credentials via `NEED_KMS_CREDENTIALS`; the controller must refetch and resupply. Failing to handle this looks like sporadic "auth failed" errors under load.
- **DEK cache staleness.** `KeyExpiration` is the cache-pruning lever — TTL expiry evicts a DEK on next lookup, not in the background. Long-lived processes that never re-encrypt may accumulate cache entries. `RewrapManyDataKey` is **key rotation** (re-encrypts each DEK with a new KEK in the key vault); it does not itself prune the local DEK cache, but is the canonical way to rotate keys on a schedule — entries then expire normally per `KeyExpiration`.
- **CSFLE vs QE algorithms confused.** `Deterministic`/`Random` are CSFLE-only; `Indexed`/`Range`/`String`/`Unindexed` are QE-only. The wrong combination on the server side fails with cryptic schema errors.
- **SafeHandle ordering bug.** A `ContextSafeHandle` outliving its parent `MongoCryptSafeHandle` dereferences a destroyed pointer. Don't rearrange disposal order without checking `GC.KeepAlive` calls.
- **TLS callback security.** `ClientEncryptionOptions` rejects insecure TLS callbacks at construction. Don't add a "for testing" bypass that disables this — tests should use the mock KMS instead.

## How to test

Most encryption tests are integration. Required env vars:

| Test target | Env vars |
|---|---|
| CSFLE / auto-encryption | `CRYPT_SHARED_LIB_PATH` |
| Mock KMS servers | `KMS_MOCK_SERVERS_ENABLED` |
| AWS KMS | `CSFLE_AWS_TEMPORARY_CREDS_ENABLED` |
| Azure KMS | `CSFLE_AZURE_KMS_TESTS_ENABLED` |
| GCP KMS | `CSFLE_GCP_KMS_TESTS_ENABLED` |

```bash
CRYPT_SHARED_LIB_PATH=<…> KMS_MOCK_SERVERS_ENABLED=true \
  dotnet test tests/MongoDB.Driver.Encryption.Tests/MongoDB.Driver.Encryption.Tests.csproj -f net10.0
```

The `MongoDB.Driver.Encryption.Tests.csproj` does not declare its own `TargetFrameworks` — it inherits them from `tests/BuildProps/Tests.Build.props`. `-f net10.0` works as long as that shared list still contains `net10.0`; if you change the shared TFM list or hit a "framework not in target list" error, drop `-f` to test against all configured TFMs.

If a required env var is unset for a test you need to run, **stop and tell the user** rather than working around it.

## Spec links

- `tests/MongoDB.Driver.Tests/Specifications/client-side-encryption/` (JSON-driven runner; covers both CSFLE and QE)

## Nullable annotations

Conventions are in the root `AGENTS.md` ("Nullable reference types"). This project follows the `MongoDB.Bson` decisions (`src/MongoDB.Bson/AGENTS.md`) and the Driver decisions it builds on (`src/MongoDB.Driver/AGENTS.md`, "Nullable annotations": the 1e exception rule, the row 2/80 convention, the 1l P3 rule and the 1m M1/M2/R1 rulings for `AutoEncryptionOptions` and the KMS registry). This section covers Pass 1o, decision rows 228-252.

### Status

Pass 1o annotated 47 of the 48 `.cs` files of this project, in five groups:
- 12 option, result and exception files and `ClientEncryptionOptions` (11 public, plus the internal `EncryptionOptionsExtensions`): `EncryptionAlgorithm`, `EncryptOptions` (with `RangeOptions`, `StringOptions`, `PrefixOptions`, `SubstringOptions` and `SuffixOptions`), `EncryptionOptionsExtensions`, `DataKeyOptions`, `RewrapManyDataKeyOptions`, `RewrapManyDataKeyResult`, `CreateEncryptedCollectionResult`, `CryptException`, `LibraryLoadingException`, `MongoEncryptionException`, `MongoEncryptionCreateCollectionException`, `ClientEncryptionOptions`;
- 18 files of the libmongocrypt P/Invoke layer: `Library`, `LibraryLoader`, `OperatingSystemHelper`, `LogLevel`, the five safe-handle files, `Binary`, `PinnedBinary`, `Status`, `IStatus` and the five crypto callbacks;
- 9 crypt client, context and KMS primitive files: `CryptClient`, `CryptClientFactory`, `CryptContext`, `CryptOptions`, `KmsCredentials`, `KmsKeyId`, `KmsRequest`, `KmsRequestCollection`, `LibmongocryptExtensionsMethods`;
- 5 controller and plumbing files: `LibMongoCryptControllerBase`, `AutoEncryptionLibMongoController` (the `AutoEncryptionLibMongoCryptController` class), `ExplicitEncryptionLibMongoCryptController`, `KmsConnectorStreamFactory`, `MongocryptdFactory`;
- 3 public facade files: `ClientEncryption`, `CsfleSchemaBuilder` (with `EncryptedCollectionBuilder<TDocument>`), `ExtensionManagerExtensions`.

14 of them declare a public type. The other 33 are internal-only; they are annotated in the same pass because the public facade forwards to them (`GetKey` returns whatever the controller's `FirstOrDefault` returns). `AssemblyInfo.cs` (attributes only) is left for Pass 3, like the Bson and Driver `AssemblyInfo.cs`. The total is now 1,009 annotated files (`.github/scripts/check-nullable.sh --base main`).

- **O1, the polyfill link (row 242).** The project gets no `InternalsVisibleTo` from `MongoDB.Bson` or `MongoDB.Driver`, so on net472 it cannot see the internal polyfill attributes of `src/MongoDB.Shared/NullableAttributes.cs`. Three internal members need a flow attribute, so `MongoDB.Driver.Encryption.csproj:164` links that file with the same line as `MongoDB.Bson.csproj:22` (the root `AGENTS.md` rule for CS0246 on net472). The file is `#if !NET`, so only the net472 assembly gains its 11 attribute classes (`.class private`). `MongoDB.Driver.Tests` is the only assembly that now sees two internal copies (Bson and this project both grant it IVT); `MongoDB.Driver.TestHelpers` and `MongoDB.Driver.Encryption.Tests` see only this project's copy. There is no CS0433/CS0436: every test file that names one of the attributes is a whole-file `#if NET6_0_OR_GREATER` contract file (checked by grep; the net472 test TFMs build only on Windows).
- **Nothing outside the project changed.** No `MongoDB.Driver` file was touched. Nothing in `src/` references this project (the Driver finds it through the `ExtensionManagerExtensions.AddAutoEncryption` registration), and the test projects stay nullable-disabled, so no consumer lit up. The full solution builds with 0 warnings.
- **IL.** Each task review compared the Release `MongoDB.Driver.Encryption.dll` with the task's base on net10.0 and net472, with nullable metadata stripped and `<PrivateImplementationDetails>` RVA labels masked: no method body, signature, `pinvokeimpl` or `marshal(...)` line changed. The only additions are three flow attributes on internal members (`[return: NotNullIfNotNull(nameof(value))]` on `LibMongoCryptControllerBase.ToBsonIfNotNull`, and `[NotNullWhen(true)]` on both `out` parameters of `MongocryptdFactory.ShouldMongocryptdBeSpawned`) and, on net472, the 11 polyfill classes. `MongoDB.Driver.dll` is unchanged. The async O2 sites are written `(await …ConfigureAwait(false))!`; the parentheses do not change IL.
- **34 `!`,** each with a same-line `// invariant:` comment and each verified by removal on all four TFMs: 3 in task 1, 4 in task 2, 3 in task 3, 17 in task 4 and 7 in task 5 (4 of the 7 are pre-existing `CsfleSchemaBuilder` `!` that only gained the comment). The list is at the end of the decisions.
- **Contract tests:** `tests/MongoDB.Driver.Tests/Encryption/NullableEncryptionProjectContractTests.cs` (34 facts), run on net6.0, net8.0 and net10.0. They cover reflection sweeps of every type of the five groups (internal types through `BindingFlags.NonPublic`) with explicit allow-lists of the `?` positions and asserted visited counts (81, 309, 99, 178 and 91 reference positions, one sweep per task), nested type arguments (`Optional<X?>`, `Task<BsonDocument?>`, `IEnumerable<byte[]?>`), the 3 flow attributes, interface parity of the auto controller and both stream factories, the 12 `ClientEncryption` sync/async pairs, and server-free behavior pins (the native libmongocrypt with a `local` KMS provider, an AWS create-data-key context that never reaches the network, Moq key-vault clients; no process is started and nothing is registered globally).
- Pass 1o is five annotation commits (`3d3e1d542e`..`716487d077`) and a comment-only code fix wave (`4c19dd2fdf`: the wording of the `LibraryLoader.cs:53`, `KmsKeyId.cs:79` and `MongocryptdFactory.cs:123` comments), then this documentation commit.

### Pass 1o decisions

The 1e-1n rule holds: a guard that throws means non-null, a body that tolerates or returns null means `?`, and an unguarded input is non-null only when every in-repo product creator passes non-null and the member is semantically required (row 2/80). Exception messages are `string?` and inner exceptions `Exception?` unless the body dereferences them (the 1e exception rule). Implementers copy their interface's exact shapes (row 160). Caller-chosen generics stay bare (`CsfleSchemaBuilder.Encrypt<T>`, `EncryptedCollectionBuilder<TDocument>`, `Property<TField>`).

**Plan or brief statements the code contradicted (code wins):**
- `PrefixOptions`/`SubstringOptions`/`SuffixOptions` are public sealed classes, not value types (R-T1-1, row 229). They are still directive-only: every member is an `int`, and their nullability lives on `StringOptions`.
- The crypto callbacks are not all directive-only (R-T2-1, row 236). `HashCallback.CalculateHash` and `HmacShaCallbacks.CalculateHash` return `HashAlgorithm.Hash` (`byte[]?` on net6.0+), so each keeps a non-null result with a real-invariant `!`.
- `KmsKeyId`'s alternate key names have nullable elements (R-T3-1, row 240), not non-null elements with a `!` at the `Select` (review list).
- `MongocryptdFactory`'s spawn-args loop needs one `!`, not two (R-T4-1, row 247): only `item.ToString()` warns; the `foreach` variable over the non-generic `IEnumerable` is not flagged.
- `GetWrappedAlternateKeyNameBytes` needs a net472-only `value!` that the plan did not list (R-T4-2, row 246): net472's `string.IsNullOrWhiteSpace` does not narrow.
- `ClientEncryption` has 12 sync/async pairs, not 13 (R-T5-1, row 249; `Dispose` has no twin).
- The O1 plan text says `MongoDB.Driver.TestHelpers` sees two polyfill copies. It does not: Bson grants it no IVT (row 242 and the Status above are right).
- There are 16 nullable public getters, not 17 (the task 1 report miscounted; task 1 review).
- `new RangeOptions(min: 0, max: 200)` is CS1503 at base and head (an `int` needs two user-defined conversions to reach `Optional<BsonValue?>`), so the probes used `new BsonInt32(0)` (R-T1-3).

**Provisional rulings.** The controller adopted these provisionally and the user may veto them (review list below).
- **O1 (row 242):** link the polyfill file (Status above).
- **O2 (row 243):** `LibMongoCryptControllerBase.ProcessStates`/`ProcessStatesAsync` return `byte[]?`/`Task<byte[]?>` (`LibMongoCryptControllerBase.cs:122/139`). The null is real: `RewrapManyDataKey` with no matching key goes NEED_MONGO_KEYS → DONE without READY (run by the task 4 reviewer over a local `CryptClient`), and its `wrappedBytes == null` branch (`ExplicitEncryptionLibMongoCryptController.cs:435/462`) returns an empty `RewrapManyDataKeyResult`. The 10 consumers whose contexts always pass READY get one hybrid `!` each:
  - the auto controller's `DecryptFields(Async)`/`EncryptFields(Async)` (`AutoEncryptionLibMongoController.cs:85/100/115/130`; "returns null as before", into the 1g non-null interface results);
  - the explicit controller's `CreateDataKey(Async)`/`DecryptField(Async)`/`EncryptField(Async)` (`ExplicitEncryptionLibMongoCryptController.cs:103/132/158/178/240/276`; "passes null on as before", into `BsonSerializer.Deserialize`/`UnwrapValue`).
- **O3 (row 228; rides with the Driver's M1/R1 and row 4):** `Optional<X?>` on every unset-able reference option (options paragraph below).
- **O4 (row 250; the 1l P3 rule, row 130):** the null-tolerant, non-defaulted `ClientEncryption` parameters `DataKeyOptions? dataKeyOptions` (`CreateDataKey(Async)`, `ClientEncryption.cs:172/185`), `RewrapManyDataKeyOptions? options` (`RewrapManyDataKey(Async)`, `:374/384`; `ClientEncryptionTests.cs:351` passes `options: null`) and `BsonDocument? masterKey` (`CreateEncryptedCollection(Async)`, `:94/136`; null for the `local` provider), plus the controller's matching `dataKeyOptions`/`options` (`ExplicitEncryptionLibMongoCryptController.cs:92/121/424/451`). No default was added.
- **O5 (rows 230/251):** `CreateEncryptedCollectionResult.EncryptedFields` and its constructor stay non-null, with a real-invariant `encryptedFields!` at each return of `ClientEncryption.CreateEncryptedCollection(Async)` (`ClientEncryption.cs:120/162`). `IterateEmptyKeyIds` (`:400`) is an iterator: for a null document its first `MoveNext` throws `InvalidOperationException` inside the `try`, and the `catch` rethrows it as `MongoEncryptionCreateCollectionException`. That exception's constructor parameter and `EncryptedFields` are `BsonDocument?` (`MongoEncryptionCreateCollectionException.cs:37/46`): it receives `createCollectionOptions.EncryptedFields?.DeepClone()?.AsBsonDocument`, which is null when the options have none.
- **O6 (rows 237/244/245), native-boundary invariants:**
  - (a) Strings from `Marshal.PtrToStringAnsi` (`string?` on net6.0+, oblivious on net472). `CryptClient.CryptSharedLibraryVersion` is `string?` (`CryptClient.cs:45`; null when crypt_shared is not loaded, pinned), and so is the auto controller's `CryptSharedLibraryVersion()` (`AutoEncryptionLibMongoController.cs:77`; the 1m interface shape, row 176). `Library.Version` (`Library.cs:244`), `KmsRequest.Endpoint` (`KmsRequest.cs:62`, read after `Check(...)`) and `KmsRequest.KmsProvider` (`:77`) stay `string` with a real-invariant `!` each; those three `!` serve net6.0+ only. `Status.ThrowExceptionIfNeeded` passes its `string?` message into `CryptException(…, string? message)` with no `!`. `Binary.ToString()` returns `string?` (it overrides `object.ToString`; null for a binary without data, pinned).
  - (b) `AutoEncryptionLibMongoCryptController.Create` passes the nullable 1f `client.Cluster.Settings.CryptClientSettings` to the non-null `CryptClientFactory.Create(CryptClientSettings)` through one hybrid `!` (`AutoEncryptionLibMongoController.cs:34`). `MongoClient` calls the provider only when `AutoEncryptionOptions != null` (`MongoClient.cs:95`), and that sets the value through `ToCryptClientSettings()` (`MongoClientSettings.cs:1303`). A user `ClusterConfigurator` runs afterwards and could clear it, which throws `NullReferenceException`, as before.
  - (c) `string? databaseName` flows through the state machine (`ProcessState(Async)` and its override, `ProcessStates(Async)`; decryption and explicit contexts pass `databaseName: null`), with a hybrid `databaseName!` at the 4 `GetDatabase(databaseName)` reads in `ProcessNeedCollectionInfoState(Async)`/`ProcessNeedMongoMarkingsState(Async)` (`AutoEncryptionLibMongoController.cs:179/198/211/236`). libmongocrypt asks for collection info and markings only in encryption contexts, which pass the command's database name; a null would throw `ArgumentNullException` from `DatabaseNamespace`, as before. The explicit controller uses the base `ProcessState`, which throws `InvalidOperationException` for those states.

**`ClientEncryption` (public, sealed; rows 249-251).** `GetKey(Async)`, `GetKeyByAlternateKeyName(Async)`, `AddAlternateKeyName(Async)` and `RemoveAlternateKeyName(Async)` return `BsonDocument?`/`Task<BsonDocument?>` (`ClientEncryption.cs:68/78/301/310/319/328/354/364`). This is not provisional. The controller returns `cursor.FirstOrDefault(Async)` (the 1e `T?`) for the two lookups, and `FindOneAndUpdate(Async)` with `ReturnDocument.Before` and no upsert (the 1l P1 `TProjection?`) for the two alternate-name updates, so all four return null when no key matches, as the spec says. Every other result is non-null: `Decrypt` (`bsonDocument["v"]`), `Encrypt`/`EncryptExpression` (`EnsureEncryptedData` throws `InvalidOperationException` otherwise; its parameter is `BsonValue?`), `GetKeys`, `DeleteKey`, `RewrapManyDataKey` (with a nullable `BulkWriteResult`), `CreateEncryptedCollection` (O5) and `CreateDataKey` (`Guid`). Every other parameter is non-null: guarded in the facade or the controller, dereferenced, or forwarded to a guarded parameter. The 12 sync/async pairs are annotated identically (pinned); `CancellationToken` and `Dispose` are untouched.

**Options (O3, row 228).** 31 `Optional<X?>` positions, 30 of them public:
- `ClientEncryptionOptions` 3: `kmsConnector` on the public constructor, the private constructor and `With` (null means "connect directly", `LibMongoCryptControllerBase.cs:62`);
- `EncryptOptions` 15: `alternateKeyName` and `queryType` on the 4 constructors and 2 `With`s, and `rangeOptions` on 2 constructors and 1 `With`;
- `RangeOptions` 2 (`min`, `max`), `StringOptions` 3 (`prefixOptions`, `substringOptions`, `suffixOptions`), `DataKeyOptions` 6 (`alternateKeyNames`, `masterKey`, `keyMaterial` on the constructor and `With`) and `RewrapManyDataKeyOptions` 2 (`masterKey`).

The option getters are `?`: `KmsConnector`; `AlternateKeyName`, `QueryType`, `RangeOptions`, `StringOptions`; `Min`, `Max`; `PrefixOptions`, `SubstringOptions`, `SuffixOptions`; `AlternateKeyNames` (elements non-null), `KeyMaterial`, `MasterKey`; `RewrapManyDataKeyOptions.MasterKey`. With `RewrapManyDataKeyResult.BulkWriteResult` and `MongoEncryptionCreateCollectionException.EncryptedFields`, that makes 16 nullable public getters. The bodies needed no `!`. Non-null:
- `keyVaultClient` everywhere. It is guarded by `Ensure.IsNotNull`, so `With(keyVaultClient:)` stays `Optional<IMongoClient>`. This differs on purpose from the Driver's `AutoEncryptionOptions`, whose `keyVaultClient` is unguarded and `Optional<IMongoClient?>` (M1).
- `tlsOptions` follows R1 (row 174): `Optional<IReadOnlyDictionary<string, SslSettings>>` with a non-null getter, and unset is an empty dictionary. An explicit null is stored (the private `EnsureKmsProvidersTlsSettingsAreValid` keeps its `== null` early return, `ClientEncryptionOptions.cs:171`), and `new ClientEncryption(options)` then throws `ArgumentNullException("tlsOptions")` from `LibMongoCryptControllerBase.cs:61` (pinned).
- `keyVaultNamespace`, `kmsProviders` (the private `EnsureKmsProvidersAreValid` guards every inner dictionary and value), `EncryptOptions.algorithm`, the 2 `StringOptions stringOptions` parameters and `RewrapManyDataKeyOptions.provider` (all guarded).

The TLS and KMS validation (including the `ServerCertificateValidationCallback` rejection) is unchanged.

**Results and exceptions (rows 230/231).** `RewrapManyDataKeyResult(BulkWriteResult bulkWriteResult)` is non-null (its only creator passes the bulk-write result; the parameterless constructor is the "no key matched" case, O2), and `BulkWriteResult` is `?`. `LibraryLoadingException(string? message)` and the internal `CryptException(…, string? message)` follow the 1e rule. `MongoEncryptionException(Exception innerException)` is non-null because it dereferences `innerException.Message` (`MongoEncryptionException.cs:42`). `MongoEncryptionCreateCollectionException(Exception innerException, BsonDocument? encryptedFields)` is the O5 split.

**Native layer (rows 233-241).**
- `IntPtr` is a struct, and the `== IntPtr.Zero` checks stay. A delegate returning a `SafeHandle` subclass is non-null (the marshaller always creates the handle; a native NULL gives `IsInvalid`), and so are the safe-handle parameters. The 4 `[MarshalAs(UnmanagedType.LPStr)] string` delegate parameters are non-null: every caller checks first or passes a guarded value. All 78 delegate types and the 72 `Lazy<>` fields and `Library.X` properties are unchanged; no delegate returns `string`.
- `extern string? dlerror()` (null when no error is pending), `string? __libmongocryptLibPath` (an environment variable) and `FunctionNotFoundException(string? message)`. `LibraryLoader` keeps `List<string>` with one hybrid `Path.GetDirectoryName(location)!` (`LibraryLoader.cs:53`, net6.0+ only; R-T2-2, row 234): an empty `Assembly.Location` (single-file publish, or an assembly loaded from bytes) gives null, which reaches `Path.Combine` (`:80`) and throws `ArgumentNullException` only when `LIBMONGOCRYPT_PATH` is unset.
- `CryptClient.StartExplicitEncryptionContext` takes `byte[]? keyId`, `byte[]? keyAltName`, `string? queryType`, `byte[]? rangeOptions` and `byte[]? stringOptions` (each null-checked). `CryptContext.GetNextKmsMessageRequest()` returns `KmsRequest?` (`CryptContext.cs:162`). `CryptOptions` takes `byte[]?` schema and encrypted-fields maps and `string?` crypt_shared paths. `KmsKeyId(byte[]? dataKeyOptionsBytes, IEnumerable<byte[]?>? alternateKeyNameBytes = null, byte[]? keyMaterialBytes = null)`. `CryptClientFactory`'s nullable locals narrow with no `!`.
- Nothing in `ReleaseHandle`, `[ReliabilityContract]`, `unsafe`/`fixed`, `GC.KeepAlive`, the delegate-keeping static fields or the marshalling attributes changed, and the `_handle != null` checks in the `Dispose` methods stay.

**Controllers and plumbing (rows 246-248).**
- `LibMongoCryptControllerBase(…, IKmsConnector? kmsConnector)` (`LibMongoCryptControllerBase.cs:54`). `ToBsonIfNotNull(BsonValue? value, …)` returns `byte[]?` with `[return: NotNullIfNotNull(nameof(value))]` (`:157`, O1), which keeps the rewrap filter, `SetCredentials` and `GetWrappedValueBytes` paths free of `!`. The `KmsProviders.TryCreate` caller (`:256`) needs no `!` while the Driver's M2 keeps `[NotNullWhen(true)]`.
- The auto controller takes and stores `IMongoClient? internalClient`/`metadataClient`, and copies the shapes of the 1g `IBinaryCommandFieldEncryptor`/`IBinaryDocumentFieldDecryptor` and the 1m `IAutoEncryptionLibMongoCryptController`. `KmsConnectorStreamFactory` and the private `NetworkStreamFactory` copy `IStreamFactory`. `KmsConnectorStreamFactory.EnsureConnectResult(Stream? stream, string methodName)` keeps its `?? throw` (`KmsConnectorStreamFactory.cs:57`), because an oblivious user `IKmsConnector` can return null; the message is pinned. All of this is pinned by `Task4_interface_parity`.
- `MongocryptdFactory(IReadOnlyDictionary<string, object>? extraOptions, bool? bypassQueryAnalysis, IEventSubscriber? eventSubscriber = null)` and `ShouldMongocryptdBeSpawned([NotNullWhen(true)] out string? path, [NotNullWhen(true)] out string? args)` (`MongocryptdFactory.cs:34/81`).
- `ProcessNeedKmsCredentials` (sync-over-async) and the KMS request, TLS and credential flow are not in the diff.

**Factory-invariant `!` (row 132).** 8 `!` sit inside `BsonDocument.Add(name, Func<BsonValue>, condition)` factories, which run synchronously and only when the condition is true: `EncryptionOptionsExtensions.cs:42/50/59` (`stringOptions.PrefixOptions!`, `SubstringOptions!`, `SuffixOptions!`; `StringOptions` is immutable) and `CsfleSchemaBuilder.cs:107/108/289/290/293`. In `CsfleSchemaBuilder`, the `keyId!.Value`/`algorithm!.Value` were already there and only gained the comment; `() => bsonTypeVal!` is new. The `CsfleSchemaBuilder` comments rely on the captured parameters and local not being reassigned before `Add` runs the factory; a refactoring that defers the factory would invalidate them.

**The 34 `!`** (each removal verified on all four TFMs by the task reviews):

| Sites | Kind | Warning without it | TFMs |
|---|---|---|---|
| `EncryptionOptionsExtensions.cs:42/50/59` | factory (row 132) | CS8602 | all 4 |
| `Library.cs:244` | O6 (a), real | CS8603 | net6.0+ |
| `LibraryLoader.cs:53` | hybrid (R-T2-2) | CS8600 + CS8604 | net6.0+ |
| `HashCallback.cs:56`, `HmacShaCallbacks.cs:51` | real (R-T2-1) | CS8603 | net6.0+ |
| `KmsRequest.cs:62/77` | O6 (a), real | CS8603 | net6.0+ |
| `KmsKeyId.cs:79` | hybrid (R-T3-1) | CS8604 | all 4 |
| `AutoEncryptionLibMongoController.cs:34` | O6 (b), hybrid | CS8604 | all 4 |
| `AutoEncryptionLibMongoController.cs:85/100/115/130` | O2, hybrid | CS8603 | all 4 |
| `AutoEncryptionLibMongoController.cs:179/198/211/236` | O6 (c), hybrid | CS8604 | all 4 |
| `ExplicitEncryptionLibMongoCryptController.cs:103/132/158/178/240/276` | O2, hybrid | CS8604 | all 4 |
| `ExplicitEncryptionLibMongoCryptController.cs:547` | real (R-T4-2) | CS8604 | net472 only |
| `MongocryptdFactory.cs:123` | hybrid (R-T4-1) | CS8602 | net6.0+ |
| `ClientEncryption.cs:120/162` | O5, real | CS8604 | all 4 |
| `CsfleSchemaBuilder.cs:107/108/290/293` (pre-existing), `:289` | factory (row 132) | CS8629; CS8603 at `:289` | all 4 |

### Signature-level changes for the 4.0 release notes (MongoDB.Driver.Encryption package, Pass 1o)

The package ships separately from `MongoDB.Driver`, so this list stands alone. The change is annotation-only: oblivious code is unaffected, and the IL is identical apart from nullable metadata, the three internal flow attributes and the net472 polyfill classes. There is no new public attribute use.
- **Probe method.** The codes come from the nullable-aware consumer and subclass probes of the task 1 and task 5 reports and reviews (tasks 2-4 changed no public surface). They were rechecked for this list against the pre-pass base (`d240904639`) and the final code: compile-only, on net10.0 and net472, one pattern per line.
- **Scope of the entries.** Every entry is new against the base and warns identically on both TFMs. There is no new CS0121, CS1503 or error, and nullable-disabled consumers get no warning at base or head. Flow analysis narrows a maybe-null local after its first warning, so each pattern was checked in isolation.
- **Audience.** `ClientEncryption`, `ClientEncryptionOptions` and the encryption options have shipped for many releases, so these warnings reach existing nullable-aware users of explicit encryption and key management.
- **Common fixes:** `?.`, `??` or a null check on the key-lookup results and the nullable getters; the plain value (or `Optional.Create<IKmsConnector?>(x)`) instead of `Optional.Create(x)` for an option; a null check before passing a maybe-null value to a guarded parameter.

**Everyday idioms first:**

- **The 8 key-lookup members return `BsonDocument?`/`Task<BsonDocument?>`:** `GetKey`, `GetKeyByAlternateKeyName`, `AddAlternateKeyName`, `RemoveAlternateKeyName` and their `Async` twins. They return null when no key matches (their XML `<returns>` text does not say so; pre-existing).
  - **CS8602** on a direct dereference, for every member, sync and async: `ce.GetKey(id)["keyAltNames"]`, `ce.GetKeyByAlternateKeyName("a")["k"]`, `ce.AddAlternateKeyName(id, "a")["k"]`, `ce.RemoveAlternateKeyName(id, "a").Contains("x")`, `(await ce.GetKeyAsync(id))["x"]` and the three other `Async` forms. Also `var k = ce.GetKey(id);` followed by `k.ElementCount`, and `(await Task.WhenAll(ce.GetKeyAsync(a), ce.GetKeyAsync(b)))[0]["k"]`.
  - **CS8600:** `BsonDocument k = ce.GetKey(id)`, `BsonDocument k = await ce.GetKeyByAlternateKeyNameAsync("a")`.
  - **CS8619:** `Task<BsonDocument> t = ce.GetKeyAsync(id)` (also `AddAlternateKeyNameAsync`), `BsonDocument[] ks = await Task.WhenAll(ce.GetKeyAsync(a), ce.GetKeyAsync(b))`, and the lambda `Func<Task<BsonDocument>> f = () => ce.GetKeyAsync(id)`.
  - **CS8621:** method groups `Func<Guid, CancellationToken, BsonDocument> f = ce.GetKey` (also `GetKeyByAlternateKeyName` and `RemoveAlternateKeyName`) and `Func<Guid, CancellationToken, Task<BsonDocument>> f = ce.GetKeyAsync`.
  - **CS8603:** `BsonDocument M() => ce.GetKey(id)`, `async Task<BsonDocument> M() => await ce.GetKeyAsync(id)` and the lambda `Func<BsonDocument> f = () => ce.GetKey(id)`.
  - **Clean:** `ce.GetKey(id)?["k"]`, `ce.AddAlternateKeyName(id, "a")?["_id"]`, `ce.GetKey(id) ?? new BsonDocument()`, `if (k != null) k["x"]`, `Task<BsonDocument?> t = ce.GetKeyAsync(id)`, `Func<Guid, CancellationToken, BsonDocument?> f = ce.GetKey`.
- **CS8620 for `Optional.Create(x)` into an O3 option.** `Optional.Create(nonNull)` infers `Optional<X>`, which does not convert to `Optional<X?>`:
  - `new ClientEncryptionOptions(client, ns, kms, kmsConnector: Optional.Create(connector))` and `ceo.With(kmsConnector: Optional.Create(connector))`;
  - `new EncryptOptions(…, rangeOptions: Optional.Create(range))`, `alternateKeyName: Optional.Create("k")`, `queryType: Optional.Create("equality")`;
  - `new StringOptions(…, prefixOptions: Optional.Create(new PrefixOptions(2, 1)))` (likewise `substringOptions`/`suffixOptions`);
  - `new DataKeyOptions(masterKey: Optional.Create(doc))`, `keyMaterial: Optional.Create(binary)`, `alternateKeyNames: Optional.Create<IReadOnlyList<string>>(names)`;
  - `new RangeOptions(min: Optional.Create<BsonValue>(b))` (likewise `max`) and `new RewrapManyDataKeyOptions("aws", masterKey: Optional.Create(doc))`.
  - **Fix:** pass the value itself (`rangeOptions: range`, `masterKey: doc`, `alternateKeyName: "k"`), or `Optional.Create<IKmsConnector?>(connector)` for the interface-typed `kmsConnector` (a bare interface argument is CS1503 in every shape, as in the 1m M1 probe).
  - **Clean:** `kmsConnector: null`, `Optional.Create<IKmsConnector?>(connector)`, `Optional.Create(maybeConnector)`, `ceo.With(kmsConnector: null)`, `alternateKeyName: maybeName`, `masterKey: maybeDoc`, `new RangeOptions(min: maybeDoc)`, `prefixOptions: new PrefixOptions(2, 1)`, `tlsOptions: dictionary` (class-typed), `ceo.With(keyVaultClient: Optional.Create(client2))` (non-null on purpose), `eo.With(alternateKeyName: null)`.
- **CS8602 on the nullable getters:** `ceo.KmsConnector.Connect(ctx, ct)`; `eo.AlternateKeyName.Length`, `eo.QueryType.Length`, `eo.RangeOptions.Min`, `eo.StringOptions.CaseSensitive`; `range.Min.AsInt32`, `range.Max.AsInt32`; `so.PrefixOptions.StrMaxQueryLength` (likewise `SubstringOptions`, `SuffixOptions`); `dko.MasterKey["key"]`, `dko.KeyMaterial.Bytes`, `dko.AlternateKeyNames.Count`; `new RewrapManyDataKeyOptions("aws").MasterKey.ElementCount`.
  - **`result.BulkWriteResult.ModifiedCount`** (`RewrapManyDataKeyResult`; null when no key matched the filter) and **`ex.EncryptedFields["fields"]`** (`MongoEncryptionCreateCollectionException`; null when the create-collection options had no encrypted fields).
  - **Clean:** `ceo.TlsOptions.Count`, `ceo.KeyVaultClient.GetDatabase("x")`, `eo.Algorithm.Length`, `result.BulkWriteResult?.ModifiedCount`, and `ce.CreateEncryptedCollection(db, "c", opts, "local", null).EncryptedFields["fields"]` (O5).
- **Constructors and methods that throw today now warn** (true positives).
  - **CS8604** for a maybe-null argument: `new ClientEncryption(maybeOptions)`; `new ClientEncryptionOptions(maybeClient, ns, kms)` and `(client, maybeNs, maybeKms)`; `new EncryptOptions(maybeAlgorithm)`, `new EncryptOptions("String", maybeStringOptions)` and `eo.With(maybeStringOptions)`; `new RewrapManyDataKeyOptions(maybeProvider)`; `new MongoEncryptionException(maybeException)` and `new MongoEncryptionCreateCollectionException(maybeException, …)` (first argument only); `ce.GetKeyByAlternateKeyName(maybeName)`, `ce.Encrypt(maybeValue, eo)`, `ce.CreateDataKey(maybeProvider, null)`; `maybeExtensionManager.AddAutoEncryption()`.
  - **CS8625:** `eo.With(algorithm: null)`, `ceo.With(keyVaultClient: null)`.
  - **CS8620:** `new DataKeyOptions(alternateKeyNames: new[] { maybeName })` (the elements are non-null; a null name reaches the pre-existing `NullReferenceException` listed below).
- **Constructors that do not throw but now warn: CS8604** for `new RewrapManyDataKeyResult(maybeBulk)` and `new CreateEncryptedCollectionResult(maybeDoc)` (row 2: their only product creators pass non-null). These reach tests and mocks that build a result by hand; `new RewrapManyDataKeyResult()` is the "no key matched" result.
- **Loosening only (no new warning):** the O4 parameters (`ce.CreateDataKey("local", null)`, `ce.RewrapManyDataKey(filter, null)`, `ce.CreateEncryptedCollection(db, "c", opts, "local", null)` and the `Async` twins with maybe-null locals), `CsfleSchemaBuilder`'s `bsonTypes` (`e.Property("ssn", bsonTypes: null)`, `e.PatternProperty("^x", bsonTypes: null)`, a maybe-null `IEnumerable<BsonType>?`) and `new LibraryLoadingException(null)`.
- **Clean:** `ce.Encrypt(value, eo).SubType`, `ce.Decrypt(binary).AsString`, `ce.GetKeys().Count`, `(await ce.DeleteKeyAsync(id)).DeletedCount`, `CsfleSchemaBuilder.Create(b => b.Encrypt<Doc>(ns, e => e.Property(x => x.MaybeName, BsonType.String, algorithm: …)))`, `Dictionary<string, BsonDocument> m = builder.Build()`, `MongoClientSettings.Extensions.AddAutoEncryption()`.

**Subclassers.** The package has no public interface of its own and no virtual member, so there is no implementer or overrider audience. `ClientEncryption`, `ClientEncryptionOptions`, the two results and every option class except `DataKeyOptions` and `EncryptOptions` are sealed; `CryptException` (internal constructor), `CsfleSchemaBuilder` (private constructor) and `EncryptedCollectionBuilder<T>` (internal constructor) cannot be subclassed outside. The probes, identical on net10.0 and net472:

| Type | Old-shape subclass | New at head |
|---|---|---|
| `MongoEncryptionException` | `E(Exception? e) : base(e)` | CS8604 (a true positive: `base(null)` throws `NullReferenceException`) |
| `MongoEncryptionCreateCollectionException` | `E(Exception? e, BsonDocument? d) : base(e, d)` | CS8604 on `e` (same reason) |
| | `E(Exception e, BsonDocument? d) : base(e, d)` | clean |
| `LibraryLoadingException` | `L(string? m) : base(m)` | clean (a loosening) |
| `DataKeyOptions`, `EncryptOptions` | `DK(BsonDocument? mk) : base(masterKey: mk)`, `EO(string? alt) : base("Indexed", alternateKeyName: alt)` | clean |

**Not new (also at base; not entries):** CS1503 for `ceo.With(kmsConnector: maybeConnector)` (an interface-typed source), for `new RangeOptions(min: 0, max: 200)` (two user-defined conversions) and for `tlsOptions:` with an `IReadOnlyDictionary` variable; CS8625 for `Optional.Create<IReadOnlyDictionary<string, SslSettings>>(null)` (from the caller's own non-null type argument; R1 adds nothing).

### For the user's end-of-pass review (may veto; decision rows)

- **O1, the polyfill link (row 242).** Gain: 3 internal flow attributes instead of `!` at the call sites. Cost: the net472 assembly gains 11 internal attribute classes, and `MongoDB.Driver.Tests` sees two internal copies (harmless today, because only whole-file `#if NET6_0_OR_GREATER` test files name them; a future net472 test file that names one would get CS0433). **Revert recipe:** remove `MongoDB.Driver.Encryption.csproj:164`, the 3 attributes (`LibMongoCryptControllerBase.cs:157`, `MongocryptdFactory.cs:81`) and their two `using System.Diagnostics.CodeAnalysis;`; add the about 6 call-site `!` row 242 lists (the rewrap filter `ToBsonIfNotNull(renderedFilter)` x2, `SetCredentials(ToBsonIfNotNull(...))`, the `GetWrappedValueBytes` return, `StartProcess(path!, args!)`); and flip the `NotNullIfNotNullAttribute`/`NotNullWhenAttribute(True)` assertions in `Task4_controllers_and_factories_pins`.
- **O2, `ProcessStates(Async)` returns `byte[]?` (row 243).** Gain: the type tells the truth on the rewrap path, whose `wrappedBytes == null` check is live. Cost: 10 hybrid `!`. **Alternative:** non-null results with one `!` inside each `ProcessStates` (2 `!`), false on the rewrap path, whose null check would then look dead. **Revert recipe:** `byte[]`/`Task<byte[]>` at `LibMongoCryptControllerBase.cs:122/139` with a `!` at each `return result;` (`:136/153`), drop the 10 consumer `!` (sites in the table above), and flip the O2 pins (`byte[]?` and the `Task<byte[]?>` nested element) in `Task4_controllers_and_factories_pins` and the `Task4_controllers_and_factories_reflection_sweep` allow-list.
- **O3, `Optional<X?>` on the unset-able options (row 228); revert together with the Driver's M1, R1 and row 4.** Gain: `kmsConnector: null`, plain values, maybe-null values and `Optional.Create(maybe)` are clean, and the bodies need no `!`. Cost: CS8620 for `Optional.Create(nonNull)` (release notes). **Revert recipe:** `Optional<X>` on the 31 positions (keep the nullable getters), add the `!` the bodies then need (not counted), and flip `Task1_Optional_reference_option_counts` (3/15/2/3/6/2) and the nested type-argument keys of `Task1_public_types_reflection_sweep`.
- **O4, P3 parameters on `ClientEncryption` (row 250); revert together with the Driver's P3 (row 130).** Gain: `CreateDataKey("local", null)`, `RewrapManyDataKey(filter, null)` and `CreateEncryptedCollection(…, "local", null)` stay clean; the bodies read these parameters with `?.` or forward them into `Optional<BsonDocument?>`. **Alternative:** non-null (the "pass an empty options object" reading), at the cost of CS8625 for those calls. **Revert recipe:** drop the 6 `?` (`ClientEncryption.cs:94/136/172/185/374/384`) and the 4 controller ones (`ExplicitEncryptionLibMongoCryptController.cs:92/121/424/451`), and remove their keys from the `Task5_public_facade_reflection_sweep` allow-list and the O4 pins in `Task4_controllers_and_factories_pins`. The private `GetKmsKeyId(string?, DataKeyOptions?)` needs no change.
- **O5, `CreateEncryptedCollectionResult.EncryptedFields` non-null (rows 230/251).** Gain: `result.EncryptedFields["fields"]` is clean. Cost: 2 real-invariant `!`. **Alternative:** `BsonDocument?` on the result (no `!`; CS8602 for that idiom). **Revert recipe:** `BsonDocument?` on `CreateEncryptedCollectionResult.cs:33/38` and its field, drop the `!` at `ClientEncryption.cs:120/162`, and add the result's keys to the `Task1_public_types_reflection_sweep` allow-list.
- **O6, native-boundary invariants (rows 237/244/245).**
  - (a) **Alternative:** `string?` on `Library.Version`, `KmsRequest.Endpoint` and `KmsRequest.KmsProvider`, with the `!` moved to their readers (`CryptClientFactory`'s `Library.Version.Split`, `CreateKmsEndPoint`/`GetTlsStreamSettings`). **Revert recipe:** the 3 `?`, move the 3 `!` (`Library.cs:244`, `KmsRequest.cs:62/77`) to those readers, and flip their pins in `Task2_native_layer_pins` and `Task3_crypt_client_and_kms_pins`.
  - (b) **Alternative:** `CryptClientFactory.Create(CryptClientSettings?)` with the `!` inside (it dereferences the settings on its first line, `CryptClientFactory.cs:49`). **Revert recipe:** move the `!` from `AutoEncryptionLibMongoController.cs:34` into `Create` and flip the `Create` parameter pin in `Task3_crypt_client_and_kms_pins`.
  - (c) The only alternative row 245 records is a non-null `databaseName`, which would need `null!` at the decryption and explicit callers; the conventions do not allow `null!`, so (c) has no practical revert.
- **R-T3-1, `KmsKeyId` alternate key names `byte[]?` (row 240).** Gain: the element type tells the truth (null, empty and whitespace names are wrapped as null), and the hybrid `!` sits where the pre-existing `NullReferenceException` happens. **Alternative (the plan's):** non-null elements with a hybrid `!` at the `Select(GetWrappedAlternateKeyNameBytes)` (`ExplicitEncryptionLibMongoCryptController.cs:522`; CS8620 otherwise), on a value whose elements really are null. **Revert recipe:** `IEnumerable<byte[]>?`/`IReadOnlyList<byte[]>` (and `Enumerable.Empty<byte[]>()`) in `KmsKeyId`, move the `!` from `KmsKeyId.cs:79` to `:522`, and flip the 3 nested-element expectations in `Task3_crypt_client_and_kms_reflection_sweep` and `Task3_crypt_client_and_kms_pins`.
- **R-T2-1, R-T4-1 and R-T4-2, `!` that differ from the plan (rows 236/246/247).** R-T2-1: the two `Hash!` (`HashCallback.cs:56`, `HmacShaCallbacks.cs:51`, net6.0+) where the plan expected directive-only callbacks; the alternative `byte[]?` results push CS8604 into `Binary.WriteBytes`. R-T4-1: one `item.ToString()!` (`MongocryptdFactory.cs:123`, net6.0+) instead of the planned `item!` plus `ToString()!`; `item!` alone leaves the warning. R-T4-2: a real-invariant `value!` (`ExplicitEncryptionLibMongoCryptController.cs:547`, net472 only) that the plan did not list. None of the three has an annotation-only alternative: a form without `!` needs a flow rewrite that changes IL. They are listed so that every `!` beyond the plan is visible.

### Notes for later

- **1p, `MongoDB.Driver.Authentication.AWS`,** followed and is done (`src/MongoDB.Driver.Authentication.AWS/AGENTS.md`, "Nullable annotations"). It does not reference this project. It links the same polyfill file, so on net472 `MongoDB.Driver.Tests` now sees three internal copies and `MongoDB.Driver.TestHelpers` sees two. Next is Pass 2.
- **Pass 2 (Driver):** the internal `Core/Misc/IReadOnlyDictionaryExtensions` stays a Driver item (`src/MongoDB.Driver/AGENTS.md`, "Pass 1m, Pass 2"); this project cannot call it (no IVT).
- **Pass 3:** enable `<Nullable>enable</Nullable>` in `MongoDB.Driver.Encryption.csproj`, drop the per-file directives and annotate `AssemblyInfo.cs`. Keep the `NullableAttributes.cs` link for as long as net472 is a target.
- **The sweep counts are brittle by design:** a new member in any of the five groups changes a visited count, which must be updated with the allow-list.
- **To confirm before merge.** The server-, KMS- and crypt_shared-backed encryption tests were not run: they need a server plus `CRYPT_SHARED_LIB_PATH`, `KMS_MOCK_SERVERS_ENABLED`, `CSFLE_AWS_TEMPORARY_CREDS_ENABLED`, `CSFLE_AZURE_KMS_TESTS_ENABLED` and `CSFLE_GCP_KMS_TESTS_ENABLED`. Each task ran a baseline diff instead: `MongoDB.Driver.Encryption.Tests` passed 29/29 at base and head, and the `MongoDB.Driver.Tests` filter `MongoDB.Driver.Tests.Encryption|MongocryptdFactoryTests` gave identical failing-name sets (31 server-backed failures with no mongod). `GetKey` returning null for a missing key (and the same for the other three lookups) is read from the code, not executed. The O2 rewrap DONE-without-READY path was executed (task 4 review). The strict IL identity backs the claim that runtime behavior is unchanged.

### Pre-existing issues found (not fixed)

- **Blank alternate key names (pinned).** `new DataKeyOptions(alternateKeyNames: new[] { " " })` (and an empty or null name from oblivious code) is wrapped as a null `byte[]` by `GetWrappedAlternateKeyNameBytes` (`ExplicitEncryptionLibMongoCryptController.cs:547`). It reaches `KmsKeyId.cs:79` and throws `NullReferenceException` on `bytes.Length` in `PinnedBinary.RunAsPinnedBinary` (`PinnedBinary.cs:36`) instead of an argument error. `A_null_alternate_key_name_element_throws_NullReferenceException_when_the_context_starts` pins it, and a fix must update that test. The failed context's `ContextSafeHandle` is left to the finalizer.
- **`LibraryLoader` with an empty `Assembly.Location`** (single-file publish, or an assembly loaded from bytes; net6.0+): `Path.GetDirectoryName("")` returns null (`LibraryLoader.cs:53`), and `Path.Combine` (`:80`) throws `ArgumentNullException` unless `LIBMONGOCRYPT_PATH` is set.
- **`dlerror` marshalling:** `static extern string? dlerror()` (`LibraryLoader.cs:301`) uses the default `string` return marshalling, which frees the returned pointer, but `dlerror` returns a static, thread-local buffer. Its only call (`:195`) is a probe that normally returns NULL; with a dl error pending on that thread it would free that buffer.
- **`new MongoEncryptionException(null)`** throws `NullReferenceException` from `innerException.Message` (`MongoEncryptionException.cs:42`) rather than `ArgumentNullException` (pinned in `Exceptions_null_tolerance`).
- **Dead code:** `KmsRequestCollection` has no product or test user (only the contract sweep names it). `Library.Delegates.mongocrypt_ctx_setopt_schema_map` (`Library.cs:646`) is declared but never loaded.
- **`Library.Delegates.mongocrypt_status`** (`Library.cs:568`) has no `[return: MarshalAs(UnmanagedType.I1)]`, unlike its `bool` siblings. Its result is discarded at both call sites (`CryptClient.cs:226`, `MongoCryptSafeHandle.cs:36`).
- **Stale comment:** `Library.cs:583` says `mongocrypt_status_set` "currently … does nothing due to MONGOCRYPT-257", but `Status_SetStatus_then_ThrowExceptionIfNeeded_throws_CryptException_with_the_message` shows that it works.
- **XML docs:** the `<returns>` text of the 8 key-lookup members (`ClientEncryption.cs:67/77/300/309/318/327/353/363`) does not say that the result is null when no key matches.
- **`new ClientEncryption(options)` with an explicit null `tlsOptions`** creates its native `CryptClient` before the controller guard throws, so that handle is left to the finalizer (harmless; task 1 review).
