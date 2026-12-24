---
area: Authentication — AWS IAM (cross-ref)
scope: ["src/MongoDB.Driver.Authentication.AWS/**/*.cs"]
reviewer-agent: auth-reviewer
adjacent-areas: [Driver/Authentication]
---

# MongoDB.Driver.Authentication.AWS — AGENTS.md

This is an **optional** project providing the `MONGODB-AWS` SASL mechanism. Kept separate from `MongoDB.Driver` so that consumers who don't need AWS IAM auth aren't forced to ship the AWS SDK / signing dependencies.

For full coverage — credential resolution (explicit MongoCredential vs the AWS SDK's `DefaultAWSCredentialsIdentityResolver` chain; consult the AWS SDK for the authoritative source order), SigV4 signing of `sts`-service requests, region derivation from the STS host header (defaulting to `us-east-1`), and registration via the `ISaslMechanismRegistry` exposed by `MongoClientSettings.Extensions.SaslMechanisms` — see the AWS IAM section in `src/MongoDB.Driver/Authentication/AGENTS.md`.

Wiring entry point: consumers call `MongoClientSettings.Extensions.AddAWSAuthentication()` once to opt into this assembly. That call resolves to the `ExtensionManagerExtensions.AddAWSAuthentication` extension method on `IExtensionManager` (in `src/MongoDB.Driver.Authentication.AWS/ExtensionManagerExtensions.cs`), which registers both `MONGODB-AWS` with `SaslMechanisms` and the AWS KMS provider with `KmsProviders`. The two are registered together because they share the same `aws-sdk-net` dependency this assembly carries — having opted in to the AWS SDK at all, registering the KMS provider too is essentially free and avoids a second opt-in for CSFLE consumers; auth-only consumers can leave `KmsProviders` empty and the KMS-side registration is inert. Nothing in this project registers itself at assembly load; the call is explicit.

For CSFLE-side KMS configuration and the broader Client-Side Encryption pipeline, see `src/MongoDB.Driver.Encryption/AGENTS.md`.

Reviewer: `auth-reviewer`.

## Nullable annotations

Conventions are in the root `AGENTS.md` ("Nullable reference types"). This project copies the Driver interface shapes it implements (`src/MongoDB.Driver/AGENTS.md`, "Nullable annotations": the 1g `ISaslMechanism`/`ISaslStep`/`SaslContext` decisions, the 1i `MongoIdentity.Username` `string?` decision and the 1m `IKmsProvider`/registry decisions). The polyfill link follows the 1o O1 reasoning (`src/MongoDB.Driver.Encryption/AGENTS.md`). This section covers Pass 1p, decision rows 253-259.

### Status

- **Scope.** Pass 1p annotated 13 of the 14 `.cs` files of this project:
  - task 1 (9 files): `AWSCredentials`, the three `CredentialsSources/` files, `AWSKmsProvider`, `AWSSignatureVersion4`, `IRandomByteGenerator`, `RandomByteGenerator` and `SystemClock` (with `IClock`);
  - task 2 (4 files): `AWSSaslMechanism`, `SaslSteps/AWSFirstSaslStep`, `SaslSteps/AWSLastSaslStep` and `ExtensionManagerExtensions`.
- **Public surface.** Only `ExtensionManagerExtensions` is public; the other 12 files are internal.
- **Not annotated.** `Properties/AssemblyInfo.cs` is left for Pass 3, like the other projects' `AssemblyInfo.cs`.
- **Total.** 1,022 annotated files (`.github/scripts/check-nullable.sh --base main`). Both separately compiled projects (`MongoDB.Driver.Encryption` and this one) are now annotated except their `AssemblyInfo.cs`.
- **A1, the polyfill link (row 255).** `MongoDB.Driver.Authentication.AWS.csproj:21` links `src/MongoDB.Shared/NullableAttributes.cs`, using the same line as `MongoDB.Bson.csproj:22`.
  - Why: the project gets no `InternalsVisibleTo` from `MongoDB.Bson` or `MongoDB.Driver`, so on net472 it cannot see their internal polyfill attributes.
  - This project grants IVT to `MongoDB.Driver.Tests`, `MongoDB.Driver.TestHelpers` and `DynamicProxyGenAssembly2`. So on net472, `MongoDB.Driver.Tests` now sees three internal copies (Bson, Encryption and this project), and `MongoDB.Driver.TestHelpers` sees two (Encryption and this project). TestHelpers' second copy is new in this pass.
  - There is no CS0433/CS0436. Every test file that names one of the attributes is a whole-file `#if NET6_0_OR_GREATER` contract file (checked by grep).
  - The net472 test TFMs build only on Windows (`tests/BuildProps/Tests.Build.props:10`). So the task 2 review force-built `tests/MongoDB.Driver.Tests` (which also builds TestHelpers) with `-p:TargetFrameworks=net472`: 0 errors.
- **IL.** The task reviews compared the Release `MongoDB.Driver.Authentication.AWS.dll` with each task's base on all four TFMs, with nullable metadata stripped. No method body or signature changed, and the `Code size` lines are identical apart from the net472 polyfill classes. There are two artifacts:
  - one `[NotNullWhen(true)]` on `AWSSaslMechanism.TryHandleAuthenticationException`'s `nextStep` (all TFMs);
  - on net472 only, the 11 internal polyfill classes (`.class private`, `AllowNull` … `MemberNotNullWhen`). The file is `#if !NET`.

  `MongoDB.Driver.dll` is unchanged.
- **Consumers.** Nothing outside the project changed, and nothing in `src/` references it. The full solution builds with 0 warnings.
- **Counts.** 7 `!`: 2 real and 5 hybrid, each with a same-line `// invariant:` comment. Each was verified by removal on all four TFMs. There is no `null!` and only the one flow attribute.
- **Contract tests.** `tests/MongoDB.Driver.Tests/Authentication/NullableAwsAuthenticationContractTests.cs` has 16 tests (17 cases) and runs on net6.0, net8.0 and net10.0. It covers:
  - NonPublic reflection sweeps of both task groups, with allow-lists of the `?` positions and asserted visited counts (55 and 66 reference positions);
  - interface parity with `ISaslMechanism` (including the `NotNullWhen` attribute), `ISaslStep` (including the tuple-element nullability), `IKmsProvider`, `IAWSCredentialsSource` and `IRandomByteGenerator`;
  - server-free behavior pins.

  The tests never call `AWSFallbackCredentialsSource`, which reads the environment and may reach the EC2/ECS metadata endpoints.
- **Commits.** Pass 1p is two annotation commits (`6381514b55`, `e5ae111ec2`) and this documentation commit. There was no code fix wave: the reviews had no code findings.

### Pass 1p decisions

The 1e-1o rule holds: a guard that throws means non-null, a body that tolerates or returns null means `?`, and implementers copy their interface's exact shapes (row 160).

**Interface parity (SASL and KMS).**
- `AWSSaslMechanism` copies the 1g `ISaslMechanism`: `ISaslStep? CreateSpeculativeAuthenticationStep()` (`AWSSaslMechanism.cs:134`; it returns null) and `[NotNullWhen(true)] out ISaslStep? nextStep` (`:145`, A1). `Initialize`, `CustomizeSaslStartCommand` and the other `TryHandle…` parameters are non-null.
- Both steps copy the 1g `ISaslStep`: `Execute(Async)(SaslConversation?, byte[]?, CancellationToken)` returning `(byte[]?, ISaslStep?)`. The sync and async methods are annotated identically.
- `AWSKmsProvider.GetKmsCredentialsAsync` returns the 1m `Task<BsonDocument>`.
- `ExtensionManagerExtensions` registers through the 1m `ISaslMechanismRegistry.Register`/`IKmsProviderRegistry.Register` delegates. The `AWSSaslMechanism.Create` method group and `() => AWSKmsProvider.Instance` convert to them without warnings.
- The build has no CS8764-CS8767.

**The session token (row 253; task 1).** `string?` on exactly 4 positions:
- the `AWSCredentials` constructor's `sessionToken` and `SessionToken` (`AWSCredentials.cs:24/33`);
- `AWSSignatureVersion4.CreateAuthorizationRequest(…, string? sessionToken, …)` (`AWSSignatureVersion4.cs:47`);
- the private `GetRequestHeaders` (`:107`), which adds `X-Amz-Security-Token` only under `sessionToken != null` (`:119`).

`AWSFallbackCredentialsSource` passes `string.IsNullOrEmpty(token) ? null : token` (`AWSFallbackCredentialsSource.cs:48`). That was the only warning of the directive-only build.

Everything else in task 1 is non-null:
- The keys are guarded by `Ensure.IsNotNull` (pinned).
- `IAWSCredentialsSource.GetCredentials(Async)`.
- `AWSInstanceCredentialsSource(AWSCredentials)`: its only creator passes the credentials after `awsCredentials != null`.
- The SigV4 helpers and the `Instance` singletons.
- `AWSKmsProvider`'s `{ "sessionToken", credentials.SessionToken, credentials.SessionToken != null }` element binds to Bson's `Add(string, BsonValue?, bool)` without a warning.

The task 1 files needed no `!`.

**Provisional rulings** (the user may veto them; review list below):
- **A1 (row 255): the polyfill link plus `[NotNullWhen(true)] out ISaslStep? nextStep`** (Status above). The task 2 probe measured the alternatives:
  - `out ISaslStep?` without the attribute gives CS8767 on all four TFMs.
  - The attribute without the link gives CS0122 (the Bson/Driver polyfills are internal) plus CS8767 on net472.
  - A non-null `out ISaslStep` with `nextStep = null!` builds, but it is the banned shape and fails the parity pin.
- **A2 (row 256): 1 hybrid `!`, `context.Identity!.Source` (`AWSSaslMechanism.cs:44`).**
  - Comment: `// invariant: SaslAuthenticator always sets Identity; exception: a SaslContext without one (ISaslMechanismRegistry.TryCreate) throws NullReferenceException as before`.
  - Why it is safe in-repo: `SaslContext.Identity` is `MongoIdentity?` (1g). The only product creator, `SaslAuthenticator.TryCreate`, is reached from `MongoCredential`, `DefaultAuthenticator` and `ClusterBuilderExtensions`, and always passes a non-null identity.
  - The later reads (`nameof(context.Identity.Source)` at `:46`, `context.Identity.Username` at `:55`) narrow through the tracked member path.
- **A3 (row 257): `AWSCredentials? CreateAwsCredentialsFromMongoCredentials(string? username, string? password, IEnumerable<KeyValuePair<string, object>>? properties)` (`AWSSaslMechanism.cs:61`), with 2 real-invariant `!`.**
  - The null result means "use the fallback chain" (`:68`).
  - `username` is the 1i `string?` `MongoIdentity.Username`, which is null for environment credentials. `password` is a `string?` local that stays null without `PasswordEvidence`.
  - `ExtractSessionTokenFromMechanismProperties` returns `string?` (`:86`, null at `:99`), and `ValidateMechanismProperties` takes a nullable parameter.
  - The final `new AWSCredentials(accessKeyId: username!, secretAccessKey: password!, sessionToken)` (`:83`) carries `// invariant: the checks above return or throw unless both username and password are non-null`. The task 2 review enumerated all 8 null/non-null combinations.
  - `KeyValuePair<string, object>` stays non-null, as in `SaslContext.MechanismProperties`.
- **A4 (row 258): 4 hybrid `!` at the 2 `ParseServerResponse(conversation!, bytesReceivedFromServer!, …)` calls (`AWSLastSaslStep.cs:48/58`).** The private `ParseServerResponse(SaslConversation, byte[], out byte[], out string)` (`:85`) stays non-null.
  - Comment: `// invariant: SaslAuthenticator passes both to the last step; exception: null bytes throw, a null conversation throws only on a validation failure, as before`.
  - `SaslAuthenticator` always passes its conversation. It passes `result?["payload"]?.AsByteArray` (`SaslAuthenticator.cs:95/161`). That is null before the first server reply when there was no speculative reply. On the last step, `result` is the saslStart reply, and a missing or `BsonNull` payload throws before `Execute`. AWS neither speculates nor restarts.
  - Null bytes throw `ArgumentNullException` from `ByteArrayBuffer`.
  - `conversation` is read only to build a `MongoAuthenticationException` (`:93/102/107`).
  - The plan's wording ("a null argument throws as before") was wrong for a null conversation with a valid response.
  - `AWSFirstSaslStep` ignores both inputs and needs no `!`.
- **A5 (row 254): no fallback was needed.** The plan header says `AWSSDK.Core` 4.0.100.2 carries nullable metadata on every TFM. That is true of the assembly, but false for every member this project uses.
  - The members checked: `DefaultAWSCredentialsIdentityResolver.GetCredentials(Async)(IClientConfig clientConfig = null)`, `Amazon.Runtime.AWSCredentials.GetCredentials(Async)()` and `ImmutableCredentials.AccessKey`/`SecretKey`/`Token`.
  - They carry no `NullableAttribute`/`NullableContextAttribute` in `lib/net472` (net472), `lib/netcoreapp3.1` (net6.0) or `lib/net8.0` (net8.0, net10.0). This was checked by `ilspycmd -il` in task 1 and by a `MetadataLoadContext` probe in the task 1 review.
  - So `GetCredentials(null)` (`AWSFallbackCredentialsSource.cs:32/40`) and the key reads (`:48`) do not warn. `CreateAWSCredentials` needs neither a hybrid `!` nor a pass-through `null!`.

**`ExtensionManagerExtensions.AddAWSAuthentication(this IExtensionManager extensionManager)` (row 259)** is non-null in and out (directive only). Its parameter is unguarded but dereferenced at once.

**The 7 `!`:**

| Sites | Kind | Warning without it | TFMs |
|---|---|---|---|
| `AWSSaslMechanism.cs:44` `context.Identity!` | A2, hybrid | CS8602 | all 4 |
| `AWSSaslMechanism.cs:83` `username!`, `password!` | A3, real | CS8604 x2 | all 4 |
| `AWSLastSaslStep.cs:48/58` `conversation!`, `bytesReceivedFromServer!` | A4, hybrid | CS8604 x4 | all 4 |

### Signature-level changes for the 4.0 release notes (MongoDB.Driver.Authentication.AWS package, Pass 1p)

The package ships separately and has one public method, `ExtensionManagerExtensions.AddAWSAuthentication`. The plan expected no new warning, but the task 2 probe found one. The probe was a nullable-enabled consumer on net10.0 and net472, compiled against the base and head assemblies, and the task 2 review repeated it on net10.0:
- **CS8604 on a maybe-null receiver:** `maybeNull.AddAWSAuthentication()`. This is a true positive: the call throws `NullReferenceException` today.
- **Clean:** `MongoClientSettings.Extensions.AddAWSAuthentication()`, chaining `.SaslMechanisms` on the result, and `result.KmsProviders.TryCreate("aws", out var p)` followed by a use of `p`.
- **Nothing else.** There was no CS0433/CS0436/CS0122. The class is static, so there is no subclasser or implementer audience.

### For the user's end-of-pass review (may veto; decision rows)

- **A1, the polyfill link (row 255).**
  - Gain: `AWSSaslMechanism` copies the public 1g shape exactly, and the parity pin holds on every TFM.
  - Cost: the net472 assembly gains 11 internal attribute classes. `MongoDB.Driver.Tests` and `MongoDB.Driver.TestHelpers` see three and two internal copies. This is harmless today, but a future net472 test file that names one would get CS0433, first on Windows CI.
  - **Revert recipe:** there is no clean revert.
    - Remove the `ItemGroup` at `MongoDB.Driver.Authentication.AWS.csproj:20-22` (keep the BOM).
    - Remove `[NotNullWhen(true)]` and `using System.Diagnostics.CodeAnalysis;` from `AWSSaslMechanism.cs`.
    - The result is CS8767 on every TFM, which breaks the 0-warning build.
    - The only 0-warning form is the banned `out ISaslStep nextStep` with `nextStep = null!`. It needs the `NotNullWhenAttribute(True)` assertion in `Task2_pins` changed, and it fails `Task2_interface_parity` against the public interface.
- **A2, the `context.Identity!` (row 256).**
  - Gain: no runtime change; the documented in-repo invariant.
  - Alternative: an `Ensure.IsNotNull` guard. That is a runtime change (`ArgumentNullException` instead of `NullReferenceException` for a public-registry caller without an `Identity`), so it was rejected.
  - **Revert recipe:** none that is annotation-only.
- **A3, the nullable credential helper with 2 real `!` (row 257).**
  - Gain: the private signature tells the truth (null means "use the fallback chain").
  - Alternative: a flow rewrite that lets the compiler correlate the four checks. It changes IL, so it was rejected.
  - **Revert recipe:** none that is annotation-only. The helper is private, so the shape has no release-note effect.
- **A4, the call-site `!` (row 258).**
  - Alternative: `ParseServerResponse(SaslConversation? conversation, byte[]? bytesReceivedFromServer, …)` with the 4 `!` inside, at `Deserialize(bytesReceivedFromServer!)` (`AWSLastSaslStep.cs:87`) and the three `conversation!.ConnectionId` (`:93/102/107`).
  - **Revert recipe:**
    - Add the two `?` to the `ParseServerResponse` parameters.
    - Move the `!` from `:48/58` to those four sites, with the same hybrid wording.
    - Add the two parameter keys to the `Task2_reflection_sweep` allow-list and update the `ParseServerResponse` assertion in `Task2_pins`.
- **A5, no SDK fallback (row 254).** There is nothing to revert. The ruling depends on the `AWSSDK.Core` version (notes below).

### Notes for later

- **Pass 2 (Driver).** The Driver's SASL internals are still oblivious: `SaslMechanismRegistry` (still the non-null `out` shape) and the 9 Driver `ISaslStep` steps with their 4 mechanisms (`src/MongoDB.Driver/AGENTS.md`, "Notes for later sub-passes": the 1g authentication note and the Pass 2 implementers note). This project does not depend on them.
- **Pass 3.**
  - Enable `<Nullable>enable</Nullable>` in `MongoDB.Driver.Authentication.AWS.csproj`, drop the per-file directives and annotate `AssemblyInfo.cs`.
  - Keep the `NullableAttributes.cs` link for as long as net472 is a target.
- **AWS SDK bump.** Re-check A5 when `AWSSDK.SecurityToken`/`AWSSDK.Core` is bumped. If the SDK annotates `ImmutableCredentials` or `DefaultAWSCredentialsIdentityResolver`, `AWSFallbackCredentialsSource.CreateAWSCredentials` and the `GetCredentials(null)` calls may need the plan's A5 fallbacks:
  - a hybrid `!` on the keys;
  - a pass-through `null!` with a decision row.
- **Brittle sweep counts.** The sweep counts (55 and 66) are brittle by design. A new member changes a visited count, which must be updated together with the allow-list.
- **To confirm before merge.**
  - The live AWS authentication tests (`AWS_TESTS_ENABLED`) were not run.
  - Instead, each task ran a baseline diff of `MongoDB.Driver.Tests.Authentication` on net10.0. The failing-name sets were identical at base and head: 26 `AuthenticationTests` cases that need a server.
  - `MongoAWSAuthenticatorTests` (20) and `AwsSignatureVersion4Tests` (8) passed at both.
  - The IL identity backs the claim that runtime behavior is unchanged.

### Pre-existing issues found (not fixed)

- **An empty `AWS_SESSION_TOKEN` mechanism property** reaches `AWSCredentials` as `""`. `ExtractSessionTokenFromMechanismProperties` returns `(string)pair.Value` (`AWSSaslMechanism.cs:94`), and only the fallback source maps empty to null (`AWSFallbackCredentialsSource.cs:48`). SigV4 then signs an empty `X-Amz-Security-Token` header, because `AWSSignatureVersion4.cs:119` tests only `!= null`. Not a nullability question.
- **`RandomByteGenerator.Instance`** is a mutable public static field on an internal class (`RandomByteGenerator.cs:24`). Harmless.
- **A `SaslContext` without an `Identity`** passed to `AWSSaslMechanism.Create` through the public `ISaslMechanismRegistry.TryCreate` throws `NullReferenceException` (`AWSSaslMechanism.cs:44`, A2) rather than an argument error.
