# Nullable Reference Types — Pass 1h (MongoDB.Driver GeoJSON object model) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate with `#nullable enable` all 61 files under `src/MongoDB.Driver/GeoJsonObjectModel/` (32 object-model files + 29 in `Serializers/`; every file declares a public type). The folder is self-contained.

**Architecture:** Same per-file opt-in as Passes 0–1g. Bottom-up: coordinates → bounding box/CRS/args/bases → concrete geometries/features/`GeoJson` factory → serializers (values first, then object/geometry/feature serializers and dispatchers). One commit per task; each builds all four TFMs with zero warnings and runs the new contract tests on net6.0/net8.0/net10.0.

**Spec / roadmap:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md`; `docs/superpowers/plans/2026-12-16-nullable-reference-types-driver-roadmap.md`. Predecessors: Pass 0, 1a–1g (branch `CSHARP-0000`, HEAD `8fe5205e13`, pushed; do NOT push from tasks). Read `src/MongoDB.Bson/AGENTS.md`, `src/MongoDB.Driver/AGENTS.md` "Nullable annotations" (incl. "Notes for later sub-passes") and `src/MongoDB.Driver/GeoJsonObjectModel/AGENTS.md` first.

## Global Constraints

Identical to the Pass 1g plan's Global Constraints (`docs/superpowers/plans/2026-12-17-nullable-reference-types-pass1g-driver-topology-sessions.md`) and the shared guides `.superpowers/sdd/driver-implementer-guide.md` and `.superpowers/sdd/driver-reviewer-guide.md`: four TFMs, `TreatWarningsAsErrors`, preserve BOM/line endings per file, `dotnet format` clean, stay on `CSHARP-0000`, commit subjects `CSHARP-0000: ...`, nothing under `docs/superpowers/` or `.superpowers/` committed, annotation-only (no runtime change except behavior-identical flow rewrites), consumers stay oblivious (full-solution build 0 warnings), `!` needs a same-line true `// invariant:` comment, no server on this machine (contract tests must not connect), **run the contract class on net6.0, net8.0 and net10.0 before reporting**. Contract tests live in `tests/MongoDB.Driver.Tests/GeoJsonObjectModel/NullableGeoJsonContractTests.cs` (create in Task 1: banner, `#if NET6_0_OR_GREATER` + net472 comment, `Param`/`Return` helpers copied from `tests/MongoDB.Driver.Tests/Core/NullableTopologyContractTests.cs`); run with `--filter "FullyQualifiedName~NullableGeoJsonContractTests"`.

## Decisions carried (the code wins; ledger deviations as Rulings)

From Bson, 1e–1g (AGENTS.md files and `.superpowers/sdd/*/progress.md` ledgers): guard → non-null; null meaningful → `?`; unguarded-by-convention non-null iff every in-repo PRODUCT creator passes non-null and the member is semantically required; `Equals(object?)`; `Ensure.*` narrows; generic `TValue` carries its own nullability (bare `T` for caller-chosen generics; class serializers follow the Bson `ClassSerializerBase` decision); pass-through `!` only where no `!`-free behavior-identical shape exists.

Pass 1h starting points (verify against bodies and creators):
1. **`GeoJsonObjectArgs<T>`/`GeoJsonFeatureArgs<T>`** are mutable carriers whose properties default to null (`BoundingBox`, `CoordinateReferenceSystem`, `ExtraMembers`, feature `Id`/`Properties`) → `?`. The `GeoJsonObject<T>` ctor takes `args` that may be null (check `args == null` handling); stored fields mirror these.
2. **`GeoJsonFeature<T>.Geometry`** — RFC 7946 allows null geometry; read the ctor/serializer before deciding.
3. **Serializer nullability**: the serializers derive from `ClassSerializerBase<T>`; follow the Bson decision on how that base exposes `T?`; `Instance`-style statics and item-serializer ctor params.
4. **Public `GeoJson` static factory**: `params` arrays guarded; elements non-null.
5. **Known cross-area consumers** (stay oblivious, 0 warnings): `FilterDefinitionBuilder` GeoIntersects/GeoWithin/Near, `IndexKeysDefinitionBuilder.Geo2DSphere`, `PipelineStageDefinitionBuilder.GeoNear` (unannotated files).

## The annotation audit

As in 1b–1g: `python3 .superpowers/scratch/enable-nullable.py <files>`; grep null-relevant lines per file; decide every public/protected member from the body; build; fix annotations first; `!` only with a true invariant. Behavior tests per family (no server).

## Standard task procedure

As in 1g: `dotnet build src/MongoDB.Driver/MongoDB.Driver.csproj` (4 TFMs, 0 warnings) and `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings/errors); contract class on net6.0/net8.0/net10.0; existing server-free GeoJSON tests (`--filter "FullyQualifiedName~GeoJson"`); guard `.github/scripts/check-nullable.sh --base main` (start 588; counts below); license; `dotnet format --verify-no-changes`; bytes (`verify-bytes.sh`); nullable-enabled consumer probe (record warnings for the release notes).

## Review Focus

1. **Null geometry / null optional members round-trip** — feature with null geometry, `properties: null`, absent `bbox`/`crs`/extra members serialize and deserialize identically to before.
2. **Discriminator dispatch** — unknown/missing `type`; both dispatchers behave identically.
3. **Equality** — `Equals(object?)`/`GetHashCode` with null optional members.
4. **Serializer base-type nullability** — consumers registering/looking up these serializers (explicit `IBsonSerializer<GeoJsonPoint<X>>`) see no new warnings beyond the documented cost.
5. **Consumers** — full-solution build 0 warnings; nullable-enabled probe: build a polygon via `GeoJson`, use in `Builders<T>.Filter.GeoIntersects`, `GeoJsonObjectArgs` with object initializer.
6. **Bytes** — BOM/line endings preserved.

## File Structure (61 files)

| Task | Files |
|---|---|
| T1 coordinates and object-type enum | `GeoJsonObjectType.cs` `GeoJsonCoordinates.cs` `GeoJson2DCoordinates.cs` `GeoJson2DGeographicCoordinates.cs` `GeoJson2DProjectedCoordinates.cs` `GeoJson3DCoordinates.cs` `GeoJson3DGeographicCoordinates.cs` `GeoJson3DProjectedCoordinates.cs` `GeoJsonLinearRingCoordinates.cs` `GeoJsonLineStringCoordinates.cs` `GeoJsonMultiLineStringCoordinates.cs` `GeoJsonMultiPointCoordinates.cs` `GeoJsonMultiPolygonCoordinates.cs` `GeoJsonPolygonCoordinates.cs` (14) |
| T2 bounding box, CRS and object/geometry bases | `GeoJsonBoundingBox.cs` `GeoJsonCoordinateReferenceSystem.cs` `GeoJsonLinkedCoordinateReferenceSystem.cs` `GeoJsonNamedCoordinateReferenceSystem.cs` `GeoJsonObjectArgs.cs` `GeoJsonFeatureArgs.cs` `GeoJsonObject.cs` `GeoJsonGeometry.cs` (8) |
| T3 geometries, features and the `GeoJson` factory | `GeoJson.cs` `GeoJsonPoint.cs` `GeoJsonLineString.cs` `GeoJsonPolygon.cs` `GeoJsonMultiPoint.cs` `GeoJsonMultiLineString.cs` `GeoJsonMultiPolygon.cs` `GeoJsonGeometryCollection.cs` `GeoJsonFeature.cs` `GeoJsonFeatureCollection.cs` (10) |
| T4 coordinate, bounding-box and CRS serializers | `Serializers/GeoJsonCoordinatesSerializer.cs` `Serializers/GeoJson2DCoordinatesSerializer.cs` `Serializers/GeoJson2DGeographicCoordinatesSerializer.cs` `Serializers/GeoJson2DProjectedCoordinatesSerializer.cs` `Serializers/GeoJson3DCoordinatesSerializer.cs` `Serializers/GeoJson3DGeographicCoordinatesSerializer.cs` `Serializers/GeoJson3DProjectedCoordinatesSerializer.cs` `Serializers/GeoJsonLinearRingCoordinatesSerializer.cs` `Serializers/GeoJsonLineStringCoordinatesSerializer.cs` `Serializers/GeoJsonMultiLineStringCoordinatesSerializer.cs` `Serializers/GeoJsonMultiPointCoordinatesSerializer.cs` `Serializers/GeoJsonMultiPolygonCoordinatesSerializer.cs` `Serializers/GeoJsonPolygonCoordinatesSerializer.cs` `Serializers/GeoJsonBoundingBoxSerializer.cs` `Serializers/GeoJsonCoordinateReferenceSystemSerializer.cs` `Serializers/GeoJsonLinkedCoordinateReferenceSystemSerializer.cs` `Serializers/GeoJsonNamedCoordinateReferenceSystemSerializer.cs` (17) |
| T5 object/geometry/feature serializers | `Serializers/GeoJsonFeatureSerializer.cs` `Serializers/GeoJsonFeatureCollectionSerializer.cs` `Serializers/GeoJsonGeometryCollectionSerializer.cs` `Serializers/GeoJsonGeometrySerializer.cs` `Serializers/GeoJsonLineStringSerializer.cs` `Serializers/GeoJsonMultiLineStringSerializer.cs` `Serializers/GeoJsonMultiPointSerializer.cs` `Serializers/GeoJsonMultiPolygonSerializer.cs` `Serializers/GeoJsonObjectSerializer.cs` `Serializers/GeoJsonObjectSerializerHelper.cs` `Serializers/GeoJsonPointSerializer.cs` `Serializers/GeoJsonPolygonSerializer.cs` (12) |
| T6 docs/verification | `src/MongoDB.Driver/AGENTS.md`, `src/MongoDB.Driver/GeoJsonObjectModel/AGENTS.md` (if stale), root `AGENTS.md` |

14 + 8 + 10 + 17 + 12 = 61. Guard counts (from 588): T1 602, T2 610, T3 620, T4 637, T5 649.

---

### Task 1: Coordinate types and `GeoJsonObjectType`

**Files:** the 14 T1 files ; create `tests/MongoDB.Driver.Tests/GeoJsonObjectModel/NullableGeoJsonContractTests.cs`.

**Interfaces:** Produces: annotated coordinate types used by every later task. See Pass 1h decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableGeoJsonContractTests.cs` (state **and** behavior). Pin: `GeoJsonObjectType` (enum, directive only), `GeoJsonCoordinates` (abstract base: `Values` shape), the six 2D/3D coordinate types (value ctors/properties are non-null doubles; `Equals(object?)`, `GetHashCode`, `ToString`; `GeoJson2DGeographicCoordinates(double, double)` etc.), and the five composite coordinate types (`GeoJsonLineStringCoordinates<T>`, `GeoJsonLinearRingCoordinates<T>`, `GeoJsonPolygonCoordinates<T>`, `GeoJsonMultiPointCoordinates<T>`, `GeoJsonMultiLineStringCoordinates<T>`, `GeoJsonMultiPolygonCoordinates<T>`: guarded ctors for positions/rings/exterior, `Positions`/`Holes`/`Exterior` non-null, `Equals`). Behavior: guarded ctors throw `ArgumentNullException`; equality/hash of equal instances; null-argument `Equals`.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableGeoJsonContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **602**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver GeoJSON coordinate types (+ contract-test file) for nullable reference types`.

---

### Task 2: Bounding box, coordinate reference systems, args and the object/geometry bases

**Files:** the 8 T2 files.

**Interfaces:** Consumes: Task 1. Produces: annotated types used by later tasks. See Pass 1h decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableGeoJsonContractTests.cs` (state **and** behavior). Pin: `GeoJsonBoundingBox<T>` (guarded min/max), `GeoJsonCoordinateReferenceSystem` (abstract `Type`), `GeoJsonLinkedCoordinateReferenceSystem` (`Href` guard, `HrefType` optional → `string?`), `GeoJsonNamedCoordinateReferenceSystem` (`Name` guard), `GeoJsonObjectArgs<T>`/`GeoJsonFeatureArgs<T>` (mutable `{get;set;}` carriers: `BoundingBox`, `CoordinateReferenceSystem`, `ExtraMembers` null by default → `?`; `Id` and `Properties` on the feature args: `Id` is `BsonValue?`, `Properties` `BsonDocument?` — verify), `GeoJsonObject<T>` (`Type`, `BoundingBox?`, `CoordinateReferenceSystem?`, `ExtraMembers?` from args; `args` ctor argument is optional-null-tolerant — read the body: `args == null` → default args), `GeoJsonGeometry<T>`. Behavior: construct with and without args; `Equals`/`GetHashCode`/`ToString` with null and non-null optional members.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableGeoJsonContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **610**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver GeoJSON bounding box, CRS and base types for nullable reference types`.

---

### Task 3: Geometries, features and the `GeoJson` factory

**Files:** the 10 T3 files.

**Interfaces:** Consumes: Tasks 1–2. Produces: annotated types used by later tasks. See Pass 1h decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableGeoJsonContractTests.cs` (state **and** behavior). Pin: the seven geometry types (ctor `(coordinates)` and `(args, coordinates)`: `args` null allowed? `coordinates` guarded?; `Coordinates` non-null; `GeoJsonGeometryCollection<T>` `Geometries` guarded + element nullability of the list), `GeoJsonFeature<T>` (`Id`, `Properties`, `Geometry` — which are nullable by body: `geometry` may be null for features without geometry per RFC 7946; read the ctor and creators), `GeoJsonFeatureCollection<T>` (`Features` guard), and the static `GeoJson` factory (`GeoJson.Point(...)`, `Polygon(params ...)`, `Position`, `Geographic`/`Projected`… : guards on every `params` array; return types non-null). Behavior: build one of each via the factory; null-arg guards throw; `Equals` over features with/without geometry.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableGeoJsonContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **620**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver GeoJSON geometries and features for nullable reference types`.

---

### Task 4: Coordinate, bounding-box and CRS serializers

**Files:** the 17 T4 files.

**Interfaces:** Consumes: Tasks 1–3. Produces: annotated types used by later tasks. See Pass 1h decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableGeoJsonContractTests.cs` (state **and** behavior). Pin: the 13 coordinate serializers and the four bounding-box/CRS serializers: each derives from `ClassSerializerBase<T>` (the Bson 1c decision: class serializer base declares `T?`-aware `Serialize`/`Deserialize` — follow how `StringSerializer : SerializerBase<string?>` was decided; check what `ClassSerializerBase<TValue>` exposes and whether `TValue` is bare `T`); `Instance`/singleton members, ctors taking item serializers (guard? `BsonSerializer.LookupSerializer<T>()` returns non-null), `ValueType`, `Equals(object?)`/`GetHashCode`, `TryGetMemberSerializationInfo`-style members if any. Behavior (no server): round-trip each type through `ToBson`/`BsonSerializer.Deserialize` and `ToBsonDocument`; BSON null for a class type returns null via the base.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableGeoJsonContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **637**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver GeoJSON coordinate, bounding-box and CRS serializers for nullable reference types`.

---

### Task 5: Object, geometry and feature serializers

**Files:** the 12 T5 files.

**Interfaces:** Consumes: Tasks 1–4. Produces: annotated types used by later tasks. See Pass 1h decisions.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm scratch scripts exist and the previous task's commit is in place.
- [ ] **Step 2 (RED):** add contract tests to `NullableGeoJsonContractTests.cs` (state **and** behavior). Pin: `GeoJsonObjectSerializerHelper<TCoordinates>` (internal? — check; `Deserialize`/`Serialize` delegating helpers, `args` population: `ExtraMembers` null vs empty `BsonDocument`, `BoundingBox`, CRS), the seven geometry serializers, `GeoJsonFeatureSerializer<T>` (`Id`, `Properties`, `Geometry` null cases), `GeoJsonFeatureCollectionSerializer<T>`, `GeoJsonGeometryCollectionSerializer<T>`, and the two discriminator dispatchers `GeoJsonObjectSerializer<T>`/`GeoJsonGeometrySerializer<T>` (unknown `type` throws; missing discriminator). Behavior: full document round-trips including bounding box, CRS (named and linked), extra members, features with null geometry and `properties: null`; dispatcher routing by `type`; unknown type → `FormatException`.
  Run `dotnet test tests/MongoDB.Driver.Tests/MongoDB.Driver.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableGeoJsonContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** `python3 .superpowers/scratch/enable-nullable.py <files>`; audit and annotate per the annotation audit and decisions above.
- [ ] **Step 4:** run the Standard task procedure with `BASE` (contract tests on net6.0, net8.0 and net10.0). Expected: zero warnings; contract tests pass on all three; guard count **649**.
- [ ] **Step 5:** commit `CSHARP-0000: Annotate Driver GeoJSON object, geometry and feature serializers for nullable reference types`.

---

### Task 6: Docs and verification

**Files:** `src/MongoDB.Driver/AGENTS.md` (extend "Nullable annotations": Pass 1h status/decisions, release-note changes with warning codes, notes for later sub-passes (esp. `FilterDefinitionBuilder`/`IndexKeysDefinitionBuilder`/`GeoNear` consumers in 1k), pre-existing issues), `src/MongoDB.Driver/GeoJsonObjectModel/AGENTS.md` only if a statement became stale, root `AGENTS.md` progress sentence.

- [ ] **Step 1:** write the docs from the task reports and ledger lines (every claim traceable; verify counts and file:line references by grep).
- [ ] **Step 2:** full verification: solution build (0 warnings), contract classes (Core/Infrastructure/Topology/GeoJson) on net6.0/net8.0/net10.0, guard (649), license, format.
- [ ] **Step 3:** commit `CSHARP-0000: Document Driver GeoJSON nullable decisions`.
