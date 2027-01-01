# Nullable Reference Types — Pass 1c (MongoDB.Bson serializers, options, ID generators) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` the 20 serialization contract files in `src/MongoDB.Bson/Serialization/` plus everything in `Serialization/Serializers/` (111), `Serialization/Options/` (5) and `Serialization/IdGenerators/` (9): 145 files, with signatures that tell the truth about `null`.

**Architecture:** Same per-file opt-in as Passes 0/1a/1b. Bottom-up by dependency: contracts first (every serializer implements them), then options/ID generators, serializer base classes, scalar serializers, BsonValue serializers, polymorphic/wrapper serializers, collections, tuples. One commit per task; each builds all four TFMs with zero warnings and runs the full `MongoDB.Bson.Tests` suite. Pass 1d (class maps, conventions, attributes, registry/providers/domain) follows and is **not** touched here.

**Tech Stack:** C# 14, `net472;net6.0;net8.0;net10.0`, xUnit + FluentAssertions, the Pass 0 polyfills, `.github/scripts/check-nullable.sh`.

**Spec:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md` (uncommitted). Predecessors: Pass 0, 1a, 1b plans (done, branch `CSHARP-0000`). Read `src/MongoDB.Bson/AGENTS.md` ("Nullable annotations") first.

## Global Constraints

Identical to the Pass 1b plan's Global Constraints (read them there): four TFMs, `TreatWarningsAsErrors`, license banner, **preserve BOM/line endings**, `dotnet format` clean, stay on `CSHARP-0000`, commit subjects `CSHARP-0000: ...`, never commit under `docs/superpowers/` or `.superpowers/`, fold small fixes into the task commit (amend), annotation-only (no runtime changes except behavior-identical flow rewrites), consumers stay nullable-oblivious so the full-solution build stays at 0 warnings, `!` needs a same-line `// invariant:` comment true on every reachable path, signature changes beyond annotation recorded as `Ruling:` in the task report, `caffeinate -ims` for long runs, no MongoDB server on this machine.

Additional for this pass:
- **Public interfaces implemented by third parties and by `MongoDB.Driver`:** `IBsonSerializer`, `IBsonSerializer<TValue>`, `IBsonDocumentSerializer`, `IBsonArraySerializer`, `IBsonDictionarySerializer`, `IBsonPolymorphicSerializer`, `IChildSerializerConfigurable`, `IMultipleChildSerializersConfigurable`, `IRepresentationConfigurable`, `IRepresentationConverterConfigurable`, `IDictionaryRepresentationConfigurable`, `IHasDiscriminatorConvention`, `IBsonIdProvider`, `IIdGenerator`. **Do not add or remove members.** Annotation changes only affect nullable-aware implementers.
- `SerializerBase<TValue>` and friends are public, **widely subclassed outside Bson** (Driver has dozens). Their `virtual`/`abstract` signatures are a compatibility surface: an aware subclass gets `CS8765/CS8764` when its override's nullability disagrees. Choose signatures to minimise that (see decisions).

## Decisions for serializers (apply consistently; ledger any deviation as a Ruling)

1. **Generic `TValue` carries its own nullability; do not write `TValue?`** in `IBsonSerializer<TValue>`, `SerializerBase<TValue>` and the other generic bases (BCL precedent: `IEqualityComparer<string?>`, `Comparer<string?>`, `Task<string?>`). A serializer whose reference-type `TValue` can legitimately be null derives from `SerializerBase<string?>`-style arguments (`StringSerializer : SerializerBase<string?>`, `ObjectSerializer : SerializerBase<object?>`, `ClassSerializerBase<TClass?>`…). This is a purely compile-time change; runtime type identity is unchanged. Cost: aware code assigning `new StringSerializer()` to `IBsonSerializer<string>` sees `CS8619`; list this in the release notes.
2. **Untyped `IBsonSerializer`:** `object? Deserialize(...)`; `void Serialize(..., object? value)`. Both directions carry null in practice (BsonNull ↔ null). `ValueType` non-null.
3. **`ClassSerializerBase<TValue>` / `SealedClassSerializerBase<TValue>`** already handle BSON null specially (`Deserialize` returns null for `BsonType.Null`; `Serialize` writes null for null). Decide from the body: if the base handles null, `TValue` documented as nullable-inclusive and the subclasses' abstract hooks (`DeserializeValue`, `SerializeValue`) take/return non-null `TValue` — the base filters null before calling them. Verify per class, never assume; pin with behavior tests.
4. **Struct serializers** (`StructSerializerBase<TValue>`, scalar serializers over value types): no `?` needed; unconstrained `TValue` with value types is unaffected.
5. **Serializer-holding properties** (`IBsonSerializer ItemSerializer`, `KeySerializer`, `ValueSerializer`, `DiscriminatorConvention`…): non-null where the constructor guards or the default is created; `?` where a constructor leaves it null (e.g. `ObjectSerializer`'s discriminator convention if lazily set — verify).
6. **`Equals(object?)`**, `GetHashCode`, `ToString` per BCL.
7. **`BsonSerializationInfo`:** `ElementName` is non-null (constructor guards? verify), `Serializer` non-null, `NominalType` non-null, `SerializeValue`/`SerializeValues` take `object?` (null values are serialized); verify each against the body.
8. **ID generators:** `IIdGenerator.GenerateId(object container, object document)` returns `object` (`object?`? `NullIdChecker`/`ZeroIdChecker` return `IsEmpty` only — read each); `IsEmpty(object? id)` takes `object?` (it is called with null ids — `NullIdChecker.IsEmpty(null)` is the whole point). Container/document params: verify guards.
9. **Contexts/args:** `BsonDeserializationArgs.NominalType` non-null; `BsonSerializationContext.Writer` non-null; `BsonDeserializationContext.Reader` non-null; `BsonDeserializationContext.AllowDuplicateElementNames` etc. unchanged; `LookupSerializer`-style delegates untouched.
10. Everything else per the Pass 0/1a/1b decisions (Try* shapes, `NotNullIfNotNull`, invariant comments, `NonNull…` accessors).

## The annotation audit

As in the 1b plan, plus one serializer-specific step: for every serializer, read `Deserialize` and `Serialize` for the null paths (`BsonType.Null`, `value == null`, `ReadNull`/`WriteNull`) and pin each class's behavior in a **test that round-trips null** (`BsonSerializer.Serialize(writer, null...)` / `Deserialize` of `{ x: null }`), not just a nullability state assertion.

## Standard task procedure

Same as the 1b plan's "Standard task procedure" (copy exactly: contract tests first, Build, Suite, Bytes, Surface, Solution, Repo checks, one commit, report). Differences: tests live in `tests/MongoDB.Bson.Tests/Serialization/NullableSerializationContractTests.cs` (create in Task 1 with the same `Param`/`Return` helpers and `#if NET6_0_OR_GREATER` gating as `NullableContractTests.cs`); the guard count assertion is stated per task; scratch scripts are in `.superpowers/scratch/`.

## Review Focus

1. **Null round-trips**: for each serializer family, `Serialize(null)` and `Deserialize` of BSON null behave as before (no new throws, no new nulls) and the nullability matches (`SerializerBase<string?>` for serializers that return null).
2. **Subclass compatibility**: a nullable-aware subclass written the natural way (`class MySerializer : SerializerBase<MyType>`) must compile with no warning for `Serialize`/`Deserialize` overrides; check with a probe project (`.superpowers/scratch/probe-1c/`, nullable-enabled, referencing the built Bson).
3. **`Driver` implementers**: the full-solution build stays 0 warnings; list anything Driver subclasses whose behavior the annotated base contradicts (Pass 1 of the Driver will deal with it; just record).
4. **Collections**: `EnumerableSerializerBase<TValue,TItem>` and dictionary bases — item/key/value nullability flows from the generic arguments, never `!`.
5. **Static/shared instances** (`StringSerializer.Instance`-style, `BsonValueSerializer.Instance`, `ObjectSerializer.Instance`): non-null; lazily created statics use honest accessors.
6. **Bytes**: BOM/line endings preserved in all 145 files.

## File Structure (145 files; `ls src/MongoDB.Bson/Serialization/Serializers/*.cs | wc -l` → `111`)

| Task | Files |
|---|---|
| T1 contracts (`Serialization/`) | IBsonSerializer IBsonSerializerExtensions BsonSerializationContext BsonSerializationArgs BsonDeserializationContext BsonDeserializationArgs BsonSerializationInfo IBsonArraySerializer IBsonDocumentSerializer IBsonDictionarySerializer IBsonPolymorphicSerializer IChildSerializerConfigurable IMultipleChildSerializersConfigurable IRepresentationConfigurable IRepresentationConverterConfigurable IDictionaryRepresentationConfigurable IHasDiscriminatorConvention IHasSerializationDomain IBsonIdProvider IIdGenerator (20) |
| T2 options + id generators | `Options/`: DateOnlyDocumentFormat DictionaryRepresentation RepresentationConverter TimeOnlyUnits TimeSpanUnits; `IdGenerators/`: AscendingGuidGenerator BsonBinaryDataGuidGenerator BsonObjectIdGenerator CombGuidGenerator GuidGenerator NullIdChecker ObjectIdGenerator StringObjectIdGenerator ZeroIdChecker (14) |
| T3 serializer bases (`Serializers/`) | SerializerBase ClassSerializerBase StructSerializerBase SealedClassSerializerBase SerializerHelper AbstractClassSerializer BsonValueSerializerBase (7) |
| T4 scalar/BCL serializers | BooleanSerializer ByteSerializer CharSerializer CultureInfoSerializer DateOnlySerializer DateTimeOffsetSerializer DateTimeSerializer Decimal128Serializer DecimalSerializer DoubleSerializer GuidSerializer HalfSerializer IPAddressSerializer IPEndPointSerializer Int16Serializer Int32Serializer Int64Serializer ObjectIdSerializer RegexSerializer SByteSerializer SingleSerializer StringSerializer TimeOnlySerializer TimeSpanSerializer UInt16Serializer UInt32Serializer UInt64Serializer UriSerializer VersionSerializer (29) |
| T5 BsonValue & BSON document serializers | BsonArraySerializer BsonBinaryDataSerializer BsonBooleanSerializer BsonDateTimeSerializer BsonDecimal128Serializer BsonDocumentSerializer BsonDoubleSerializer BsonInt32Serializer BsonInt64Serializer BsonJavaScriptSerializer BsonJavaScriptWithScopeSerializer BsonMaxKeySerializer BsonMinKeySerializer BsonNullSerializer BsonObjectIdSerializer BsonRegularExpressionSerializer BsonStringSerializer BsonSymbolSerializer BsonTimestampSerializer BsonUndefinedSerializer BsonValueCSharpNullSerializer BsonValueSerializer LazyBsonDocumentSerializer PartiallyRawBsonDocumentSerializer RawBsonDocumentSerializer (25) |
| T6 polymorphic, wrapper, enum, class-map serializers | ObjectSerializer NullableSerializer UndiscriminatedActualTypeSerializer DowncastingSerializer DiscriminatedInterfaceSerializer DiscriminatedWrapperSerializer ImpliedImplementationInterfaceSerializer SerializeAsNominalTypeSerializer ElementAppendingSerializer ProjectingDeserializer BsonClassMapSerializer BsonDocumentBackedClassSerializer BsonDocumentWrapperSerializer DynamicDocumentBaseSerializer ExpandoObjectSerializer EnumSerializer KeyValuePairSerializer (17) |
| T7 collections | ArraySerializer BinaryVectorSerializer BitArraySerializer ByteArraySerializer DictionaryInterfaceImplementerSerializer DictionarySerializerBase EnumerableInterfaceImplementerSerializer EnumerableInterfaceImplementerSerializerBase EnumerableSerializerBase IEnumerableDeserializingAsCollectionSerializer IOrderedEnumerableSerializer ImmutableArraySerializer ImmutableDictionarySerializer ImmutableHashSetSerializer ImmutableListSerializer ImmutableQueueSerializer ImmutableSortedDictionarySerializer ImmutableSortedSetSerializer ImmutableStackSerializer LazyBsonArraySerializer MemorySerializer PrimitivesArrayReader PrimitivesArrayWriter QueueSerializer RawBsonArraySerializer ReadOnlyCollectionSerializer ReadOnlyCollectionSubclassSerializer ReadOnlyDictionaryInterfaceImplementerSerializer StackSerializer ThreeDimensionalArraySerializer TwoDimensionalArraySerializer (31) |
| T8 tuples | TupleSerializers ValueTupleSerializers (2) |
| T9 docs/verification | `src/MongoDB.Bson/AGENTS.md`, root `AGENTS.md` |

20+14+7+29+25+17+31+2 = 145. Annotated-file guard count after each task starting from 129: T1 149, T2 163, T3 170, T4 199, T5 224, T6 241, T7 272, T8 274.

---

### Task 1: Serialization contracts (+ contract-test file)

**Files:** the 20 T1 files; create `tests/MongoDB.Bson.Tests/Serialization/NullableSerializationContractTests.cs`.

**Interfaces:** Produces: annotated `IBsonSerializer`/`IBsonSerializer<TValue>`, contexts, args, `BsonSerializationInfo`, configurable/representation interfaces, `IIdGenerator`/`IBsonIdProvider` consumed by every later task.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: Pin decision 2 (untyped `object?`), decision 7 (`BsonSerializationInfo` guards, `SerializeValue(object?)`), decision 9, and `IBsonSerializerExtensions` (`ThrowIfNull`-style helpers? read it; `GetSerializer`/`ToBsonDocument`-like extensions get `NotNullIfNotNull` where null in → null out; extension `this` arguments non-null). Behavior: `new BsonSerializationInfo(null, ...)` throws or not — read and pin. `IIdGenerator`/`IBsonIdProvider` per decision 8 (read `IBsonIdProvider.GetDocumentId(object, out object, out Type, out IIdGenerator)` and decide `[MaybeNullWhen(false)]`/`NotNullWhen(true)` shapes for `out` params, including `id` which may be null on a successful `true`).
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **149**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON serialization contracts (+ contract-test file) for nullable reference types`.

---

### Task 2: Options and ID generators

**Files:** the 14 T2 files.

**Interfaces:** Consumes: Task 1's `IIdGenerator`. Produces: annotated `RepresentationConverter`, enums, generators consumed by serializers and (1d) class maps.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: `RepresentationConverter.Equals(object?)`; each generator's `GenerateId(object container, object document)` (decision 8: read what each returns and accepts), `IsEmpty(object? id)` on every generator (`NullIdChecker`, `ZeroIdChecker`: `IsEmpty(null)` returns true — pin it), static `Instance` properties non-null. `StringObjectIdGenerator.GenerateId` returns a string. Behavior tests call `GenerateId(null, null)` where legal.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **163**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON options and id generators for nullable reference types`.

---

### Task 3: Serializer base classes

**Files:** the 7 T3 files.

**Interfaces:** Consumes: Task 1 contracts. Produces: the annotated bases every later serializer extends — **highest-compatibility-risk task; most reviewer scrutiny**.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: `SerializerBase<TValue>` (decision 1: no `TValue?`; explicit `IBsonSerializer.Deserialize` returns `object?`, `Serialize(object? value)` — note the explicit `(TValue)value` cast: null-in for a reference TValue is legal, for a value TValue throws `NullReferenceException`/`InvalidCastException` as before; keep, comment honestly), `Equals(object?)`; `ClassSerializerBase`/`SealedClassSerializerBase` (decision 3 — read the null handling carefully; pin: null round trip; abstract `DeserializeValue` non-null return, `SerializeValue(... TValue value)`), `StructSerializerBase`, `SerializerHelper` (`Members` tables, `DeserializeMembers` delegate parameters), `AbstractClassSerializer`, `BsonValueSerializerBase<TValue>`. **Probe**: write a throwaway nullable-enabled project in `.superpowers/scratch/probe-1c/` (never committed) subclassing each public base the natural way and confirm zero warnings; record the result in the report. Where the natural subclass warns, change the base annotation, not the plan.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **170**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON serializer base classes for nullable reference types`.

---

### Task 4: Scalar and BCL-type serializers

**Files:** the 29 T4 files.

**Interfaces:** Consumes: Task 3 bases.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: Per class decide whether `TValue` is nullable-inclusive: value-type serializers need nothing; `StringSerializer`, `RegexSerializer`, `UriSerializer`, `VersionSerializer`, `CultureInfoSerializer`, `IPAddressSerializer`, `IPEndPointSerializer` are class serializers — read how they treat BSON null/`null` (they derive from `SerializerBase<T>` or `ClassSerializerBase<T>`) and set `<T?>` iff null is a reachable value. Constructors taking `BsonType representation`, `GuidRepresentation`, `DateTimeKind`, `Action` etc.: no null concerns; `IRepresentationConfigurable<T>.WithRepresentation` returns the concrete serializer, non-null. `Instance`/`static` fields non-null. Tests: null round trip for every reference-type serializer; `StringSerializer` BsonNull deserialize; `GuidSerializer` null-ish `GuidRepresentation` n/a.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **199**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON scalar and bcl-type serializers for nullable reference types`.

---

### Task 5: BsonValue and BSON-document serializers

**Files:** the 25 T5 files.

**Interfaces:** Consumes: Tasks 1, 3. Cross-ref the 1a decisions (`BsonValue` conversions, `BsonDocument` APIs).

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: `BsonValueSerializer`/`BsonValueCSharpNullSerializer` (**the C#-null ↔ BsonNull serializer**: `Serialize(null)` writes BsonNull, `Deserialize` returns null for BsonNull — `TValue` is `BsonValue?` there; the plain `BsonValueSerializer` and typed ones (`BsonStringSerializer`…) throw/handle null differently: read each, do not generalise); `Raw/Lazy/PartiallyRaw` document serializers (slice/`IByteBuffer` handling, `BsonDocument?` returns per 1a); `BsonDocumentSerializer.TryGetMemberSerializationInfo(string memberName, out BsonSerializationInfo serializationInfo)` — `[NotNullWhen(true)] out` shape (this is `IBsonDocumentSerializer`, decided in Task 1: keep identical).
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **224**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON bsonvalue and bson-document serializers for nullable reference types`.

---

### Task 6: Polymorphic, wrapper, enum and class-map serializers

**Files:** the 17 T6 files.

**Interfaces:** Consumes: Tasks 1, 3, 4, 5. `BsonClassMapSerializer` touches the (1d, still oblivious) `BsonClassMap`/`BsonMemberMap`; treat those as oblivious inputs and annotate the serializer's own members honestly. Record every spot where the answer depends on 1d (`BsonMemberMap.Serializer`, `DiscriminatorConvention`, `ClassMap` members) in the report under **Depends on 1d** for a later check.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: `ObjectSerializer` (`object?` TValue; discriminator convention + `AllowedTypes` delegates; `Instance`/`GetInstance`); `NullableSerializer<T>` (struct wrapper: null ↔ BsonNull, `TValue` is `T?` over struct — **no change to generics**, check `where T : struct` usage); `DiscriminatedInterfaceSerializer`/`DiscriminatedWrapperSerializer`/`ImpliedImplementationInterfaceSerializer`/`SerializeAsNominalTypeSerializer`/`DowncastingSerializer`/`UndiscriminatedActualTypeSerializer`/`ElementAppendingSerializer`/`ProjectingDeserializer`: constructors guarding child serializers (non-null) vs `Equals`; `BsonDocumentBackedClassSerializer` (`BsonDocumentBackedClass` is a 1d-root type: oblivious-compatible); `DynamicDocumentBaseSerializer`/`ExpandoObjectSerializer` (dynamic values, `object?` dictionaries); `EnumSerializer<TEnum>` (`TEnum : struct`); `KeyValuePairSerializer`. Null round trips pinned where the class supports null.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **241**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON polymorphic, wrapper, enum and class-map serializers for nullable reference types`.

---

### Task 7: Collection serializers

**Files:** the 31 T7 files (everything in `Serializers/` for arrays, enumerables, dictionaries, immutable/readonly collections, queue/stack, memory, binary vector, bit array, byte array, lazy/raw arrays, primitive array reader/writer, ordered enumerable).

**Interfaces:** Consumes: Tasks 1, 3, 5, 6. Produces: annotated generic collection bases whose item/key/value nullability flows from type arguments.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: `EnumerableSerializerBase<TValue, TItem>` / `ArraySerializer<T>` / `Queue`/`Stack`/`Immutable*` / `ReadOnly*`: `TItem` carries its own nullability; `new List<TItem>()` etc. need no `!`; `Deserialize` of BsonNull returns null **iff** the existing body does (`TValue` nullable-inclusive then — pin). `DictionarySerializerBase<TDictionary>`: `TryGetMemberSerializationInfo`, `ValueSerializer`/`KeySerializer`/`GetDocumentRepresentationSerializer`; `IBsonDictionarySerializer` shape from Task 1. `ByteArraySerializer`/`BitArraySerializer`/`MemorySerializer` null round trips. `PrimitivesArrayReader/Writer` (internal span helpers; annotate, no `!`). Constructor guards on child serializers stay non-null.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **272**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON collection serializers for nullable reference types`.

---

### Task 8: Tuple serializers

**Files:** `TupleSerializers.cs`, `ValueTupleSerializers.cs` (2 files, ~2,700 lines — repetitive arity-N generated shapes).

**Interfaces:** Consumes: Task 1, 3, 6.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm the scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableSerializationContractTests.cs` (state **and** behavior). Pin: Do arity 1 carefully, then apply the same shape mechanically to the rest, spot-checking arities 3 and 7 and the largest. `Tuple<T1,..>` is a class: `TValue` is `Tuple<T1,...>?` iff the body returns null for BsonNull (read); `ValueTuple` serializers are struct-based — no `?`. Per-item serializers (`Item1Serializer`…): non-null (constructor guards or default creation). Tests: one arity of each, null round trip for `Tuple<,>`.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableSerializationContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and the decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count **274**.
- [ ] **Step 5:** commit with subject `CSHARP-0000: Annotate BSON tuple serializers for nullable reference types`.

---

### Task 9: Docs and verification

**Files:** `src/MongoDB.Bson/AGENTS.md` (extend "Nullable annotations": serializer decisions 1–10, the **Signature-level changes for the 4.0 release notes** list for 1c, "Depends on 1d" items), root `AGENTS.md` (progress sentence: add `Serialization/Serializers`, `Options`, `IdGenerators` and the serialization contracts).

- [ ] **Step 1:** write the docs from the task reports and the ledger `Ruling:` lines (do not invent; every claim traceable).
- [ ] **Step 2:** full verification: solution build, Bson suite, guard (`274`), license, format, `api-surface.sh` over the whole pass (zero non-annotation signature lines apart from listed rulings).
- [ ] **Step 3:** commit `CSHARP-0000: Document BSON serialization nullable decisions`.
