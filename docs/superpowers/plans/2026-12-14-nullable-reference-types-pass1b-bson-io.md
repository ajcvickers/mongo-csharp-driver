# Nullable Reference Types — Pass 1b (MongoDB.Bson `IO/`) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Annotate every file in `src/MongoDB.Bson/IO/` (71 files: readers, writers, buffers, streams, JSON) with `#nullable enable`, with public/protected signatures that tell the truth about `null`.

**Architecture:** Same per-file opt-in as Passes 0/1a. Work bottom-up by dependency: interfaces/enums first, then buffers, streams/encodings, reader/writer bases + settings/contexts/bookmarks, then the concrete binary, document and JSON readers/writers. One commit per task; each builds all four TFMs with zero warnings and runs the full `MongoDB.Bson.Tests` suite.

**Tech Stack:** C# 14, `net472;net6.0;net8.0;net10.0`, xUnit + FluentAssertions, the Pass 0 polyfills (`NullableAttributes.cs`), `.github/scripts/check-nullable.sh`.

**Spec:** `docs/superpowers/specs/2026-12-14-nullable-reference-types-design.md` (uncommitted). Predecessors: Pass 0 and Pass 1a plans in the same folder (done, on branch `CSHARP-0000`). Decisions already made for the object model are in `src/MongoDB.Bson/AGENTS.md` ("Nullable annotations") — read it first; this pass follows it.

## Global Constraints

- Targets `net472;net6.0;net8.0;net10.0`; `TreatWarningsAsErrors=true`; every `.cs` keeps the `.github/license-header.txt` banner.
- **Preserve each file's BOM and line endings** (the 1a files had none, but do not assume; the insertion script is byte-exact). Never rewrite a whole file.
- `dotnet format CSharpDriver.sln --verify-no-changes` stays clean.
- Branch: stay on `CSHARP-0000` (stacked, user decision). Commit subjects `CSHARP-0000: ...`. Never commit under `docs/superpowers/` or `.superpowers/`. Small follow-up fixes are folded into the task commit (amend; branch unpushed).
- `T?` only where `null` is a real, reachable value for callers; a parameter whose guard clause throws `ArgumentNullException` is non-nullable; BCL precedent decides edge cases; `!` needs a same-line `// invariant: ...` comment that is **true on every reachable path** (reviewers check this rigorously — including after `Dispose`).
- **Annotation-only.** No runtime changes except behavior-identical flow-analysis rewrites. Pre-existing NullReferenceException paths (e.g. use after `Dispose`) are left as they are and the comment says so honestly.
- Consumers (`MongoDB.Driver`, `Encryption`, tests, benchmarks) are nullable-oblivious: the full-solution build must stay at 0 warnings. `IBsonReader`, `IBsonWriter`, `IByteBuffer`, `IBsonChunk`, `IBsonChunkSource`, `IElementNameValidator`, `INameDecoder` are **public interfaces implemented outside Bson** — annotating them changes warnings for nullable-aware implementers only; **do not add or remove interface members.**
- Signature changes beyond annotation (allowed in 4.0) are recorded as a `Ruling:` in the task report.
- Wrap long runs in `caffeinate -ims`; redirect long output to files and read tails.
- Driver tests that need a MongoDB server cannot run on this machine (no server). Do not work around it; say so.

## Decisions carried from Passes 0/1a (apply consistently)

- `Try*` methods: `[NotNullWhen(true)] out T? value` (reference `T`); input `string?` gets `[NotNullWhen(true)]` only when the body returns false for null. **Exception:** when a successful result can itself be null, `out T?` with no attribute (as `MapToDotNetValue`).
- When a non-null argument always yields a non-null result and null yields null, add `[return: NotNullIfNotNull(nameof(arg))]` (conversions, `ToBsonDocument`, `GetValue(name, default)`). Do this in the same task — retrofitting later is churn.
- `Equals(object?)`, `CompareTo(T?)`, `IFormatProvider?`, `params object?[]` for `string.Format`-style args.
- Fields that are legitimately null before initialisation or after `Dispose` are `T?`; read through a private `NonNull…` accessor with a **truthful** `// invariant:` comment, as in the Raw/Lazy types of 1a. Never `null!` to silence `CS8618`.
- `default(BsonElement)`-style default struct instances are outside the contract.

## The annotation audit (how every file is done)

The compiler warns about *flow* mistakes but is silent when a signature lies the other way (a parameter declared non-null whose body tolerates `null`, or a return typed non-null that can be null). Per file:

1. Insert the directive: `python3 .superpowers/scratch/enable-nullable.py <files>` (recreate the scratch scripts from the 1a plan's Task 1 Step 2 if `.superpowers/scratch/` is missing: `enable-nullable.py`, `verify-bytes.sh`, `api-surface.sh`).
2. List null-relevant lines: `grep -nE "== null|!= null|is null|is not null|\?\?|return null|= null|default\(|ArgumentNullException" <file>`.
3. For every **public/protected** reference-typed parameter, return, property, field, event decide from the body: guard that throws → non-null; body handles `null` → `?`; `return null` / `out x = null` → `?` / `[NotNullWhen]`/`[MaybeNullWhen]`. Check interface implementations against the interface and overrides against the base.
4. Build; resolve warnings (`CS8600`–`CS8604`, `CS8618`, `CS8625`, `CS8765`, `CS8767`) by fixing the annotation if wrong, otherwise the code; `!` only with a true invariant comment.
5. `internal`/`private` members are annotated in the same pass (the file is the unit).

## Standard task procedure (every task runs these; commands are literal)

- **TDD:** write the task's contract tests first and watch the state assertions fail (`Unknown` nullability before the directive). Each test asserts the nullability state (`NullabilityInfoContext`, net6+, file gated by `#if NET6_0_OR_GREATER`) **and** real behavior (e.g. `Assert.Throws<ArgumentNullException>`, null-in/null-out) — a state-only test is vacuous. Put the tests in `tests/MongoDB.Bson.Tests/IO/NullableIOContractTests.cs` (create it in Task 1 with its own `Param(MethodBase,int)`/`Return(MethodInfo)` helpers, copied from `tests/MongoDB.Bson.Tests/NullableContractTests.cs`; same license banner; same `#if NET6_0_OR_GREATER` gating with the explanatory comment about `net472`). Guard attribute lookups with `.Should().NotBeNull()` before dereferencing.
- **Build:** `dotnet build src/MongoDB.Bson/MongoDB.Bson.csproj` → `0 Warning(s)`, all four TFMs.
- **Suite:** `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0` → `Passed!`, only the 1 pre-existing skip.
- **Bytes:** `.superpowers/scratch/verify-bytes.sh <BASE> <changed src files>` → no `CHANGED` lines.
- **Surface:** `.superpowers/scratch/api-surface.sh <BASE>` → prints only `using System.Diagnostics.CodeAnalysis;` lines and body edits you can justify; list every line in the report (it does not show attribute lines — `git diff` is the authority).
- **Solution:** `caffeinate -ims dotnet build CSharpDriver.sln` → `0 Warning(s)`, `0 Error(s)`.
- **Repo checks:** `.github/scripts/check-license-headers.sh`; `dotnet format CSharpDriver.sln --verify-no-changes`; `.github/scripts/check-nullable.sh --base main` (the reported annotated-file count must rise by exactly the task's file count).
- **Commit:** one commit, explicit `git add` of the task's files + the test file (never `-A`), subject given in the task.
- **Report:** rulings (each deviation from a decision above), the `!` list with why each invariant is true, and any signature-visible change for the release notes.

## Review Focus

1. **Reader/writer state-machine and `Dispose` paths** — fields nulled in `Dispose` (`_bsonStream`, `_buffer`, `_chunks`, context stacks) read after dispose must keep their old exception; every `!` comment must say so truthfully.
2. **Public interfaces implemented outside Bson** (`IBsonReader`/`IBsonWriter`/`IByteBuffer`/chunk interfaces) — member nullability must match what the implementations (and the Driver's own implementers) actually return/accept; no members added.
3. **`out`/`ref` parameters** (`INameDecoder`, `BsonTrie.TryGetValue`, `JsonReader` helpers, `MultiChunkBuffer`) — `NotNullWhen`/`MaybeNullWhen` shape per the decisions.
4. **Strings/encodings** — `Encoding` properties on settings (`BsonBinaryReaderSettings.Encoding` etc.): defaulted vs null; `Utf8Encodings`/`CStringUtf8Encoding` null guards; `ReadString` etc. returning non-null.
5. **JSON** — `JsonReader` has many local `string base64String = null`-style variables and nullable `Guid?`: locals must be `string?` and flow-checked without behavior change; `JsonWriterSettings` indent/newline strings.
6. **Bytes** — BOM/CR preserved in all 71 files; directives present.

## File Structure (71 files; verify with `ls src/MongoDB.Bson/IO/*.cs | wc -l` → `71`)

| Task | Files (all in `src/MongoDB.Bson/IO/`, `.cs`) |
|---|---|
| T1 interfaces, enums, extensions | `IBsonReader IBsonWriter IByteBuffer IBsonChunk IBsonChunkSource IElementNameValidator INameDecoder IStreamEfficientCopyTo BsonReaderState BsonWriterState ContextType JsonOutputMode IBsonReaderExtensions IBsonWriterExtensions` (14) |
| T2 buffers & chunks | `ByteArrayBuffer ByteArrayChunk ByteBufferFactory ByteBufferSlice SingleChunkBuffer MultiChunkBuffer BsonChunkPool InputBufferChunkSource OutputBufferChunkSource ThreadStaticBuffer RawBsonSliceHelper JsonBuffer` (12) |
| T3 streams, encodings, name decoding | `BsonStream BsonStreamAdapter BsonStreamExtensions ByteBufferStream CStringUtf8Encoding EncodingHelper Utf8Encodings Utf8Helper BsonTrie TrieNameDecoder Utf8NameDecoder ArrayElementNameAccelerator BinaryPrimitivesCompat NoOpElementNameValidator` (14) |
| T4 reader/writer bases, settings, bookmarks, contexts | `BsonReader BsonWriter BsonReaderSettings BsonWriterSettings BsonBinaryReaderSettings BsonBinaryWriterSettings BsonDocumentReaderSettings BsonDocumentWriterSettings JsonReaderSettings JsonWriterSettings BsonReaderBookmark BsonBinaryReaderBookmark BsonDocumentReaderBookmark JsonReaderBookmark BsonBinaryReaderContext BsonBinaryWriterContext BsonDocumentReaderContext BsonDocumentWriterContext JsonReaderContext JsonWriterContext` (20) |
| T5 binary reader/writer | `BsonBinaryReader BsonBinaryWriter` (2) |
| T6 document reader/writer & wrappers | `BsonDocumentReader BsonDocumentWriter WrappingBsonWriter ElementAppendingBsonWriter` (4) |
| T7 JSON | `JsonReader JsonWriter JsonScanner JsonToken JsonConvert` (5) |
| T8 docs/verification | `src/MongoDB.Bson/AGENTS.md` (extend "Nullable annotations"), root `AGENTS.md` (progress sentence) |

14+12+14+20+2+4+5 = 71.

---

### Task 1: Interfaces, enums, extension classes (+ the IO contract-test file)

**Files:** the 14 T1 files; create `tests/MongoDB.Bson.Tests/IO/NullableIOContractTests.cs`.

**Interfaces:**
- Produces: the annotated `IBsonReader`/`IBsonWriter`/`IByteBuffer`/`IBsonChunk`/`IBsonChunkSource`/`IElementNameValidator`/`INameDecoder` contracts that every later task implements or consumes, and the contract-test file + helpers later tasks extend.

- [ ] **Step 1:** `git checkout CSHARP-0000`; record `BASE=$(git rev-parse HEAD)`; confirm `ls src/MongoDB.Bson/IO/*.cs | wc -l` is `71` and the scratch scripts exist.
- [ ] **Step 2 (RED):** create the test file (banner, `#if NET6_0_OR_GREATER` with the net472 comment, helpers) and write failing contract tests, state **and** behavior where an implementation exists. Pin at least these (read the real implementations — `BsonBinaryReader`/`BsonDocumentReader`/`JsonReader`, `BsonBinaryWriter` etc. — to confirm each before asserting):
  - `IBsonReader.ReadString()/ReadSymbol()/ReadJavaScript()/ReadJavaScriptWithScope()/ReadBytes()/ReadBinaryData()/ReadRegularExpression()/ReadRawBsonDocument()/ReadRawBsonArray()/ReadName(INameDecoder)` return non-null; `PushSettings(Action<BsonReaderSettings>)` parameter non-null (check implementations' guards).
  - `IBsonWriter.WriteString(string)`, `WriteSymbol`, `WriteJavaScript`, `WriteJavaScriptWithScope`, `WriteName`, `WriteBytes`, `WriteBinaryData`, `WriteRegularExpression`, `WriteRawBsonDocument/Array(IByteBuffer)` parameter nullability: decide from the implementations' guards (`BsonBinaryWriter.WriteString` forwards to `BsonStream.WriteString`, which throws for null — verify) and pin behavior with `Assert.Throws<ArgumentNullException>` where they throw.
  - `IByteBuffer`, `IBsonChunk`, `IBsonChunkSource`, `IElementNameValidator.StartDocument/ValidateElementName`, `INameDecoder.Decode(...)` — decide `Decode`'s `out string` and any `IByteBuffer?` members from the implementations.
  - Run: `dotnet test tests/MongoDB.Bson.Tests/MongoDB.Bson.Tests.csproj -f net10.0 --filter "FullyQualifiedName~NullableIOContractTests"` — state assertions FAIL, behavior assertions pass.
- [ ] **Step 3 (GREEN):** insert directives; audit and annotate the 14 files per "The annotation audit". The two `*Extensions` classes are static extension methods over the interfaces: audit each for `this` argument and optional-parameter nullability (e.g. `ReadBytes`-style helpers, `ReadStartDocument(this IBsonReader)`); `[return: NotNullIfNotNull]` where applicable.
- [ ] **Step 4:** run the Standard task procedure with `BASE`. Expected: zero warnings; suite `Passed!`; guard count `58 + 14 = 72`.
- [ ] **Step 5:** commit: `CSHARP-0000: Annotate BSON IO interfaces, enums and extensions for nullable reference types`.

---

### Task 2: Buffers and chunks

**Files:** the 12 T2 files. Test: `NullableIOContractTests.cs`.

**Interfaces:**
- Consumes: Task 1's `IByteBuffer`, `IBsonChunk`, `IBsonChunkSource`.
- Produces: annotated buffer classes consumed by Task 3 (`ByteBufferStream`) and Tasks 5–7 (readers/writers' `ReadRawBsonDocument`, `RawBsonDocument` in 1a already references `IByteBuffer`).

- [ ] **Step 1 (RED):** contract tests for distinct rules (state + behavior): constructors guarding `null` (`ByteArrayBuffer(byte[])`, `MultiChunkBuffer(IBsonChunkSource)` / `(IEnumerable<IBsonChunk>, int?, bool)`, `SingleChunkBuffer(IBsonChunk, ...)`, `ByteBufferSlice(IByteBuffer, ...)`); `ByteBufferFactory.Create(...)` overloads; `MultiChunkBuffer` fields nulled in `Dispose` (`_chunks`, `_positions`, `_chunkSource`) — behavior after dispose; `BsonChunkPool` members; `InputBufferChunkSource`/`OutputBufferChunkSource` constructors; `ThreadStaticBuffer`; `RawBsonSliceHelper`; `JsonBuffer`.
- [ ] **Step 2 (GREEN):** directives + audit + annotate. Fields nulled on dispose: `T?` + private `NonNull…` accessor with a truthful invariant comment (`ThrowIfDisposed()` first on every public path? **verify per caller**; where it is not, say so — the pre-existing NRE stays).
- [ ] **Step 3:** Standard task procedure; guard count `72 + 12 = 84`.
- [ ] **Step 4:** commit: `CSHARP-0000: Annotate BSON IO buffers and chunks for nullable reference types`.

---

### Task 3: Streams, encodings, name decoding

**Files:** the 14 T3 files. Test: `NullableIOContractTests.cs`.

**Interfaces:**
- Consumes: Task 1 interfaces, Task 2 buffers.
- Produces: `BsonStream`/`BsonStreamAdapter`/`BsonStreamExtensions` (null-checks `stream`, `encoding`, `value`), `BsonTrie<TValue>.TryGetValue(...)` (decide: `out TValue? value` vs `[MaybeNullWhen(false)] out TValue value` — generic `TValue` unconstrained → **use `[MaybeNullWhen(false)] out TValue value`**, the `Dictionary<TKey,TValue>.TryGetValue` idiom, because `TValue?` on an unconstrained generic means something different), `INameDecoder` implementations (`TrieNameDecoder`, `Utf8NameDecoder`) consumed by Tasks 4–7.

- [ ] **Step 1 (RED):** tests for: `BsonStreamExtensions` guards (`stream == null` ⇒ `ArgumentNullException`, so `this Stream stream` non-null); `BsonStreamAdapter`/`ByteBufferStream` encoding/value guards; `BsonTrie.TryGetValue` attribute shape (reflect `MaybeNullWhenAttribute` with `ReturnValue == false`; behavior: miss returns false and `default`); `Utf8Encodings`/`CStringUtf8Encoding` null guards; `Utf8Helper` members.
- [ ] **Step 2 (GREEN):** directives + audit + annotate. `ByteBufferStream`'s `_buffer` is nulled on dispose — apply the accessor/invariant pattern only if the compiler needs it; prefer `T?` with explicit checks you can show are behavior-identical.
- [ ] **Step 3:** Standard task procedure; guard count `84 + 14 = 98`.
- [ ] **Step 4:** commit: `CSHARP-0000: Annotate BSON IO streams, encodings and name decoding for nullable reference types`.

---

### Task 4: Reader/writer bases, settings, bookmarks, contexts

**Files:** the 20 T4 files. Test: `NullableIOContractTests.cs`.

**Interfaces:**
- Consumes: Tasks 1–3.
- Produces: `BsonReader`/`BsonWriter` abstract bases (overridden in Tasks 5–7: every `override` must match exactly), the settings classes (`Encoding`, `GuidRepresentation`, `Clone()`), the contexts and bookmarks. **Settings `Encoding`/string properties:** decide from setters/defaults (a setter that guards `null` ⇒ non-null).

- [ ] **Step 1 (RED):** tests for `BsonReader.ReadString()`-style virtuals vs interface; settings setters (null encoding ⇒ throws?); `Clone()` returns non-null; bookmark/context constructors; `BsonReader.Dispose`/`Close` pattern; `BsonWriter.PushSettings`/`WriteName` guards.
- [ ] **Step 2 (GREEN):** directives + audit + annotate; the abstract bases are the contract for T5–T7 — if you find an abstract/virtual signature a concrete reader cannot honor, report it as a `Ruling` and fix the base, not the subclass.
- [ ] **Step 3:** Standard task procedure; guard count `98 + 20 = 118`.
- [ ] **Step 4:** commit: `CSHARP-0000: Annotate BSON reader/writer bases, settings, bookmarks and contexts for nullable reference types`.

---

### Task 5: `BsonBinaryReader` and `BsonBinaryWriter`

**Files:** `BsonBinaryReader.cs`, `BsonBinaryWriter.cs`. Test: `NullableIOContractTests.cs`.

**Interfaces:** Consumes Tasks 1–4. Produces: nothing later tasks depend on.

- [ ] **Step 1 (RED):** tests for constructor guards (`BsonBinaryReader(Stream)`, `(Stream, settings)`, `BsonBinaryWriter(Stream)`); `Settings` property; `ReadBytes`, `ReadBinaryData`, `ReadRawBsonDocument`, `ReadName`; the `_bsonStream`/`_context` fields nulled in `Dispose` and read afterwards (behavior after dispose stays an `ObjectDisposedException` where `Disposed` is checked — pin it); writer `WriteBytes(null)`, `WriteString(null)` behavior (read the code and pin what happens).
- [ ] **Step 2 (GREEN):** directives + audit + annotate. Every `!` needs a comment true on all paths (use-after-dispose included).
- [ ] **Step 3:** Standard task procedure; guard count `118 + 2 = 120`.
- [ ] **Step 4:** commit: `CSHARP-0000: Annotate BsonBinaryReader and BsonBinaryWriter for nullable reference types`.

---

### Task 6: Document reader/writer and wrapping writers

**Files:** `BsonDocumentReader.cs`, `BsonDocumentWriter.cs`, `WrappingBsonWriter.cs`, `ElementAppendingBsonWriter.cs`. Test: `NullableIOContractTests.cs`.

**Interfaces:** Consumes Tasks 1–5. Produces: nothing later tasks depend on.

- [ ] **Step 1 (RED):** tests for `BsonDocumentReader(BsonDocument)` guard, `BsonDocumentWriter(BsonDocument)` guard and its `CurrentDocument`/`Document` property (null before/after use? read the body), `WrappingBsonWriter(IBsonWriter)`/`ElementAppendingBsonWriter` constructor guards and the delegating members (each wrapper member's nullability must equal the interface's).
- [ ] **Step 2 (GREEN):** directives + audit + annotate.
- [ ] **Step 3:** Standard task procedure; guard count `120 + 4 = 124`.
- [ ] **Step 4:** commit: `CSHARP-0000: Annotate BSON document readers/writers and wrappers for nullable reference types`.

---

### Task 7: JSON reader, writer, scanner, tokens, convert

**Files:** `JsonReader.cs` (2210 lines), `JsonWriter.cs`, `JsonScanner.cs`, `JsonToken.cs`, `JsonConvert.cs`. Test: `NullableIOContractTests.cs`.

**Interfaces:** Consumes Tasks 1–6. Produces: nothing later tasks depend on.

- [ ] **Step 1 (RED):** tests for `JsonReader(string)`/`(TextReader)`/`(JsonBuffer)` constructor guards, `JsonWriter(TextWriter)` + `Settings`; `JsonConvert.ToString/ToDouble/ToInt32/...` input nullability (read bodies: many take `string`/`object` and throw or return); `JsonToken` value properties (`StringValue`, `Lexeme`, typed `*Value`) — decide `string?` vs non-null from `JsonScanner` construction; behavior assertions through real round-trips (`new JsonReader("{ a : 1 }")`).
- [ ] **Step 2 (GREEN):** directives + audit + annotate. `JsonReader` has many local variables initialised to `null` then assigned in loops (`string base64String = null`, `string[] formats = null`, `Guid? guid = null`): make them `T?` and let flow analysis prove non-null at use, without adding `!` unless an invariant comment is true on every path.
- [ ] **Step 3:** Standard task procedure; guard count `124 + 5 = 129`. Also run the JSON-heavy existing tests explicitly once: `dotnet test ... --filter "FullyQualifiedName~Json"` (included in the full suite, but report the count).
- [ ] **Step 4:** commit: `CSHARP-0000: Annotate BSON JSON reader, writer, scanner and tokens for nullable reference types`.

---

### Task 8: Record decisions; verify the sub-pass

**Files:** `src/MongoDB.Bson/AGENTS.md` (extend "Nullable annotations"), root `AGENTS.md` (progress sentence).

- [ ] **Step 1:** Extend the "Nullable annotations" section of `src/MongoDB.Bson/AGENTS.md`: change "Annotated (Pass 1a)" to cover `IO/` too ("Not yet: `Serialization/`"), and add one bullet per IO decision actually made (read every `Ruling:` in the task reports/ledger; verify each claim against the code with grep before writing it): reader/writer interface nullability; `INameDecoder`/`BsonTrie.TryGetValue` shapes; settings `Encoding`; dispose-time nulling (what keeps its pre-existing NRE); JSON conventions. Extend the "signature-level changes for the 4.0 release notes" list with every consumer-observable IO change (verified; include third-party implementer warnings for `IBsonReader`/`IBsonWriter`/`IByteBuffer`/chunk interfaces). Keep concise; do not list internal-only types. Preserve the file's bytes/style (check first bytes before/after; no duplicate headings — re-read the section after editing).
- [ ] **Step 2:** whole-sub-pass verification (literal commands): `caffeinate -ims dotnet build CSharpDriver.sln` (0 warnings/errors); `dotnet format CSharpDriver.sln --verify-no-changes`; `.github/scripts/check-license-headers.sh`; `.github/scripts/test-check-nullable.sh | tail -1`; `.github/scripts/check-nullable.sh --base main` (expect **129 annotated files**); full Bson suite on net10.0; `for d in IO ObjectModel Exceptions; do ls src/MongoDB.Bson/$d/*.cs | xargs grep -L '^#nullable enable'; done` prints nothing.
- [ ] **Step 3:** commit: `CSHARP-0000: Document BSON IO nullable decisions`.
- [ ] **Step 4:** controller runs the final whole-branch review and the `bson-reviewer`/`api-stability-reviewer`/`async-reviewer` agents on the range (not the implementer).

---

## What comes next

Sub-pass 1c (`Serialization/Serializers`, `Options`, `IdGenerators`, ~125 files) and 1d (class maps, conventions, attributes, registry/providers, ~75 files), then the `MongoDB.Driver` areas, `Encryption`, `AWS` — each from its own plan, informed by `src/MongoDB.Bson/AGENTS.md`.
