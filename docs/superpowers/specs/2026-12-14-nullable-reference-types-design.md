# Nullable Reference Types Annotation - Design

Date: 2026-12-14
Target release: 4.0 (breaking signature changes allowed, listed in release notes)

## Goal

Fully annotate the driver (`src/`) for C# nullable reference types, for two purposes:

1. Accurate consumer-facing API contracts.
2. Internal correctness (finding NullReferenceException-class bugs).

Direction is outside-in: the public surface, informed by BCL nullability precedent and expected usage, drives
annotations; internals are filled in by tracing inward over several passes. Every pass leaves the repo building and
mergeable.

## Current state

- No file in `src/` has `#nullable`; no project sets `<Nullable>`.
- ~1,900 files, ~276k lines: `MongoDB.Bson` (378 files), `MongoDB.Driver` (1,459), `MongoDB.Driver.Encryption` (48),
  `MongoDB.Driver.Authentication.AWS` (14), `MongoDB.Shared` (4).
- `TreatWarningsAsErrors=true`, `LangVersion=14`, targets `net472;net6.0;net8.0;net10.0`.
- `net472` lacks the BCL nullable attributes. Shared sources are linked per project (e.g. `Hasher.cs`).
- No PublicAPI analyzer or baseline exists.

## Approach: per-file opt-in

Projects keep nullable disabled. A file opts in with `#nullable enable` after its license header. Pass 3 flips
`<Nullable>enable</Nullable>` per project and deletes the directives.

Rejected: project-wide enable with `#nullable disable` in every file (huge mechanical PR, merge conflicts, BOM risk);
project-wide enable with suppressed/baselined warnings (conflicts with `TreatWarningsAsErrors`, hides review state).

Known cost: unannotated ("oblivious") code gives no warnings at its boundary with annotated code, so inward tracing
is by deliberate review, and new files do not default to nullable-on until Pass 3.

## Conventions

- `T?` only where `null` is a real, reachable value for callers. Where behavior and existing guard clauses disagree,
  the guard clause wins.
- Parameters that throw `ArgumentNullException` today are non-nullable.
- `!` requires a one-line comment stating the invariant.
- BCL precedent decides edge cases (`Equals(object?)`, `ToString()`, `IEnumerable<T>`, `IDictionary`).
- Serializer, convention and `BsonValue` APIs get case-by-case rules recorded in the owning area's `AGENTS.md`.
- Polyfills: `MongoDB.Shared/NullableAttributes.cs`, `#if !NET`-guarded, all `internal` (`AllowNull`, `MaybeNull`,
  `NotNull`, `NotNullWhen`, `NotNullIfNotNull`, `MemberNotNull`, ...), linked into each project like `Hasher.cs`.
- Regression guard (lightweight script/CI check): fails if an annotated file loses `#nullable enable` or a `!` has no
  justification comment.

## Passes

- **Pass 0 - infrastructure.** Polyfills, conventions in root `AGENTS.md`, guard. Done when a pilot `MongoDB.Bson`
  file compiles on all four target frameworks.
- **Pass 1 - public surface.** Annotate every public/protected signature. Order: `MongoDB.Bson`, `MongoDB.Driver` by
  functional area, Encryption, AWS. Enabling a file annotates its whole body, so internals reached by public code are
  annotated or `!`-justified as needed. Done per area when its files build with zero nullable warnings.
- **Pass 2 - trace inward.** Annotate remaining internal-only files, starting with those public code calls most.
- **Pass 3 - flip.** Enable `<Nullable>` per project, remove directives, remove the guard.
- **Tests** are out of scope; test projects stay nullable-disabled.

## Risks

- Signature changes are allowed for 4.0 but each must be listed in the 4.0 release notes.
- `MongoDB.Bson` dominates the dependency graph, so it goes first and slowly.
- Review annotation PRs per area using the `/review-areas` reviewers.
