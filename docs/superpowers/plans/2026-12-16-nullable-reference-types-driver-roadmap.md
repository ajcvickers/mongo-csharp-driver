# Nullable Reference Types — MongoDB.Driver roadmap (Pass 1, sub-passes 1e onward)

> Master plan only. Each sub-pass gets its own detailed plan (like 1a–1d) written just before it runs. Same process as 1a–1d: plan → fresh implementer + fresh reviewer per task → whole-pass final review (whole-branch reviewer, `bson-reviewer`-equivalent area reviewer(s), `api-stability-reviewer`, `async-reviewer`) → one fix wave → docs. **Executed on branch `CSHARP-0000`, stacked, nothing pushed.**

**Spec:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`. **Predecessors:** Pass 0 and 1a–1d (MongoDB.Bson fully annotated, `src/MongoDB.Bson/AGENTS.md` records the decisions and the 4.0 release-note list).

## Scope and approach

`MongoDB.Driver` has 1,459 `.cs` files; 535 declare a public/protected type. Pass 1 annotates the public surface outside-in; internal-only files (about 924, including the 536 files of `Linq/Linq3Implementation`) wait for Pass 2, so they stay oblivious and produce no warnings at the boundary. Enabling a file annotates its whole body. A file is annotated in the sub-pass that owns its public type; small internal helper files may ride along when that avoids churn (decide in each plan).

Already known Driver work from the Bson passes (see `src/MongoDB.Bson/AGENTS.md` "Driver sites"): `OfTypeMongoCollection.cs:63` and `DiscriminatorAstExpression.cs:36` (null discriminator), ~13 sites passing `BsonSerializationInfo.ElementName` (`string?`), `AddItem(object, object)` overrides (`object?`), explicit `StringSerializer.Instance` type arguments, `IIdGenerator` implementers and `IBsonSerializationProvider` implementers (none in Driver).

## Driver-specific global decisions (apply from the first sub-pass; ledger deviations as Rulings)

- Everything from the Bson `AGENTS.md` "Nullable annotations" section applies (`T?` only where null is reachable; guard wins; `!` needs a same-line `// invariant:`; `NotNullWhen`/`MaybeNullWhen`/`NotNullIfNotNull`; `Equals(object?)`; contract tests pin state AND behavior and must pass on net6.0, net8.0 and net10.0 — **run all three before reporting**).
- Generic `TDocument`/`TResult`/`TValue` carry their own nullability (BCL precedent); no `TDocument?` in public generic contracts unless the body returns/accepts a documented "absent" value (e.g. `ChangeStreamDocument<TDocument>.FullDocument` — decide from the body).
- Public async APIs: `Task<T>` results follow the same rules; `CancellationToken` stays non-nullable; `Optional<T>` wrappers keep their own semantics.
- Options/settings classes: properties that default to null (unset) are `?`; properties that always have a default are non-null; a setter that guards null is non-null.
- Test project is `tests/MongoDB.Driver.Tests` (nullable-oblivious; contract tests live in a new `Nullable*ContractTests.cs` per sub-pass; no MongoDB server may be assumed — contract tests must not connect; filter by class when running).
- `MongoDB.Driver` sees `NullableAttributes.cs` through `InternalsVisibleTo` from Bson; if a TFM reports CS0246 for a polyfill attribute, link the file (see root `AGENTS.md`).
- Process lessons carried: run per-TFM (net6.0/net8.0/net10.0); avoid broad `sed`; never leave probe files in the repo root; run builds/tests from the real repo path (not the `/tmp` symlink); the known flaky Bson `EnumerableSerializerTests.TestOneC/TestTwoCs` pair may fail in full Bson runs but is irrelevant to Driver contract filters.

## Sub-pass roadmap (each ~one plan, 5–9 tasks)

| Sub-pass | Content | Files (approx) |
|---|---|---|
| **1e** | `Core/*.cs` public value types: namespaces, concerns, preferences, collation, options, exceptions, cursors, change-stream types | 65 |
| 1f | Public types in `Core/Events`, `Core/Configuration`, `Core/Logging`, `Core/Misc`, `Compression`, `Support` | ~110 |
| 1g | Public types in `Core/Clusters`, `Servers`, `Connections`, `Bindings`, `Operations`, `WireProtocol`, `Authentication` | ~70 |
| 1h | `GeoJsonObjectModel` (self-contained) | 61 |
| 1i | Root: settings/credentials/URL/identity/session/telemetry types | ~35 |
| 1j | Root: options, write models, results, errors (simple classes) | ~100 |
| 1k | Root: definitions and builders (Filter/Update/Projection/Sort/IndexKeys/Pipeline/SetFields/FieldDefinition/RenderArgs) | ~45 |
| 1l | Root: `IMongoClient`/`IMongoDatabase`/`IMongoCollection`, implementations, fluent (`Find`/`Aggregate`), extensions, bulk write, OfType, sessions | ~40 |
| 1m | `GridFS`, `Search`, `Driver/Encryption` public types | ~65 |
| 1n | `Linq` public surface (15 files) | ~15 |
| later | `MongoDB.Driver.Encryption` (48), `MongoDB.Driver.Authentication.AWS` (14), Pass 2 (internal-only files), Pass 3 (flip `<Nullable>` per project) | — |

Order rationale: leaf value types first (everything depends on them), then infrastructure, then the facades that compose them, so each sub-pass can use settled decisions and the late (generic/builders) sub-passes meet the hardest design questions with the most precedent. Re-order if a sub-pass plan finds a better dependency order.
