# Pass 2h, 2i and 3 decisions

Pass 2h: `Linq3Implementation/Ast` (178 files). Pass 2i: `Linq3Implementation/Translators` (235 files). Pass 3: `MongoDB.Shared`, `<Nullable>enable</Nullable>` in `src/Directory.Build.props`, and removal of the 1,895 `#nullable enable` directives, `check-nullable.sh`, its test and its CI job. No public signature changed, so there are no release notes.

**Proof.** 0 warnings on all four target frameworks. Every method body of `MongoDB.Driver` is identical in IL before and after (17,041 methods on net10.0, 17,133 on net472). Each `!` answers a compiler warning: 226 operators on 222 lines, 54 of those lines only on net6.0 and later. 1,155 contract tests and 5,864 LINQ tests pass on net10.0 (2 LINQ tests skipped). No new contract tests were added, because the types are internal and the project-wide setting now protects the shapes.

## Rulings

- **H1, `Ast` nodes.** An optional part is `?` on the field, constructor, property, `Update` and factory method. Guarded parameters stay non-null. Stages that no driver code creates (`$geoNear`, `$merge`, `$out`, `$setWindowFields`, `$accumulator`) follow what their `Render` tolerates.
- **H2, visitors.** `AstNodeVisitor.Visit`, `VisitAndConvert` and `AstNodeReplacer.Replace` use `[return: NotNullIfNotNull]`. This keeps every `Update` call free of `!`.
- **H3, pick expressions.** `As`, `Selector`, `SortBy` and `N` are `?`, because which ones are required depends on the operator. `Render` has `!` that name the `Ensure...IsValid` method.
- **I1, null constants.** `GetConstantValue<X?>` wherever the code tests for null or passes null on as a value (`Equals`, `Contains`, `Compare`, `Constant`, trim characters, result serializers, windows). Elsewhere it stays bare, as in G7.
- **I2, `Object` and `Expression`.** `!` at the definition, after the check that makes the member an instance member.
- **I3, `FirstOrDefault` and `SingleOrDefault` finalizers** keep `IExecutableQueryFinalizer<TOutput, TOutput>` and return `...OrDefault()!`. `TOutput?` would change the type argument of `ExecutableQuery` for every caller.
- **I4, `ExecutableQuery`.** Both `_collection` and `_database` are `?`; exactly one is set by each public constructor.
- **P1, `MongoDB.Shared`.** `Hasher.Hash(object?)`, `HashElements(IEnumerable<T>?)`, `GetHashCode<T>([DisallowNull] T)`; the comparers accept null for both arguments; `DictionaryComparer` has `where TKey : notnull`.
- **P2, the guard is gone.** The compiler enforces annotations now. The rule that a `!` needs an `// invariant:` comment is no longer checked by CI, only by review.

## Changed after the user's review (2027-01-02)

These replace the earlier decisions. No method body changed.

- **Rows 38 and 42, P4, M4:** `ReadConcern`, `ReadPreference` and `WriteConcern` on `MongoDatabaseSettings` and `MongoCollectionSettings` are non-null, with one `!` in each getter. The `!` at the places that read them are gone, and `GridFSBucket.GetReadConcern()` is non-null.
- **Row 63:** `ClientBulkWriteException.WriteConcernErrors` is non-null, with one `!` in the constructor. The constructor parameter stays `?`.
- **Row 218:** `DateTimeExtensions.Week(timezone)` takes a non-null `string`, and its XML doc no longer says "can be null".
