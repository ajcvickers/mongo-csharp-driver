# Nullable Reference Types — Pass 1d (MongoDB.Bson class maps, conventions, attributes, registries/providers) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` the remaining 103 source files of `MongoDB.Bson` — the rest of `src/MongoDB.Bson/Serialization/` root (31), `Serialization/Conventions/` (43) and `Serialization/Attributes/` (29) — finishing `MongoDB.Bson`. (`Properties/AssemblyInfo.cs` holds only assembly attributes; leave it, and note it for Pass 3.)

**Architecture:** Same per-file opt-in as Passes 0–1c. Bottom-up: interfaces first (everything implements them), then class maps, domain/registry/providers, small root helpers, convention infrastructure and discriminators, remaining conventions, attributes. One commit per task; each builds all four TFMs with zero warnings and runs the full `MongoDB.Bson.Tests` suite.

**Tech Stack:** C# 14, `net472;net6.0;net8.0;net10.0`, xUnit + FluentAssertions, the Pass 0 polyfills, `.github/scripts/check-nullable.sh`.

**Spec:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md` (uncommitted). Predecessors: Pass 0, 1a, 1b, 1c plans (done, branch `CSHARP-0000`, HEAD `de32000a7a`). Read `src/MongoDB.Bson/AGENTS.md` ("Nullable annotations", esp. the Pass 1c decisions, "Depends on 1d" and "Signature-level changes" lists) first.

## Global Constraints

Identical to the Pass 1b plan's Global Constraints (read them there; `docs/superpowers/plans/2026-12-14-nullable-reference-types-pass1b-bson-io.md`): four TFMs, `TreatWarningsAsErrors`, license banner, **preserve BOM/line endings**, `dotnet format` clean, stay on `CSHARP-0000`, commit subjects `CSHARP-0000: ...`, never commit under `docs/superpowers/` or `.superpowers/`, fold small fixes into the task commit (amend), annotation-only (no runtime changes except behavior-identical flow rewrites), consumers (`MongoDB.Driver`, tests, benchmarks) stay nullable-oblivious so the full-solution build stays at 0 warnings, `!` needs a same-line `// invariant:` comment true on every reachable path (the "none (deliberate, unchanged)" pass-through form only where no `!`-free shape exists — try alternatives first), signature changes beyond nullability recorded as `Ruling:` in the task report, `caffeinate -ims` for long runs, no MongoDB server on this machine. Avoid broad `sed` over directories (an earlier task edited unrelated files); edit only your task's files and check `git status` before committing.

Additional for this pass:
- **Public interfaces implemented outside Bson/Driver:** `IBsonSerializationProvider`, `IBsonSerializerRegistry`, `IBsonSerializationDomain`, `IBsonClassMapRegistry`, `ICreatorSelector`, `IConvention` and the convention interfaces, `IDiscriminatorConvention` and friends, `IBsonClassMapAttribute`/`IBsonMemberMapAttribute`/`IBsonCreatorMapAttribute`/`IBsonPostProcessingAttribute`. **Do not add or remove members.**
- **Attributes are public API used by customers in source** (`[BsonElement("x")]`, `[BsonDefaultValue(null)]`, `[BsonKnownTypes(...)]`): a constructor parameter that is `null` today with meaning (e.g. `BsonDefaultValueAttribute(null)`) must be `object?`.
- **`BsonClassMap`/`BsonMemberMap`/`BsonCreatorMap`** are the most heavily used public mutable types: every property that is null before `Freeze`/initialisation or for "none" (`IdMemberMap`, `ExtraElementsMemberMap`, `BaseClassMap`, `Discriminator`, `ShouldSerializeMethod`, `IdGenerator`, `DefaultValue`, `Serializer` before lookup, ...) is `?`; setters accept null only where the body does something meaningful with it (guard wins).

## Decisions carried (apply consistently; ledger any deviation as a Ruling)

From 1a–1c (see `src/MongoDB.Bson/AGENTS.md`): `Try*` shapes `[NotNullWhen(true)] out`; `NotNullIfNotNull` for null-in/null-out; `Equals(object?)`; guard wins; fields null before init or after Dispose are `T?` with a truthful `NonNull…` accessor; `ElementName` is `string?` on `BsonSerializationInfo`; generic `TValue` carries its own nullability; `class?` constraint loosenings are attribute-only; `default(struct)` outside the contract.

Pass 1d specific starting points (the code wins — verify each against the body):
1. `IBsonSerializationProvider.GetSerializer(Type)` returns `IBsonSerializer?` (null = "not handled", providers are chained) — confirm in `BsonSerializerRegistry`/`BsonSerializationDomain`; `BsonSerializerRegistry.GetSerializer`/`BsonSerializer.LookupSerializer` return non-null (they throw).
2. `IDiscriminatorConvention.GetDiscriminator(Type nominalType, Type actualType)` returns `BsonValue?` where a convention can return null (read `ObjectDiscriminatorConvention`, `ScalarDiscriminatorConvention`, `HierarchicalDiscriminatorConvention`); `GetActualType(IBsonReader, Type nominalType)` non-null.
3. Conventions: `IConventionPack.Conventions` non-null; `ConventionRegistry.Lookup(Type)` non-null; convention name properties non-null; delegate-based conventions guard their delegates (check).
4. The four 1c "Depends on 1d" `!` invariants in `BsonClassMapSerializer` (`SetExtraElementsMember` type validation, duplicate-element-name check in `Freeze`) and the other items in `src/MongoDB.Bson/AGENTS.md` "Depends on 1d": for each, decide the 1d annotation and confirm the 1c invariant comments stay true (report; if one becomes false, fix the 1c comment in this pass and ledger it).
5. `BsonDocumentBackedClass` (passes `BsonSerializationInfo.ElementName` which is `string?` into non-null parameters): resolve honestly (a guarded local or an invariant-commented `!`); also look at the ~13 Driver sites noted in the 1c deferred list and record them (Driver is a later pass).
6. Static state (`BsonSerializer` facade, `BsonClassMap` registry statics, `ConventionRegistry`) — lazily created statics get honest accessors; threading behavior untouched.

## The annotation audit

As in the 1b/1c plans: directive insertion via `.superpowers/scratch/enable-nullable.py`, grep null-relevant lines per file, decide every public/protected member from the body, build, resolve warnings by fixing annotations first. Serialization-specific: pin each class's null behavior in a test that exercises it (not just a state assertion).

## Standard task procedure

Same as the 1b plan's (contract tests first, Build, Suite, Bytes, Surface, Solution, Repo checks, one commit, report). Tests live in `tests/MongoDB.Bson.Tests/Serialization/NullableClassMapContractTests.cs` (create in Task 1 with the same `Param`/`Return` helpers, banner and `#if NET6_0_OR_GREATER` gating as `NullableSerializationContractTests.cs`); conventions/attributes tests may go in the same file. `EnumerableSerializerTests.TestOneC/TestTwoCs` are a known pre-existing flaky pair — rerun once if only they fail. Avoid tests that mutate global registries without restoring them.

## Review Focus

1. **Provider/registry null semantics** — chained providers returning null; `LookupSerializer` throwing vs returning; domain default instance non-null.
2. **Class-map mutability** — properties set during configuration vs frozen state; freeze-time validation that the 1c `!` comments rely on.
3. **Convention callbacks** — `BsonClassMap`/`BsonMemberMap` passed to conventions are non-null; delegate conventions' ctor guards.
4. **Attributes** — named args and constructor values that legitimately take null.
5. **Consumers** — full-solution build 0 warnings; a nullable-enabled probe of everyday class-map/convention/attribute registration code (`BsonClassMap.RegisterClassMap<T>(cm => { cm.AutoMap(); cm.MapMember(x => x.P).SetDefaultValue(null); })`, `ConventionRegistry.Register`, custom conventions and providers) compiles without new warnings except those listed.
6. **Bytes** — BOM/line endings preserved in all 103 files.

## File Structure (103 files)

| Task | Files |
|---|---|
| T1 interfaces | `Serialization/`: IBsonSerializationProvider IBsonSerializerRegistry IBsonSerializationDomain IBsonClassMapRegistry ICreatorSelector; `Conventions/`: IConvention IClassMapConvention IMemberMapConvention ICreatorMapConvention IPostProcessingConvention IConventionPack IConventionRegistry IDiscriminatorConvention IHierarchicalDiscriminatorConvention IScalarDiscriminatorConvention; `Attributes/`: IBsonClassMapAttribute IBsonCreatorMapAttribute IBsonMemberMapAttribute IBsonPostProcessingAttribute (19) |
| T2 class maps | `Serialization/`: BsonClassMap BsonMemberMap BsonCreatorMap BsonDocumentBackedClass MostArgumentsCreatorSelector CreatorMapDelegateCompiler ExpressionVisitor (7) |
| T3 domain, registries, providers | `Serialization/`: BsonSerializationDomain BsonSerializer BsonSerializerRegistry BsonClassMapRegistry BsonSerializationProviderBase AttributedSerializationProvider BsonClassMapSerializationProvider BsonObjectModelSerializationProvider CollectionsSerializationProvider DiscriminatedInterfaceSerializationProvider PrimitiveSerializationProvider TypeMappingSerializationProvider (12) |
| T4 binary-vector/type helpers | `Serialization/`: BinaryVectorExtensions BinaryVectorReader BinaryVectorWriter BsonBinaryDataExtensions SerializerConfigurator TypeExtensions TypeNameDiscriminator (7) |
| T5 convention infrastructure & discriminators | `Conventions/`: ConventionBase ConventionPack ConventionRegistry ConventionRegistryInstance ConventionRunner DefaultConventionPack AttributeConventionPack DelegateClassMapConvention DelegateMemberMapConvention DelegatePostProcessingConvention HierarchicalDiscriminatorConvention ObjectDiscriminatorConvention ScalarDiscriminatorConvention StandardDiscriminatorConvention (14) |
| T6 remaining conventions | `Conventions/`: CamelCaseElementNameConvention EnumRepresentationConvention IgnoreExtraElementsConvention IgnoreIfDefaultConvention IgnoreIfNullConvention ImmutableTypeClassMapConvention LookupIdGeneratorConvention MemberDefaultValueConvention MemberNameElementNameConvention NamedExtraElementsMemberConvention NamedIdMemberConvention NamedParameterCreatorMapConvention NoIdMemberConvention ObjectSerializerAllowedTypesConvention ReadWriteMemberFinderConvention ResetClassMapConvention ResetMemberMapsConvention StringIdStoredAsObjectIdConvention StringObjectIdIdGeneratorConvention (19) |
| T7 attributes | `Attributes/`: BinaryVectorAttribute BsonConstructorAttribute BsonDateOnlyOptionsAttribute BsonDateTimeOptionsAttribute BsonDefaultValueAttribute BsonDictionaryOptionsAttribute BsonDiscriminatorAttribute BsonElementAttribute BsonExtraElementsAttribute BsonFactoryMethodAttribute BsonGuidRepresentationAttribute BsonIdAttribute BsonIgnoreAttribute BsonIgnoreExtraElementsAttribute BsonIgnoreIfDefaultAttribute BsonIgnoreIfNullAttribute BsonKnownTypesAttribute BsonMemberMapAttributeUsageAttribute BsonNoIdAttribute BsonRepresentationAttribute BsonRequiredAttribute BsonSerializationOptionsAttribute BsonSerializerAttribute BsonTimeOnlyOptionsAttribute BsonTimeSpanOptionsAttribute (25) |
| T8 docs/verification | `src/MongoDB.Bson/AGENTS.md`, root `AGENTS.md` |

Guard counts after each task (from 274): T1 293, T2 300, T3 312, T4 319, T5 333, T6 352, T7 377.

---

### Task 1: Interfaces (+ contract-test file)

**Files:** the 19 T1 files; create `tests/MongoDB.Bson.Tests/Serialization/NullableClassMapContractTests.cs`.

**Interfaces:** Produces: annotated provider/registry/domain/convention/attribute interfaces every later task implements. Use decisions 1–3.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: provider `GetSerializer(Type)` null semantics (check each in-repo implementer's behavior, incl. Driver's provider classes), `IBsonSerializationDomain`/`IBsonSerializerRegistry`/`IBsonClassMapRegistry` member shapes (read the implementers `BsonSerializationDomain`, `BsonSerializerRegistry`, `BsonClassMapRegistry`), `ICreatorSelector.SelectCreator(Type, ...)`, convention interfaces' `Apply(BsonClassMap/BsonMemberMap/BsonCreatorMap)` parameters (non-null) and discriminator conventions' `GetDiscriminator` return nullability (decision 2), attribute interfaces' `Apply` parameters.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON interfaces (+ contract-test file) for nullable reference types`.

---

### Task 2: Class maps, member maps, creator maps

**Files:** the 7 T2 files.

**Interfaces:** Consumes: Task 1. This is the highest-risk task (public mutable types; the 1c `BsonClassMapSerializer` `!` invariants depend on `SetExtraElementsMember` validation and the `Freeze` duplicate-name check).

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: property/field nullability from bodies (`BaseClassMap`, `IdMemberMap`, `ExtraElementsMemberMap`, `Discriminator`, `DiscriminatorConvention`, `CreatorMaps`, `GetMemberMap(string)`, `BsonMemberMap.Serializer/IdGenerator/DefaultValue/ShouldSerializeMethod/Setter/Getter`, `SetXxx` fluent setters' parameter nullability incl. `SetDefaultValue(null)`/`SetIdGenerator(null)`/`SetSerializer(null)`), `BsonClassMap<T>` lambdas, `Freeze()` idempotence, `BsonDocumentBackedClass` (decision 5), `CreatorMapDelegateCompiler`/`ExpressionVisitor` internals, `MostArgumentsCreatorSelector`. Verify and report the four 1c Depends-on-1d invariants (decision 4).
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON class maps, member maps, creator maps for nullable reference types`.

---

### Task 3: Domain, registries and providers

**Files:** the 12 T3 files.

**Interfaces:** Consumes: Tasks 1–2.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: decision 1 (provider null = not handled, registry/lookup non-null or throws), `BsonSerializer` static facade (`LookupSerializer<T>`, `RegisterSerializer`, `TryRegisterSerializer`, `Serialize/Deserialize` extensions, `IsTypeDiscriminated`, `LookupActualType`, `LookupDiscriminatorConvention`, `LookupIdGenerator`, `RegisterIdGenerator`, `Deserialize` overloads with `object?`), `BsonSerializationDomain` (large; default instance non-null), `TypeMappingSerializationProvider` dictionary lookups with `TryGetValue`, `AttributedSerializationProvider` (attribute lookups returning null), `CollectionsSerializationProvider`, `PrimitiveSerializationProvider`. Null round trips for `BsonSerializer.Deserialize<T>`/`Serialize` with null values.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON domain, registries and providers for nullable reference types`.

---

### Task 4: Binary-vector helpers and type helpers

**Files:** the 7 T4 files.

**Interfaces:** Consumes: Tasks 1–3.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: `BinaryVectorReader`/`BinaryVectorWriter`/`BinaryVectorExtensions`/`BsonBinaryDataExtensions` (return nullability, `byte[]`/`BsonBinaryData` handling; extension `this` arguments non-null, `NotNullIfNotNull` where null-in null-out), `TypeExtensions` (`GetTypeInfo`-style helpers, `IsNullable` etc.), `TypeNameDiscriminator` (`GetActualType(string)` returns? `GetDiscriminator(Type)`), `SerializerConfigurator`.
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON binary-vector helpers and type helpers for nullable reference types`.

---

### Task 5: Convention infrastructure and discriminator conventions

**Files:** the 14 T5 files.

**Interfaces:** Consumes: Tasks 1–4.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: `ConventionRegistry` static + `ConventionRegistryInstance` (`Lookup`, `Register`, `Remove`; non-null returns), `ConventionRunner`, `ConventionPack` (`IEnumerable<IConvention>`, `Add*`), `ConventionBase.Name`, `DefaultConventionPack.Instance` non-null, `AttributeConventionPack`, delegate conventions' constructor guards (pin), discriminator conventions (decision 2: `GetDiscriminator` null cases, `GetActualType` throws vs returns, `ElementName`, `Instance` statics, `RootClass`-style members).
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON convention infrastructure and discriminator conventions for nullable reference types`.

---

### Task 6: Remaining conventions

**Files:** the 19 T6 files.

**Interfaces:** Consumes: Tasks 1–5.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: each convention's `Apply(BsonClassMap/BsonMemberMap)` body: calls on possibly-null `IdMemberMap`/`ExtraElementsMemberMap`/`DefaultValue` etc. (Task 2 shapes; use pattern matching not `!`), name/pattern strings, `Func<...>` predicates, `StringIdStoredAsObjectIdConvention` (serializer lookups), `ImmutableTypeClassMapConvention`, `NamedParameterCreatorMapConvention`, `MemberDefaultValueConvention`, `LookupIdGeneratorConvention`, `ObjectSerializerAllowedTypesConvention`. Behavior tests: apply a convention to a class map and assert outcome incl. null-ish cases (`IgnoreIfNull`, `IgnoreIfDefault`).
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON remaining conventions for nullable reference types`.

---

### Task 7: Attributes

**Files:** the 25 T7 files.

**Interfaces:** Consumes: Tasks 1–6.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableClassMapContractTests.cs` (state **and** behavior). Pin: constructor parameters and public properties of each attribute from bodies (`BsonDefaultValueAttribute(object? defaultValue)`, `BsonElementAttribute(string? elementName)`?, `BsonDiscriminatorAttribute(string? discriminator)`, `BsonKnownTypesAttribute(params Type[])`, `BsonSerializerAttribute(Type?)`, `BsonRepresentationAttribute`, options attributes), `Apply(...)` implementations' parameters (non-null) and local flow (no `!` without a true invariant), `BsonSerializationOptionsAttribute` abstract members. Behavior tests via `BsonClassMap.AutoMap` on a class decorated with the attributes (null defaults pinned).
  Run `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableClassMapContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count per the File Structure table.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate BSON attributes for nullable reference types`.

---

### Task 8: Docs and verification

**Files:** `src/MongoDB.Bson/AGENTS.md` (extend "Nullable annotations": Pass 1d decisions, "Signature-level changes for the 4.0 release notes" for 1d, resolve the "Depends on 1d" list (each item: resolved how), note `Properties/AssemblyInfo.cs` left for Pass 3, state `MongoDB.Bson` is fully annotated), root `AGENTS.md` (progress sentence: `MongoDB.Bson` fully annotated; next the Driver).

- [ ] **Step 1:** write the docs from the task reports and ledger `Ruling:` lines (every claim traceable; verify counts by grep).
- [ ] **Step 2:** full verification: solution build, Bson suite, guard (377), license, format, `api-surface.sh` over the whole pass; additionally confirm that **every** `.cs` under `src/MongoDB.Bson` except `Properties/AssemblyInfo.cs` and `obj/` carries `#nullable enable`.
- [ ] **Step 3:** commit `CSHARP-0000: Document BSON class map, convention and attribute nullable decisions`.
