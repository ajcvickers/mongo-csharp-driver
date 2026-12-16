---
area: MongoDB.Driver — public API surface (router)
scope: ["src/MongoDB.Driver/*.cs"]
reviewer-agent: [client-api-reviewer, builders-reviewer, aggregation-reviewer]
adjacent-areas: [Core/Operations, Core, Linq, GridFS, Search, Encryption, GeoJsonObjectModel, Authentication]
---

# MongoDB.Driver — AGENTS.md (router)

This file is the entry point for any work under `src/MongoDB.Driver/`. Over 200 `.cs` files at this directory root are predominantly the **public API surface** — client facades, builders DSL, fluent APIs, and option/result types — though a meaningful minority (~20%) are `internal` helpers that happen to live alongside it. Public API is **not confined to this directory**: `Core/`, `Core/Events/`, `Core/Logging/`, `GridFS/`, `Search/`, `Linq/`, `GeoJsonObjectModel/`, and the `MongoDB.Bson` project also expose public types. Subdirectories own their own deep concerns and have their own `AGENTS.md`. **This file holds substantive guidance only for code that actually lives at the root.**

## Area router

| If you're editing… | See |
|---|---|
| `Core/Clusters/`, `Core/Servers/`, `Core/Connections/`, `Core/ConnectionPools/`, `Core/WireProtocol/`, `Core/Configuration/`, `Core/Misc/`, `Compression/` | `Core/AGENTS.md` (Connection & Transport / SDAM) |
| `Core/Operations/`, `Core/Bindings/`, plus `ClientSession*.cs`, `CoreSession*` | `Core/Operations/AGENTS.md` (Operations, Sessions & Transactions) |
| `Authentication/` | `Authentication/AGENTS.md` |
| `Linq/`, `Linq/Linq3Implementation/` | `Linq/AGENTS.md` (LINQ provider) |
| `GridFS/` | `GridFS/AGENTS.md` |
| `Search/` | `Search/AGENTS.md` (Atlas Search & Vector Search) |
| `Encryption/` (driver-side glue) | `Encryption/AGENTS.md` and the sibling `src/MongoDB.Driver.Encryption/AGENTS.md` (libmongocrypt) |
| `Core/Events/`, `Core/Logging/` | `Core/Events/AGENTS.md` and `Core/Logging/AGENTS.md` |
| `GeoJsonObjectModel/` | `GeoJsonObjectModel/AGENTS.md` |

The substantive sections below cover only files that live in `src/MongoDB.Driver/` directly.

## Scope (root files)

User-facing facades, fluent APIs, builders, and option/result records. The OperationExecutor at this layer dispatches to `Core/Operations/`; everything below the wire is in `Core/`.

## Client facades & settings

- `MongoClient.cs` / `IMongoClient.cs` — top-level entry. Constructors: parameterless (defaults to `mongodb://localhost`), or one accepting `MongoClientSettings`, `MongoUrl`, or a connection string. Holds the cluster reference; `Dispose()` shuts down connections.
- `IMongoDatabase.cs` / `MongoDatabase.cs`, `IMongoCollection.cs` / `MongoCollectionImpl.cs` (defining `MongoCollectionImpl<TDocument>`) — derived from the client; carry their own settings (read/write concern, read preference, serializer registry). The public abstractions are the interfaces `IMongoDatabase` and `IMongoCollection<TDocument>`; `MongoDatabase`, `MongoCollectionBase<TDocument>`, and `MongoCollectionImpl<TDocument>` are all `internal`.
- Settings types — `MongoClientSettings`, `MongoDatabaseSettings`, `MongoCollectionSettings`, `SslSettings`, `MongoUrl`, `MongoUrlBuilder`, `MongoServerAddress`, `MongoCredential` (and identity subtypes), `AutoEncryptionOptions`, `ClusterKey`. (`ServerApi` is part of the same surface — surfaced via `MongoClientSettings.ServerApi` — but the type lives at `Core/ServerApi.cs`, not at the driver root.) **`MongoUrl` vs `MongoUrlBuilder`:** `MongoUrl` is immutable (parsed from a connection string, exposes only getters; `ToString()` is redacted, and `Url` returns the real canonical form); `MongoUrlBuilder` is the mutable builder counterpart used to assemble or mutate a connection string before calling `ToMongoUrl()` for the immutable form.

**Settings freeze invariant.** All `*Settings` types are mutable until `Freeze()` is called. The driver freezes settings when they're passed into a client/database/collection. After that, mutation throws. Treat settings as immutable once handed to the framework — clone before mutating.

**`OperationExecutor` / `IOperationExecutor`** — `internal` seam between facades and `Core/Operations` (defined in `IOperationExecutor.cs` and `OperationExecutor.cs`; not part of the public API). All public methods bottom out by constructing a `Core/Operations` operation and handing it to the executor. Don't bypass it; retry, session attachment, and command-monitoring hooks live there.

## Builders DSL

Hub: `Builders<TDocument>` (`Builders.cs`) exposes the six core builder properties — listed alphabetically to match the source: `Filter`, `IndexKeys`, `Projection`, `SetFields`, `Sort`, `Update` — plus the Atlas Search builder hubs (`Search`, `SearchPath`, `SearchScore`, `SearchScoreFunction`, `SearchFacet`, `SearchSpan`). Each property returns a builder that produces an immutable `*Definition<TDocument>`.

The same `*Definition` / `*DefinitionBuilder` pattern is used by `FilterDefinition*`, `UpdateDefinition*`, `ProjectionDefinition*`, `SortDefinition*`, `IndexKeysDefinition*`, `SetFieldDefinitions*`. **`SetFields` is the odd one out** in that family: the builder is singular (`SetFieldDefinitionsBuilder<T>`) but the definition it produces is plural (`SetFieldDefinitions<T>`, a collection). Don't grep for a non-existent `SetFieldDefinitionBuilder`. `PipelineDefinition*` and `PipelineStageDefinition*` follow the same shape, but their helpers are the standalone static classes `PipelineDefinitionBuilder` / `PipelineStageDefinitionBuilder` rather than properties on `Builders<T>`. `FieldDefinition` and `ArrayFilterDefinition` are definition-only — polymorphic subtypes are constructed directly, with no builder hub. For fields specifically, there are two parallel generic shapes: `FieldDefinition<T>` (untyped field) with `StringFieldDefinition<T>` / `ExpressionFieldDefinition<T>` subclasses, and `FieldDefinition<T, TField>` (typed field, used when the projected field's CLR type matters) with `StringFieldDefinition<T, TField>` / `ExpressionFieldDefinition<T, TField>` subclasses. Renders bottom out in `RenderedFieldDefinition` / `RenderedFieldDefinition<TField>`.

- A `*Definition<T>` is an abstract immutable that knows how to `Render(RenderArgs<T>)` to BSON. Most types render to a `BsonDocument`, with three notable exceptions. `UpdateDefinition<T>.Render` returns the broader `BsonValue` because pipeline-form updates render as a `BsonArray`; cast accordingly when asserting against rendered output. The two-generic `ProjectionDefinition<TSource, TProjection>.Render` returns `RenderedProjectionDefinition<TProjection>` (a wrapper of `BsonDocument` plus the projection-result serializer); only the single-generic `ProjectionDefinition<TSource>.Render` returns a bare `BsonDocument`. `PipelineDefinition<TInput, TOutput>.Render` returns `RenderedPipelineDefinition<TOutput>` (a wrapper of `IReadOnlyList<BsonDocument>` plus the output serializer), not a `BsonDocument`. **Signature outlier:** `ArrayFilterDefinition<TItem>.Render` does *not* take `RenderArgs<T>` — it exposes two overloads, the non-generic `Render(IBsonSerializer itemSerializer, IBsonSerializerRegistry serializerRegistry)` declared on the base `ArrayFilterDefinition` and the typed `Render(IBsonSerializer<TItem> itemSerializer, IBsonSerializerRegistry serializerRegistry)` on `ArrayFilterDefinition<TItem>` (see `ArrayFilterDefinition.cs:46` and `:103`). Don't waste time grepping for a `RenderArgs` overload on it.
- A `*DefinitionBuilder<T>` constructs concrete definitions via fluent methods.
- Implicit conversions vary by definition type. Most accept `BsonDocument` and `string` (parsed as JSON — a frequent overload-ambiguity hazard); the `FieldDefinition` family accepts only `string`; `SetFieldDefinitions<T>` accepts nothing. The full matrix:

  | Definition type | `BsonDocument` | `string` (JSON) | Other implicit conversions |
  |---|---|---|---|
  | `FilterDefinition<T>` | ✅ | ✅ | `Expression<Func<T, bool>>` |
  | `UpdateDefinition<T>` | ✅ | ✅ | `PipelineDefinition<T, T>` (pipeline-update form) |
  | `ProjectionDefinition<TSource>` | ✅ | ✅ | — |
  | `ProjectionDefinition<TSource, TProjection>` | ✅ | ✅ | `ProjectionDefinition<TSource>` (up-cast adding projection-result type) |
  | `SortDefinition<T>` | ✅ | ✅ | — |
  | `IndexKeysDefinition<T>` | ✅ | ✅ | — |
  | `ArrayFilterDefinition<TItem>` | ✅ | ✅ (JSON) | — |
  | `FieldDefinition<T>` | ❌ | ✅ (treated as a **literal field name** via `StringFieldDefinition<T>` — *not* JSON-parsed; this is the asymmetry vs. the other definitions' string conversions, and it applies family-wide — `FieldDefinition<TDocument, TField>` below behaves the same way) | — |
  | `FieldDefinition<TDocument, TField>` | ❌ | ✅ (also a literal field name) | up-cast **to** `FieldDefinition<TDocument>` (drops field-CLR-type parameter) |
  | `PipelineDefinition<TInput, TOutput>` | ❌ | — | `IPipelineStageDefinition[]`, `List<IPipelineStageDefinition>`, `BsonDocument[]`, `List<BsonDocument>` (arrays/lists of `BsonDocument`, **not** a singular `BsonDocument` — wrap a single doc in `new[] { doc }` to use the array conversion) |
  | `SetFieldDefinitions<T>` (plural, the collection type exposed via `Builders<T>.SetFields`; distinct from the singular `SetFieldDefinition<T>`, no `s`) | ❌ | ❌ | — |

  The four `PipelineDefinition<TInput, TOutput>` array/list conversions are a known overload-resolution hazard: a method overloaded on both `PipelineDefinition<…>` and one of those collection shapes may resolve to either depending on the call site. `Expression<Func<T, bool>>` is implicit-convertible **only** on `FilterDefinition<T>`; other definitions accept LINQ expressions exclusively via builder methods.

**Render is where bugs hide.** `Render` receives `RenderArgs<TDocument>` carrying the active serializer registry, document serializer, and translation options. A definition rendered with the wrong document serializer produces silently-wrong BSON — never compile errors. When changing builder behavior, add a test that compares the rendered BSON, not just round-trip behavior.

**Pitfall: lambda overload ambiguity.** Builders have many `Expression<Func<…>>` overloads. The C# compiler sometimes picks the wrong one — be explicit with type parameters when refactoring.

## Aggregation fluent API

- `IAggregateFluent<TResult>` / `AggregateFluentBase<TResult>` (public abstract) / `AggregateFluent<TInput,TResult>` (`internal abstract`) — fluent stage chaining over a `PipelineDefinition`.
- Stage options and result records: `AggregateOptions` (consult `AggregateOptions.cs` for the full list of properties; load-bearing ones include `AllowDiskUse`, `BatchSize`, `Comment`, `Hint`, `MaxTime`, `MaxAwaitTime`, `Collation`, `Let`, `BypassDocumentValidation`, and `TranslationOptions`; **`UseCursor` is `[Obsolete]`** and new code should not propagate it to any new API surface), `AggregateBucket*`, `AggregateFacet*`, `AggregateGraphLookupOptions`, `AggregateLookupOptions`, `AggregateUnwindOptions`. `AggregateHelper` is `internal static` (a render helper), not part of the public surface. `MaxAwaitTime` (here on `AggregateOptions`, mirrored on `ChangeStreamOptions`) is honored only by **tailable / change-stream** cursors (it bounds the server-side wait on `getMore`); it is **inert** for ordinary aggregation cursors — see `AggregateOptions.cs` for the property definition and surrounding context. Don't set it expecting it to bound a regular aggregation.
- `AggregateExpressionDefinition<TSource, TResult>` is separate — an aggregation-expression abstraction with concrete subclasses `BsonValueAggregateExpressionDefinition<TSource, TResult>`, `ExpressionAggregateExpressionDefinition<TSource, TResult>`, and `DocumentsAggregateExpressionDefinition<TDocument>`. The last is the input shape for `$documents` and is consumed via the `PipelineStageDefinitionBuilder.Documents(...)` helper, which produces the first stage on a client- or database-level `Aggregate(...)`; there is no collection-level fluent equivalent (collection-level aggregates run against the collection itself). Used by stage builders that take expression arguments, not itself a stage option.
- Bottoms out in `Core/Operations/AggregateOperation<T>` and `AggregateToCollectionOperation` (for `$out` / `$merge`).

Boundary with `operations-reviewer`: this layer owns **stage shape and pipeline semantics**. The Operations layer owns **cursor lifecycle, retry, and binding selection**.

## Change streams

- `ChangeStreamOptions`, `ChangeStreamPreAndPostImagesOptions`, `ChangeStreamStageOptions`. `ChangeStreamHelper` is `internal static` (an internal render helper), not part of the public surface.
- Entry points `IMongoClient.Watch` (cluster-wide), `IMongoDatabase.Watch` (db-wide), `IMongoCollection.Watch` (collection-scoped). Bottoms out in `Core/Operations/ChangeStreamOperation` and `ChangeStreamCursor`.

The change-stream pipeline input type is `ChangeStreamDocument<BsonDocument>` for client- and database-level watches and `ChangeStreamDocument<TDocument>` for collection-level watches; only the output type is user-defined. Stages that materialize results (`$out`, `$merge`) are rejected by the **server** in a change-stream pipeline — the driver does not validate this client-side. If client-side validation is ever added, treat the change in *which* stages are legal as a SemVer-relevant behavior change, not a pure bug-fix.

**Resume tokens are opaque.** The resume token round-trips as an opaque `BsonDocument` — `ResumeAfter` / `StartAfter` accept whatever shape the server emitted in `_id` on a prior change event. Do not normalize, reshape, prune fields from, or stringify-and-reparse the token: the server treats it as a black box, and any client-side rewrite risks producing a token the server will reject or — worse — that points to a different resume position.

## Sessions surface

- Public: `IClientSessionHandle` (declared in `IClientSession.cs` alongside `IClientSession`); the implementation `ClientSessionHandle` (in `ClientSessionHandle.cs`) is `internal sealed`. `ClientSessionOptions` is public; `AbortTransactionOptions` and `CommitTransactionOptions` are currently `internal sealed` — the user-facing public abstraction is just `ClientSessionOptions`. **The `internal` visibility on these two options types is gated on CSOT GA**; expect them to be promoted to `public` (a SemVer-additive change) when CSOT ships, so don't bake assumptions about their internal-ness into long-lived code.
- `ClientSessionHandle` wraps `ICoreSessionHandle` (declared in `Core/Bindings/ICoreSession.cs`; the implementation is `CoreSessionHandle` in `Core/Bindings/CoreSessionHandle.cs`, which wraps the underlying `CoreSession` from `Core/Bindings/CoreSession.cs`).

**Ownership boundary.** The `client-api-reviewer` owns *only* the surface-level interface (constructors, properties, `IMongoClient.StartSession*`). Session state, transaction state machine, cluster time, server pinning, and retryable-transaction semantics belong to the **operations-reviewer** (see `Core/Operations/AGENTS.md`).

## Find fluent API

- `IFindFluent<TDocument,TProjection>` / `FindFluentBase<TDocument,TProjection>` (public abstract) / `FindFluent<TDocument,TProjection>` (`internal`) — chain Skip/Limit/Sort/Project/etc.
- `FindOptions<TDocument,TProjection>`, `FindOneAndUpdateOptions`, `FindOneAndDeleteOptions`, `FindOneAndReplaceOptions`.
- `Count` is `[Obsolete]` on `IFindFluent` — use `CountDocuments` on the fluent surface. (`EstimatedDocumentCount` lives on `IMongoCollection<T>`, not on the find-fluent surface.) Per the SemVer rules in **Public-API change discipline** below, removing the obsolete `Count` requires a major-version bump even though it has carried `[Obsolete]` for several release cycles.

## Bulk write — two layers

Two parallel surfaces, do **not** mix them.

- **Collection-level** (`IMongoCollection<T>.BulkWriteAsync`): single collection. Models derive from `WriteModel<T>` (`InsertOneModel<T>`, `UpdateOneModel<T>`, `UpdateManyModel<T>`, `DeleteOneModel<T>`, `DeleteManyModel<T>`, `ReplaceOneModel<T>`). Result: `BulkWriteResult<TDocument>`. Failure: `MongoBulkWriteException<TDocument>` (the non-generic `MongoBulkWriteException` is the abstract base — `catch` blocks should target the sealed generic).
- **Client-level** (`IMongoClient.BulkWriteAsync`, MongoDB 8.0+): cross-collection. Models derive from `BulkWriteModel`. Result: `ClientBulkWriteResult`. Failure: `ClientBulkWriteException` (which carries partial results).

## Index management

- `IMongoIndexManager<T>` / `MongoIndexManagerBase<T>` for normal indexes.
- `CreateIndexModel<T>`, `CreateIndexOptions` — `Unique`, `Sparse`, `Background`, TTL (`ExpireAfter`), partial filter, collation.
- Atlas Search index helpers: `CreateSearchIndexModel`, `SearchIndexType`. Vector-search index models share a common base — `CreateVectorSearchIndexModelBase<TDocument>` — with concrete subclasses `CreateVectorSearchIndexModel<TDocument>` and `CreateAutoEmbeddingVectorSearchIndexModel<TDocument>`. Tests for these are gated by `ATLAS_SEARCH_INDEX_HELPERS_TESTS_ENABLED` (see root `AGENTS.md`).

## Vector search surface

- `QueryVector`, `BinaryVectorExtensions`, `VectorSearchOptions`, `VectorEmbeddingModality`, `VectorIndexingMethod`, `VectorQuantization`, `VectorSimilarity`.
- The fluent search builders themselves live under `Search/` — see `Search/AGENTS.md`.

## Exceptions

`MongoWriteException`, `MongoBulkWriteException`, `ClientBulkWriteException` derive from the Core exception hierarchy. `WriteError`, `WriteConcernError`, `BulkWriteError` carry per-operation failure details. Network/transient errors are surfaced via the Core layer (`MongoConnectionException`, `MongoServerException`, etc.) — see `Core/AGENTS.md`.

## Public-API change discipline

The driver root is a major SemVer surface — but not the only one. Public types also live under `Core/`, `Core/Events/`, `Core/Logging/`, `GridFS/`, `Search/`, `Linq/`, `GeoJsonObjectModel/`, and the `MongoDB.Bson` project. Treat additions as load-bearing; treat changes (signature, behavior, default options) as breaking, wherever they occur. Specifically:

- Adding overloads is fine; changing an existing default value is not.
- Renaming a property on a `*Options` record is breaking.
- Builders' `Render` output is a behavior contract — pipeline shape changes break user expectations even if the C# signature is unchanged. (LINQ3 translator changes are a separate exception class: pipeline-shape evolution there is governed by the LINQ provider's own translation-stability rules, not the builders contract — see `Linq/AGENTS.md`.)
- New methods on `IMongoClient` / `IMongoDatabase` / `IMongoCollection` break implementers (mocks, test doubles).
- **`Freeze()` timing is a behavioral contract.** Settings types (`MongoClientSettings`, `MongoDatabaseSettings`, `MongoCollectionSettings`, `SslSettings`, etc.) freeze when handed to the framework. Moving the freeze point earlier — or later — can break callers that currently mutate post-construction, even when no signature changes.

When in doubt, add an `[Obsolete]` overload first and route through the new path.

## How to test (root-level changes)

```bash
dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 \
  --filter "FullyQualifiedName~MongoCollectionImplTests|FullyQualifiedName~FilterDefinitionBuilderTests|FullyQualifiedName~UpdateDefinitionBuilderTests|FullyQualifiedName~ProjectionDefinitionBuilderTests|FullyQualifiedName~SortDefinitionBuilderTests|FullyQualifiedName~IndexKeysDefinitionBuilderTests|FullyQualifiedName~PipelineDefinitionBuilderTests|FullyQualifiedName~AggregateFluentTests"
```

For builder rendering specifically: most tests under `tests/MongoDB.Driver.Tests/` at the root assert against rendered BSON via `.Render(...)` rather than executing against a server — fast and deterministic. Prefer adding to that pattern.

JSON-driven CRUD spec tests in `tests/MongoDB.Driver.Tests/Specifications/crud/` exercise the public API end-to-end — see `tests/MongoDB.Driver.Tests/Specifications/AGENTS.md`.

## Common pitfalls

- Mutating settings after they've been handed to a `MongoClient`/`MongoDatabase`/`MongoCollection`. Frozen → throws.
- Passing the wrong `TDocument` to a builder, then rendering produces silently-wrong BSON. Tests should assert rendered BSON.
- Confusing `WriteModel<T>` (collection bulk) with `BulkWriteModel` (client bulk). Different result types and different exception types.
- Forgetting that change-stream pipelines cannot end with materializing stages — the **server** rejects `$out`/`$merge` in this position; the driver does not validate it.
- Adding a new method to `IMongoCollection<T>` without considering test doubles in user code — prefer extension methods on `IMongoCollectionExtensions` (a `public static class`, paralleling `IMongoClientExtensions`) when the new functionality can compose existing methods. **Naming note:** this codebase keeps the `I` prefix on the type itself, not just the file name — the `I`-prefixed name on a non-interface is the established convention here, so match it.
- Marking sync methods `Obsolete` without keeping the async version — sync APIs are still load-bearing for many consumers.

## Nullable annotations

Conventions are in the root `AGENTS.md` ("Nullable reference types"); the `MongoDB.Bson` decisions this pass follows are in `src/MongoDB.Bson/AGENTS.md`. Decisions are recorded per sub-pass; this section covers Pass 1e.

### Status

`MongoDB.Bson` is fully annotated. In `MongoDB.Driver`, Pass 1e annotated the 65 top-level files of `src/MongoDB.Driver/Core/*.cs` (the public value types: read/write concerns, read preference, collation, namespaces, `Optional<T>`, tags, server API, time-series and transaction options, the `Mongo*Exception` family, cursors and cursor helpers, change-stream types and serializers). Every other Driver file, including `Core/` subdirectories, is still oblivious until later sub-passes (rest of the Driver by functional area, per `docs/superpowers/plans/2026-12-16-nullable-reference-types-driver-roadmap.md`). `Ensure.*` is oblivious too: it neither narrows nor warns, so annotated code that relies on its guards uses the guard-wins rule rather than flow analysis.

### Pass 1e decisions

- **Enums and internal constants** (`ReadConcernLevel`, `ReadPreferenceMode`, `ChangeStream*` enums, `DocumentValidation*`, `ServerErrorCategory`, `TimeSeriesGranularity`, `ServerErrorCode`, `MongoInternalDefaults`): directive only.
- **Value types, `Equals`:** `Equals(object?)`/`Equals(T?)` on the namespace, tag, server-API, read/write-concern, read-preference, collation and hedge types (every body returns false for null); `==`/`!=` on `ServerApi`/`ServerApiVersion` take nullable operands. `CollectionNamespace.IsValid`/`DatabaseNamespace.IsValid` take `[NotNullWhen(true)] string?`. The namespace and tag types have no `Parse`/`TryParse`; `FromFullName` is non-null in and out.
- **`Optional<T>` with `T?`:** `Optional<T>` carries the type argument's own nullability. Where null is a real "unset"/reset value the parameter is `Optional<RefType?>`: `TransactionOptions` (`ReadConcern`/`ReadPreference`/`WriteConcern`; the properties are nullable), `TimeSeriesOptions.metaField` (`Optional<string?>`, `MetaField` is `string?`, a null meta field is omitted from `ToBsonDocument`), `WriteConcern` `w` (`Optional<WValue?>`, null resets). `MongoClient`/`MongoUrl` already pass possibly-null values. `Optional.Enumerable<TItem>(IEnumerable<TItem>)` stays non-null (no guard, but every in-repo caller passes a sequence; a null would force `Optional<IEnumerable<TItem>?>` onto the settings it feeds). `Collation.With(Optional<string> locale, ...)` stays non-null because `With(locale: null)` throws through the constructor guard.
- **`WriteConcern.W` is `WValue?`** (null means unset). `WValue` implicit conversions from `int?`/`string?` return `WValue?` with `[return: NotNullIfNotNull]`; `WriteConcernResult.LastErrorMessage` is `string?` and `Upserted` is `BsonValue?`. `ReadPreference` accepts null `tagSets`/`hedge`; `TagSets` is non-null, `Hedge` is nullable. The `FromBsonDocument` methods and `TagSet.ContainsAll` have no guard and are non-null by the unguarded-but-non-null convention (null still throws `NullReferenceException`, pinned).
- **`Collation.Locale` is non-null** (guarded; the plan had it nullable, the code wins).
- **Exceptions:** every `message` parameter is `string?` and every `innerException` is `Exception?`. `ConnectionId` parameters are non-null (guarded). `MongoCommandException.Command`/`Result`/`CodeName` are nullable (callers pass `null`; `ExceptionMapper` passes `command: null`), `ErrorMessage` is non-null. `Code`/`CodeName`/`ErrorMessage` still throw `NullReferenceException` when `Result` is null (unchanged, pinned, 3 pass-through `!`). `MongoExecutionTimeoutException.CodeName`, `MongoQueryException.Query`/`QueryResult` and `MongoWriteConcernException.MappedWriteConcernResultException` are nullable. `MongoNotPrimaryException` takes nullable `command`/`result`; `MongoNodeIsRecoveringException` takes a non-null `result` (its message formatting dereferences it). `MongoException.HasErrorLabel`/`RemoveErrorLabel` take `string?` (`List<string>` tolerates null; `BsonArray.Contains(BsonValue?)` precedent); `AddErrorLabel` is non-null (guarded). None of the 19 exceptions has a serialization constructor, `GetObjectData` or `[Serializable]`.
- **`IAsyncCursor<T>.Current` is non-null `IEnumerable<T>`** (defined only after `MoveNext` returned true; `IEnumerator<T>.Current` precedent; all managed cursors throw before the first `MoveNext`). Cost if wrong: aware code reading `Current` outside an iteration over a server cursor gets null without a warning, as today. The internal `AsyncCursor` and `ChangeStreamCursor` (oblivious) return null before the first `MoveNext` and after it returned false.
- **`*OrDefault`:** `FirstOrDefault`/`SingleOrDefault` return `TDocument?` and the async forms `Task<TDocument?>`, on both `IAsyncCursorExtensions` and `IAsyncCursorSourceExtensions`; the internal `IMongoQueryableForwarder<T>` matches. `First`/`Single`/`ToList` keep a bare `TDocument`. Every `this` cursor/source and every `ForEachAsync` processor is non-null. `IAsyncCursorSource<T>.ToCursor`/`ToCursorAsync` return non-null.
- **`IChangeStreamCursor<T>.GetResumeToken()` returns `BsonDocument?`** (its only body is a `??` chain of four nullable fields; an existing test expects null). Internal `ICursorBatchInfo.PostBatchResumeToken` is `BsonDocument?`.
- **`ChangeStreamDocument<T>`:** members absent from some events are nullable (`ClusterTime`, `CollectionNamespace`, `DatabaseNamespace`, `DocumentKey`, `OperationDescription`, `RenameTo`, `ResumeToken`, `SplitEvent`, `UpdateDescription`); `FullDocument`/`FullDocumentBeforeChange` are `TDocument?` (the documented absent-value exception to "generics carry their own nullability", like `*OrDefault`; delete, invalidate, drop, rename and update-without-lookup events have none). `ChangeStreamUpdateDescription` `updatedFields`/`removedFields` are non-null (guarded), `TruncatedArrays`/`DisambiguatedPaths` nullable.
- **Five serializers declare `<T?>`** (`VersionSerializer` precedent): `ChangeStreamDocumentSerializer<TDocument>`, `ChangeStreamUpdateDescriptionSerializer`, `ChangeStreamSplitEventSerializer` and the collection/database namespace serializers (the namespace serializers also return null for an incomplete namespace). The operation-type and namespace-type serializers got the directive only.
- **`!` conventions used:** (1) `BsonDocument.Add(name, Func<BsonValue>, condition)` invokes the factory only when the condition is true, so `_field!.Value` inside those lambdas carries a real invariant (`TimeSeriesOptions`, `ReadConcern`, `WriteConcern`, `Collation`); (2) `List<T>.Contains`/`Remove` accept null (error labels); (3) `// invariant: none (deliberate, unchanged): ...` pass-through only where no `!`-free, behavior-identical shape exists: `WriteConcern.FromBsonDocument` (`w.ToString()!`), `MongoCommandException.Code`/`CodeName`/`ErrorMessage`, the two `ForEachAsync` forwarding overloads (null processor forwarded so the inner overload disposes the cursor and throws), `ChangeStreamUpdateDescriptionSerializer.DeserializeValue` (`updatedFields!`/`removedFields!`, the constructor guard throws as before). Behavior-identical flow rewrites for net472's unannotated `string.IsNullOrWhiteSpace`: `name is null ||` in `DatabaseNamespace.IsValid`, `is not null &&` prefixes in the two namespace serializers.

### Signature-level changes for the 4.0 release notes (Driver Core, Pass 1e)

Annotation-only; oblivious code is unaffected (no binary or source break). Nullable-aware callers/implementers see:

- **`Optional<RefType?>` parameters (CS8620).** `TransactionOptions` ctor/`With` (`ReadConcern`/`ReadPreference`/`WriteConcern`), `TimeSeriesOptions` `metaField`, `WriteConcern` ctor/`With` `w` (`Optional<WValue?>`). `Optional<T>` is an invariant struct, so passing an explicitly typed `Optional<ReadConcern>` (variable, `Optional.Create(nonNull)`, `new Optional<ReadConcern>(x)`, `default(Optional<ReadConcern>)`, a conditional typed `Optional<ReadConcern>`; likewise `Optional<string>`, `Optional<WriteConcern.WValue>`) warns CS8620. Implicit conversions from a value or `null` do not warn. Workarounds: pass the value directly, or `Optional.Create<ReadConcern?>(x)`. No such explicit usages exist in the repo's src (tests are nullable-disabled, and the contract tests do build explicit Optionals).
- **Nullable members (CS8600/CS8602 on assignment to a non-null local or dereference):** `TransactionOptions.ReadConcern`/`ReadPreference`/`WriteConcern`, `TimeSeriesOptions.MetaField`, `WriteConcern.W`, `WriteConcernResult.LastErrorMessage`/`Upserted`, `ReadPreference.Hedge`, `MongoCommandException.Command`/`Result`/`CodeName`, `MongoExecutionTimeoutException.CodeName`, `MongoQueryException.Query`/`QueryResult`, `MongoWriteConcernException.MappedWriteConcernResultException`, `ChangeStreamUpdateDescription.TruncatedArrays`/`DisambiguatedPaths`.
- **Non-null requirements (CS8604 for a maybe-null argument):** `Collation(locale)`/`With(locale: ...)`; `new WriteConcern(mode)`/`With(mode)`; `ConnectionId` constructor parameters; `AddErrorLabel`; `MongoWriteConcernException`/`MongoDuplicateKeyException` `writeConcernResult`/`commandResult`; `MongoNodeIsRecoveringException` `result`; `MongoIncompatibleDriverException` `clusterDescription`; `ChangeStreamUpdateDescription` `updatedFields`/`removedFields`; `ChangeStreamDocument` and `ChangeStreamDocumentSerializer` constructor arguments; the `this` cursor/source of every cursor extension and every `ForEachAsync` processor (for example `maybeNullCursor.ToList()`, `ToEnumerable`/`ToAsyncEnumerable`). Exception subclasses chaining `: base(...)` with a maybe-null `ConnectionId`/`WriteConcernResult`/`result` get CS8604, as does a call to the protected `AddErrorLabelsFromCommandResult(MongoServerException, BsonDocument?)` with a maybe-null exception. No virtual reference-type member of the exceptions changed, so exception subclasses get no CS8765/CS8764. The rule applies to every parameter of the 65 annotated files that is non-null, whether guarded or unguarded-but-non-null: a maybe-null argument warns CS8604. This includes `new DatabaseNamespace(string)`, `CollectionNamespace(string, string)`/`(DatabaseNamespace, string)`/`FromFullName`, `Tag(name, value)`, `TagSet(IEnumerable<Tag>)`, `ServerApi(ServerApiVersion, ...)`, `TimeSeriesOptions(timeField)`, `CreateIndexCommitQuorum.Create(string)`, `WriteConcern.WValue.Parse`/`WMode(string)`, `WriteConcernResult(BsonDocument)` and the `FromBsonDocument` methods of `WriteConcern`/`ReadConcern`/`ReadPreference`/`Collation`. Probed: `DatabaseNamespace`, `CollectionNamespace`, `Tag` and `TagSet` (CS8604). The others were not probed individually; they follow from the rule (already guarded or non-null before).
- **Loosenings (fewer warnings):** `string? message`/`Exception? innerException` on every exception constructor; `HasErrorLabel(string?)`/`RemoveErrorLabel(string?)`; nullable `command`/`result`/`query` constructor parameters (`MongoCommandException`, `MongoNotPrimaryException`, `MongoNodeIsRecoveringException` command, `MongoExecutionTimeoutException`, `MongoQueryException`, `MongoCursorNotFoundException` query); `ReadPreference` `tagSets`/`hedge`; `ChangeStreamUpdateDescription` `truncatedArrays`/`disambiguatedPaths`; `Equals(object?)`/`Equals(T?)`, nullable `==`/`!=` operands, `[NotNullWhen(true)] string?` on the two `IsValid` methods.
- **`WValue`:** implicit conversions from `int?`/`string?` return `WValue?` (`NotNullIfNotNull`: non-null input gives non-null output; `WValue w = maybeNullString;` warns CS8600).
- **No `ToString` override on `WriteConcern.WValue` or `CreateIndexCommitQuorum`** (both abstract; `WCount`/`WMode` override it): the static call is `object.ToString()`, which is `string?`, so `string s = someWValue.ToString();` warns CS8600 even for a non-null value (net6.0+ consumers only: the net472 library is unannotated, so there is no warning there). Not changed (adding an override is outside annotation-only).
- **Aware subclasses of unsealed/abstract types:** overriding `ServerApi.Equals(object)` without `?` warns CS8765; overriding `CreateIndexCommitQuorum.ToBsonValue` and returning `BsonValue?` warns CS8764. Aware subclasses of the unsealed public `ChangeStreamDocumentSerializer<T>`/`ChangeStreamUpdateDescriptionSerializer` inherit the `?` type argument.
- **Cursors:** `FirstOrDefault`/`SingleOrDefault` (and async) return nullable: `doc["x"]` after `var doc = await cursor.FirstOrDefaultAsync()` warns CS8602, `BsonDocument d = await cursor.FirstOrDefaultAsync();` warns CS8600, and `Task<BsonDocument> t = cursor.FirstOrDefaultAsync();` warns CS8619 (value-type documents are unaffected: `int n = await intCursor.FirstOrDefaultAsync();` is clean). `IChangeStreamCursor<T>.GetResumeToken()` is nullable (CS8602/CS8600 as above; an implementer may keep a non-null return without warning). `Find(...)`/`Aggregate()` fluent `FirstOrDefaultAsync` are still oblivious (later sub-pass).
- **Cursor implementers and test doubles:** an `IAsyncCursorSource<T>` implementer declaring `IAsyncCursor<T>? ToCursor` gets CS8766 and `Task<IAsyncCursor<T>?> ToCursorAsync` gets CS8613; an `IAsyncCursor<T>` implementer declaring `IEnumerable<T>? Current` gets CS8766, and one declaring `IEnumerable<string?>` for `IAsyncCursor<string>` gets CS8613 (implement `IAsyncCursor<string?>` instead). Aware tests stubbing `Current` to return null (for example Moq `Returns((IEnumerable<T>)null)`) get CS8600/CS8625.
- **Change streams:** `change.FullDocument.X` warns CS8602 (also inside LINQ pipelines such as `Match(c => c.FullDocument["x"] == 1)`); the same for `DocumentKey`, `CollectionNamespace`, `UpdateDescription`, `ClusterTime` and the other nullable members. `Person p = change.FullDocument;` and `BsonDocument token = change.ResumeToken;` warn CS8600. Workarounds: a null check/`?.`, an explicit cast, or `!`. `ResumeToken` is never null for events delivered by `Watch` (a resume token is always present), so `change.ResumeToken!` is safe there; it is nullable because a hand-built `ChangeStreamDocument` or an `Aggregate` with a change-stream stage can lack one. The five `<T?>` serializers are `IBsonSerializer<X?>`: assigning one to a non-null `IBsonSerializer<ChangeStreamDocument<Person>>`/`IBsonSerializer<ChangeStreamUpdateDescription>` warns CS8619, and `serializer.Deserialize(ctx)` results are nullable (CS8602/CS8600). `BsonSerializer.RegisterSerializer<ChangeStreamDocument<T>>(ser)` with an explicit type argument warns CS8620 (the inferred form `RegisterSerializer(ser)` is clean).

### Notes for later sub-passes

- **`Optional<IFoo?>` (CS1503):** interface-typed settings parameters declared `Optional<IFoo?>` cannot use the implicit conversion from `IFoo`; only `Optional.Create(x)` works, and it always warns CS8620 with a non-null local. Affects `ClusterSettings` `Optional<IServerSelector>` pre/post server selector, `ConnectionSettings` `Optional<IAuthenticatorFactory>`, `AutoEncryptionOptions`/`ClientEncryptionOptions` `Optional<IMongoClient>`/`Optional<IKmsConnector>`. Decide deliberately and list in the release notes.
- **`AsyncCursor`/`ChangeStreamCursor` `Current` (Core/Operations):** when annotated, `_currentBatch`/`_current` become `?`, and the `Current` getter needs `// invariant: none (deliberate, unchanged): null before the first MoveNext and after MoveNext returned false; IAsyncCursor<T>.Current is defined only after MoveNext returned true` (or a NonNull accessor).
- **Linq:** `MongoQuery`, the only `IMongoQueryableForwarder<T>` implementer, must declare `Task<T?>` on `FirstOrDefaultAsync`/`SingleOrDefaultAsync` when annotated, or it gets CS8613/CS8766.
- **`ChannelPinningHelper`:** once `ICoreSession.CurrentTransaction` becomes `CoreTransaction?`, put `[NotNullWhen(true)]` on `IsChannelPinned` (truthful, and it removes warnings on `session.CurrentTransaction.PinnedServer`).
- **`ChangeStreamOptions`:** `ResumeAfter`, `StartAfter` and `StartAtOperationTime` (`BsonTimestamp`, `ChangeStreamOptions.cs:163`) should accept nullable so `options.ResumeAfter = change.ResumeToken` and `StartAtOperationTime = change.ClusterTime` stay warning-free.
- **`ChangeStreamHelper.cs:118` and `PipelineStageDefinitionBuilder.cs:349`** pass `ChangeStreamDocumentSerializer<T>` (an `IBsonSerializer<ChangeStreamDocument<T>?>`) where a non-null type argument is expected: CS8620/CS8619 once annotated. Fix with an explicit cast (probe: no warning) or a commented `!`, not by making `TResult` nullable.

### Pre-existing issues found (not fixed)

- `MongoCommandException.Result` can be null (`AsyncCursor.cs:582/595` build the exception through the 3-arg constructor, so `Result` is null; both are thrown from the kill-cursors checks and swallowed in the `Dispose` catch blocks; no live path found where one escapes). If one ever escaped, `Code` would throw `NullReferenceException` at `RetryabilityHelper.cs:195/228/287`, `MongoTelemetry.cs:211` (`cmd.Code`), the `ex.Code` checks in `DropIndexOperation.cs:221`, `DropCollectionOperation.cs:230` and `ListIndexesUsingCommandOperation.cs:191`, and `HelloHelper.cs:96/115`. `CommandWireProtocol.cs:464-466` dereferences `exception.Result` directly (exceptions that reach it always carry a result). Consumers of the other new nullable members that are safe: `CoreSession.cs:396` (transaction `WriteConcern`), `QueryHelper.cs:76` (`Hedge` is null-checked), `DefaultServer.cs:261` (`?.` on `MappedWriteConcernResultException`) and `ExceptionMapper`'s `LastErrorMessage` use.
- `BsonSerializer.Deserialize<ChangeStreamDocument<T>>` through the registry fails: `[BsonSerializer(typeof(ChangeStreamDocumentSerializer<>))]` reaches `Activator.CreateInstance` and the serializer has no parameterless constructor (the driver builds its serializers directly).
- `ChangeStreamSplitEvent`'s constructor reports `of` as the `ParamName` for an invalid `fragment`.
- `AsyncCursor.cs:582/595` create exceptions with a null `Result`; `MongoCursorNotFoundException` dereferences `connectionId` before the base guard runs, `MongoWriteConcernException` dereferences `writeConcernResult.Response` before its guard, and `MongoIncompatibleDriverException`/`MongoNodeIsRecoveringException` dereference their arguments unguarded (all `NullReferenceException`, unchanged and pinned).
- Unguarded-but-non-null inputs that fail with `NullReferenceException` rather than `ArgumentNullException`: the `FromBsonDocument` methods and `TagSet.ContainsAll(null)`.
