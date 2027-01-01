# Nullable Reference Types — Pass 2g (Linq3 `Misc`, `Reflection`, `Serializers`, `SerializerFinders`, root files) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add `#nullable enable` to the **123** still-oblivious `.cs` files of `src/MongoDB.Driver/Linq/Linq3Implementation` outside `Ast/` and `Translators/`, and annotate them. The roadmap (`docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2-roadmap.md`, row 2g) said about 120. The survey at `68b237cc3f` (guard 1,359; `comm` of `find` vs `grep -rl '^#nullable enable'`, run under `bash -c`) finds **536** unannotated `.cs` files under `Linq3Implementation`, none annotated, so **123 files, 16,573 lines** are in scope: `Misc` 29, `Reflection` 41, `SerializerFinders` 18, `Serializers` 30, `ExtensionMethods` 1 and the 4 root files `GroupingWithOutputExpressionStageDefinitions.cs`, `MongoQuery.cs`, `MongoQueryProvider.cs`, `ReflectionHelper.cs`. `Ast/` (178) and `Translators/` (235) are **out of scope** (2h, 2i) but are the main **consumers** of the 2g types; every ruling below was decided from their real call sites (two read-only consumer surveys, summarized in "Shapes 2h/2i will meet"). **Every one of the 123 files declares only internal (or private nested) types**: the strict public/protected type regex finds nothing (the only nested public type in `Linq3Implementation`, `AstGroupingPipelineOptimizer.UnableToRemoveReferenceToElementsException`, is in `Ast/`, 2h). So 2g changes no public signature, there is no release-note list, and the `api-stability-reviewer` only confirms that the public surface of `MongoDB.Driver.dll` is unchanged. The guard goes from **1,359 to 1,482** (the directive-only probe copy shows exactly 1,482). Afterwards the only unannotated `src/MongoDB.Driver` files are the 413 in `Linq3Implementation/Ast` and `Translators` (2h, 2i) and `Properties/AssemblyInfo.cs` (Pass 3).

**Architecture:** The same per-file opt-in as Passes 0–2f, inside `MongoDB.Driver.csproj`:
- four TFMs, `TreatWarningsAsErrors` and `LangVersion 14`;
- `src/MongoDB.Shared/NullableAttributes.cs` is visible through `InternalsVisibleTo` from `MongoDB.Bson`, so internal and private members may carry flow attributes on net472 (including `[NotNullIfNotNull]` on the `ExpressionVisitor.Visit` overrides, G3).

**LINQ translation output must be byte-identical.** This pass touches the reflection constants the translators dispatch on, the serializers that materialize projection results, the serializer finder that decides them, the partial evaluator and the query provider. The rule "annotation-only, IL identical except documented artifacts" is restated as a hard requirement that **every reviewer confirms explicitly** (task reviewers, `linq-reviewer` in every task, the final reviews):
- **dispatch identity:** every `MethodInfo`/`ConstructorInfo`/`PropertyInfo` constant is the same object (translators compare by reference, `Linq/AGENTS.md` "Reference-equality on `MethodInfo`"); a lambda passed to `ReflectionInfo.Method/Constructor/Property` may change only parameter-type **annotations** (`object` → `object?`) and take a `!` (G15); expression trees do not encode nullability, so the captured member and the IL are unchanged;
- **TFM-conditional members:** the `#if NET6_0_OR_GREATER`/`FirstOrDefault`/`SingleOrDefault` lookups that are null on some target frameworks (G1) keep their exact runtime values on every TFM; `MethodInfoSet.Create` keeps filtering nulls;
- **rendered pipelines:** constant quoting (`AstConstantExpression.Render`, `$literal`), field-name validation (`AstFieldName.IsSafe`) and `ProjectionHelper.QuoteIfNecessary` are untouched (`Linq/AGENTS.md` pitfalls); `ClientSideProjectionHelper`/`ProjectionHelper` produce the same stages;
- **partial evaluation:** `PartialEvaluator`, `LinqExpressionPreprocessor`, `ClrCompatExpressionRewriter` and `ExpressionExtensions.CompileForOneShotEvaluation` (the CSHARP-6093 interpreter path and its `Switch.MongoDB.Driver.DisableLinqInterpretedEvaluation` switch) are IL-identical;
- **serialization:** every serializer reads and writes the same BSON (BSON null handling, the `{ }`-to-`default` read of `WrappedValueSerializer` that `MaxAsync`/`MinAsync` rely on, 1n row 227), and every `Create(...)` factory builds the same closed type.

Nullable annotations add only `NullableAttribute`/`NullableContextAttribute` metadata (and flow attributes and `notnull` constraint metadata); the IL comparison proves it per task.

**Five annotation tasks, dependency-ordered** (leaf helpers first, then the reflection constants, then the serialization helpers, the serializers and the finder that consumes them all):
1. the `Misc` type, method and expression helpers (`TypeExtensions`, `MethodInfoExtensions`, the visitors and `PartialEvaluator`), `ExtensionMethods/ExpressionExtensions` and `ReflectionHelper`, plus the contract-test file (20 files);
2. the reflection infrastructure (`ReflectionInfo`, `MethodInfoSet`) and the framework method families (`StringMethod`, `MathMethod`, `MemoryExtensionsMethod`, `RegexMethod`, the `Dictionary*`/`List*`/`HashSet*`/`Tuple*`/`DateTime*`/`Bson*` families; 30 files);
3. the LINQ and driver method families (`EnumerableMethod`, `QueryableMethod`, `EnumerableOrQueryableMethod`, `MongoQueryableMethod`, `MongoEnumerableMethod`, `WindowMethod`, `MqlMethod`, …) and the serialization, projection and symbol helpers of `Misc` (`SerializationHelper`, `DocumentSerializerHelper`, `MemberSerializationInfo`, `IBsonSerializerExtensions`, `SymbolTable`, …; 22 files) — **the 5 annotated consumer sites of `SerializationHelper.SerializeValue` land here**;
4. the 30 `Serializers` (30 files);
5. the 18 `SerializerFinders` and the root files `MongoQuery`, `MongoQueryProvider`, `GroupingWithOutputExpressionStageDefinitions` (21 files) — **the 4 annotated consumer sites in `LinqProviderAdapter` and `PipelineStageDefinitionBuilder` land here**.

Each annotation task is one commit that builds all four TFMs with zero warnings and runs the contract tests on net6.0/net8.0/net10.0. After the five annotation tasks come:
- the final reviews;
- a **code fix wave placeholder (Task 6), only if the final reviews find something that needs a code change; it may be skipped**;
- the docs (Task 7, with the final-review triage list);
- a docs check;
- a docs-only fold into the docs commit with `--amend`.

**Spec / roadmap / templates:**
- Spec: `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`.
- Roadmap: the Pass 2 roadmap above (row 2g; "each sub-pass: survey → plan → per-task implementer + reviewers → docs task → final reviews → ONE fix wave").
- Templates: the 2f plan `docs/superpowers/plans/2026-12-27-nullable-reference-types-pass2f-driver-authentication.md` and the 2e plan `docs/superpowers/plans/2026-12-26-nullable-reference-types-pass2e-driver-operations.md`.
- Predecessors: Pass 0, 1a–1p, 2a–2f (branch `CSHARP-0000`, HEAD `68b237cc3f`, 1,359 annotated). Tasks never push.

**Read first:**
- `.superpowers/HANDOFF-nullable-reference-types.md` §5–7 (process, rules, gotchas) and §15–20 (state after 2a–2f; §20 is the 2f end state).
- `src/MongoDB.Driver/AGENTS.md` "Nullable annotations", especially:
  - the general rules: row 54 (net472 `string.IsNullOrEmpty` does not narrow), row 67, row 70 (caller-chosen generic serializers stay bare), row 80 (unguarded-but-required), 1l P3 (non-defaulted parameters whose bodies accept null → `?`), 1l P4 (no private non-null accessors; a `!` only where the compiler flags a read), row 160 (implementers copy interface shapes);
  - **Pass 1n decisions** (the public `LinqProviderAdapter`, `IMongoQueryProviderInternal` and `MongoQueryable` shapes the root files must match; N3 and row 227 on `WrappedValueSerializer` returning `default`; N5 `GetClient`);
  - **Pass 1k row 99** (the `ElementName!` hybrid wording), **row 100** (the internal `FieldValueSerializerHelper.IEnumerableSerializer<TItem> : SerializerBase<IEnumerable<TItem>?>` precedent), **rows 135/141/209** (explicit nullability-only casts at a stage boundary);
  - **Pass 2e E2/E14 and T6 R1** (caller-chosen `TResult` stays bare; `ElementDeserializer.cs:49` pass-through `default(TValue)!`; the bare private request serializers);
  - the 2c/2d/2e/2f **Lessons** paragraphs and complete IL artifact lists;
  - "Notes for later sub-passes": the 1e Linq note, the "Pass 1j, 1n and Linq3" note, the "Pass 1k, 1n and Pass 2 (Linq3)" note, the "Pass 1n, Pass 2 (`Linq3Implementation`, the root Linq3-only file)" note, the 2a "2g, the Linq3 projector lambda" note and the 2e/2f "adds no shape" notes (every item is placed below).
- `src/MongoDB.Bson/AGENTS.md` "Nullable annotations" lines 42-48: the serializer conventions (`<X?>` for fixed types that map BSON null; caller-chosen generics bare; pass-through `!` in bases; `where TKey : notnull`; `BsonSerializationInfo.ElementName` is `string?`; `IBsonSerializer` untyped members take/return `object?`; `EnumerableSerializerBase.AddItem(object accumulator, object? item)`).
- `src/MongoDB.Driver/Linq/AGENTS.md` (pipeline, directories, pitfalls: closure capture, reference-equality dispatch, constant quoting, field-name validation).
- `.superpowers/DECISIONS-nullable-reference-types.md`: append a row for every difficult nullable-or-not call; **new rows start at 471**.
- The shared guides `.superpowers/sdd/driver-implementer-guide.md` and `driver-reviewer-guide.md`. Their "`Ensure.*` is oblivious" line is stale: `Ensure` has been annotated since 1f and narrows, also on net472.
- The 2f ledger `.superpowers/sdd/2026-12-27-nullable-reference-types-pass2f-driver-authentication/progress.md` and `final-review.md` (IL normalizer, complete artifact list format, `AssertAsyncTwinParity`, `AssertInterfaceParityWithNarrowedResults`, `InterfaceImplNullableFlag`).

## Global Constraints

As in the 2f plan, for `MongoDB.Driver`:
- **Builds and format:** four TFMs (`net472`, `net6.0`, `net8.0`, `net10.0`), `TreatWarningsAsErrors`, and zero warnings for both `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` and `caffeinate -ims dotnet build CSharpDriver.sln`. `dotnet format CSharpDriver.sln --verify-no-changes` must be clean: check the real exit code and never pipe it through `tail`.
- **A concurrent run may own the repo's `bin/obj`.** At plan time a server test run was using the repo's build output. Before building in the repo, check that no other run is active; if one is, build and test in a `git archive` copy under `/private/tmp/nrt-scratch/2g-t<N>/` and only commit from the repo.
- **Bytes:** all 123 files are BOM-less, with LF endings, a final newline, the standard `/* Copyright 2010-present MongoDB Inc.` banner and a blank line after it (surveyed: `lines.txt`). Some files use file-scoped namespaces (`Reflection/MethodInfoSet.cs`, the `SerializerFinders` partials, several `Serializers`); `enable-nullable.py` handles both (all 123 enabled cleanly in the probe). Check per file with `.superpowers/scratch/verify-bytes.sh`, including every annotated consumer touched (none expected).
- **Git:** stay on `CSHARP-0000`; commit subjects `CSHARP-0000: ...`; nothing under `docs/superpowers/` or `.superpowers/` is committed; no worktrees.
  - **Only the task implementer runs mutating git commands, and only its own final `git add <files>` and `git commit`** (and `--amend` in a fix round while the commit is the HEAD and unpushed). Reviewers, probes and every concurrently running agent never run `checkout`, `switch`, `reset`, `stash`, `commit`, `rebase`, `clean`, `restore`, `worktree` or `branch -f`.
  - **Nobody creates files in the repo root** (or anywhere in the repo outside the task's files, the contract-test file and `.superpowers/`). Use `/private/tmp/nrt-scratch/<task>/` or `.superpowers/scratch/<tag>/`.

**Annotation-only.** No runtime change except documented IL-identical rewrites. Never:
- add null checks, throws, guards or `??`, or remove a defensive `?.`/`== null` (for example `MongoQueryProvider.Client => (_database ?? _collection?.Database)?.Client`, `SerializerMap.IsKnown`'s `node != null &&`, `IEnumerableSerializerBase.Serialize`'s `value == null`, `SerializationHelper.SerializeValue`'s `value == null` branch);
- add or remove parameter defaults, or rename parameters or fields (**`MongoQueryProviderTests.cs:82-89` reads `_collection`, `_options` and `_session` by reflection**; `TypeExtensions.TryGetGenericInterface`'s misspelled `genericInterfaceDefintion` stays);
- delete dead code (`UpcastingSerializer` has no product creator, `ReflectionHelper.GetCollectionElementType` and `ReflectionInfo.IndexerSet` have no caller): annotate it truthfully and record it (G22);
- change a lambda passed to `ReflectionInfo.Method/Constructor/Property/IndexerGet/IndexerSet` beyond parameter-type annotations and a `!` (G15);
- touch `CompileForOneShotEvaluation`, the `#if NET472`/`#if NET6_0_OR_GREATER` branches (`ExpressionExtensions.cs:50-59`, `StringMethod.cs:143-155/197-214`, `EnumerableMethod.cs:365-367`, `MathMethod.cs:69-73`, `QueryableMethod.cs:264-266`, `KeyValuePairMethod.cs:19-36`, `SerializerFinderVisitMethodCall.cs:191-193/614-637`) or the two `CancellationToken.None` uses in `MongoQuery.Execute()`/`ExecuteAsync()` (pre-existing, not part of this pass).

**`!` rules.** Every `!` carries a same-line `// invariant:` comment that is true on every path, using the hybrid `invariant …; exception …` and pass-through `none (deliberate, unchanged)` forms per `src/MongoDB.Driver/AGENTS.md`. It is verified by removal on all four TFMs, and the report records which TFMs it serves.
- **Prefer no pragma.** 2b and 2c each added a nullable pragma and the user flagged them. A new one needs a Ruling with the probed `!`-count alternative. None is expected in 2g.
- **Parenthesize a `!` meant for a whole null-conditional chain:** `a?.B!` applies the `!` to `B`; write `(a?.B)!` (IL-identical).
- **No `null!`/`default!` to silence CS8618** (`MemberSerializationInfo` uses `T?` fields with a real `!` in the getter, G9). `default!` **as a returned value** of a bare generic is the documented pass-through (G5, G7; Bson AGENTS line 44, 2e `ElementDeserializer.cs:49`).

**TFM differences** (directive-only probe):
- **net6.0+ only (163 of 322 directive-only sites):** the BCL reflection and expression-tree annotations that net472 lacks: `MemberInfo.DeclaringType`, `Type.GetElementType()`, `Type.GetMethod/GetProperty/GetConstructor`, `PropertyInfo.GetGetMethod/GetSetMethod`, `NewExpression.Constructor`, `IndexExpression.Indexer`, `MethodCallExpression.Object`, `MemberExpression.Expression`, `ConstantExpression.Value`, `ParameterInfo.Name`, `MethodBase.Invoke`, `Delegate.DynamicInvoke`, `Activator.CreateInstance`, `Enumerable.FirstOrDefault/SingleOrDefault`, `ExpressionVisitor.Visit` (CS8765), `IEqualityComparer<T>.Equals`, `IOrderedEnumerable<T>.CreateOrderedEnumerable` (CS8767). Their `!` serve net6.0+ only.
- **net472 only (28 sites):** all in `StringMethod.cs` and `MathMethod.cs`, where `#else` branches and `= null` initializers leave a `MethodInfo` null on net472. G1 (`MethodInfo?`) clears all 28 with no `!` (probe-verified). No net472-only `!` is expected. `string.IsNullOrEmpty` is used once (`NameGenerator.cs:28`, on the oblivious-on-net472 `ParameterExpression.Name`): no row 54 site.
- Line numbers in this plan are **original** line numbers (the directive-only probe's minus 2 in the 123 files; annotated consumer files are unshifted).

**Third-party / BCL nullability:** the BSON types are annotated (Pass 1): `BsonSerializationInfo.ElementName` is `string?` (its getter throws `InvalidOperationException` for path infos built by `CreateWithPath`), `ElementPath` is `IReadOnlyList<string>?`; `IBsonDocumentSerializer.TryGetMemberSerializationInfo(string, [NotNullWhen(true)] out BsonSerializationInfo?)` and `IBsonArraySerializer.TryGetItemSerializationInfo([NotNullWhen(true)] out BsonSerializationInfo?)`; `IBsonSerializer.Deserialize` returns `object?`, untyped `Serialize` takes `object? value`; `SerializerBase<TValue>` keeps bare `TValue`; `EnumerableSerializerBase.AddItem(object accumulator, object? item)`; `DictionarySerializerBase` keys unconstrained. `System.Linq.Expressions` and `System.Reflection` are annotated on net6.0+ and oblivious on net472 (above). Re-check any surprise with `ilspycmd -il` and record it.

**Internal-only.** `InternalsVisibleTo` (to `MongoDB.Driver.Tests`, `TestHelpers`, `Benchmarks`, `AtlasConnectivity.Tests`, `MongoDB.Analyzer.MQLGenerator`, `DynamicProxyGenAssembly2`) does not make anything public (root `AGENTS.md` versioning conventions). No change here is a SemVer item and there are no release notes. Flow attributes on internal and private members are fine. **`MongoDB.Analyzer.MQLGenerator` is an external IVT consumer of the Linq3 internals**; internal annotation changes are not a contract with it (root `AGENTS.md`), so it is not a review item. `MongoDB.Driver.Encryption` and the AWS project reference no 2g type.

**Contract tests: a new file, `tests/MongoDB.Driver.Tests/Linq/NullableInternalLinq3MiscReflectionSerializersContractTests.cs`.** Namespace `MongoDB.Driver.Tests.Linq`. Task 1 creates it with:
- the banner and `#if NET6_0_OR_GREATER` plus the net472 comment;
- the helpers copied from `tests/MongoDB.Driver.Tests/Authentication/NullableInternalAuthenticationContractTests.cs` (the newest copy): `Param`/`Return`/`Property`/`Field`/`Methods`/`AssertParameters`/`FlowAttributes`/`GenericArgumentStates`/`NullableFlag`/`NestedNotNotNull`/`CheckPosition`/`SweepAll` (with `signatureKeyed`/`arityKeyed`)/`AssertInterfaceParity(…, params string[] widenedParameters)`/`AssertInterfaceParityWithNarrowedResults`/`AssertAsyncTwinParity` (with the 2f `ValueTask<T>`, tuple and trailing-`CancellationToken` extensions)/`InterfaceImplNullableFlag`/`Nested`. **Add a `BaseTypeNullableFlags(Type)` helper** that reads the class-level `NullableAttribute` byte array through `System.Reflection.Metadata` (as 1m did for the serializer base type arguments), for G5, and a `GenericParameterNotNull(Type, string)` helper for the G6 `notnull` constraints (reflection does not expose either).

**Decision: a new file, not an extension of `NullableRootLinqMqlContractTests.cs`.** The roadmap convention is one `Nullable<X>ContractTests.cs` per sub-pass; the 1n file pins the public LINQ surface with its own sweep counts. `--filter "FullyQualifiedName~NullableInternalLinq3MiscReflectionSerializersContractTests"` matches no other class, and no other contract class name is a substring of it (verified against the 22 existing `Nullable*ContractTests.cs` names: 4 in `MongoDB.Bson.Tests`, 18 in `MongoDB.Driver.Tests`). The only allowed edits to existing contract files are updates forced by a 2g shape (none expected: the 1n `NullableRootLinqMqlContractTests` pins the Lookup-provider `Client`/`CollectionNamespace`/`GetTranslationOptions()`/`Session` as null through public types and `LinqProviderAdapter`, which 2g keeps; re-run it in T5).

**Contract-test policy** (as 2f):
1. **one reflection sweep per task** over that task's types (`BindingFlags.Public | NonPublic | Instance | Static | DeclaredOnly`, compiler-generated members excluded; fields, properties (read and write), constructor and method parameters and returns), asserting that the set of `?` positions **equals** an explicit sorted allow-list and asserting the visited-position count. The reflection families have hundreds of static `MethodInfo` properties: sweep them with one count assertion per class and an explicit allow-list of the G1 `MethodInfo?` positions;
2. **raw `NullableAttribute` flags** for generic positions (`GetConstantValue<TValue>` return and `TryGetConstantValue` `out` flag 1, `PartialEvaluator.IsConstant<T>`/`BothAreConstant<T>` `out` flag 2, `TypeExtensions.GetDefaultValueGeneric<TValue>` return flag 2, `WrappedValueSerializer<TValue>` base flag 1, the G5 serializer base type arguments `[…, 2]`), because reflection reports bare type-parameter nullability as Unknown and TFM-variable;
3. **flow attributes** pinned by name and argument (`NotNullWhenAttribute(true)`, `MaybeNullWhenAttribute(false)`, `NotNullIfNotNullAttribute("node")`, `DisallowNullAttribute`);
4. **parity:** `AssertInterfaceParity` for every implementer of an annotated interface: the Bson `IBsonSerializer`/`IBsonSerializer<T>`/`IBsonArraySerializer`/`IBsonDocumentSerializer` (every Linq3 serializer that implements one directly), the 1n `IMongoQueryProviderInternal` (`MongoQueryProvider`), the 1e/1n `IMongoQueryableForwarder<T>`, `IAsyncCursorSource<T>` (`MongoQuery`), the BCL `IEqualityComparer<T>` (`ReferenceEqualityComparer<T>`, net6.0+ shapes), `IOrderedEnumerable<T>` (`IOrderedEnumerableWrapper`), `IGrouping<TKey,TElement>` (`Grouping`), and every 2g interface (`IReadOnlyMethodInfoSet`, `IReadOnlySerializerMap`, `IWrappedValueSerializer`, `IWrappedEnumerableSerializer`, `ISetWindowFieldsPartitionSerializer`, `IUnknowableSerializer`, `IIgnoreSubtreeSerializer`, `IPolymorphicArraySerializer`, `INestedAsQueryableSerializer`, `INestedAsOrderedQueryableSerializer`, `IConvertEnumToIntegralTypeSerializer`, `IConvertIntegralTypeToEnumSerializer`), with `widenedParameters`/`narrowedResults` only where a Ruling says so; `AssertAsyncTwinParity` for `MongoQuery`/`MongoQueryProvider`. **Note (2e T3 R3):** the non-generic BCL `IEnumerator.Current` and some BCL interface positions read as Unknown through `NullabilityInfoContext`; pin BCL-interface shapes through the sweep and `InterfaceImplNullableFlag`, not `AssertInterfaceParity`;
5. **server-free behavior pins:** no server, no network, no global state (never `BsonSerializer.RegisterSerializer`, never `BsonClassMap.RegisterClassMap` on a shared type: use private test types; a `MongoQueryProvider` over a Moq `IMongoCollection<T>`/`IMongoDatabase` with a set-up `Settings`, as 1n did), no queryable executed; **do not pin TFM-specific values** (a G1 member is non-null on some TFMs and null on others: pin its declared state, not its value).

**Scratch:** implementer `.superpowers/scratch/<tag>/`; clones and probes under `/private/tmp/nrt-scratch/2g-t<N>/` (fresh dirs; `rm` is denied; the folder is wiped on reboot); never leave probe files in the repo root. Start every shell command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`. Use `bash -c` for globs **and for word-splitting a file list held in a variable**: zsh breaks `--include=*.cs` and does not split `$F`. Put long multi-pattern `grep` surveys in a script file under the scratch folder and run it with `bash <script>` (a `bash -c` string that contains `rm`-like text tripped a sandbox safety check at plan time).

## Directive-only probe (plan-time, `/private/tmp/nrt-scratch/2g-plan/`)

**Setup.** A `git archive` copy of `68b237cc3f` (`2g-plan/`), with only the directive inserted into the 123 files by `enable-nullable.py`. The copy's guard shows 1,482 files with the directive. It was built with `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj -c Debug -p:TreatWarningsAsErrors=false` (four TFMs, 0 errors) and bucketed with `/private/tmp/nrt-scratch/2g-plan-work/bucket.py`.

**Result: 322 warning sites at 284 locations.**
- By TFM: 131 on all TFMs, 163 on net6.0+ only, 28 on net472 only (all `StringMethod`/`MathMethod`, G1).
- By code: CS8625 63, CS8603 61, CS8604 48, CS8601 43, CS8600 41, CS8602 21, CS8765 14, CS8714 12, CS8618 7, CS8619 3, CS8767 3, CS8616 2, CS8620 2, CS8629 1, CS8605 1.
- **313 sites are in 79 of the 123 files** (44 are silent). **9 are in 5 annotated consumers:**
  - `SerializationHelper.SerializeValue(IBsonSerializer, object value)` CS8604 ×5 (T3): `RangeWindowBoundary.cs:103`, `Search/OperatorSearchDefinitions.cs:177/524/525`, `SetFieldDefinition.cs:63` (bare `TValue`/`TField`/`Bound<T>.Value` values that can be null);
  - `MongoQueryProvider<TDocument>(…, IClientSessionHandle session, …)` CS8604 ×2 (T5): `Linq/LinqProviderAdapter.cs:42/51` (the 1n `IClientSessionHandle? session`);
  - `BucketWithOutputExpressionStageDefinition`/`BucketAutoWithOutputExpressionStageDefinition` `options` CS8604 ×2 (T5): `PipelineStageDefinitionBuilder.cs:183/319` (the 1k `options = null`).
- The 7 CS8618 are `MemberSerializationInfo._elementPath`/`_elementName` (one-of constructors), `MongoQueryProvider._executedQuery` ×3 (null until execution), `QueryableMethod.__leftJoin` (net6.0+: `FirstOrDefault`) and `StringMethod.__startsWithWithChar` (net472).
- The 12 CS8714 are `Dictionary<TKey, TValue>` uses in the three dictionary serializers (G6). The 3 CS8619/2 CS8616 are `MongoQuery`'s `FirstOrDefaultAsync`/`SingleOrDefaultAsync` forwarders (G12) and the `AggregateBucketAutoResultId<TValue>?` grouping serializer (G13).

**Shape probe (`/private/tmp/nrt-scratch/2g-plan-probe2/`, `2g-plan-work/shapes.py`, `by-site2.txt`, `residual2.txt`).** The directive plus the shapes of G1 (TFM-conditional `MethodInfo?`, `MethodInfoSet.Create(IEnumerable<MethodInfo?>)` with 2 `Where(…)!`, `Is/IsOneOf(MethodInfo?)`), G3 (5 `Visit` overrides), G4 (the `MethodInfoExtensions`, `DocumentSerializerHelper`, `SerializerMap.IsKnown` `[NotNullWhen(true)]` shapes), G5 (`<X?>` on `IEnumerableSerializer`, `ListSerializer`, `ICollectionSerializer`, loosened `IEnumerableSerializerBase` constraint, `default!`), G6 (`where TKey : notnull` ×3), G9, G10 (one `ElementName!`), G11 (`object? value`), G12 (all `MongoQuery`/`MongoQueryProvider` shapes), G13 (key cast, `options?`, `translationOptions?`), plus `#nullable enable` in six **2i consumer files** that reference G1 members (`StartsWithContainsOrEndsWithMethodToAggregationExpressionTranslator.cs`, `TrigMethodToAggregationExpressionTranslator.cs`, `ContainsMethodToAggregationExpressionTranslator.cs`, `JoinMethodToPipelineTranslator.cs`, `SplitMethodToAggregationExpressionTranslator.cs`, `StringExpressionToRegexFilterTranslator.cs`). Results:
- **all 9 annotated-consumer sites clear with no consumer edit;**
- every probed file is clean apart from the `Activator.CreateInstance` sites not yet given a `!`;
- **the six enabled 2i files show no warning at any G1 member reference** (their own warnings are unrelated 2i sites);
- `SerializerFinderVisitMethodCall.cs:161` then warns CS8601 (`RegisterSerializerDeducers([MongoQueryableMethod.LeftJoin, QueryableMethod.LeftJoin], …)`), cleared by `RegisterSerializerDeducer(MethodInfo? method, …)` (its body returns on null, `:280-283`) in T5;
- residual: 184 locations in 2g files (`residual2.txt`, classified by `classify.py`: 35 `out x = null` (G4), 23 `Activator` (G2), 17 BCL reflection (G2), 12 constant-value casts (G7/G15/G16), 8 override parity (G5), 6 `return null` (G16), 4 null literals, 79 other). That residual is the basis of the expected-`!` table.
- **IL check of the G13 cast:** `ilspycmd -il` of `BucketAutoWithOutputExpressionStageDefinition<,,>.RenderGroupingStage` (Debug, net10.0) at base and probe: the method bodies are identical (same two `castclass`); the only difference is a `.param [3]` header for the `translationOptions` `?`.
- **`n!.Value` inside `ReflectionInfo.Property((int? n) => n!.Value)` suppresses the CS8629** (net10.0 build, G15).

**Files** (recreate them the same way if the folder is gone):
- `2g-plan-work/files.txt`: the 123 files; `lines.txt`: lines, BOM, CR count, final byte and banner per file;
- `by-site.txt`: directive-only sites (probe line numbers; subtract 2 for original lines in the 123 files); `by-site2.txt`/`residual2.txt`: the shape probe (residual2 has original line numbers);
- `shapes.py`: the mechanical probe edits; `tasks.py`: the task partition, line and site counts (asserts disjoint and equal to `files.txt`); `bucket.py`, `classify.py`, `residual.py`, `ilmethod.py`; `consumers1.sh`, `nulls.sh`: surveys.

**Hidden sites (counts are lower bounds).** A warned argument hides later sites in the same method, and a non-null parameter hides every dereference until the parameter becomes nullable. Expect the implementers to find more, especially in `SerializerFinderVisitMethodCall.cs` (1,807 lines, 24 directive-only sites).

## Provisional rulings (USER MAY VETO; none blocks implementation)

The user reviews all decisions at the end and asked that work continue. Each ruling gets a decision-log row (from 471) and an entry in the "for the user's end-of-pass review" list in `src/MongoDB.Driver/AGENTS.md`, with its revert recipe. Everything is internal, so every revert is consumer-invisible. The recommended option comes first, with the alternative after it.

- **G0 (all tasks): the general policy.** Guard wins (`Ensure.IsNotNull`/`IsNotNullOrEmpty`, `ArgumentNullException`); a body that tolerates or returns null means `?` (P3); unguarded inputs are non-null only on product-creator evidence (row 80); implementers copy their interface's exact shapes (row 160); caller-chosen generics stay bare (row 70, Bson line 45). **Reuse, do not re-decide:** the 1n shapes (`IMongoQueryProviderInternal.Client`/`CollectionNamespace`/`LoggedStages`/`GetTranslationOptions()` nullable, `LinqProviderAdapter.AsQueryable(…, IClientSessionHandle? session, AggregateOptions options)`, `MongoQueryable.FirstOrDefaultAsync`/`SingleOrDefaultAsync` `Task<TSource?>`), the 1k `RenderArgs.TranslationOptions` (`ExpressionTranslationOptions?`) and `RenderedFieldDefinition.FieldSerializer?`, the 1j `AggregateBucketAutoResultIdSerializer.Create` (`IBsonSerializer<AggregateBucketAutoResultId<TValue>?>`) and `ConvertOptions.OnErrorWasSet(out object?)`, the Bson serializer contracts above. **No new guard, no new `??`, no new throw** anywhere, even where a null would crash today (the pre-existing list, G21).

- **G1 (T2, T3, T5; consumers T1): TFM-conditional reflection members are `MethodInfo?` on all TFMs.** The 23 static fields and their properties that are null on some target framework: `StringMethod` `__containsWithChar`, `__containsWithCharAndComparisonType`, `__containsWithStringAndComparisonType`, `__endsWithWithChar`, `__startsWithWithChar` (and their 5 properties), `__splitWithCharAndOptions`, `__splitWithCharAndCountAndOptions`, `__splitWithStringAndOptions`, `__splitWithStringAndCountAndOptions` (null on net472, `StringMethod.cs:143-155/197-214`); `MathMethod` `Acosh`/`Asinh`/`Atanh` (`= null` initializers at `:31/33/36`, assigned under `#if NET6_0_OR_GREATER` at `:69-73`); `MemoryExtensionsMethod`'s 7 members (`FirstOrDefault`, `MemoryExtensionsMethod.cs:56-141`; the comparer overloads exist only on newer TFMs) (T2); `EnumerableMethod.TakeLast` (`:184/365-367`) and `ReverseWithArray` (`:147/328`, `GetReverseWithArrayMethodInfo()` returns `SingleOrDefault`, `:707-713`, which becomes `MethodInfo?`), `QueryableMethod.TakeLast` (`:128/264-266`) and `LeftJoin` (`FirstOrDefault`, `:212-213`; null below net10.0) (T3).
  - The consumers already tolerate null: `MethodInfoExtensions.Is(this MethodInfo method, MethodInfo? comparand)` tests `comparand != null` (`MethodInfoExtensions.cs:71-88`) and the 4 `IsOneOf(MethodInfo…)` overloads take `MethodInfo?` comparands (T1); `MethodInfoSet.Create(IEnumerable<MethodInfo?>)` and `Create(IEnumerable<IEnumerable<MethodInfo?>>)` filter with `Where(m => m != null)` (`MethodInfoSet.cs:30-45`), with **2 real `!`** on the filtered sequences (`:33/43`, CS8620 into `HashSet<MethodInfo>.UnionWith`: `// invariant: the Where removes the null entries`) (T2); `RegisterSerializerDeducer(MethodInfo? method, …)` returns on null (`SerializerFinderVisitMethodCall.cs:276-283`) and `RegisterSerializerDeducers(IEnumerable<MethodInfo?>)` (T5). `IReadOnlyMethodInfoSet : IEnumerable<MethodInfo>` stays non-null.
  - Consumer evidence (survey): no member of the list is dereferenced anywhere in `src` (only `Is`/`IsOneOf`, set entries and deducer registration); the only dereferences of reflection constants in `src` are `EnumerableMethod.Contains`/`SequenceEqual.MakeGenericMethod` (`ClrCompatExpressionRewriter.cs:68/95`, never null). Tests dereference `MemoryExtensionsMethod.*` (`WhereMemoryExtensionsContainsTests.cs:214-270`, nullable-disabled, net6.0+ only) and `QueryableMethod.Select`.
  - Probe: clean on 4 TFMs, including the six enabled 2i files. **Alternative:** `#if`-split declarations (non-null on net6.0+, `?` on net472): rejected, because `TakeLast`, `LeftJoin`, `ReverseWithArray` and some `MemoryExtensions` members are null on net6.0/net8.0 too, and a single non-null declaration would lie on some TFM; `null!` is banned.
- **G2 (all tasks): BCL reflection and expression-tree results that are nullable on net6.0+ get a real `!` with a standard wording** (net6.0+ only; net472's BCL is oblivious). Wordings (adapt the member name):
  - (a) `Activator.CreateInstance(…)` and `MethodBase.Invoke` in the `Create` factories (26 sites: 23 in `Serializers`, `ArraySerializerHelper.cs:28`, `MongoQueryProvider.cs:115`, `SerializerFinderNewExpressionSerializerCreator.cs:91`, plus the `classMapConstructorInfo.Invoke(…)` of `:104`): the 1n/Bson wording `// invariant: X<…> is a closed generic class, and Activator.CreateInstance returns null only for Nullable<T>` (`LookupResult.cs:55/72` precedent). Write `(IBsonSerializer)Activator.CreateInstance(…)!` (the `!` binds to the call, so the cast sees a non-null operand).
  - (b) `MemberInfo.DeclaringType` (about 20 sites: `MethodInfoExtensions.cs:99`, `PropertyInfoExtensions.cs:29`, `ReflectionInfo.cs:92/122`, `BsonValueMethod.cs:38/50`, `DictionaryConstructor.cs:26`, `DictionaryMethod.cs:28/40`, `EnumerableMethod.cs:640`, `HashSetConstructor.cs:28`, `IComparableMethod.cs:33`, `IListMethod.cs:31`, `ISetMethod.cs:27`, `KeyValuePairConstructor.cs:28`, `ListConstructor.cs:28`, `ListMethod.cs:26`, `TupleOrValueTupleConstructor.cs:27`, `SerializerFinderVisitIndex.cs:73`, `SerializerFinderVisitMember.cs:35`, `SerializerFinderVisitMethodCall.cs:~1720`, `SerializerFinderVisitNew.cs:129`): `// invariant: a member reached through a C# expression tree always has a declaring type (only module-level functions have none)`. Put the `!` where the local is assigned (`var declaringType = method.DeclaringType!;`) so one `!` covers every later read (an argument `!` does not narrow, 2c lesson); `x.DeclaringType == typeof(...)` comparisons need none.
  - (c) `Type.GetElementType()` (`TypeExtensions.cs:236` in `IsArray`, `ReflectionHelper.cs:28`, `SerializerFinderVisitNewArray.cs:~113`, `SerializerFinderVisitMethodCall.cs:~734`): `// invariant: the type is an array (IsArray checked above / a params array parameter)`.
  - (d) `GetMethod(nameof(…))`/`GetProperty(name)`/`GetConstructor(…)`/`GetGetMethod()` (`TypeExtensions.cs:58-60`, `ReflectionInfo.cs:126`, `EnumerableProperty.cs:35`, `SerializerFinderNewExpressionSerializerCreator.cs:103`): name the member that exists (`// invariant: GetDefaultValueGeneric is a private static method of this class`, `// invariant: the generic type definition declares the same property`, …).
  - (e) `NewExpression.Constructor` (`ReflectionInfo.cs:86`; `SerializerFinderVisitNew.cs:44/63`): `// invariant: every in-repo ReflectionInfo.Constructor lambda calls a class constructor or a constructor with arguments (Constructor is null only for new S() of a struct)` (the lambdas are `new BsonDocument()` and constructors with arguments, survey) / `// invariant: reached only with arguments, which implies a constructor`.
  - (f) `MethodCallExpression.Object` / `MemberExpression.Expression` of an instance member passed to a non-null parameter (`EnumerableMethod.cs:652`, about 8 `SerializerFinderVisitMethodCall` `Deduce*` sites, `SerializerFinderVisitIndex.cs:84`): `// invariant: an instance method call always has an Object (it is null only for static calls)`. Where the receiving helper tolerates null (`IsKnown`, G16) the parameter becomes `Expression?` instead (P3, no `!`).
  - (g) `IndexExpression.Indexer` (`SerializerFinderVisitIndex.cs:~70`): `// invariant: VisitIndex reaches this branch only for indexer properties`.
  - **Alternatives:** nullable locals with flow (changes IL), a private helper extension (`GetDeclaringType()`, adds IL; 1l P4), widening the receiving helpers (most dereference): rejected.
- **G3 (T1, T5): `ExpressionVisitor.Visit` overrides copy the net6.0+ BCL shape** `[return: NotNullIfNotNull(nameof(node))] public override Expression? Visit(Expression? node)` (the parameter keeps its name: `node`, or `expression` in `PartialEvaluator`, with `nameof` of it): `ExpressionReplacer.cs:38`, `ExpressionIsReferencedVisitor.cs:42`, `PartialEvaluator.cs:63` (`SubtreeEvaluator`, which already returns null for null) and `:255` (`Nominator`) (T1), `SerializerFinderVisitor.cs:64` (T5). Directive-only: CS8765 on net6.0+ at each; probe: clean on 4 TFMs, no CS8825, and the two `PartialEvaluator` CS8603 at `:67/275` disappear (the attribute lets `EvaluatePartially`/`Nominate` keep non-null results with no `!`). The other `VisitXxx(XxxExpression node)` overrides keep the BCL's non-null shapes. Five flow-attribute artifacts. **Alternative:** `Expression? Visit(Expression? node)` without the attribute: 2 `!` in `PartialEvaluator` and a nullable result for every 2i/2h caller of these visitors (`ExpressionReplacer.Replace` at `LookupMethodToPipelineTranslator.cs:252/306`).
- **G4 (all tasks): bool-plus-`out` helpers take `[NotNullWhen(true)] out T?`** (the `Try*` rule): all 17 `out` methods of `TypeExtensions` (24 positions, including both `out`s of `ImplementsDictionaryInterface`, `IsEnumOrNullableEnum` and the 2-`out` `IsNullableEnum`, and the 8 `TryGet*GenericInterface`), `MethodInfoExtensions.Has1GenericArgument/Has2Parameters/Has3Parameters` (6), `ClrCompatExpressionRewriter`'s private helper (`:120`), `ExpressionExtensions.IsConvert` (T1); `EnumerableMethod.IsContainsMethod`/`IsToArrayMethod`, `RegexMethod.IsIsMatchMethod` (T2/T3), `DocumentSerializerHelper.AreMembersRepresentedAsFields`, `IBsonSerializerExtensions.IsKeyValuePairSerializer` (4), `SymbolTable.TryGetSymbol`, `ConvertHelper.IsNullableNumericOrCharConversion` (2) (T3); `StandardSerializers.TryGetSerializer` and the copied Bson `TryGetItemSerializationInfo`/`TryGetMemberSerializationInfo` of every serializer (T4); `SerializerMap.IsKnown`, the visitor's `IsKnown`/`IsItemSerializerKnown`/`IsAnyKnown`/`AreAllKnown`, `SerializerFinderNewExpressionSerializerCreator`'s `out creatorMap` (T5).
  - Consumer evidence (survey): **no `out` value of any of these is read on a path where the method returned false** (every read is in the true branch, after `&&`, in a true ternary arm or after `if (!x) throw`). Forwarders copy the attribute (compiler-verified through the forwarded call): `TypeExtensions.IsEnumOrNullableEnum` (`:281-290`), `ConvertHelper.cs:103-104`, `SerializerFinderVisitUnary.cs:288-291` (`IsConvertToNullableType`).
  - Exceptions: `TryGetConstantValue` (G7: true-path null is real); `PartialEvaluator.IsConstant<T>`/`BothAreConstant<T>` (G8); a `[NotNullWhen(true)]` whose true-path value comes from a Bson `string? ElementName` needs the G10 hybrid (`IsKeyValuePairSerializer`, 2). Compiler-verified: no CS8762 (probe for `MethodInfoExtensions`, `DocumentSerializerHelper`, `SerializerMap`, `WrappedValueSerializer`).
- **G5 (T4): serializer type arguments.**
  - **Caller-chosen generics stay bare** (row 70, Bson line 45): `WrappedValueSerializer<TValue>` (`IBsonSerializer<long>`/`<int>`/`<BsonNull>` fields in 5 executable-query translators hold `new WrappedValueSerializer<…>`), `KeyValuePairWrappedValueSerializer<TKey,TValue>`, `NumericConversionSerializer<TSource,TTarget>`, `UnknowableSerializer<TValue>`, `IgnoreNodeSerializer<TValue>`, `IgnoreSubtreeSerializer<TValue>`, `UpcastingSerializer<TBase,TDerived>`, and `IEnumerableSerializerBase<TEnumerable,TItem>` (bare `TEnumerable`, constraint loosened to `IEnumerable<TItem>?` so the derived classes below can pass `<X?>`, as Bson loosened its enumerable bases).
  - **Fixed reference types that do not map BSON null stay non-null:** `IGroupingSerializer<TKey,TElement>` (its `Deserialize` starts with `ReadStartDocument`; typed consumers: the three `out IBsonSerializer<IGrouping<…>>` in `GroupingWithOutputExpressionStageDefinitions.cs:116/161/197` and `IGroupingSerializer.Create<TKey,TElement>`), `ISetWindowFieldsPartitionSerializer<TInput>` (the annotated `PipelineStageDefinitionBuilder.cs:1934/1972/2014` pass it to `args.WithNewDocumentType`, inferring the invariant `RenderArgs<ISetWindowFieldsPartition<TInput>>`: a `?` there would warn immediately), `PolymorphicArraySerializer<TItem>` (no null branch), `DictionaryValueCollectionSerializer<TKey,TValue>` (dereferences the inner result's `.Values`).
  - **Fixed reference types whose `Deserialize` maps BSON null to null declare `<X?>` (the Bson convention; the 1k row 100 precedent of the same-shaped internal `IEnumerableSerializer`):** `IEnumerableSerializer<TItem> : IEnumerableSerializerBase<IEnumerable<TItem>?, TItem>`, `IQueryableSerializer`, `IOrderedQueryableSerializer`, `IOrderedEnumerableSerializer` (and through them `NestedAsQueryableSerializer`/`NestedAsOrderedQueryableSerializer`) — `IEnumerableSerializerBase.Deserialize` returns `default` for BSON null (`IEnumerableSerializerBase.cs:37-41`); `ListSerializer<T>` (`List<T>?`), `HashSetSerializer<T>`, `ICollectionSerializer<TItem>`, `DictionarySerializer<TKey,TValue>` (`Dictionary<TKey,TValue>?`) and `DictionaryKeyCollectionSerializer` (`Dictionary<TKey,TValue>.KeyCollection?`) — their Bson bases return null for BSON null (`EnumerableSerializerBase.cs:109/319`, `DictionarySerializerBase`). 9 classes. Every consumer reaches them through the static `Create(...)` factories, which return the untyped `IBsonSerializer` (survey: no typed `IBsonSerializer<List<T>>`-style holder exists in `src` or tests), so the change is consumer-invisible. Probe: `IEnumerableSerializer`, `ListSerializer`, `ICollectionSerializer` compile clean with `<X?>` (overrides may keep non-null returns, a legal narrowing).
  - **`IBsonSerializer` parity with the annotated Bson interfaces:** `Equals(object? obj)` on every override (`ConvertEnumToIntegralTypeSerializer.cs:61`, `ConvertIntegralTypeToEnumSerializer.cs:61`, `IGroupingSerializer.cs:63`, `IEnumerableSerializerBase.cs:54`, `ISetWindowFieldsPartitionSerializer.cs:46`, `UpcastingSerializer.cs:55`, `WrappedValueSerializer.cs:67`, …); `ISetWindowFieldsPartitionSerializer`'s explicit `Serialize(…, object? value)` and `object? IBsonSerializer.Deserialize(…)` (`:64/69`); `AddItem(object accumulator, object? item)` (`DictionaryKeyCollectionSerializer.cs:42`, `ICollectionSerializer.cs:41`); `[NotNullWhen(true)] out BsonSerializationInfo?` on every `TryGetItemSerializationInfo`/`TryGetMemberSerializationInfo` (copied even where the body throws, `WrappedValueSerializer.cs:83-86`; and forwarded by `UpcastingSerializer.cs:79/89`); `IOrderedEnumerableWrapper.CreateOrderedEnumerable<TKey>(Func<TItem,TKey>, IComparer<TKey>? comparer, bool)` (the BCL shape, CS8767 net6.0+, `IOrderedEnumerableSerializer.cs:37`).
  - **Pass-through `!` (Bson line 44 wording `none (deliberate, unchanged)`):** `WrappedValueSerializer.cs:55` `value = default!;` (an empty `{ }` document deserializes to `default`, which `MaxAsync`/`MinAsync` return as null, 1n row 227; the 2e `ElementDeserializer.cs:49` precedent), `IEnumerableSerializerBase.cs:40` `return default!;` (BSON null), `PolymorphicArraySerializer.cs:68` `(TItem)…Deserialize(context)!` (a BSON null item), `ICollectionSerializer.cs:41` `(TItem)item!` (a BSON null item reaches `AddItem`), `UpcastingSerializer.cs:52`.
  - **Alternative for the `<X?>` group:** bare everywhere (the 2e T6 R1 precedent; one consumer survey's recommendation): consumer-invisible either way; **revert recipe:** drop the 9 `?` (and the constraint loosening) and flip the `BaseTypeNullableFlags` pins.
- **G6 (T4): `where TKey : notnull` on `DictionarySerializer<TKey,TValue>`, `DictionaryKeyCollectionSerializer<TKey,TValue>` and `DictionaryValueCollectionSerializer<TKey,TValue>`** (the Bson precedent, `src/MongoDB.Bson/AGENTS.md` line 47: "the BCL types they instantiate carry it; attribute-only"). Clears the 12 net6.0+ CS8714 (`Dictionary<TKey, TValue>` at `DictionaryKeyCollectionSerializer.cs:35/42/44/46/48`, `DictionarySerializer.cs:38/48/50`, `DictionaryValueCollectionSerializer.cs:35/37/42/46`); probe-verified. The factories close the types with `MakeGenericType` (no compile-time check; a runtime `null` key type is impossible). `DictionaryKeyCollectionSerializer.AddItem` takes `object? item` and carries **1 hybrid** `(TKey)item!` (`// invariant: a key collection serializes non-null keys; exception: a BSON null item throws ArgumentNullException from Dictionary.Add as before`) and **1 real** `default(TValue)!` (`// invariant: the key-collection accumulator never reads its values`). Artifact: `notnull` constraint metadata on the three `TKey` (`.param type` headers). **Alternative:** a `!` per `Dictionary<TKey,TValue>` use (12): rejected (Bson precedent).
- **G7 (T1): constant-value accessors (`ExtensionMethods/ExpressionExtensions.cs`).** `Evaluate` returns `object?` (`:27-36`: `ConstantExpression.Value` and `DynamicInvoke` results); **`GetConstantValue<TValue>` returns bare `TValue` and `TryGetConstantValue<TValue>(…, [MaybeNullWhen(false)] out TValue value)` with a pass-through `(TValue)constantExpression.Value!`** (`:80`, net6.0+: `// invariant: none (deliberate, unchanged): a null constant is handed out as default(TValue); callers that accept a null constant use <X?>`). Caller-chosen generic (row 70, Bson line 45, 2e E2). `IsConvert` takes `[NotNullWhen(true)] out Expression?` (G4); `GetCollectionInfoFromQueryable` stays non-null (the `mongoQueryProvider.CollectionNamespace != null` test narrows the 1n `CollectionNamespace?` member path, probe-clean).
  - Consumer evidence (survey): 112 `GetConstantValue<…>` calls in 2h/2i, about 58 with a reference type argument; **9 test the result for null** (`IndexOfAnyMethodToAggregationExpressionTranslator.cs:98-99`, `AppendStageMethodToPipelineTranslator.cs:45-46`, `AsMethodToPipelineTranslator.cs:41-43`, `StringExpressionToRegexFilterTranslator.cs:241-242/487-499`, `EqualsMethodToFilterTranslator.cs:75-80`, `SerializerFinderVisitMethodCall.cs:764-765`, `ConstantMethodToAggregationExpressionTranslator.cs:55-58`, `WindowMethodToAggregationExpressionTranslator.cs:463→476`); many others dereference unchecked (`InjectMethodToFilterTranslator.cs:46-47`, `ReplaceMethodToAggregationExpressionTranslator.cs:76`, `SplitMethodToAggregationExpressionTranslator.cs:50-66`, …); `TryGetConstantValue` has 2 callers and `ReplaceMethodToAggregationExpressionTranslator.cs:43-45` handles a true-path null (`replacement ??= ""`).
  - **2h/2i consequence:** the 9 null-testing callers (and `SerializerFinderVisitMethodCall.cs:764`, T5) write `GetConstantValue<X?>(…)`; the unchecked dereferences stay unflagged (each already throws on a null constant, G21).
  - **Alternative:** `TValue?` return and `out TValue? value` without an attribute (the survey's recommendation; honest for reference `TValue`): costs a `!` or a check at roughly 49 unchecked dereference sites in 2i (each a crash today on a user-supplied null constant). **Revert recipe:** `TValue?` on the return and the `out`, drop the pass-through `!`, flip the raw-flag pins (1 → 2).
- **G8 (T1): `PartialEvaluator`.** The two `Visit` overrides (G3); the private `IsConstant<T>`/`BothAreConstant<T>` take `out T? constantValue` with no attribute (every caller uses `<bool>`, `PartialEvaluator.cs:86-161`, so `T?` is `bool`; the `(T?)constantExpression.Value` cast is IL-identical, `unbox.any !!T`), clearing the 9 `PartialEvaluator` CS8600/CS8601 with no `!`. `EvaluatePartially` is non-null in and out. `CompileForOneShotEvaluation` (`ExpressionExtensions.cs:48-60`) untouched.
- **G9 (T3): `MemberSerializationInfo` (one-of fields).** `string? _elementName`, `IReadOnlyList<string>? _elementPath` (each constructor sets exactly one and guards it, `MemberSerializationInfo.cs:29-39`); `ElementName` stays `string` with **1 real** `return _elementName!;` (`:49`; `// invariant: the name constructor set it; the path constructor makes the getter throw above`); `ElementPath` is `IReadOnlyList<string>?`; `Serializer` non-null. Its only reader (`MemberExpressionToAggregationExpressionTranslator.cs:90-104`, 2i) tests `ElementPath == null` first. Probe clean. **Alternative:** `null!` initializers (banned) or a pragma.
- **G10 (T3, T4): reads of the Bson `string? BsonSerializationInfo.ElementName` into non-null slots take a hybrid `!` with the 1k row 99 wording** (`// invariant: TryGetMemberSerializationInfo returned true, and the in-repo IBsonDocumentSerializers return named member infos or path infos whose ElementName getter throws; exception: a third-party serializer returning an unnamed member info passes null on, as before`): `DocumentSerializerHelper.cs:87` (into the guarded `MemberSerializationInfo(string elementName, …)`), `IBsonSerializerExtensions.cs:147/148` (the `IsKeyValuePairSerializer` true-path `out`s), `WrappedValueSerializer.cs:102` (into `CreateWithPath([_fieldName, …])`) — 4 expected.
- **G11 (T3): `SerializationHelper`.** `SerializeValue(IBsonSerializer serializer, object? value)` (P3: the `ConstantExpression` overload passes a null value through, `SerializationHelper.cs:215-222`; clears the 5 annotated consumer sites, probe-verified; 2i callers pass `ConstantExpression.Value`, `out object?` from `OnErrorWasSet`, `GetDefaultValue()`). `SerializeValues(IBsonSerializer itemSerializer, IEnumerable values)` stays non-null (row 80: the `foreach` throws for null; 4 2i callers with maybe-null sequences take a `!`). Every serializer and `Expression` parameter is non-null.
- **G12 (T5): `MongoQuery` and `MongoQueryProvider` (the 1e and 1n notes land here).**
  - `MongoQueryProvider`: `AggregateOptions? _options`/`Options`, `IClientSessionHandle? _session`/`Session`, `IClientSessionHandle? session` and `AggregateOptions? options` on all three constructors (`LinqProviderAdapter.cs:42/51` pass the 1n `IClientSessionHandle?`; `LookupMethodToPipelineTranslator.cs:249` passes `session: null, options: null`; tests pass null too); `IMongoClient? Client`, `CollectionNamespace? CollectionNamespace`, `BsonDocument[]? LoggedStages`, `ExpressionTranslationOptions? GetTranslationOptions()` (copying `IMongoQueryProviderInternal`); `MongoQueryProvider<T>`: `IMongoCollection<T>? _collection`/`Collection`, `IMongoDatabase? _database`/`Database` (each public constructor sets one; the internal Lookup constructor sets neither), `ExecutableQuery<T>? _executedQuery` (null until execution; clears the 3 CS8618). `CreateQuery` takes one Activator `!` (G2a). **Field names unchanged** (reflection in `MongoQueryProviderTests.cs:82-89`).
  - `MongoQuery<TDocument,TOutput>`: `BsonDocument[]? LoggedStages`; the forwarders `Task<TOutput?> IMongoQueryableForwarder<TOutput>.FirstOrDefaultAsync(…)`/`SingleOrDefaultAsync(…)` (copying the 1e/1n interface; clears CS8616/CS8619 at `MongoQuery.cs:120/122`); the `provider` parameter stays non-null (every creator passes a provider). **1 real `executableQuery.ToString()!`** (`:106`, net6.0+): `ExpressionToExecutableQueryTranslator.Translate` returns the abstract `ExecutableQuery<TDocument, IAsyncCursor<TOutput>>`, which does not override `ToString` (so `object.ToString()`, `string?`), and its only concrete subclass overrides it non-null (`ExecutableQuery.cs:135`): `// invariant: the only ExecutableQuery implementation overrides ToString with a non-null string`.
  - Probe: clean on 4 TFMs; `LinqProviderAdapter` clean; the 1n contract pins hold (re-run `NullableRootLinqMqlContractTests`).
- **G13 (T5): `GroupingWithOutputExpressionStageDefinitions` (the 1j note `:158`).** One explicit, nullability-only cast at the key serializer: `var keySerializer = (IBsonSerializer<AggregateBucketAutoResultId<TValue>>)AggregateBucketAutoResultIdSerializer.Create(valueSerializer);` (`:158`; the `$bucketAuto` `_id` is always a `{ min, max }` document, the stage-boundary view of rows 135/141/209; comment in that form). Probe: clears the CS8619 at `:161`; the `RenderGroupingStage` body is IL-identical (no `castclass` added). `AggregateBucketOptions<TValue>? _options` and constructor parameter, `AggregateBucketAutoOptions? _options` and constructor parameter (the bodies test `_options != null`, `:114/159`; clears `PipelineStageDefinitionBuilder.cs:183/319`), `ExpressionTranslationOptions? translationOptions` on the abstract `RenderGroupingStage`, its 3 overrides, `RenderProjectStage` and `OptimizeGroupingStages` (6 positions; `args.TranslationOptions` is the 1k `ExpressionTranslationOptions?`). The `out IBsonSerializer<TGrouping>`/`<TOutput>` stay non-null. **Alternative:** `IGrouping<AggregateBucketAutoResultId<TValue>?, TInput>` as `TGrouping`: pushes CS8620 into the annotated public `PipelineStageDefinitionBuilder.BucketAuto` (`Expression<Func<IGrouping<…>, TOutput>>` is invariant): rejected.
- **G14 (T1, T3): symbols and names.** `Symbol` and `SymbolTable` are non-null throughout (every constructor guards; no member returns null); `SymbolTable.TryGetSymbol(ParameterExpression, [NotNullWhen(true)] out Symbol?)` (G4). `NameGenerator.GetVarName(string? symbolName)` (P3: `IsValidVarName` tests `name != null`, `NameGenerator.cs:51-54`; every caller passes non-null, a harmless loosening); `GetParameterName` needs nothing (net6.0+ narrows `ParameterExpression.Name` through `IsNullOrEmpty`, net472 sees it oblivious). `ConstructorInfoExtensions.Is/IsOneOf(this ConstructorInfo? constructor, ConstructorInfo? comparand…)` (P3: the bodies use only `==`; 2i passes the `ConstructorInfo?` `NewExpression.Constructor` at `NewBsonDocumentExpressionToAggregationExpressionTranslator.cs:74-79` and `NewDateTimeExpressionToAggregationExpressionTranslator.cs:39-41`, which avoids 3 `!` in 2i). `CustomLinqExtensionMethodHelper.CreateNotSupportedException([CallerMemberName] string? methodName = null)` (the BCL `CallerMemberName` shape; 168 annotated callers pass nothing).
- **G15 (T2, T3): lambdas that only name a member.** Nullable analysis runs inside expression lambdas. The `ReflectionInfo.Method/Property` lambdas may change parameter-type annotations to match the annotated targets — `MongoQueryableMethod.cs:236` `Expression<Func<object, object?>>[] partitionByFields` and `:243` `Expression<Func<object, object?, object>> resultSelector` (the 1n `Densify`/`LeftJoin` shapes; the 1n note) — and `NullableProperty.cs:28` `(int? n) => n!.Value` (probe: suppresses CS8629). Wording: `// invariant: the lambda only names the member; it is never invoked`. IL identical (expression trees do not record nullability; the captured method is the generic method definition). Other lambdas (non-null parameter types) are clean.
- **G16 (T5): `SerializerFinders` plumbing.**
  - `SerializerFinder.FindSerializers(…, ExpressionTranslationOptions? translationOptions, …)` and the visitor's constructor parameter and field (`SerializerFinderVisitor.cs:29/32`; `TranslationContext.cs:63/79` forward the nullable options, all 29 SerializerFinder tests pass `translationOptions: null`; the field is never read).
  - `SerializerMap.IsKnown(Expression? node, [NotNullWhen(true)] out IBsonSerializer? serializer)` (P3: `node != null &&`, `SerializerMap.cs:101-105`) and the visitor's private `IsKnown`/`IsItemSerializerKnown`/`IsAnyKnown`/`AreAllKnown` with the same shapes (`SerializerFinderHelperMethods.cs:34/54/251/276`): this clears the about 10 net6.0+ CS8604 where `expression.Object`/`MemberExpression.Expression` reaches `IsKnown` (`SerializerFinderVisitIndex.cs:42/52`, `SerializerFinderVisitMember.cs:43`, `SerializerFinderVisitMethodCall.cs:860/1639/1655/1692/1797`). `GetSerializer`/`AddSerializer`/`AddNodeSerializer`/`DeduceSerializer(s)` keep non-null parameters (they dereference).
  - Null-returning helpers return `?`: `GetSerializerDeducer` (`SerializerFinderVisitMethodCall.cs:1562`; its caller checks), `CreateCollectionSerializerFromItemSerializer`/`…FromCollectionSerializer` (`SerializerFinderHelperMethods.cs:104-118`: `(… as IChildSerializerConfigurable)?.WithChildSerializer(…)`), `SerializerFinderNewExpressionSerializerCreator.cs:61/81`, `SerializerFinderVisitBinary.cs:141`, `SerializerFinderVisitMember.cs:179`, `SerializerFinderVisitMethodCall.cs:1573/1583`, `SerializerFinderVisitNew.cs:137`, `SerializerFinderVisitUnary.cs:109`; their checked callers need nothing. **2 hybrid `!`** where an unchecked caller passes the result to `AddNodeSerializer` (`SerializerFinderHelperMethods.cs:163/169`: `// invariant: the in-repo collection types have a creatable serializer; exception: a collection serializer that is not IChildSerializerConfigurable reaches AddNodeSerializer with null and throws NullReferenceException from SerializerMap.AddSerializer as before`, G21).
  - Nullable inputs: `CreateNewExpressionSerializer(…, IEnumerable<MemberBinding>? bindings)` (callers pass `bindings: null`, `SerializerFinderVisitNew.cs:76/134`), `CreateClassMap(Type classType, ConstructorInfo? constructorInfo, …)` (called with `null` at `SerializerFinderNewExpressionSerializerCreator.cs:99`), `BsonClassMap? baseClassMap` local and `new object?[] { baseClassMap }` (IL-identical).
  - Constant casts (`SerializerFinderVisitMethodCall.cs:471/477/505`): a result-serializer constant that can legitimately be null (the public `AppendStage`/`As` take `resultSerializer = null`) is an `IBsonSerializer?` local when the code tests it, otherwise a hybrid `!`; the stage-definition constant (`:471`; `AppendStage` guards `stage`) is real. The `(dictionarySerializer as IBsonDictionarySerializer)?.KeySerializer` into `AddNodeSerializer` (`:1658`), `serializer` into `DeduceSerializer` (`:562`) and `itemSerializer` into `AddNodeSerializer` (`:655`) are hybrid (`exception: … throws NullReferenceException from SerializerMap.AddSerializer as before`), unless the body shows the value is never null on that path.
- **G17 (all tasks): net472 vs net6.0+.** See "TFM differences": no net472-only `!` is expected; the net6.0+-only `!` are the G2/G7/G15 BCL sites. A `!` that warns on net6.0+ only is still verified by removal on all four TFMs (the report says which TFMs it serves).
- **G18 (T1, T4, T5): `default(T)` and `Activator`.** `TypeExtensions.GetDefaultValue(this Type)` returns `object?` (boxed `default`; its 3 2i callers pass it to `SerializeValue(…, object?)`), with the real `GetMethod(…)!` (G2d); the private `GetDefaultValueGeneric<TValue>()` returns `TValue?` (raw flag 2). `SerializerFinderNewExpressionSerializerCreator.cs:~178` `Activator.CreateInstance(type)` for a member default lands in an `object?` local. The `Create` factories: G2a.
- **G19 (all tasks): `Try*` and flow attributes.** Expected: `[NotNullWhen(true)]` on the G4 positions (about 60: T1 about 32 (`TypeExtensions` 24, `MethodInfoExtensions` 6, `ClrCompatExpressionRewriter` 1, `IsConvert` 1), T2 about 3 (`RegexMethod` 2, plus any `MemoryExtensionsMethod` helper), T3 about 10, T4 about 10, T5 about 8), `[MaybeNullWhen(false)]` ×1 (`TryGetConstantValue`, G7), `[NotNullIfNotNull]` ×5 (G3), `[DisallowNull]` ×1 (`ReferenceEqualityComparer<T>.GetHashCode([DisallowNull] T obj)`, the BCL `IEqualityComparer<T>` shape; `Equals(T? x, T? y)`). Every other attribute is a Ruling (verify by removal; no CS8762/CS8774/CS8775; one attribute per member, no `params string[]` `[MemberNotNull]`, CS3016). Each attribute is an IL artifact.
- **G20 (T5): sync/async twins are annotated identically.** Pairs: `MongoQuery.Execute()`/`ExecuteAsync()`, `ToCursor`/`ToCursorAsync`, `MongoQueryProvider.Execute<TResult>(Expression)`/`ExecuteAsync<TResult>(Expression, …)` and the typed `Execute(executableQuery, …)`/`ExecuteAsync(executableQuery, …)`. The 123 files contain **no `await`, no `async`, no `ConfigureAwait`, no `lock`** (grep); the two `CancellationToken.None` uses in `MongoQuery.Execute()`/`ExecuteAsync()` are pre-existing and untouched. `AssertAsyncTwinParity` pins them.
- **G21 (known pre-existing issues): do NOT fix, record.** Annotation preserves each exactly; the docs task lists them under "Pre-existing issues found (not fixed)" (plan-time candidates to confirm or drop):
  - `SerializerFinderHelperMethods.cs:162-163/168-169` pass the possibly-null result of `CreateCollectionSerializerFromItemSerializer` (`?.WithChildSerializer`) to `AddNodeSerializer`, which throws `NullReferenceException` in `SerializerMap.AddSerializer` (`serializer.ValueType`) for a collection type whose registered serializer is not `IChildSerializerConfigurable` (the checked caller at `:187-191` shows the intended handling);
  - `DictionaryConstructor.IsWithIEnumerableKeyValuePairConstructor` dereferences its argument, and `NewDictionaryExpressionToAggregationExpressionTranslator.cs:32` (2i) passes `NewExpression.Constructor` unchecked (null only for `new S()` of a struct routed there; latent);
  - a user-supplied null constant reaches unchecked dereferences of `GetConstantValue<…>` results in 2i (`InjectMethodToFilterTranslator.cs:46-47`, `ReplaceMethodToAggregationExpressionTranslator.cs:76`, …) and of `SerializeValues` sequences (`ContainsMethodToFilterTranslator.cs:66-67`, `DocumentsMethodToPipelineTranslator.cs:49→63`, `All/AnyWithContainsInPredicate…`), giving `NullReferenceException`/`ArgumentNullException` at translation instead of `ExpressionNotSupportedException`;
  - `MemberExpressionToFilterFieldTranslator.cs:40` (2i) passes `memberExpression.Expression` (null for a static member) to `ConvertHelper.RemoveConvertToInterface`, which dereferences it (`PartialEvaluator` folds static members first, so it is latent);
  - an executed Lookup-pipeline `MongoQueryProvider` (internal constructor, no collection or database) would throw in `ExecutableQuery` (`ExecutableQuery.cs:47-49`); it is only ever translated (informational);
  - `WrappedValueSerializer` implements `IBsonArraySerializer` but `TryGetItemSerializationInfo` throws `InvalidOperationException` (`:83-86`), and `SerializerFinderVisitor._translationOptions` is stored but never read (informational).
- **G22 (T1, T2, T4): dead code is annotated, not deleted.** `UpcastingSerializer` (no product creator), `ReflectionHelper.GetCollectionElementType` (no caller; 1 real `GetElementType()!`), `ReflectionInfo.IndexerSet` (no caller: `ExtractIndexerSetMethodInfoFromLambda` returns `MethodInfo?`, because `GetSetMethod()` is null for a get-only indexer; no `!`). Record them for a separate cleanup ticket.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson and 1e–2f:
- guard → non-null; null meaningful → `?`;
- unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required (rows 2/80);
- P3: non-defaulted parameters whose bodies accept null → `?`;
- `Equals(object?)` on every override;
- `Try*` → `[NotNullWhen(true)] out T?`; a `Try*` string input → `[NotNullWhen(true)] string?`;
- **implementers copy their interface's exact shapes** (row 160): the Bson serializer interfaces, the 1n `IMongoQueryProviderInternal`/`IMongoQueryableForwarder<T>`, the BCL interfaces (net6.0+ shapes), and every 2g interface once annotated;
- caller-chosen generics stay bare (row 70); fixed serializer types that map BSON null declare `<X?>` (Bson line 42, row 3, 1k row 100);
- `T?` fields plus flow or a true `!`, never `null!`/`default!` to silence CS8618;
- flow attributes on private and internal members where they are true and compiler-verified;
- the row 54 net472 convention (no site in 2g);
- row 67 (`?` with no `[return: NotNullIfNotNull]` when every result lands in a nullable slot);
- explicit nullability-only casts at a stage boundary are IL-identical (rows 135/141/209; G13 probe);
- **2c–2f lessons:**
  - `x!` as an argument or as an extension-method receiver suppresses the warning but does **not** narrow `x`; put the `!` where the local is assigned or on the first `x!.Member` read (G2b);
  - an earlier `?.` on a value makes later dereferences warn;
  - a warned argument hides later sites in the same method; counts are lower bounds;
  - a comment stating a null-state invariant must be checked against every reader that tests the value for null;
  - a test's reflection read of a closed interface's type argument is TFM-variable: pin raw `InterfaceImpl` flags;
  - sum per-task IL line counts before stating a total (the 2f `+15/+87` slip).

## Reverse dependencies (survey at `68b237cc3f`; verify in each task's build)

Annotated files that reference a 2g type (consumer survey; all compile clean today only because the 2g files are oblivious):
- **root Driver:** `FieldValueSerializerHelper.cs` (`TypeExtensions.IsNullable/IsNullableEnum/ImplementsIEnumerable/IsNumeric/IsConvertibleToEnum`; it has its own nested `IEnumerableSerializer<TItem>`, not the Linq3 one), `AggregateExpressionDefinition.cs:169` (`SerializeValues`, `AsReadOnlyList`), `RangeWindowBoundary.cs:103`, `SetFieldDefinition.cs:63` (`SerializeValue`), `PipelineStageDefinitionBuilder.cs` (`ClientSideProjectionHelper` ×32, `ISetWindowFieldsPartitionSerializer<TInput>` ×3, the three grouping stage definitions at `:183/319/947`), `FieldDefinition.cs:399/451` (comments name `WrappedValueSerializer`; still true), `RenderArgs.cs` (`WithNewDocumentType` receives the partition serializer);
- **Search:** `Search/OperatorSearchDefinitions.cs` (`SerializeValue` ×4, `ArraySerializerHelper.GetItemSerializer` ×2);
- **Linq:** `Linq/LinqProviderAdapter.cs` (`MongoQueryProvider`, `MongoQuery`, `LinqExpressionPreprocessor` ×6), `Linq/IQueryableExtensions.cs:45/57` (`IMongoQueryProviderInternal.Client`/`LoggedStages`), `Linq/MongoQueryable.cs` (`MongoQuery` through `IMongoQueryableForwarder`), the 1n stub files `Mql`, `DateTimeExtensions`, `StringExtensions`, `NullableDateTimeExtensions`, `MongoEnumerable`, `LinqExtensions` (`CustomLinqExtensionMethodHelper.CreateNotSupportedException`, 168 calls);
- **unannotated 2h/2i consumers:** everything under `Ast/` and `Translators/` (see "Shapes 2h/2i will meet").

| Annotated consumer | 2g member | Directive-only result | Fix | Task |
|---|---|---|---|---|
| `RangeWindowBoundary.cs:103`, `SetFieldDefinition.cs:63`, `Search/OperatorSearchDefinitions.cs:177/524/525` | `SerializationHelper.SerializeValue(IBsonSerializer, object value)` | CS8604 ×5 | G11 `object? value` | 3 |
| `Linq/LinqProviderAdapter.cs:42/51` | `MongoQueryProvider<T>(…, IClientSessionHandle session, …)` | CS8604 ×2 | G12 `IClientSessionHandle?` | 5 |
| `PipelineStageDefinitionBuilder.cs:183/319` | `Bucket(Auto)WithOutputExpressionStageDefinition(…, options)` | CS8604 ×2 | G13 `options?` | 5 |
| `FieldValueSerializerHelper.cs`, `AggregateExpressionDefinition.cs`, the 1n stubs (`CreateNotSupportedException`), `PipelineStageDefinitionBuilder.cs` (`ClientSideProjectionHelper`, partition serializer), `Search/OperatorSearchDefinitions.cs` (`GetItemSerializer`), `Linq/IQueryableExtensions.cs`, `Linq/MongoQueryable.cs` | type, projection, partition and provider helpers | clean | non-null shapes re-checked; G4 outs; G14 `string? methodName` | 1, 3, 4, 5 |

Directive-only consumer sites by task: T3 5, T5 4, T1/T2/T4 0 = 9. **Expected consumer edits: none.** The shape probe clears all 9 through truthful 2g shapes. Any annotated consumer that warns after a task is a Ruling: fix it annotation-only in the 2g file (or in the consumer if the consumer is wrong) and list the file in the report.

**Annotated-callee / oblivious-caller silence:** between tasks, a 2g file annotated earlier stays silent toward a 2g caller annotated later, and the 2h/2i callers stay silent throughout. T3 annotates `SerializationHelper` and the Misc serializer helpers before the T4 serializers they create (`IEnumerableSerializer.Create`, `IPolymorphicArraySerializer`, `IWrappedValueSerializer`); T4 re-checks them. T5 consumes everything; it is the task where hidden sites surface.

## Carry-forward decisions that land in 2g (from `src/MongoDB.Driver/AGENTS.md` "Notes for later sub-passes")

| Note | Placed in |
|---|---|
| 1e Linq: `MongoQuery` must declare `Task<T?>` on `FirstOrDefaultAsync`/`SingleOrDefaultAsync` (`MongoQuery.cs:120/122`) | G12 (T5) |
| 1n Pass 2: `MongoQuery.LoggedStages` `BsonDocument[]?`; `MongoQueryProvider` `IMongoClient? Client`, `CollectionNamespace?`, `BsonDocument[]? LoggedStages`, `ExpressionTranslationOptions? GetTranslationOptions()`, `IClientSessionHandle? session`, `AggregateOptions? options` (Lookup provider passes null) | G12 (T5) |
| 1n Pass 2: the `MongoQueryableMethod`/`QueryableMethod` reflection helpers' pre-typed `Densify`/`LeftJoin` arguments meet the 1n shapes (`object?` selectors, nullable inner type argument) | G15 (T3): `MongoQueryableMethod.cs:236/243` |
| 1j/1n Pass 2: `GroupingWithOutputExpressionStageDefinitions.cs:158` receives `IBsonSerializer<AggregateBucketAutoResultId<TValue>?>` | G13 (T5): explicit cast at the key |
| 1k/1n Pass 2: `FieldValueSerializerHelper` non-null in and out is consistent with the Linq3 consumers (`EqualsMethodToFilterTranslator.cs:87`); `WindowMethodToAggregationExpressionTranslator.cs:561` returns the nullable `FieldSerializer` | 2i (Translators); nothing in 2g |
| 1j/1n Pass 2: the Convert/EJson translators (`out object?` from `OnErrorWasSet`) and the window translator (null serializers into `RangeWindowBoundary.Render(IBsonSerializer?)`) | 2i; their `SerializeValue` calls already fit G11 |
| 1k: "the remaining Bson 'Driver sites' `ElementName` reads are Linq3" | G10 (T3, T4) for the 2g sites; 2h/2i for the rest |
| 2a "2g": the Linq3 projector lambda passed to `ClientSideProjectionSnippetsDeserializer` should take `object?[]` | **No 2g change; re-targeted to 2i as a no-op:** the lambda is built untyped in `Translators/…/ClientSideProjectionRewriter.cs:37-40` (`Expression.Lambda(…, Expression.Parameter(typeof(object[]), "snippets"))`), compiled to a plain `Delegate` at `ClientSideProjectionTranslator.cs:60` and bound by reflection to the 2a `Func<object?[], TProjection>` (`ClientSideProjectionSnippetsDeserializer.cs:28-43`); the delegate type is never written in source, so annotations cannot affect it |
| 2e/2f: "adds no shape that an oblivious 2g-2i file meets" | confirmed: no 2e/2f type is referenced by the 123 files |

## Scope decisions

Survey at `68b237cc3f`, with `bash -c` over `find` and `grep -rl '^#nullable enable'`:
- `Linq3Implementation/` has 536 `.cs` files, none annotated. In scope: 123 (16,573 lines), all internal: `Misc` 29, `Reflection` 41, `SerializerFinders` 18, `Serializers` 30, `ExtensionMethods` 1, root 4. Out: `Ast` 178, `Translators` 235.

Judgment calls:
- **Five annotation tasks** (requested about 5 of 20-30 files): T1 20, T2 30, T3 22, T4 30, T5 21; lines 1,823–5,984 per task (T3 is large in lines but 6 of its files are big directive-only reflection tables).
- **T1 groups the leaf helpers with the expression visitors and `PartialEvaluator`.** Everything else consumes `TypeExtensions`/`MethodInfoExtensions` (G4) and the G1 comparand shapes, so they go first; `ExpressionExtensions` (G7) is the most consumer-visible decision of the pass and is reviewed early.
- **T2 is the reflection infrastructure plus the framework families** (mostly directive-only plus the mechanical G2b `DeclaringType` `!`); **T3 pairs the LINQ/driver families with the `Misc` serialization helpers** to balance sizes; both halves are low-risk and independent.
- **T4 is exactly the `Serializers` folder** (G5, G6, G2a): `bson-reviewer` reviews the serializer conventions in one place.
- **T5 is `SerializerFinders` plus the root files**, which consume all earlier tasks; `async-reviewer` joins for the query provider's task-returning members.
- **Docs go into `src/MongoDB.Driver/AGENTS.md`** ("Nullable annotations": the intro sentence, a Status paragraph, "Pass 2g decisions", the release-note section "None: internal only", the review list, notes for later (the 2h/2i shapes), pre-existing issues) plus the root `AGENTS.md` progress sentence. `src/MongoDB.Driver/Linq/AGENTS.md` gets factual fixes only if a sentence is wrong (none found at plan time).

## Plan-premise doubts (verify; the code wins)

1. **File count:** the roadmap's ~120 is 123 (the 4 root files and `ExtensionMethods` included).
2. **"GetMethod/GetProperty/GetField results nullable on net6.0+ → real `!` or hybrid":** most reflection constants are captured through `ReflectionInfo` lambdas, not `GetMethod`; the nullable-on-net6.0+ sites are mostly `DeclaringType` (G2b), `NewExpression.Constructor`, `FirstOrDefault` lookups (G1, no `!`) and a handful of `GetMethod`/`GetProperty`/`GetConstructor` calls (G2d). There is no `GetField` call in the 123 files.
3. **`MongoQuery`/`MongoQueryProvider` are in 2g's root files** (yes; G12, T5).
4. **The 2a projector-lambda note does not land in 2g** (it is in `Translators`, and has no compile-time effect; table above).
5. **No logging, events, async or locks** in the 123 files (grep): `diagnostics-reviewer` is not needed; `async-reviewer` only for twin parity (T5, final).
6. **Counts are probe-based lower bounds** (hidden sites behind warned arguments and non-null parameters), especially in `SerializerFinderVisitMethodCall.cs`.
7. **`SerializerFinderVisitor`'s many `Visit*` overrides** keep the BCL non-null `VisitXxx(XxxExpression node)` shapes; only `Visit(Expression)` changes (G3).

## The annotation audit

As in 1b–2f:
1. `python3 .superpowers/scratch/enable-nullable.py <files>`.
2. Grep null-relevant lines per file **with `bash -c`** (or a script file): `= null`, `== null`, `!= null`, `is null`, `is not null`, `?.`, `??`, `??=`, ` as `, `Ensure.`, `return null`, `return default`, `default(`, `default;`, `TryGetValue`, `out `, `HasValue`, `.Value`, `() =>`, `=>`, `Activator.CreateInstance`, `.Invoke(`, `DeclaringType`, `GetElementType`, `GetMethod(`, `GetProperty(`, `GetConstructor(`, `GetGetMethod`, `GetSetMethod`, `.Constructor`, `.Object`, `.Expression`, `.Indexer`, `ConstantExpression`, `FirstOrDefault`, `SingleOrDefault`, `ElementName`, `override`, `Equals(object`, `Visit(`, `ReflectionInfo.`, `#if`.
3. Decide every member (public, internal and private) from the body, its guard, its initializer, every constructor and every product creator (G0), and from the 2h/2i call sites ("Shapes 2h/2i will meet").
4. Build all four TFMs.
5. Fix annotations first, and use `!` only with a true (or hybrid) invariant.

**Expected directive-only files** (44 silent in the probe; most stay shape-free): `ConstructorInfoExtensions` (changes: G14), `MethodCallExpressionExtensions`, `LambdaExpressionExtensions`, `ExpressionHelper`, `BsonTypeExtensions`, `AsReadOnlyListExtensions` (receiver stays non-null: the 8 `x?.AsReadOnlyList()` Ast callers use `?.`), `Grouping`, `NameGenerator` (changes: G14), `LinqExpressionPreprocessor`; `ArrayMethod`, `BsonDocumentConstructor`, `BsonDocumentMethod`, `DateTimeConstructor`, `DateTimeMethod`, `EnumMethod`, `KeyValuePairMethod`, `ObjectMethod`, `StringProperty`, `TupleMethod`, `TupleOrValueTupleMethod`, `ValueTupleMethod`, `EnumerableOrQueryableMethod`, `LinqExtensionsMethod`, `MongoDBMathMethod`, `MongoEnumerableMethod`, `MqlMethod`, `NullableDateTimeMethod`, `WindowMethod`; `ClientSideProjectionHelper`, `NestedAsQueryableHelper`, `ProjectionHelper`, `Symbol`; `IEnumerableOrIQueryableSerializer`, `IOrderedEnumerableOrIOrderedQueryableSerializer`, `IWrappedEnumerableSerializer`, `TupleOrValueTupleSerializer`; `SerializerFinder` (changes: G16), `SerializerFinderVisitConditional`, `SerializerFinderVisitConstant`, `SerializerFinderVisitLambda`, `SerializerFinderVisitListInit`, `SerializerFinderVisitMemberInit`, `SerializerFinderVisitTypeBinary`. **Expected to change although silent:** `ConstructorInfoExtensions`, `NameGenerator` (G14), `SerializerFinder` (G16), `MongoEnumerableMethod`/`EnumerableOrQueryableMethod` only if they hold a G1 member (they do not, at plan time).

**Expected `!` sites (about 98, estimated from the shape probe's residual list; anything else is a finding to justify):**

| Task | Expected `!` | Form | Count |
|---|---|---|---|
| T1 | `TypeExtensions.cs:58-60` `GetMethod(…)!`, `:236` `GetElementType()!` | real, G2 (net6.0+) | 2 |
| T1 | `MethodInfoExtensions.cs:99`, `PropertyInfoExtensions.cs:29` `DeclaringType!` | real, G2b (net6.0+) | 2 |
| T1 | `ReflectionHelper.cs:28` `GetElementType()!` | real, G2c/G22 (net6.0+) | 1 |
| T1 | `ExpressionExtensions.cs:80` `(TValue)constantExpression.Value!` | pass-through, G7 (net6.0+) | 1 |
| T2 | `DeclaringType!` in `BsonValueMethod.cs:38/50`, `DictionaryConstructor.cs:26`, `DictionaryMethod.cs:28/40`, `HashSetConstructor.cs:28`, `IComparableMethod.cs:33`, `IListMethod.cs:31`, `ISetMethod.cs:27`, `KeyValuePairConstructor.cs:28`, `ListConstructor.cs:28`, `ListMethod.cs:26`, `TupleOrValueTupleConstructor.cs:27` | real, G2b (net6.0+) | 13 |
| T2 | `MethodInfoSet.cs:33/43` `Where(m => m != null)!` | real, G1 (all) | 2 |
| T2 | `NullableProperty.cs:28` `n!.Value` | real, G15 (all) | 1 |
| T2 | `ReflectionInfo.cs:86` `Constructor!`, `:92/122` `DeclaringType!`, `:126` `GetProperty(…)!` | real, G2 (net6.0+) | 4 |
| T2 | `RegexMethod.cs:96` `(Regex)…Value!`, `:111/131` `pattern` | hybrid, G2/G16 wording (net6.0+) | 2 |
| T2 | `RegexMethod.cs:123` `(RegexOptions)…Value!` (a value-type parameter's constant is never null) | real (net6.0+) | 1 |
| T3 | `EnumerableMethod.cs:640` `DeclaringType!`, `:652` `.Object!`; `EnumerableProperty.cs:35` `GetGetMethod()!`; `ArraySerializerHelper.cs:28` Activator | real, G2 (net6.0+) | 4 |
| T3 | `MemberSerializationInfo.cs:49` `_elementName!` | real, G9 (all) | 1 |
| T3 | `DocumentSerializerHelper.cs:87`, `IBsonSerializerExtensions.cs:147/148` `ElementName!` | hybrid, G10 (all) | 3 |
| T4 | the 23 `Serializers` `Create` factories `Activator.CreateInstance(…)!` | real, G2a (net6.0+) | 23 |
| T4 | `WrappedValueSerializer.cs:55` `default!`, `IEnumerableSerializerBase.cs:40` `default!`, `PolymorphicArraySerializer.cs:68`, `ICollectionSerializer.cs:41` `(TItem)item!`, `UpcastingSerializer.cs:52` | pass-through, G5 (all) | 5 |
| T4 | `DictionaryKeyCollectionSerializer.cs:42` `(TKey)item!` (hybrid) and `default(TValue)!` (real) | G6 (all) | 2 |
| T4 | `WrappedValueSerializer.cs:102` `ElementName!` | hybrid, G10 (all) | 1 |
| T5 | `MongoQueryProvider.cs:115` Activator, `MongoQuery.cs:106` `ToString()!` | real, G2a/G12 (net6.0+) | 2 |
| T5 | `SerializerFinderHelperMethods.cs:163/169` | hybrid, G16 (all) | 2 |
| T5 | `SerializerFinderNewExpressionSerializerCreator.cs:91` Activator, `:103-104` `GetConstructor(…)!`/`Invoke(…)!` | real, G2 (net6.0+) | 3 |
| T5 | `SerializerFinderVisitIndex.cs` (`Indexer!`, `DeclaringType!`, `.Object!`), `SerializerFinderVisitMember.cs:35` (and a second `DeclaringType` read if in another method), `SerializerFinderVisitNew.cs:44/63/129`, `SerializerFinderVisitNewArray.cs:~113` | real, G2 (net6.0+) | about 9 |
| T5 | `SerializerFinderVisitMethodCall.cs`: `.Object!` into `Deduce*` (`:1509/1612/1681/1735/1777/1789`), `DeclaringType!` (`:~1720`), `documentType` (`:735`), the stage constant (`:471`) | real, G2/G16 (net6.0+) | about 9 |
| T5 | `SerializerFinderVisitMethodCall.cs`: result-serializer constants (`:477/505`, unless `?` locals), `serializer` (`:562`), `itemSerializer` (`:655`), `keySerializer` (`:1658`) | hybrid, G16 (mostly all) | about 5 |

Totals: **about 98** (about 80 real, 13 hybrid, 6 pass-through); by task T1 6, T2 23, T3 8, T4 31, T5 about 30. TFM-specific: about 76 net6.0+-only (G2 BCL sites), about 22 on all TFMs, **0 net472-only**. The T5 count is the least certain (hidden sites; implementers may widen an internal `Deduce*` parameter instead when its body tolerates null, P3).

**Expected flow attributes:** G19. Any other is a Ruling.

## Standard task procedure

**Builds:** `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings; covers the AWS and Encryption projects).

**Contract tests:** the 2g contract class on net6.0/net8.0/net10.0, plus every other contract class that pins a file the task edits or consumes:
- `NullableRootLinqMqlContractTests` (1n: `LinqProviderAdapter`, the Lookup provider, `MongoQueryable` forwarders, `CustomLinqExtensionMethodHelper` stubs) for T1 and T5;
- `NullableRootDefinitionsContractTests` (1k: `FieldValueSerializerHelper`, `PipelineStageDefinitionBuilder` bucket/group stages, `SetFieldDefinition`) for T3 and T5;
- `NullableRootOptionsContractTests` (1j: `RangeWindowBoundary`, `AggregateBucketAutoResultIdSerializer`) for T3 and T5;
- `NullableRootGridFsSearchEncryptionContractTests` (1m: `OperatorSearchDefinitions`) for T3.

At the end of each task, run the whole set (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net10.0; **1,120 facts before the pass**.

**Baseline diff of the existing tests.** Run at `BASE` in a `git archive` copy under `/private/tmp/nrt-scratch/2g-t<N>/` and at head, on net10.0; the failing-test name sets must be identical:

```
dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "<2g baseline filter>"
```

The 2g baseline filter is:

```
FullyQualifiedName~MongoDB.Driver.Tests.Linq|FullyQualifiedName~PipelineStageDefinitionBuilderTests|FullyQualifiedName~PipelineDefinitionBuilderTests|FullyQualifiedName~FilterDefinitionBuilderTests|FullyQualifiedName~ProjectionDefinitionBuilderTests|FullyQualifiedName~UpdateDefinitionBuilderTests|FullyQualifiedName~SetFieldDefinitionsBuilderTests|FullyQualifiedName~AggregateFluentTests|FullyQualifiedName~Search
```

- Most Linq3 tests assert the rendered pipeline (`Translate(...)`, `AssertStages`), so they are the main behavioral regression net: a changed pipeline is a failure even when the test passes at base. The SerializerFinder tests (`tests/MongoDB.Driver.Tests/Linq/Linq3Implementation/SerializerFinders/`, 29 call `FindSerializers` with `translationOptions: null`) and `MongoQueryProviderTests` (reads `_collection`/`_options`/`_session` by reflection) must stay green.
- **No `mongod` runs here** (the root `AGENTS.md` "connection always available" is false on this machine), so server-backed tests (for example the 76 Linq3 client-side projection tests) fail identically at base and head. The Atlas-gated search tests need `ATLAS_SEARCH_TESTS_ENABLED`/`ATLAS_SEARCH_URI` (unset): they skip; record them as unrun.
- Wrap the run in `caffeinate -ims`.

**Repository checks:**
- guard `.github/scripts/check-nullable.sh --base main` (counts below);
- `.github/scripts/check-license-headers.sh`;
- `dotnet format CSharpDriver.sln --verify-no-changes` (real exit code);
- bytes: `.superpowers/scratch/verify-bytes.sh <BASE> <files>`, including every annotated consumer touched (none expected).

**IL comparison.** Compare the whole `MongoDB.Driver.dll`, **Release**, base vs head, on net10.0 + net472, with `ilspycmd -il` (`~/.dotnet/tools/ilspycmd`) and the normalizer `norm2.py` (latest copy `/private/tmp/nrt-scratch/2f-t5/norm2.py` or `2e-final/tools/norm2.py`; recreate it from the 2f `final-review.md` if it is gone), mode `mid`. It:
- strips the `Nullable*Attribute` blobs and blank lines;
- masks the `<PrivateImplementationDetails>` RVA labels;
- drops the `.param type`/`.param [n]` headers;
- **keeps the `.param constraint` and `.interfaceimpl` headers**.

The result must be identical except for documented artifacts:
- the flow attributes of G19 (and any Ruling);
- `.interfaceimpl` `NullableAttribute` carriers on every 2g type (and compiler-generated type) that implements an interface in a nullable context: expected carriers include `MethodInfoSet : IReadOnlyMethodInfoSet` and `IReadOnlyMethodInfoSet : IEnumerable<MethodInfo>` (non-zero `[0,1]`), `ReferenceEqualityComparer<T> : IEqualityComparer<T>`, `Grouping<TKey,TElement> : IGrouping<TKey,TElement>`, `SerializerMap : IReadOnlySerializerMap`, every serializer that declares `IBsonArraySerializer`/`IBsonDocumentSerializer`/a 2g marker interface, `ISetWindowFieldsPartitionSerializer<TInput> : IBsonSerializer<ISetWindowFieldsPartition<TInput>>` (non-zero), `IOrderedEnumerableWrapper<TItem> : IOrderedEnumerable<TItem>` (non-zero), `MongoQuery<TDocument,TOutput> : IOrderedQueryable<TOutput>, IAsyncCursorSource<TOutput>, IMongoQueryableForwarder<TOutput>` (non-zero), `MongoQueryProvider : IMongoQueryProviderInternal`, `MongoQueryProvider<T> : IHasSerializationDomain`, and the `IEnumerable`/`IEnumerator` carriers of any iterator. **List separately the carriers with a non-zero type-argument flag**;
- **base-type `NullableAttribute` blobs** of the 9 G5 `<X?>` serializers (class-level byte arrays, `[…, 2]` at the base type argument) and of `IEnumerableSerializerBase`'s loosened constraint (a `.param constraint` line);
- the 3 G6 `notnull` constraints (`.param type TKey` `NullableAttribute(1)`; informational, dropped by `mid`, listed);
- informational `.param type`/`.param [0]` headers on generic positions (G7, G8, G18);
- the `#nullable enable` cached-delegate artifact of 1k/1n (a dead `stloc`/`ldloc` of a statically cached delegate in a generic method with explicit type arguments; confirm any delegate surprise with a control build of the base file with only the directive). Expression lambdas are not cached delegates and must show **no** difference;
- explicit nullability-only casts and type arguments that are IL-identical (G13, G5 `default!` sites, `new object?[]`, `(T?)` casts).

**Every task report lists its complete artifact set**, not a sample: counts per kind and per TFM, every carrier named, the non-zero blobs, and the informational `.param` +/- counts per TFM. **Every task report also states, method by method, that the dispatch- and translation-critical bodies listed in the header are IL-identical** (name the methods compared: for example `ReflectionInfo.*`, `MethodInfoSet.Create`, `MethodInfoExtensions.Is*`, `PartialEvaluator.*`, `ExpressionExtensions.CompileForOneShotEvaluation`, each serializer's `Deserialize`/`Serialize`, `SerializerFinder.FindSerializers`, `MongoQueryProvider.*`).

**Public surface dump** of `MongoDB.Driver.dll`, base vs head (reflection or `ilspycmd` over public/protected members, nullable attributes filtered): identical, since 2g has no public type. There is no idiom probe (nothing is public); record the annotated-consumer build result instead.

## Review Focus

1. **LINQ behavior byte-identical (linq-reviewer, every task):** confirm in writing that dispatch identity, TFM-conditional member values, constant quoting, field-name validation, partial evaluation, client-side projection and every serializer's BSON shape are unchanged (IL-identical method bodies, named).
2. **Reverse dependencies:** every annotated consumer in the table builds clean on four TFMs with **no consumer edit**.
3. **G0–G22** applied exactly where stated, with counts; every non-null unguarded input has its creator evidence written down; every `?` has its null-producing or null-tolerating path cited.
4. **Every `!`** audited by removal on all four TFMs, with true (or hybrid) wording and the TFMs it serves (expected list above). Hybrid exception halves describe the real present-day failure (exception type and thrower). No `a?.B!` mistakes; no `null!`.
5. **Interface parity** (no CS8764–CS8769, CS8612, CS8613, CS8615, CS8616, CS8619): every Bson serializer interface implementer, `MongoQueryProvider` vs `IMongoQueryProviderInternal`, `MongoQuery` vs `IMongoQueryableForwarder<T>`, the BCL interfaces, every 2g interface implementer.
6. **Serializer conventions (bson-reviewer, T4 and final):** G5 (`<X?>` only where BSON null maps to null; caller-chosen generics bare), G6 (`notnull`), the pass-through `default!` sites, `Equals(object?)`, the copied `TryGet*SerializationInfo` shapes.
7. **Async/threading (async-reviewer, T5 and final):** twins annotated identically (G20); no `CancellationToken` expression changed.
8. **IL/public surface:** identical except the documented artifacts, listed completely. **Bytes:** no BOM added, LF preserved.

## File Structure (123 files)

All paths are under `src/MongoDB.Driver/Linq/Linq3Implementation/`. Lines / directive-only sites per file in parentheses.

| Task | Files | Lines | Probe sites |
|---|---|---|---|
| T1 `Misc` type, method and expression helpers (+ contract-test file) | `Misc/TypeExtensions.cs` (472/20) `Misc/MethodInfoExtensions.cs` (146/7) `Misc/PropertyInfoExtensions.cs` (71/1) `Misc/ConstructorInfoExtensions.cs` (60/0) `Misc/MethodCallExpressionExtensions.cs` (37/0) `Misc/LambdaExpressionExtensions.cs` (56/0) `Misc/ExpressionHelper.cs` (49/0) `Misc/BsonTypeExtensions.cs` (24/0) `Misc/AsReadOnlyListExtensions.cs` (33/0) `Misc/ReferenceEqualityComparer.cs` (32/1) `Misc/Grouping.cs` (46/0) `Misc/NameGenerator.cs` (75/0) `Misc/CustomLinqExtensionMethodHelper.cs` (28/1) `Misc/ExpressionReplacer.cs` (48/1) `Misc/ExpressionIsReferencedVisitor.cs` (60/1) `Misc/ClrCompatExpressionRewriter.cs` (124/1) `Misc/PartialEvaluator.cs` (334/13) `Misc/LinqExpressionPreprocessor.cs` (33/0) `ExtensionMethods/ExpressionExtensions.cs` (111/6) `ReflectionHelper.cs` (42/1) (20) | 1,881 | 53 |
| T2 Reflection infrastructure and framework method families | `Reflection/ArrayMethod.cs` (32/0) `BsonDocumentConstructor.cs` (35/0) `BsonDocumentMethod.cs` (38/0) `BsonValueMethod.cs` (59/2) `DateTimeConstructor.cs` (38/0) `DateTimeMethod.cs` (274/0) `DictionaryConstructor.cs` (37/1) `DictionaryMethod.cs` (47/2) `EnumMethod.cs` (32/0) `HashSetConstructor.cs` (41/1) `IComparableMethod.cs` (53/1) `IListMethod.cs` (35/1) `ISetMethod.cs` (40/1) `KeyValuePairConstructor.cs` (44/1) `KeyValuePairMethod.cs` (36/0) `ListConstructor.cs` (41/1) `ListMethod.cs` (39/1) `MathMethod.cs` (203/6) `MemoryExtensionsMethod.cs` (146/7) `MethodInfoSet.cs` (71/0) `NullableProperty.cs` (34/1) `ObjectMethod.cs` (37/0) `ReflectionInfo.cs` (132/5) `RegexMethod.cs` (141/7) `StringMethod.cs` (613/25) `StringProperty.cs` (31/0) `TupleMethod.cs` (71/0) `TupleOrValueTupleConstructor.cs` (29/1) `TupleOrValueTupleMethod.cs` (32/0) `ValueTupleMethod.cs` (71/0) (30, all under `Reflection/`) | 2,532 | 64 |
| T3 LINQ and driver method families, `Misc` serialization/projection/symbol helpers | `Reflection/EnumerableMethod.cs` (728/8) `Reflection/EnumerableOrQueryableMethod.cs` (1005/0) `Reflection/EnumerableProperty.cs` (45/1) `Reflection/LinqExtensionsMethod.cs` (31/0) `Reflection/MongoDBMathMethod.cs` (34/0) `Reflection/MongoEnumerableMethod.cs` (442/0) `Reflection/MongoQueryableMethod.cs` (945/2) `Reflection/MqlMethod.cs` (161/0) `Reflection/NullableDateTimeMethod.cs` (32/0) `Reflection/QueryableMethod.cs` (594/3) `Reflection/WindowMethod.cs` (676/0) `Misc/ArraySerializerHelper.cs` (69/2) `Misc/ClientSideProjectionHelper.cs` (59/0) `Misc/ConvertHelper.cs` (189/2) `Misc/DocumentSerializerHelper.cs` (95/5) `Misc/IBsonSerializerExtensions.cs` (165/7) `Misc/MemberSerializationInfo.cs` (57/2) `Misc/NestedAsQueryableHelper.cs` (43/0) `Misc/ProjectionHelper.cs` (169/0) `Misc/SerializationHelper.cs` (269/1) `Misc/Symbol.cs` (72/0) `Misc/SymbolTable.cs` (104/1) (22) | 5,984 | 34 + 5 consumer |
| T4 `Serializers` | `Serializers/ConvertEnumToIntegralTypeSerializer.cs` (92/3) `ConvertIntegralTypeToEnumSerializer.cs` (92/3) `DictionaryKeyCollectionSerializer.cs` (49/9) `DictionarySerializer.cs` (51/5) `DictionaryValueCollectionSerializer.cs` (57/6) `HashSetSerializer.cs` (42/2) `ICollectionSerializer.cs` (48/3) `IEnumerableOrIQueryableSerializer.cs` (30/0) `IEnumerableSerializer.cs` (41/2) `IEnumerableSerializerBase.cs` (91/2) `IGroupingSerializer.cs` (127/4) `IOrderedEnumerableOrIOrderedQueryableSerializer.cs` (30/0) `IOrderedEnumerableSerializer.cs` (52/3) `IOrderedQueryableSerializer.cs` (42/2) `IQueryableSerializer.cs` (42/2) `ISetWindowFieldsPartitionSerializer.cs` (80/2) `IWrappedEnumerableSerializer.cs` (25/0) `IgnoreNodeSerializer.cs` (41/2) `IgnoreSubtreeSerializer.cs` (41/2) `KeyValuePairWrappedValueSerializer.cs` (54/2) `ListSerializer.cs` (42/2) `NestedAsOrderedQueryableSerializer.cs` (55/2) `NestedAsQueryableSerializer.cs` (55/2) `NumericConversionSerializer.cs` (72/2) `PolymorphicArraySerializer.cs` (98/4) `StandardSerializers.cs` (78/1) `TupleOrValueTupleSerializer.cs` (35/0) `UnknowableSerializer.cs` (45/2) `UpcastingSerializer.cs` (92/7) `WrappedValueSerializer.cs` (124/7) (30, all under `Serializers/`) | 1,823 | 83 |
| T5 `SerializerFinders` and the root files | `SerializerFinders/SerializerFinder.cs` (39/0) `SerializerFinderHelperMethods.cs` (282/4) `SerializerFinderNewExpressionSerializerCreator.cs` (201/10) `SerializerFinderVisitBinary.cs` (164/1) `SerializerFinderVisitConditional.cs` (40/0) `SerializerFinderVisitConstant.cs` (41/0) `SerializerFinderVisitIndex.cs` (91/6) `SerializerFinderVisitLambda.cs` (33/0) `SerializerFinderVisitListInit.cs` (38/0) `SerializerFinderVisitMember.cs` (229/4) `SerializerFinderVisitMemberInit.cs` (97/0) `SerializerFinderVisitMethodCall.cs` (1807/24) `SerializerFinderVisitNew.cs` (140/6) `SerializerFinderVisitNewArray.cs` (146/3) `SerializerFinderVisitTypeBinary.cs` (30/0) `SerializerFinderVisitUnary.cs` (306/1) `SerializerFinderVisitor.cs` (76/1) `SerializerMap.cs` (106/2) (18, under `SerializerFinders/`); `MongoQuery.cs` (124/5) `MongoQueryProvider.cs` (161/9) `GroupingWithOutputExpressionStageDefinitions.cs` (202/3) (root) (21) | 4,353 | 79 + 4 consumer |
| T6 Final reviews, then the code fix wave (**may be skipped** if no finding needs a code change) | files named by the findings | | |
| T7 Docs and verification (+ final-review triage list) | `src/MongoDB.Driver/AGENTS.md`, root `AGENTS.md` | | |

20 + 30 + 22 + 30 + 21 = 123 files (16,573 lines), disjoint and equal to the survey (script-verified by `tasks.py`). Probe sites: 313 in the 123 files + 9 in the 5 annotated consumers = 322.

**Guard counts (cumulative, from 1,359):**

| After | Guard |
|---|---|
| T1 | **1,379** |
| T2 | **1,409** |
| T3 | **1,431** |
| T4 | **1,461** |
| T5 | **1,482** |
| T6, T7 | **1,482** |

**Order:**
1. **T1–T5.** Each task: opus implementer → opus task reviewer + area reviewers in parallel → fix round via `SendMessage`. Amend with `--amend` while unpushed and before the next task commits; otherwise use a new commit.
   - The reviewers run on a `git archive` copy of the task's HEAD under `/private/tmp/nrt-scratch/2g-t<N>-review/`, **never building in the repo**, because the next task's implementer overlaps them in the repo. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only use). Reviewers never run a mutating git command and never create files in the repo.
2. **T6: final reviews** over `BASE_T1..HEAD_T5`, in parallel; the list is in T6. **Then, only if a finding needs a code change, one code fix wave** (one NEW commit; Important findings + chosen Minors; guard unchanged). If nothing needs code, record "no fix wave" in the ledger and skip the commit (2b precedent).
3. **T7: docs.** They describe the final code and include the triage table of every final-review finding and deferred task-review Minor.
4. **Docs check.** The opus whole-pass reviewer, `linq-reviewer` and `bson-reviewer` re-read the docs against the code.
5. **Fold the docs fixes into the T7 commit with `--amend`** (docs only). A code finding at this stage gets its own commit and a re-verify, then the docs are amended to match.

**Ledger hygiene (2a–2f lesson):** save **every reviewer Minor's full text verbatim** into `progress.md` (task reviewers, area reviewers and final reviewers alike), not a paraphrase.

---

### Task 1: `Misc` type, method and expression helpers (+ contract-test file)

**Files:** the 20 T1 files. Create `tests/MongoDB.Driver.Tests/Linq/NullableInternalLinq3MiscReflectionSerializersContractTests.cs`. Consumer edits: none expected.

**Per-task review (parallel):** opus task reviewer + `linq-reviewer` (partial evaluation, closure capture, the visitors, `ClrCompatExpressionRewriter`'s `MemoryExtensions` rewrites, `CompileForOneShotEvaluation` untouched, G7's consequence for the translators) + `api-stability-reviewer` (confirms no public surface change; the `CustomLinqExtensionMethodHelper` loosening is internal).

**Interfaces.**
- *Consumes:* BCL reflection/expressions (net6.0+ annotated), Bson (`BsonType`), the 1n `IMongoQueryProviderInternal` (`ExpressionExtensions.GetCollectionInfoFromQueryable`), `Reflection` constants (still oblivious until T2/T3: `ClrCompatExpressionRewriter` reads `MemoryExtensionsMethod`/`EnumerableMethod`).
- *Produces:* `TypeExtensions`/`MethodInfoExtensions`/`PropertyInfoExtensions`/`ConstructorInfoExtensions` (every later task; annotated `FieldValueSerializerHelper`), `ExpressionExtensions` (2h/2i: 112 `GetConstantValue` calls), `PartialEvaluator`/`LinqExpressionPreprocessor` (annotated `LinqProviderAdapter`, T5 grouping stages), the visitors, `NameGenerator`, `CustomLinqExtensionMethodHelper` (the 1n stubs), `ReferenceEqualityComparer` (2h `AstProjectStage`, `AstComputedDocumentExpression`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **G4:** the 24 `TypeExtensions` outs and 6 `MethodInfoExtensions` outs, the `IsEnumOrNullableEnum` forwarder, `IsConvert`, `ClrCompatExpressionRewriter`'s private out (`:120`).
2. **G1 consumers:** `Is(this MethodInfo, MethodInfo? comparand)` and the `IsOneOf` comparands; `ConstructorInfoExtensions` receivers/comparands (G14).
3. **G3/G8:** the four `Visit` overrides in T1; `IsConstant<T>`/`BothAreConstant<T>` `out T?`.
4. **G7:** `Evaluate` `object?`; `GetConstantValue<TValue>` bare; `TryGetConstantValue` `[MaybeNullWhen(false)]` + pass-through.
5. **G2/G18/G22:** the 5 real `!` (`TypeExtensions.cs:58-60/236`, `MethodInfoExtensions.cs:99`, `PropertyInfoExtensions.cs:29`, `ReflectionHelper.cs:28`), `GetDefaultValue` `object?`, `GetDefaultValueGeneric` `TValue?`.
6. **G14:** `NameGenerator.GetVarName(string?)`, `CreateNotSupportedException(string? methodName = null)`; `ReferenceEqualityComparer<T>` BCL shapes. Directive only expected: `MethodCallExpressionExtensions`, `LambdaExpressionExtensions`, `ExpressionHelper`, `BsonTypeExtensions`, `AsReadOnlyListExtensions`, `Grouping`, `LinqExpressionPreprocessor`.

**Review focus (in addition to the header):** `PartialEvaluator`, `LinqExpressionPreprocessor`, `ClrCompatExpressionRewriter`, `ExpressionExtensions.Evaluate`/`CompileForOneShotEvaluation` and every `TypeExtensions`/`MethodInfoExtensions` body IL-identical; the 168 annotated `CreateNotSupportedException` callers and `FieldValueSerializerHelper` clean with no edit; `NullableRootLinqMqlContractTests` still passes.

- [ ] **Step 1:** `git branch --show-current` is `CSHARP-0000`; record `BASE=$(git rev-parse HEAD)` (expect `68b237cc3f` or a later docs-free HEAD); confirm the scratch scripts exist; guard 1359; check that no concurrent run owns the repo's `bin/obj`.
- [ ] **Step 2 (RED):** create the contract-test file (banner, gating, helpers copied from the 2f file plus `BaseTypeNullableFlags`/`GenericParameterNotNull`), then add pins (state **and** behavior).
  - **Sweep:** the 20 files' types (private nested `SubtreeEvaluator`/`Nominator` through `NonPublic`), with an allow-list of the `?` positions and a count. Expected: the G4 `out`s, `Is`/`IsOneOf` comparands, `ConstructorInfoExtensions` receivers/comparands, the `Visit` parameters and returns, `Evaluate`, `GetDefaultValue`, `GetVarName(symbolName)`, `CreateNotSupportedException(methodName)`, `ReferenceEqualityComparer.Equals(x, y)`, `IsConvert(operand)`. Adjust to the code.
  - **Raw flags:** `GetConstantValue<TValue>` return and `TryGetConstantValue` `out` flag 1; `IsConstant<T>`/`BothAreConstant<T>` `out` flag 2; `GetDefaultValueGeneric<TValue>` return flag 2.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on every G4 `out` (count); `MaybeNullWhenAttribute(false)` on `TryGetConstantValue`; `NotNullIfNotNullAttribute` on the 4 T1 `Visit` returns; `DisallowNullAttribute` on `ReferenceEqualityComparer.GetHashCode`.
  - **Parity:** `ReferenceEqualityComparer<T>` vs the net6.0+ `IEqualityComparer<T>` shapes (sweep and `InterfaceImplNullableFlag`), `Grouping<TKey,TElement> : IGrouping<TKey,TElement>`.
  - **Behavior (server-free):**
    - `typeof(int).IsNullable(out var v)` is false with `v` null; `typeof(int?).IsNullable(out v)` is true with `typeof(int)`; `typeof(List<int>).TryGetIEnumerableGenericInterface(out var i)` is true; `typeof(int).IsArray(out var e)` is false with `e` null;
    - `someMethod.Is(null)` is false; `IsOneOf(m, null, m)` is true;
    - `Expression.Constant(null, typeof(string)).GetConstantValue<string>(containing)` returns null (the G7 bare-generic hole, pinned as behavior) and `TryGetConstantValue<string>` returns true with null; `Expression.Parameter(typeof(int)).TryGetConstantValue<int>(…, out var x)` is false with `x == 0`;
    - `ExpressionReplacer.Replace(e, original, replacement)` replaces; a `Visit(null)` on `ExpressionReplacer` returns null;
    - `new NameGenerator().GetVarName(null)` returns a generated `v__0`;
    - `CustomLinqExtensionMethodHelper.CreateNotSupportedException()` message names the calling method.
  - **Run** `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableInternalLinq3MiscReflectionSerializersContractTests"`: the state assertions FAIL and the behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate; append decision-log rows (from 471).
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract classes: the new one, `NullableRootLinqMqlContractTests`, `NullableRootDefinitionsContractTests`). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1379**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the Linq3 type, method and expression helpers for nullable reference types`.

---

### Task 2: Reflection infrastructure and framework method families

**Files:** the 30 T2 files. Consumer edits: none expected.

**Per-task review (parallel):** opus task reviewer + `linq-reviewer` (dispatch identity, the G1 TFM-conditional members, `MethodInfoSet` membership, the `ReflectionInfo` lambdas).

**Interfaces.**
- *Consumes:* Task 1 (`TypeExtensions`, `MethodInfoExtensions`), BCL reflection.
- *Produces:* `ReflectionInfo`, `MethodInfoSet`/`IReadOnlyMethodInfoSet` (T3 families, T5 deducers, 2i translators' 46 `MethodInfoSet.Create` calls), the framework constants (2i dispatch).

**Audit starting points (verify; the code wins, record Rulings):**
1. **G1:** the 9 `StringMethod` fields (5 properties), `MathMethod` ×3, `MemoryExtensionsMethod` ×7 as `MethodInfo?`; `MethodInfoSet.Create` ×2 with the 2 `Where(…)!`.
2. **G2:** the 13 `DeclaringType!` (on the local assignment), the 4 `ReflectionInfo` `!`; `ReflectionInfo.IndexerSet`/`ExtractIndexerSetMethodInfoFromLambda` `MethodInfo?` (G22).
3. **G4/G15:** `RegexMethod.IsIsMatchMethod` outs and its constant casts (`:96` hybrid, `:111/131` hybrid, `:123` real); `NullableProperty.cs:28` `n!.Value`.
4. Directive only expected: `ArrayMethod`, `BsonDocumentConstructor`, `BsonDocumentMethod`, `DateTimeConstructor`, `DateTimeMethod`, `EnumMethod`, `KeyValuePairMethod` (whole file `#if NET6_0_OR_GREATER`: non-null), `ObjectMethod`, `StringProperty`, `TupleMethod`, `TupleOrValueTupleMethod`, `ValueTupleMethod`.

**Review focus (in addition to the header):** every reflection family's static constructor IL-identical (the expression-tree construction of every `ReflectionInfo.*` lambda unchanged, including the `n!.Value` lambda); `MethodInfoSet.Create`/`Contains` IL-identical; the G1 members' values unchanged per TFM (state, not values, are pinned).

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 30 files' types: per class, the count of static `MethodInfo`/`ConstructorInfo`/`PropertyInfo` properties and fields, and an explicit allow-list of the G1 `MethodInfo?` positions (fields and properties); `ReflectionInfo` (`IndexerSet` return `?`), `MethodInfoSet.Create` parameters (nested `MethodInfo?` element states), `RegexMethod` outs.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on the `RegexMethod.IsIsMatchMethod` outs (and any other T2 `Is…(…, out …)` helper).
  - **Parity:** `MethodInfoSet : IReadOnlyMethodInfoSet`; `IReadOnlyMethodInfoSet : IEnumerable<MethodInfo>` raw `InterfaceImpl` flag `[0,1]`.
  - **Behavior (server-free; no TFM-specific values):** `MethodInfoSet.Create(new MethodInfo?[] { null, StringMethod.Concat… })` contains the non-null member and has one element; `Create(new[] { set1, new MethodInfo?[] { null } })` ignores the null; `StringMethod.ContainsWithString` is non-null; `ReflectionInfo.Constructor(() => new BsonDocument())` returns the parameterless constructor; `NullableProperty.Value` is `Nullable<int>.Value`'s generic definition property.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1409**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the Linq3 reflection infrastructure and framework method families for nullable reference types`.

---

### Task 3: LINQ and driver method families, `Misc` serialization, projection and symbol helpers

**Files:** the 22 T3 files. Consumer edits: none expected (the 5 `SerializeValue` consumer sites clear through G11).

**Per-task review (parallel):** opus task reviewer + `linq-reviewer` (the LINQ/driver families, `MongoQueryableMethod` lambdas, projection helpers, `SymbolTable`) + `bson-reviewer` (`SerializationHelper`, `DocumentSerializerHelper`, `IBsonSerializerExtensions`, the `ElementName` hybrids).

**Interfaces.**
- *Consumes:* Tasks 1–2, Bson (`BsonSerializationInfo`, `IBsonDocumentSerializer`, `IKeyValuePairSerializer`), the 1n public `MongoQueryable`/`MongoEnumerable`/`Mql` shapes (lambdas), Serializers (still oblivious until T4).
- *Produces:* the LINQ/driver constants (2i dispatch; T5 deducers), `SerializationHelper` (annotated `RangeWindowBoundary`, `SetFieldDefinition`, `OperatorSearchDefinitions`, `AggregateExpressionDefinition`; 35 2i calls), `ArraySerializerHelper` (annotated `OperatorSearchDefinitions`), `ClientSideProjectionHelper` (annotated `PipelineStageDefinitionBuilder`), `DocumentSerializerHelper`/`MemberSerializationInfo`, `IBsonSerializerExtensions`, `Symbol`/`SymbolTable` (2i `TranslationContext`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **G1:** `EnumerableMethod.TakeLast`/`ReverseWithArray` (with `GetReverseWithArrayMethodInfo()` `MethodInfo?`), `QueryableMethod.TakeLast`/`LeftJoin`.
2. **G15:** `MongoQueryableMethod.cs:236/243` lambda parameter types.
3. **G2/G4:** `EnumerableMethod.cs:640/652`, `IsContainsMethod`/`IsToArrayMethod` outs (`:657-658/693`; the `:675` switch arm `_ => null` assigns the nullable out), `EnumerableProperty.cs:35`, `ArraySerializerHelper.cs:28`.
4. **G9/G10/G11/G14:** `MemberSerializationInfo`, `DocumentSerializerHelper`, `IBsonSerializerExtensions` (outs, 2 hybrids, `GetMatchingMemberSerializationInfo(…, string? constructorParameterName)` P3 instead of a `ParameterInfo.Name!`), `SerializationHelper.SerializeValue(…, object? value)`, `ConvertHelper` outs, `SymbolTable.TryGetSymbol`. Directive only expected: `EnumerableOrQueryableMethod`, `LinqExtensionsMethod`, `MongoDBMathMethod`, `MongoEnumerableMethod`, `MqlMethod`, `NullableDateTimeMethod`, `WindowMethod`, `ClientSideProjectionHelper`, `NestedAsQueryableHelper`, `ProjectionHelper`, `Symbol`.

**Review focus (in addition to the header):** the 5 consumer sites clean with no edit; `ProjectionHelper`/`ClientSideProjectionHelper` bodies IL-identical (`QuoteIfNecessary`, `$literal`); the `MongoQueryableMethod` static constructor IL-identical; `NullableRootDefinitionsContractTests`, `NullableRootOptionsContractTests` and `NullableRootGridFsSearchEncryptionContractTests` still pass.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 22 files' types (per-class property counts for the families, G1 allow-list), `MemberSerializationInfo` (`ElementPath?`; private fields), `SerializationHelper` (`SerializeValue(value)`), `DocumentSerializerHelper`/`IBsonSerializerExtensions`/`ConvertHelper`/`SymbolTable` outs.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on every T3 G4 `out` (count).
  - **Behavior (server-free):** `new MemberSerializationInfo(new[] { "a", "b" }, s).ElementName` throws `InvalidOperationException` and `ElementPath` is the path; `new MemberSerializationInfo("a", s).ElementPath` is null; `SerializationHelper.SerializeValue(StringSerializer.Instance, null)` is `BsonNull.Value`; `DocumentSerializerHelper.AreMembersRepresentedAsFields(Int32Serializer.Instance, out var d)` is false with `d` null; `new SymbolTable().TryGetSymbol(p, out var s)` is false with `s` null; `EnumerableMethod.IsContainsMethod` on a non-`Contains` call is false with null outs.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootDefinitionsContractTests`, `NullableRootOptionsContractTests`, `NullableRootGridFsSearchEncryptionContractTests`). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1431**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the Linq3 LINQ and driver method families and the serialization helpers for nullable reference types`.

---

### Task 4: `Serializers`

**Files:** the 30 T4 files. Consumer edits: none expected.

**Per-task review (parallel):** opus task reviewer + `linq-reviewer` (how LINQ chooses and builds serializers; `Create` factories; `WrappedValueSerializer`'s `{ }` read for `MaxAsync`/`MinAsync`) + `bson-reviewer` (G5/G6 conventions, `IBsonSerializer` parity, BSON null handling, pass-through `default!`).

**Interfaces.**
- *Consumes:* Tasks 1–3 (`TypeExtensions`, `SerializationHelper`, `IBsonSerializerExtensions`, `ArraySerializerHelper`, `Grouping`), Bson serializer bases and interfaces (annotated), the 1j `AggregateBucketAutoResultIdSerializer`.
- *Produces:* every Linq3 serializer (2i translators through `Create`, T5 finder, the annotated `PipelineStageDefinitionBuilder` partition serializer, T5 grouping stages through `IGroupingSerializer.Create<TKey,TElement>`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **G5:** bare caller-chosen serializers; non-null fixed types (`IGroupingSerializer`, `ISetWindowFieldsPartitionSerializer`, `PolymorphicArraySerializer`, `DictionaryValueCollectionSerializer`); `<X?>` on the 9 null-mapping serializers with the loosened `IEnumerableSerializerBase` constraint; `Equals(object?)`, the explicit `IBsonSerializer` members, `AddItem(…, object? item)`, the copied `TryGet*SerializationInfo` shapes; the 5 pass-through `!`.
2. **G6:** `where TKey : notnull` ×3 and the `DictionaryKeyCollectionSerializer.AddItem` hybrid + real.
3. **G2a:** the 23 `Activator.CreateInstance(…)!`.
4. **G10:** `WrappedValueSerializer.cs:102` hybrid. **G4:** `StandardSerializers.TryGetSerializer`, `IGroupingSerializer`/`UpcastingSerializer` outs. Directive only expected: `IEnumerableOrIQueryableSerializer`, `IOrderedEnumerableOrIOrderedQueryableSerializer`, `IWrappedEnumerableSerializer`, `TupleOrValueTupleSerializer`.

**Review focus (in addition to the header):** every `Deserialize`/`Serialize`/`Create`/`Equals`/`GetHashCode`/`TryGet*` body IL-identical (name them); the `PipelineStageDefinitionBuilder` partition-serializer sites and `GroupingWithOutputExpressionStageDefinitions` (still oblivious) unaffected; the G5 base-type blobs and G6 constraint metadata listed as artifacts.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 30 files' types (allow-list: `Equals(obj)`, `AddItem(item)`, `TryGet*SerializationInfo` outs, `CreateOrderedEnumerable(comparer)`, the explicit `IBsonSerializer.Serialize(value)`/`Deserialize` return).
  - **Raw flags / metadata:** `BaseTypeNullableFlags` of the 9 `<X?>` serializers (nullable base type argument) and of `WrappedValueSerializer<TValue>`/`IGroupingSerializer<,>`/`ISetWindowFieldsPartitionSerializer<>` (not nullable); `GenericParameterNotNull` for the 3 `TKey`.
  - **Flow attributes:** `NotNullWhenAttribute(true)` on every `TryGet*` out.
  - **Parity:** each serializer vs `IBsonArraySerializer`/`IBsonDocumentSerializer` where it declares one; `ISetWindowFieldsPartitionSerializer<TInput>` vs `IBsonSerializer<ISetWindowFieldsPartition<TInput>>` (raw `InterfaceImpl` flags); `IOrderedEnumerableWrapper` vs the BCL shape.
  - **Behavior (server-free; private test types, nothing registered):** `IEnumerableSerializer.Create(Int32Serializer.Instance)` deserializes `null` (a `{ v : null }` document read through a wrapper) to null and `[1, 2]` to a list; `new WrappedValueSerializer<string>("_v", new StringSerializer())` deserializes `{ }` to null and `{ _v : "a" }` to `"a"`; `ListSerializer.Create(StringSerializer.Instance)` deserializes BSON null to null; `DictionaryKeyCollectionSerializer.Create(StringSerializer.Instance, Int32Serializer.Instance)` round-trips `["a", "b"]`; `StandardSerializers.TryGetSerializer(typeof(object), out var s)` is false with `s` null; `new IGroupingSerializer<int, int>(…).Equals(null)` is false.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one; the SerializerFinder tests and `Linq3Implementation/Serializers/*Tests` in the baseline diff). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1461**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the Linq3 serializers for nullable reference types`.

---

### Task 5: `SerializerFinders` and the root files

**Files:** the 21 T5 files. Consumer edits: none expected (the 4 consumer sites clear through G12/G13).

**Per-task review (parallel):** opus task reviewer + `linq-reviewer` (serializer deduction, the deducer registry, the query provider, the grouping stages) + `async-reviewer` (G20 twins of `MongoQuery`/`MongoQueryProvider`, the `IMongoQueryableForwarder` `Task<T?>` forwarders; no token expression changed) + `bson-reviewer` (`SerializerFinderNewExpressionSerializerCreator`'s class-map construction).

**Interfaces.**
- *Consumes:* Tasks 1–4, the 1n `IMongoQueryProviderInternal`/`IMongoQueryableForwarder<T>`/`LinqProviderAdapter`/`MongoQueryable`, the 1k `RenderArgs`/`PipelineStageDefinition`/`PipelineStageDefinitionBuilder`, the 1j `AggregateBucketAutoResultIdSerializer`/`AggregateBucket(Auto)Options`, 2i types (`ExecutableQuery`, `TranslationContext`, `ExpressionToExecutableQueryTranslator`, oblivious).
- *Produces:* `SerializerFinder.FindSerializers`/`SerializerMap` (2i `TranslationContext`), `MongoQuery`/`MongoQueryProvider` (annotated `LinqProviderAdapter`, `IQueryableExtensions`, `MongoQueryable`; 2i `LookupMethodToPipelineTranslator`, `ExecutableQuery`), the grouping stage definitions (annotated `PipelineStageDefinitionBuilder`).

**Audit starting points (verify; the code wins, record Rulings):**
1. **G12:** every `MongoQueryProvider`/`MongoQuery` shape; the `ToString()!` and Activator `!`; field names unchanged.
2. **G13:** the key cast, `options?`, `translationOptions?` ×6.
3. **G16:** `FindSerializers`/visitor `translationOptions?`; the `IsKnown` family; null-returning helpers and their 2 hybrid callers; nullable `bindings`/`constructorInfo`; constant casts; the `AddNodeSerializer`/`DeduceSerializer` hybrids; `RegisterSerializerDeducer(s)` `MethodInfo?` (G1).
4. **G2/G3:** the `SerializerFinderVisitor.Visit` override; the `DeclaringType`/`Constructor`/`Indexer`/`.Object`/`GetElementType`/`GetConstructor`/Activator `!`.

**Review focus (in addition to the header):** `LinqProviderAdapter.cs:42/51` and `PipelineStageDefinitionBuilder.cs:183/319` clean with no edit; `SerializerFinder.FindSerializers`, every `SerializerFinderVisit*` body, `SerializerMap.*`, `MongoQueryProvider.*`, `MongoQuery.*` and the three `RenderGroupingStage` bodies IL-identical; `NullableRootLinqMqlContractTests` (Lookup provider pins) and `MongoQueryProviderTests` still pass.

- [ ] **Step 1:** record `BASE`; confirm the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests.
  - **Sweep:** the 21 files' types (allow-list: `MongoQueryProvider` fields, properties, constructor parameters and `GetTranslationOptions`; `MongoQuery.LoggedStages`; the forwarders' `Task<TOutput?>` (raw flag on the `Task` type argument); the grouping stages' `options`/`translationOptions`; `FindSerializers(translationOptions)`; `SerializerMap.IsKnown(node, serializer)`; the visitor's private `IsKnown` family and null-returning helpers).
  - **Flow attributes:** `NotNullWhenAttribute(true)` on the T5 G4 outs; `NotNullIfNotNullAttribute` on `SerializerFinderVisitor.Visit`.
  - **Parity/twins:** `MongoQueryProvider` vs `IMongoQueryProviderInternal`; `MongoQuery<,>` vs `IMongoQueryableForwarder<T>` (`Task<T?>` forwarders) and `IAsyncCursorSource<T>`; `AssertAsyncTwinParity` for `MongoQuery` and `MongoQueryProvider`.
  - **Behavior (server-free, nothing executed):** a Lookup-style `new MongoQueryProvider<BsonDocument>(domain, serializer, session: null, options: null)` has null `Client`, `CollectionNamespace`, `LoggedStages`, `Session`, `Options`, `GetTranslationOptions()` (overlaps the 1n pins; keep both); `new SerializerMap().IsKnown(null, out var s)` is false with `s` null; `SerializerFinder.FindSerializers(lambdaBody, translationOptions: null, map)` deduces an `Int32Serializer` for `x => x.Id + 1` over a private document class with an unregistered class map built locally; `MethodCallSerializerDeducers.GetSerializerDeducer(unknownMethod)` is null.
  - **Run** the contract filter on net10.0: state FAIL, behavior pass.
- [ ] **Step 3 (GREEN):** enable, annotate, log rows.
- [ ] **Step 4:** Standard task procedure (contract classes: the new one, `NullableRootLinqMqlContractTests`, `NullableRootDefinitionsContractTests`, `NullableRootOptionsContractTests`). Expected: zero warnings; no consumer edit; contract tests pass on all three TFMs; public surface unchanged; guard **1482**; the 123 files fully annotated (the `comm` survey of `Linq3Implementation` minus `Ast`/`Translators` is empty).
- [ ] **Step 5:** commit `CSHARP-0000: Annotate the Linq3 serializer finders and query provider for nullable reference types`.

---

### Task 6: Final reviews, then the code fix wave (before the docs; may be skipped)

**Run the final reviews first.** They run in parallel, each on its own `git archive` copy under `/private/tmp/nrt-scratch/2g-final-<reviewer>/`, over `BASE_T1..HEAD_T5`, and never run a mutating git command or create files in the repo:
- **opus whole-pass reviewer:**
  - IL base vs head on net10.0 + net472 for `MongoDB.Driver.dll` (Release) with the header-keeping normalizer, and the **complete** artifact list: counts per kind and per TFM, every `.interfaceimpl` carrier named, the non-zero type-argument blobs, the G5 base-type blobs and the G6 constraint metadata, the flow attributes, and the informational `.param` +/- per TFM (sum the per-task counts before stating a total);
  - the strip-annotation diff;
  - every `!` by removal on four TFMs (expected list of about 98; wording; no `a?.B!`; no `null!`);
  - cross-task consistency of G0–G22 and of the directive-only claims;
  - the reverse-dependency table re-checked (no consumer edit);
  - the deferred task-review Minors triaged;
- **`linq-reviewer`:** all 123 files' translation behavior (dispatch identity, TFM-conditional members, partial evaluation, projection, serializer deduction, the query provider); **explicit confirmation that rendered pipelines and translation errors are unchanged** (the baseline diff of the Linq tests);
- **`bson-reviewer`:** the 30 serializers and the serializer helpers (G5, G6, G9, G10, G11); **explicit confirmation that every serializer reads and writes the same BSON**;
- **`async-reviewer`:** `MongoQuery`/`MongoQueryProvider` twins and forwarders (G20); nothing changed;
- **`security-reviewer`:** deserialization safety of the Linq3 serializers and constant handling (`$literal` quoting, `AstFieldName.IsSafe` callers untouched, `ClassMap` construction in `SerializerFinderNewExpressionSerializerCreator`); no behavior change;
- **`api-stability-reviewer`:** the public surface dump of `MongoDB.Driver.dll` filtered of nullable attributes (expected identical); confirm that no type among the 123 is reachable as public.

`diagnostics-reviewer` is not run: the 123 files contain no logging or event code.

Write `final-review.md` in the ledger folder with **every finding's full text**.

**Then, only if a finding needs a code change,** one opus (or sonnet) implementer applies every Important finding and the chosen Minors, annotation-only, in **one new commit** `CSHARP-0000: Address Pass 2g review feedback (…)`. Contract tests are updated with each change, the Standard task procedure runs, and the guard stays at **1482**. **If nothing needs a code change, record that in the ledger and skip the commit** (2b precedent). A finding that would change behavior (for example fixing a G21 bug) is **not** applied: it is recorded as pre-existing for the user (user decision 2026-12-29: record only).

---

### Task 7: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` ("Nullable annotations"):
- **Intro sentence:** the sentence that lists the covered sub-passes gains Pass 2g.
- **Status paragraph** after the Pass 2f one:
  - the 123 internal files in their five groups, the total 1,482, and that `Linq3Implementation` is annotated except `Ast` (178) and `Translators` (235);
  - 414 Driver files left oblivious (413 in `Linq3Implementation` plus `Properties/AssemblyInfo.cs`);
  - the annotated consumers touched (expected: none) and the contract-test file and its fact count (1,120 before the pass);
  - IL identical except the documented artifacts; public surface unchanged; translation output confirmed unchanged by `linq-reviewer` and serializer behavior by `bson-reviewer`.
- **Pass 2g decisions:**
  - G0–G22 with counts and file:line, marking **code vs plan** deviations;
  - every `!` with its TFMs, in a table like 2f's;
  - the flow attributes;
  - the directive-only list;
  - the **complete IL artifact list** (every kind, counts per TFM, every `.interfaceimpl` carrier, the non-zero blobs, the G5/G6 metadata, the informational `.param` counts), from the whole-pass review.
- **Signature-level changes for the 4.0 release notes (Pass 2g):** one sentence, "None: every 2g type is internal (InternalsVisibleTo does not make anything public)".
- **The "for the user's end-of-pass review" list:** G1–G22 with revert recipes. Call out G7 (bare `GetConstantValue<TValue>` vs `TValue?`), G5 (`<X?>` on 9 serializers vs bare), G1 (`MethodInfo?` on all TFMs), G3 (the `[NotNullIfNotNull]` overrides), G13 (the key cast) and G16 (the SerializerFinder hybrids).
- **Notes for later sub-passes** (new, each verified by grep at the 2g head): the "Shapes 2h/2i will meet" list below, updated to the final code; anything the tasks report.
- **Mark DONE** the carried notes in the carry-forward table (the 1e Linq note, the 1n "Pass 2 (`Linq3Implementation`)" items for `MongoQuery`, `MongoQueryProvider`, the reflection helpers and `GroupingWithOutputExpressionStageDefinitions.cs:158`; re-target the 2a projector-lambda note to 2i as a no-op). Fix stale current-state sentences that call these files oblivious. Leave historical per-pass statements, adding "now annotated in Pass 2g" pointers where a reader could be misled.
- **Pre-existing issues found (not fixed):** the confirmed G21 candidates and anything the tasks report; dead code (G22).

Root `AGENTS.md` progress sentence: 1,482 annotated; Pass 2g done (Linq3 `Misc`, `Reflection`, `Serializers`, `SerializerFinders`, root files); next is 2h (`Linq3Implementation/Ast`). The controller updates the handoff (`.superpowers/HANDOFF-nullable-reference-types.md`) and the Pass 2 roadmap, including the row 2g correction (123 files, not ~120); both stay uncommitted.

**Final-review triage list.** The docs task works from it; fill it in from `final-review.md` and `progress.md`. It is a table with one row per final-review finding and per deferred task-review Minor: id, source (reviewer + task), **full text**, and disposition (`T6 fix wave` (commit sha) / `T7 docs` (section) / `dropped` (reason) / `pre-existing` / `note for 2h/2i`). Every row must be resolved before Step 3; the docs check after T7 re-verifies the table against the final code.

- [ ] **Step 1:** write the docs from the task reports, `final-review.md`, the fix-wave report (if any) and the ledger. Every claim must be traceable; verify counts and file:line references by grep against the final code.
- [ ] **Step 2:** full verification:
  - solution build (0 warnings);
  - every Driver contract class (`FullyQualifiedName~Nullable&FullyQualifiedName~ContractTests`) on net6.0/net8.0/net10.0 (expect 1,120 + the 2g facts);
  - the 2g baseline diff;
  - guard (1482);
  - license;
  - format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Pass 2g nullable decisions`.

**Docs check** (parallel, after Task 7): the opus whole-pass reviewer (docs spot-check against the code, the triage table, counts and file:line, the complete IL artifact list), `linq-reviewer` (the translation decisions and the 2h/2i notes) and `bson-reviewer` (the serializer decisions). Fold docs-only fixes into the Task 7 commit with `git commit --amend` (re-run guard, license and format). A code finding at this stage gets its own commit, a re-verify and an amended docs commit that matches. Then ledger the pass complete (HEAD, 1,482) and update the handoff (controller).

## Shapes 2h/2i will meet (for the 2h/2i plans; verify against the final 2g code)

From the two consumer surveys (counts in `src`, excluding the 2g files):
- **G7 `GetConstantValue<TValue>` bare (112 calls):** the 9 null-testing callers (listed in G7) should write `GetConstantValue<X?>(…)`; the unchecked dereferences stay unflagged. `TryGetConstantValue` (2 calls): `[MaybeNullWhen(false)]`, true-path null possible (`ReplaceMethodToAggregationExpressionTranslator.cs:43`). If G7 is vetoed to `TValue?`, about 49 unchecked dereferences need a `!` or a check.
- **G4 outs:** every `TypeExtensions`/`MethodInfoExtensions`/`DocumentSerializerHelper`/`IBsonSerializerExtensions`/`ConvertHelper`/`SymbolTable` out is read only on the true path; two 2i callers declare an explicitly typed non-null `out Symbol symbol` (`ParameterExpressionToAggregationExpressionTranslator.cs:27`, `ParameterExpressionToFilterFieldTranslator.cs:28`): CS8600 once annotated (use `out var` or `Symbol?`).
- **G1 `MethodInfo?` members:** reached only through `Is`/`IsOneOf`/`MethodInfoSet.Create`; 2i needs nothing (probe: six enabled 2i files clean at these references).
- **G11 `SerializeValue(…, object? value)`:** the 2i callers passing `ConstantExpression.Value`, `out object?` from `OnErrorWasSet`/`OnNullWasSet`, `GetDefaultValue()` and `GetConstantValue<object>` stay clean; `SerializeValues(…, IEnumerable values)` stays non-null, so `ContainsMethodToFilterTranslator.cs:66-67`, `DocumentsMethodToPipelineTranslator.cs:49→63`, `AllWithContainsInPredicate…:59-60`, `AnyWithContainsInPredicate…:68-69` need a `!` (hybrid: a null constant throws as before).
- **G9 `MemberSerializationInfo`:** its reader (`MemberExpressionToAggregationExpressionTranslator.cs:90-104`) tests `ElementPath == null` first: clean.
- **G14:** `ConstructorInfoExtensions` takes `ConstructorInfo?` receivers, so `NewBsonDocumentExpressionToAggregationExpressionTranslator.cs:74-79` and `NewDateTimeExpressionToAggregationExpressionTranslator.cs:39-41` need no `!`; `DictionaryConstructor.IsWithIEnumerableKeyValuePairConstructor(ConstructorInfo)` stays non-null, so `NewDictionaryExpressionToAggregationExpressionTranslator.cs:32` needs a `!` (G21).
- **G12:** `LookupMethodToPipelineTranslator.cs:249` passes `session: null, options: null` (clean); `ExecutableQuery` reads `Collection`/`Database`/`Options` (`ExecutableQuery.cs:47-49`) as nullable; `UnionMethodToPipelineTranslator.cs:45-46` and `ConcatMethodToPipelineTranslator.cs:43-44` already null-check `CollectionNamespace`.
- **G5 serializers:** reached through untyped `Create(...)`; the typed holders `IBsonSerializer<long>/<int>/<BsonNull> = new WrappedValueSerializer<…>` (5 executable-query translators) stay clean because `WrappedValueSerializer<TValue>` is bare; `GroupByMethodToPipelineTranslator.cs:51` uses the typed `IGroupingSerializer.Create<TKey,TElement>` (non-null); `WindowMethodToAggregationExpressionTranslator.cs:196` casts to `ISetWindowFieldsPartitionSerializer`.
- **G16:** `TranslationContext.cs:61-79/208/213` (`FindSerializers`, `SerializerMap`, `GetSerializer`, `HasResultSerializer`) stay clean; `FindSerializers` accepts the nullable translation options.
- **G2 analogues in 2h/2i:** the same BCL net6.0+ sites (`DeclaringType`, `NewExpression.Constructor`, `MethodCallExpression.Object`, `ConstantExpression.Value`, `GetElementType`) will need the G2 wordings there too; `MemberExpressionToFilterFieldTranslator.cs:40` (`memberExpression.Expression` into the non-null `ConvertHelper.RemoveConvertToInterface`) needs a `!` (G21).
- **2a projector lambda:** no-op (see the carry-forward table).
- **G3:** `ExpressionReplacer.Replace` callers (`LookupMethodToPipelineTranslator.cs:252/306`) get a non-null result through `[NotNullIfNotNull]`.
- **`AsReadOnlyList`:** 8 Ast stage constructors call `x?.AsReadOnlyList()`; the receiver stays non-null, the result non-null.
- **`ReferenceEqualityComparer<T>`:** `AstProjectStage.cs:170`, `AstComputedDocumentExpression.cs:54` (BCL shapes; clean).

## Known pitfalls (from 2a–2f and this survey)

- **zsh:** `--include=*.cs` globs break, and a `$F` holding a file list is not word-split (`File name too long`). Run such commands under `bash -c`, or put long surveys in a script file under the scratch folder and run `bash <script>`. Start every command with `cd /Users/arthur.vickers/code/mongo-csharp-driver`, because cwd drifts. `echo ===` fails in zsh (`=` expansion): quote it.
- **A concurrent run may own the repo's `bin/obj`** (a server test run did at plan time): check first; if so, build and test in a `git archive` copy and commit from the repo.
- **Concurrency: use `git archive` copies, and never mutate git state.**
  - Reviewers, and any probe or base build that runs while the next task's implementer works in the repo, build only in `git archive` copies under `/private/tmp/nrt-scratch/<task>-review/`, never in the repo.
  - A copy has no `.git`, so SourceLink/gpg warnings are noise; the real check is 0 CS/CA/IDE warnings. Run the guard in the copy with `GIT_DIR` pointed at the repo's `.git` (read-only).
  - No reviewer or concurrent agent runs `git checkout`/`switch`/`reset`/`stash`/`restore`/`clean`/`commit`/`rebase`/`worktree`. Implementers make their `BASE` copies with `git archive` and run only their own final `git add <files>` + `git commit`.
- **Never create files in the repo root** (or anywhere in the repo outside the task's files, the contract-test file and `.superpowers/`).
- **Save each reviewer Minor's full text into `progress.md`** (task and final reviews, opus and area reviewers alike), not a paraphrase.
- **The IL normalizer must KEEP the `.interfaceimpl` and `.param constraint` lines.** Every report (and then the docs) lists the **complete** artifact set: flow attributes, every carrier, **the non-zero type-argument blobs**, the G5 base-type blobs, the G6 `notnull` metadata and the informational `.param` +/- counts per TFM, plus any blob-only change outside the pass files; never sample it. Sum the per-task counts before stating a total.
- **Expression trees:** nullable analysis runs inside expression lambdas; a `!` or an annotation inside a lambda never changes the tree (expression trees record no nullability). A reflection-capturing lambda must keep naming the same member; dispatch is by reference equality.
- **TFM-conditional members (G1)** are null on some TFMs: pin their declared state, never their value, in tests (the contract tests run on net6.0/8.0/10.0 only; net472 is covered by the build).
- **`x!` does not narrow `x` when it is an argument or an extension-method receiver:** put the `!` where the local is assigned (`var declaringType = method.DeclaringType!;`) so later reads narrow.
- **An earlier `?.` makes later reads warn**; fields are not narrowed across methods.
- **A warned argument or a non-null parameter hides later sites**: re-build after each shape change; the probe counts are lower bounds (`SerializerFinderVisitMethodCall.cs` especially).
- **`IBsonSerializer<T>` and `Expression<T>` are invariant:** a `<X?>` on a serializer held in a typed slot, or a nullable type argument in a stage definition's `TGrouping`, pushes CS8619/CS8620 into its holders (G5 keeps `IGroupingSerializer`/`ISetWindowFieldsPartitionSerializer` non-null; G13 casts at the key instead of changing `TGrouping`).
- **Do not rename fields** that tests read by reflection (`MongoQueryProvider._collection`/`_options`/`_session`).
- **Prefer no pragma** (two nullable pragmas exist, both flagged by the user); probe and record the `!` count instead.
- **`Try*` outputs take `[NotNullWhen(true)]`** (G4); a `[MemberNotNullWhen]` on a method that returns false for unrelated reasons gives CS8775.
- **Generic results:** reflection reports bare `TValue` positions as Unknown; pin them with the raw `NullableAttribute` flag; serializer base type arguments and `notnull` constraints need `System.Reflection.Metadata`.
- **Contract tests:** reflection sweeps with set-equality allow-lists and counts; behavior pins never touch a server, the network, `BsonSerializer.RegisterSerializer`/`BsonClassMap.RegisterClassMap` of a shared type, or execute a queryable.
- **`rm` is denied** (use fresh dirs only), and `/private/tmp/nrt-scratch` is wiped on reboot. Recreate the probes from this plan's recipe: `2g-plan/` directive only (`git archive` + `enable-nullable.py` over `files.txt`); `2g-plan-probe2/` = a fresh `git archive` + `enable-nullable.py` + `shapes.py`; `bucket.py`, `classify.py`, `residual.py`, `tasks.py` in `2g-plan-work/`.
- **Never pipe `dotnet format … --verify-no-changes` through `tail`**: it hides the exit code.
