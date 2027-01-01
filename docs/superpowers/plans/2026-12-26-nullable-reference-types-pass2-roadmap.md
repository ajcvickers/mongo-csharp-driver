# NRT Pass 2 roadmap — internal `MongoDB.Driver` files

Survey 2026-12-26 at HEAD 374d7ea4ce (guard 1022): **874** unannotated `src/MongoDB.Driver` `.cs` files
(list: regenerate with `comm` of `find` vs `grep -rl '^#nullable enable'`, run under `bash -c`, not zsh).
`Properties/AssemblyInfo.cs` is left for Pass 3. Process, rules and gotchas: HANDOFF §5-7 (unchanged).
Order is inside-out from the already-annotated surface: dependencies first so callers see real nullability,
and the carry-forward `!`/`?` lists in `src/MongoDB.Driver/AGENTS.md` land where they belong.

| Sub-pass | Scope | Files |
|---|---|---|
| 2a | root internals (`OperationContext`, `OperationContextExtensions`, `TargetFramework`, `AsyncCursorHelper`, `ClientSideProjectionSnippetsDeserializer`), `Support`, `Compression`, `Core/Misc` | ~51 |
| 2b | `Core/Logging`, `Core/Events`, `Core/ConnectionPools` | ~32 |
| 2c | `Core/Servers`, `Core/Clusters`, `Core/Connections` | ~47 |
| 2d | `Core/Bindings`, `Core/WireProtocol` | ~53 |
| 2e | `Core/Operations` (carry-forwards: MongoCollectionImpl/MongoDatabase/GridFS nullable-concern reads, `TransactionActivityScope`, `ICoreSessionInternal`, `FindAndModifyValueDeserializer`, `ClientBulkWriteOpsSectionFormatter`, `CreateSearchIndexRequest(string? name)`, `ClientBulkWriteOperation.cs:382`) | 83 (split in 2) |
| 2f | `Authentication` internals (Gssapi, Oidc, ScramSha, External, Plain, root) | ~96 |
| 2g | `Linq3Implementation` `Misc`, `Reflection`, `Serializers`, `SerializerFinders`, root files | ~120 |
| 2h | `Linq3Implementation/Ast` | 178 (split in 3) |
| 2i | `Linq3Implementation/Translators` (ExpressionToFilter 50, ExpressionToPipeline 21, ExpressionToExecutableQuery 21, aggregation-expression 138, other) | 235 (split in 4-5) |
| 3 | flip `<Nullable>enable</Nullable>` per project, delete directives, guard script and CI job, `AssemblyInfo.cs` files | — |

Each sub-pass: survey exact files → plan (opus, from the 1p/1o template) → per-task implementer + reviewers →
docs task → final reviews → ONE fix wave. Contract tests per sub-pass in `Nullable<X>ContractTests.cs`
(internal types: use `InternalsVisibleTo` reflection where the test project can see them).
