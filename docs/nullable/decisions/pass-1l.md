# Pass 1l decisions

Same rule as 1g-1k: a guard that throws means non-null; a body that tolerates or returns null means `?`; an unguarded input is non-null only when every in-repo product creator passes non-null and the member is semantically required. Caller-chosen generics (`TDocument`, `TProjection`, `TResult`, `TNewResult`, `TField`, `TItem`) stay bare, except the documented absent-value results (`*OrDefault`, and `FindOneAnd*` under P1). Decision rows 138-172.

**Parity is a build requirement.** Every public interface and its public abstract base or internal implementation carry identical annotations, since CS8764-CS8767 and CS8633 break the 0-warning build. Defaults were never added or removed: where the interface has `= null` and the base does not (`FindFluentBase.As`, and `AggregateFluentBase.As`/`OfType`/`Lookup(string…)`/`Unwind`), both sides get `?`. No flow attribute was added to a public interface or overridable member (only `T?` syntax), so net472 implementers have no polyfill gap in 1l.

**Plan or brief statements the code contradicted (code wins):**
- `IMongoCollection<TDocument>` declares 92 members (86 methods, 6 properties), not 94.
- `IAggregateFluentExtensions` declares 63 methods, not 64.
- `IMongoCollectionExtensions` declares 108 methods with 100 `= null` defaults. The grep counts of 109 and 101 also match the class line and an `== null`.
- The nested `MongoIndexManager` overrides 16 `options` parameters, not 20: it inherits the base's 4 `CreateOne(Async)` overloads with options.
- `IMongoClient` has 14 session parameters and no `AppendMetadata` member. `AppendMetadata` is a `MongoClient` method plus an `IMongoClientExtensions` extension.
- `MongoDatabase` has 12 settings reads, not "about 10".
- `TransactionExecutor.ShouldAbortTransaction` cannot carry `[NotNullWhen(true)]` (row 144).
- `ClientSessionHandle.StartTransaction(null)` forwards non-null effective options, not null.
- `Out("c", null)` renders `{ $out : { db, coll } }`.
- The aggregate fluent has no `ToString(ExpressionTranslationOptions)`.
- `OfTypeSerializer.SetDocumentId` keeps the Bson `object id`.
- `IBulkWriteModelRenderer` carries only whole models, so it gets the directive only.
- `db.RunCommand<BsonDocument>(maybeJson)` already warned CS8604 at base, through the 1k `Command<TResult>` conversion; it is not a 1l change.

**Provisional rulings.** The controller adopted these provisionally and the user may veto them; see the review list below.
- **P1:** `FindOneAndDelete`/`FindOneAndReplace`/`FindOneAndUpdate` return `TProjection?`/`Task<TProjection?>`, and `TDocument?`/`Task<TDocument?>` for the extension forms without a projection.
- **P2:** the 1k U1/U2 selector conventions carry forward.
- **P3:** null-tolerant non-defaulted parameters of the public interfaces become `?` (row 130).
- **P4:** for settings reads, the plan's private non-null accessors are rejected (they add methods and change IL). Instead there is a `!` only at a read the compiler flags.
- **P5:** public `IClientSessionHandle session` parameters stay non-null.

**Client plumbing and helpers (task 1; rows 138-141)**

- **`CompressorConfiguration.Properties`** (public, sealed) is a non-null `IDictionary<string, object>` with **non-null values** (row 138; user may veto). The only product creator, `ConnectionString`, adds the parsed zlib level as an `int`, and `CompressorSource.cs:83` unboxes `(int)Properties["Level"]`. The `object?` alternative would make every read CS8602 and would warn CS8620 at the annotated `ConnectionString.cs:1747`. `Equals(object?)`.
- **`ClusterKey`** (internal): exactly the 12 members that `MongoClientSettings.ToClusterKey` fills from nullable settings are `?`: `ApplicationName`, `ClusterConfigurator`, `Credential`, `CryptClientSettings`, `LibraryInfo`, `LoggingSettings`, `ReplicaSetName`, `ServerApi`, `Socks5ProxySettings`, `SrvAllowedHostsSuffix`, `SslSettings`, `TracingOptions`. `Compressors`, `Servers` and `SrvServiceName` are non-null.
- **`IInheritableMongoClientSettings`** (internal): `ReadEncoding`/`WriteEncoding` are `UTF8Encoding?`; the three concerns and `SerializationDomain` are non-null. This matches its only implementer, `MongoClientSettings`.
- `IClusterSource`, `ExtensionManager`, `IBulkWriteModelRenderer` and `AggregateHelper`: directive only. The optional parts of the models `IBulkWriteModelRenderer` carries are read by the Pass 2 `ClientBulkWriteOpsSectionFormatter`.
- **`BsonSerializerExtensions`** (internal):
  - `GetDocumentId`/`SetDocumentIdIfMissing` return `object?`.
  - `SetDocumentIdIfMissing(…, object? container, …)` (row 139): the client bulk write formatter passes `null`.
  - `document` stays a bare `TDocument`, so passing it to the Bson `object document` parameters takes 4 `document!` (row 140, `!` list below). `document!` does not narrow the parameter, so each later site needs its own.
- **`ChangeStreamHelper`** (row 141):
  - `ChangeStreamOptions? options` and `ExpressionTranslationOptions? translationOptions`: callers forward the public `options = null` unchanged, and `SetOperationOptions` does `options ??= new ChangeStreamOptions()`.
  - `readConcern`, `messageEncoderSettings` and `serializationDomain` are non-null. The Core operation guards the first two; every caller passes a non-null domain getter (row 103).
  - The `ChangeStreamDocumentSerializer<TDocument>` passed to `RenderArgs<ChangeStreamDocument<TDocument>>` gets the row 135 explicit cast with a comment (`ChangeStreamHelper.cs:122`; IL identical).

**Session handle, transactions and executors (task 2; rows 142-145; all internal, no public signature change)**

- **`ClientSessionHandle`:**
  - `ClusterTime` is `BsonDocument?`, and `OperationTime`/`SnapshotTime` are `BsonTimestamp?`; they forward the 1g core values.
  - `_serverSession` is `IServerSession?`: it is created lazily, and the getter narrows it.
  - `StartTransaction`/`WithTransaction(Async)` take `TransactionOptions? transactionOptions = null`.
  - The 4 explicit `IClientSessionInternal` implementations take `AbortTransactionOptions?`/`CommitTransactionOptions?` (row 145; the interface matches).
  - Non-null: `Client`, `Options`, `ServerSession`, `WrappedCoreSession`, `Fork()`, the constructor inputs and the fields. Every product creator passes non-null; the existing `_client?.Settings?`/`_options?.` are kept as unreachable tolerance.
- **`ServerSession.Id`** forwards the nullable 1g `ICoreServerSession.Id` into the non-null 1i `IServerSession.Id` through a real-invariant `!` (row 142).
- **`TransactionExecutor`:**
  - It takes `TransactionOptions? transactionOptions`.
  - Two real-invariant `CurrentTransaction!` sit right after `StartTransaction` (row 143).
  - The private `ShouldAbortTransaction(…, out AbortTransactionOptions? abortOptions)` has no `[NotNullWhen(true)]` (row 144). It also returns true with null options when no root-context timeout is configured.
- `IOperationExecutor`, `OperationExecutor`, `AbortTransactionOptions` and `CommitTransactionOptions`: directive only. Every facade caller passes a non-null read preference, and `StartImplicitSession()` is non-null.

**Find fluent and index manager (task 3; rows 146-150)**

- **`IFindFluent`, `FindFluentBase` and the internal `FindFluent` are identical, with 4 `?` parameters each:**
  - `Sort(SortDefinition<TDocument>? sort)` (P3, row 146): null clears the sort.
  - `Project<TNewProjection>(ProjectionDefinition<TDocument, TNewProjection>? projection)` (P3, row 147): `MongoCollectionImpl.cs:1058` substitutes `ClientSideDeserializationProjectionDefinition`, so `Project<T>(null)` behaves like `As<T>()`.
  - `As<TResult>(IBsonSerializer<TResult>? resultSerializer = null)` and `ToString(ExpressionTranslationOptions? translationOptions)`: both forced, by the interface default and by `FindFluent.ToString()` passing null.
  - `Filter` (guarded setter), `Options` and every return are non-null. The internal `FindFluent` takes `IClientSessionHandle? session` (P5 plumbing).
- **`IFindFluentExtensions`:**
  - U1 `Expression<Func<TDocument, object?>>` on the 4 `SortBy`/`SortByDescending`/`ThenBy`/`ThenByDescending` selectors. They wrap the untyped `ExpressionFieldDefinition<TDocument>`, so they need no `field!`.
  - `FirstOrDefault`/`SingleOrDefault` return `TProjection?`, and the async forms `Task<TProjection?>` (1e `*OrDefault`). `First`/`Single` stay bare.
  - `ThenBy`/`ThenByDescending` combine the nullable `find.Options.Sort` into the 1k non-null-element `Combine`, through two hybrid `!` (row 149).
- **`IMongoIndexManager` and `MongoIndexManagerBase` (identical):** all 20 `options` parameters are `?` (row 148). The 14 without a default are P3: the only product implementer forwards `null` from every shorter overload and reads `options?.`. Sessions, models, names and results are non-null.

**Aggregate fluent (task 4; rows 151-155)**

- **The fluent mirrors the 1k stage shapes (row 130).** `IAggregateFluent`, `AggregateFluentBase` and the internal `AggregateFluent` overrides are identical, with 30 `?` parameters each:
  - the options of `Bucket` x2, `BucketAuto` x2, `ChangeStream`, `Facet`, `GraphLookup`, `Lookup` x2, `Unwind` and `VectorSearch`;
  - `GraphLookup` `FieldDefinition<TAsElement, int>? depthField` and `Lookup` `BsonDocument? let`;
  - the two `Densify` `partitionByFields` shells;
  - `Search` `highlight`/`indexName`/`count`, `Search(searchDefinition, SearchOptions<TResult>? searchOptions)`, and `SearchMeta` `indexName`/`count`;
  - `UnionWith` `withPipeline`;
  - fluent-only: `As`/`OfType` `newResultSerializer`, `Merge(Async)` `mergeOptions` (coalesced) and `Out(Async)(…, TimeSeriesOptions? timeSeriesOptions, …)` x4 (P3; no default).

  The internal `AggregateFluent` takes `IClientSessionHandle? session` (P5 plumbing).
- **The `TAs` constraints mirror row 137 (row 152; user may veto with row 137).** All 8 fluent constraints read `where TAs : IEnumerable<TAsElement>?` (`IEnumerable<TFrom>?` for the two 7-type-parameter `GraphLookup` extensions): `IAggregateFluent.cs:206/255`, `AggregateFluentBase.cs:138/162`, `IAggregateFluentExtensions.cs:323/381/416/551`. The two `AggregateFluent` overrides inherit them.
- **There are six deliberate differences from the stage builder (row 153); they form the parity test's allow-list.**
  - `Merge(Async)` `mergeOptions` is `?` although the stage's is non-null: `AggregateFluent` coalesces `?? new MergeStageOptions<TOutput>()`.
  - The 4 extension `Search`/`SearchMeta` overloads take a non-null `returnScope` although the stage's is `?`. Guard wins: both `FieldDefinition` overloads call `Ensure.IsNotNull(returnScope)`, and the expression overloads build the guarded `ExpressionFieldDefinition`.
- **`IAggregateFluentExtensions` (63 methods):**
  - 34 parameter-level `?`: the stage `options`, the `Documents` serializers, `GraphLookup` `depthField`, `Lookup` `let` x2, `RankFusion`/`ScoreFusion` `weights`, `Search` `searchOptions` x2, `SearchMeta` `indexName`/`count` x2, and the 2 `Densify` shells.
  - 15 U1 `object?` selectors (13 direct plus 2 `Densify` shell elements).
  - 1 U2 selector, `Expression<Func<TResult, IEnumerable<TNewResult>?>> returnScope`, with a real-invariant `returnScope!` (row 154). The alternative `new ExpressionFieldDefinition<TResult, IEnumerable<TNewResult>?>(returnScope)` was rejected: it only moves the CS8620 to the typed `Search` stage call, whose `returnScope` parameter would have to accept a `?` type argument (another public signature change).
  - 4 `*OrDefault` results, `TResult?`/`Task<TResult?>` (row 155).
  - The `GeoNear` points (`GeoJsonPoint<TCoordinates> near`, `double[] near`) are non-null and their `options` are `?`.

**Collection contract (task 5; rows 156-161)**

- **`IMongoCollection<TDocument>` and the internal `MongoCollectionBase` are identical (92 members):**
  - All 78 `options` are `?`: 74 with `= null`, plus the 4 non-defaulted `DeleteMany`/`DeleteOne(Async)(filter, DeleteOptions? options, ct)` (P3, row 157).
  - The 12 `FindOneAnd*` results are `TProjection?`/`Task<TProjection?>` (P1, row 156). `FindAndModifyValueDeserializer` is `ElementDeserializer("value", deserializeNull: false)`, so `value: null` and a missing `value` both give `default`. `value: null` comes back when no document matched, or for `ReturnDocument.Before` on an upsert that inserted.
  - The 38 sessions (P5), the definitions, `requests`, the properties and every other result are non-null.
  - `document`, `replacement` and the `InsertMany` elements stay bare (row 161). The `Ensure.IsNotNull((object)document)` guards became `(object?)` casts, with the same IL.
- **Overrides need `where TProjection : default`.** C# requires it for `T?` on an unconstrained type parameter in an override (CS0453 + CS0508 otherwise). There are 12 in `FilteredMongoCollectionBase` and 12 in `MongoCollectionImpl`; the constraint emits no metadata. Static extension methods need none.
- **Filtered collections:**
  - `IFilteredMongoCollection.Filter` is non-null.
  - `FilteredMongoCollectionBase`'s private `CombineFilters` is `[return: NotNullIfNotNull("filter")] FilterDefinition<TDocument>? CombineFilters(FilterDefinition<TDocument>? filter)` (row 158), because `MapReduce` passes the nullable `MapReduceOptions.Filter`.
  - `OfTypeMongoCollection` passes the possibly-null discriminator to `BsonArray.Add` through a hybrid `discriminator!` (row 159).
  - `OfTypeSerializer` copies the Bson `IBsonIdProvider`/`IBsonDocumentSerializer` shapes exactly (row 160).

**Collection implementation (task 6; rows 162-165)**

- **The `MongoCollectionImpl` overrides are identical to `MongoCollectionBase`.** There are 54 overriding methods (50 `options` `?`, 12 `FindOneAnd*` `TProjection?` with `where TProjection : default`, 24 guarded non-null sessions) and 6 properties.
- **Private helpers are decided from their bodies (row 164):**
  - `X? options` where the body coalesces, tests or forwards null; non-null where every caller coalesces first.
  - `ReadPreference? explicitReadPreference`, `ExpressionTranslationOptions?` and `IBsonSerializer<TResult>? resultSerializer`.
  - `RenderArrayFilters` takes and returns a plain `?`.
- **The three non-`async` session overloads `FindOneAnd*Async(IClientSessionHandle, …)`** (`MongoCollectionImpl.cs:414/446/489`) return the helper's `Task<TProjection?>` with no `!` since Pass 2e (E4): `FindAndModifyOperationBase<TResult>` returns `TResult?`, so the nested conversion that needed the real-invariant `ExecuteWriteOperationAsync(…)!` (row 163) no longer warns, and the 3 `!` were removed (IL-identical). The sync twins (`:399/430/468`) never needed one.
- **The nested `MongoIndexManager`** overrides 16 `X? options`.
- **The nested `MongoSearchIndexManager`** (row 165) implements the still-oblivious 1m `IMongoSearchIndexManager`:
  - `CreateOne(Async)(BsonDocument definition, string? name = null)`: null is the server's default name.
  - `List(Async)(string? indexName, AggregateOptions? aggregateOptions = null)`: the implementation has no default on `indexName`; a null name is omitted from `$listSearchIndexes` (P3).
  - `DropOne(Async)`/`Update(Async)` are non-null: the Core operation constructors guard.

**Collection extensions (task 7; rows 166-168)**

- **`IMongoCollectionExtensions` (108 methods):**
  - 104 options parameters are `?`: 98 `options = null`, 2 `aggregateOptions = null`, and the 4 non-defaulted `DeleteMany`/`DeleteOne(Async)(collection, Expression filter, DeleteOptions? options, ct)` (P3, row 168).
  - 36 `FindOneAnd*` results are `TDocument?`/`TProjection?` and `Task<…?>` (P1, row 166). Static methods need no `where T : default`.
  - 8 U2 `DistinctMany(Async)` selectors are `Expression<Func<TDocument, IEnumerable<TItem>?>>`, with 8 real-invariant `field!` (row 167). Their 4 `FieldDefinition<TDocument, IEnumerable<TItem>>` twins keep the non-null type argument (row 115).
  - The 52 public sessions (P5), 108 receivers and 100 `filter` parameters are non-null, and the 16 `replacement` parameters stay bare.
  - The private `FindHelper`/`AsQueryableHelper` take `IClientSessionHandle?`, because the session-less overloads pass null.
  - 100 of the 108 forward to a same-name `IMongoCollection` member with identical annotations. The other 8 (`Aggregate` x2, `Find` x4, `AsQueryable` x2) build a fluent or a queryable and return non-null.

**Database and client facades (task 8; rows 169-172)**

- **`IMongoDatabase` and the internal `MongoDatabase` are identical (51 members), with 41 `?` positions:**
  - 36 `options`, including the 4 non-defaulted `DropCollection(Async)` ones (P3, row 170);
  - 4 `RunCommand(Async)` `ReadPreference? readPreference = null`;
  - `GetCollection(name, MongoCollectionSettings? settings = null)`.

  The 22 sessions, the names, `pipeline`, `command`, the `With*` arguments and the results are non-null; `RunCommand` returns a bare `TResult`. The private helpers are decided from their bodies, including the 1j `CreateCollectionHelper(Async)`/`CreateCreateCollectionOperation` `CreateCollectionOptions<TDocument>? options`. The `CreateCollection(Async)` reflection path needs 5 real-invariant `!` on net6.0+ (row 171).
- **`IMongoClient` and the public sealed `MongoClient` are identical (36 members), with 19 `?` positions:**
  - 18 `options`, including the 8 non-defaulted `ListDatabaseNames(Async)`/`ListDatabases(Async)` ones (P3, row 170);
  - `GetDatabase(name, MongoDatabaseSettings? settings = null)`.

  The 14 sessions, `name`, `models`, `pipeline`, the `With*` arguments and the results are non-null (`StartSession(Async)` returns a non-null handle). The constructors and `AppendMetadata(LibraryInfo)` are non-null (row 172). The internal `LibMongoCryptController` and `_libMongoCryptController` are `IAutoEncryptionLibMongoCryptController?` (created only with `AutoEncryptionOptions`), and `_logger` is `?`.
- `IMongoDatabaseExtensions` has 8 `options` `?` and a private `AsQueryableHelper(…, IClientSessionHandle? session, …)`. `IMongoClientExtensions` has 4 `Watch(Async)` `options` `?`. Their receivers, sessions and `libraryInfo` are non-null.

**Settings reads (P4; rows 162/169).** The database and collection settings concerns are the 1i `[DisallowNull] X?` (rows 38/42). `MongoCollectionImpl` has 22 product reads and `MongoDatabase` 12.
- **Only one read in each class reaches a non-null parameter**: the task 1 `ChangeStreamHelper` `readConcern`. So each class has exactly one `!`:
  - `MongoCollectionImpl.cs:855` is hybrid. `MongoCollectionSettings.Clone` is `public virtual`, so a subclass whose `Clone` drops values makes `With*` build a collection with a null `ReadConcern`; `Watch` then throws `ArgumentNullException("value")` as before (pinned). The `_settings.WriteConcern` read at `:793` (into a `var`, no `!` needed) has the same exposure and carries a one-line note.
  - `MongoDatabase.cs:766` is a real invariant. `MongoDatabaseSettings` has no virtual members, so every `_settings` is a plain clone with the defaults applied through guarded setters.
- **The other reads get no `!`.** They flow into oblivious Core operation properties or into the 1i `GetEffectiveReadPreference(ReadPreference?)` and do not warn, so a `!` there would fail the necessity-by-removal rule. No accessors were added, so the IL is unchanged. **Pass 2e update:** the Core operation properties are annotated now (E1). Most are `T?`, so those reads stay clean, and the guarded non-null ones took 12 `!` in these two classes (`MongoCollectionImpl` 10 hybrid, `MongoDatabase` 2 real; see the Pass 2e decisions).
- **Pass 2 cost.** When the Core operation `ReadConcern`/`ReadPreference`/`WriteConcern` properties are annotated non-null, these sites warn CS8601:
  - At most 19 in `MongoCollectionImpl`: 18 direct assignments, plus `WriteConcern = effectiveWriteConcern` at `:840`. The `:793` read goes into that `var` local, and the two `:1221/1231` reads go into the nullable `GetEffectiveReadPreference` parameter, which never warns. The task 6 count of "21" was an overcount.
  - 9 in `MongoDatabase`: `:549/570/601/602/604/654/676/689/738`.
  - **DONE in Pass 2e (E1):** the Core properties are `T?` where their setters tolerate null (about 116 consumer sites clear with no edit), and the guarded ones took the 12 `!` above (`MongoCollectionImpl` 10, `MongoDatabase` 2).

**For the user's end-of-pass review (may veto; decision rows):**

- **P1, `FindOneAnd*` results `TProjection?`/`Task<TProjection?>` (rows 156/163/166).** It covers the 12 `IMongoCollection` members, their 12 `MongoCollectionBase` virtuals, the 12 `FilteredMongoCollectionBase` and 12 `MongoCollectionImpl` overrides, and the 36 `IMongoCollectionExtensions` methods.
  - Gain: null is the normal "no document matched" result (and the `ReturnDocument.Before` result of an upsert that inserted). Aware callers now get CS8602 at the dereference that would throw `NullReferenceException`, the same reasoning as the 1e `*OrDefault`.
  - Cost: the everyday `c.FindOneAndUpdate(f, u).Name` warns (see the release notes). Old-shape implementers of `IMongoCollection<T>` get CS8613/CS8616 on the 6 async members. A C# 8 project (typical for nullable-enabled net472) cannot fix those, because `Task<TProjection?>` needs C# 9 (CS8627).
  - **Revert recipe (signature-only, IL unchanged):**
    - Change all 84 declarations back to bare `TProjection`/`Task<TProjection>` (and `TDocument`/`Task<TDocument>` in the extensions): 12 interface + 12 base + 24 overrides + 36 extensions.
    - Remove the 24 `where TProjection : default` (12 in `FilteredMongoCollectionBase`, 12 in `MongoCollectionImpl`), which exist only because of the `?`.
    - Since Pass 2e (E4) the 3 `ExecuteWriteOperationAsync(…)!` at `MongoCollectionImpl.cs:414/446/489` no longer exist, so reverting P1 must now cover both twins: restore the 3 async `!` (CS8619) and add 3 sync `!` at `:399/430/468` (CS8603, inferred from the shape, not probed), 6 `!` in all, or revert E4 together with P1 (see the Pass 2e veto list).
    - Flip the `FindOneAndResultFlag` expectations from 2 to 1 in `NullableRootFacadesContractTests.cs`.
    - Revert all layers together: a bare interface with `?` extensions, or the reverse, warns CS8603/CS8619 at every forward.
- **P2, the 1k U1/U2 selectors carried forward (rows 150/154/155/167).**
  - U1: `object?` on 19 selectors, 15 in `IAggregateFluentExtensions` (including the 2 `Densify` shell elements) and 4 in `IFindFluentExtensions`.
  - U2: nullable `IEnumerable` results on 9 selectors: the 8 `IMongoCollectionExtensions.DistinctMany(Async)` `IEnumerable<TItem>?` and the `IAggregateFluentExtensions.Search` `returnScope` `IEnumerable<TNewResult>?`.
  - The 8 `field!` (`IMongoCollectionExtensions.cs:750/802/831/889/915/967/996/1054`) and the 1 `returnScope!` (`IAggregateFluentExtensions.cs:804`) exist only because of U2.
  - **Revert recipe:** revert together with the 1k U1/U2 packet; do not mix shapes.
    - Change `object?>>` back to `object>>` in the two fluent extension files.
    - Change the 9 U2 selectors back to `IEnumerable<…>>` and remove the 9 `!`.
    - Flip the selector counts and states in `IFindFluentExtensions_annotations`, `IAggregateFluentExtensions_annotations` and `IMongoCollectionExtensions_annotations`.
- **P3, null-tolerant non-defaulted parameters of the public interfaces made `?` (rows 130/146/147/148/151/157/168/170).** Each body forwards, coalesces or tests the null (pinned).
  - `IFindFluent`/`FindFluentBase`: `Sort` and `Project` (2 per type; rows 146/147).
  - `IMongoIndexManager`/`MongoIndexManagerBase`: the 14 `options` without a default (row 148).
  - `IAggregateFluent`/`AggregateFluentBase`: `Out(Async)` `timeSeriesOptions` x4, `Search` `searchOptions`, `Lookup` `let` and `GraphLookup` `depthField` (7 per type; row 151).
  - `IMongoCollection`/`MongoCollectionBase`: `DeleteMany`/`DeleteOne(Async)` `options` x4 (row 157), and the same 4 in `IMongoCollectionExtensions` (row 168).
  - `IMongoDatabase.DropCollection(Async)` x4 and `IMongoClient.ListDatabaseNames(Async)`/`ListDatabases(Async)` x8 (row 170).

  It is a loosening only for callers. Old-shape implementers get CS8767/CS8769 and overriders CS8765 (see the release notes). **Revert recipe:** drop the `?` on the listed positions of the interface, the base or implementation and the overrides together (CS8765-CS8767 otherwise), and remove the names from the allow-lists of the matching sweeps. The defaulted siblings stay `?`, forced by their `= null`.
- **P4, settings reads (rows 162/169; collapses with the 1i rows 38/42).** There are no private non-null accessors (the plan's shape, rejected because it adds methods and changes IL). Instead each class has one `!` where a read reaches a non-null parameter: `MongoCollectionImpl.cs:855` (hybrid) and `MongoDatabase.cs:766` (real). If rows 38/42 are vetoed (non-null getters), both `!` go away. If the user prefers the accessors, add one private accessor per member per class and route the reads through it (an IL change).
- **P5, public `IClientSessionHandle session` parameters stay non-null.** These are the 38 in `IMongoCollection`, 52 in `IMongoCollectionExtensions`, 22 in `IMongoDatabase`, 14 in `IMongoClient`, 4 in `IMongoDatabaseExtensions` and 2 in `IMongoClientExtensions`, plus the `IMongoIndexManager` session overloads. Every one is guarded or forwards to a guarded parameter, and session-less overloads exist. `IClientSessionHandle?` appears only on internal plumbing that receives the implicit-session null (`FindFluent`, `AggregateFluent`, the extension helpers). The `?` alternative would hide the `ArgumentNullException`.
- **Row 138, `CompressorConfiguration.Properties` values non-null.** Cost: CS8625/CS8601/CS8604/CS8619/CS8620 for aware callers that store or copy nullable values (see the release notes). The `object?` alternative would make every read CS8602.
- **Row 140, the 4 `document!` in `BsonSerializerExtensions`.** The veto is about the comment forms: 2 pass-through at `:27/42` and 2 hybrid at `:46/47`. The type is internal, so consumers see no effect.
- **Row 142, `ServerSession.Id!` (real invariant).** Veto it together with the 1i `IServerSession.Id` non-null call. `ClientSessionHandle` and `ServerSession` are both `internal sealed`, so a null `Id` is reachable only from `InternalsVisibleTo` test assemblies (`NoCoreSession.NewHandle()`), never from product code. A future product path that wraps `NoCoreSession` in a `ClientSessionHandle` would return null unflagged.
- **Rows 146/147, `IFindFluent.Sort(SortDefinition<TDocument>? sort)` and `Project<TNewProjection>(ProjectionDefinition<…>? projection)`.** These are the P3 calls most visible to users. `As`/`ToString` are forced by the interface default and by the implementation's own null argument.
- **Row 152, the 8 fluent `TAs` constraints relaxed to `IEnumerable<…>?`.** All-or-nothing with the 1k row 137. Reverting brings back CS8631 (plus CS8621 on the inferred form) for a nullable as member, and `AggregateFluentBase` must still match `IAggregateFluent` (CS8633).

**`!` list (29 operators on 29 lines).** Each was verified by a build with it removed, on all four TFMs unless noted, and each has a same-line comment.

- **Real invariants:**
  - `ServerSession.cs:40` `_coreServerSession.Id!` (row 142; CS8603). The only creator, `ClientSessionHandle.ServerSession`, wraps a pooled `CoreServerSession` on every product path, and that class generates its Id in its constructor. Both types are `internal sealed`; only `InternalsVisibleTo` test code can wrap a `NoCoreSession` (null `Id`).
  - `TransactionExecutor.cs:49/95` `CurrentTransaction!` (row 143; CS8602). `StartTransaction` has just returned without throwing, and `CoreSession` either assigns a new `CoreTransaction` or throws.
  - `IAggregateFluentExtensions.cs:804` `returnScope!` and `IMongoCollectionExtensions.cs:750/802/831/889/915/967/996/1054` `field!` x8 (rows 154/167; CS8620). Annotations are erased at runtime, so the field renders the same path and value serializer; `returnScope!` suppresses only the type-argument variance mismatch (`Expression<Func<…, IEnumerable<T>?>>` against the invariant `ExpressionFieldDefinition<…, IEnumerable<T>>`, no alternative; `returnScope` itself is non-null). The wording is not row 115's "only the path is rendered", because the `$search` stage reads the value serializer and `CreateDistinctManyOperation` reads the item serializer.
  - (Removed in Pass 2e, E4.) `MongoCollectionImpl.cs:414/446/489` no longer carry the `ExecuteWriteOperationAsync(…)!` of row 163: `FindAndModifyOperationBase<TResult>` returns `TResult?`, so the `Task<TProjection>` to `Task<TProjection?>` conversion no longer warns.
  - `MongoDatabase.cs:766` `_settings.ReadConcern!` (row 169; CS8604).
  - `MongoDatabase.cs:181/218` `GetMethod(…)!`, `:223` `Invoke(…)!` and `:190/227` `InnerException!` (row 171; the async twin also catches a `TargetInvocationException` the awaited Task faults with, and `InnerException` is null only for a hand-built `new TargetInvocationException(null)`, as before). These warn on net6.0+ only, where the BCL reflection API is annotated: CS8602, CS8600 + CS8602, and CS8597.
- **Hybrid invariant/exception:**
  - `BsonSerializerExtensions.cs:46/47` `document!` (row 140; CS8604). They are reached only after `GetDocumentId` returned true, and the in-repo id providers throw for a null document first. Exception: a third-party `IBsonIdProvider` that returns true for null passes it on as before.
  - `IFindFluentExtensions.cs:117/137` `find.Options.Sort!` (row 149; CS8604). An ordered find comes from `SortBy`/`SortByDescending`, which store a non-null sort. Exception: a sort cleared afterwards, or an ordered find that never had one (`FindFluentBase` implements `IOrderedFindFluent` directly, so a cast of an unsorted `collection.Find(f)` or a `FindFluentBase`-typed reference qualifies), still combines null and throws `NullReferenceException` at render (pinned).
  - `OfTypeMongoCollection.cs:84` `discriminator!` (row 159; CS8604). Class maps give a discriminator for a derived or required type. Exception: `OfType<TRoot>()` without one, or a custom convention, passes null, and `BsonArray.Add` throws `ArgumentNullException` as before (pinned).
  - `MongoCollectionImpl.cs:855` `_settings.ReadConcern!` (row 162; CS8604; see P4 above).
- **Pass-through "none (deliberate, unchanged)":** `BsonSerializerExtensions.cs:27/42` `GetDocumentId(document!, …)` (row 140; CS8604). `TDocument` is caller-chosen. `:42` (`SetDocumentIdIfMissing`) is reached with a null document by `BulkWrite`, `InsertMany` and the client bulk write (`ClientBulkWriteOpsSectionFormatter.cs:152`, `BulkWriteInsertOneModel`; `InsertOne` guards), and `BsonDocumentSerializer` throws `NullReferenceException` as before (pinned). `:27` (`GetDocumentId`) is reached only from `InsertOneResult.FromBulkWriteResult` (after `InsertOne`'s guard) and `InsertManyResult`, where a null element already failed at `:42` unless a third-party id provider tolerates null.

**Behavior-identical rewrites and IL.** Beyond `?` and `!`, the only source changes are IL-neutral:
- 6 `Ensure.IsNotNull((object)x)` casts became `(object?)` (rows 161/164);
- a few locals became nullable (`object? id`, `IIdGenerator? idGenerator`, `BsonSerializationInfo?`, `BulkWriteOptions?`, `CommitTransactionOptions?`);
- the `ChangeStreamHelper.cs:122` cast;
- the 24 `where TProjection : default` constraints, which emit no metadata.

The task reviews compared the whole Driver IL against each task's base (net10.0 and net472, nullable metadata stripped): no method body or signature changed, and the only additions are the three internal flow attributes listed in the status. No `Count<TInput>()`-style cached-delegate artifact appeared. The remaining raw differences are metadata layout: empty `.param`/`.interfaceimpl` headers left by the stripped attributes, and moved `<PrivateImplementationDetails>` RVA labels.
