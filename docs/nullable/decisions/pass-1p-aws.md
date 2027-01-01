# Pass 1p decisions (MongoDB.Driver.Authentication.AWS)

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


## For the user's end-of-pass review (may veto; decision rows)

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
