# Nullable annotations: working notes

The decision log for annotating the driver for nullable reference types (4.0). It was moved verbatim out of the `AGENTS.md` files, which agents load automatically. Nothing here loads automatically, so open only what you need. The lasting rules are in the root and per-area `AGENTS.md` files.

| File | Read it when |
|---|---|
| [open-items.md](open-items.md) | Starting pass 2h, 2i or 3 |
| [decisions/](decisions/) | Changing an annotation, or reviewing rulings. One file per pass, each with its "may veto" list |
| [release-notes-4.0.md](release-notes-4.0.md) | Writing the 4.0 release notes |
| [later-notes-archive.md](later-notes-archive.md) | An older decision points to a note that isn't in the open items |
| [status-history.md](status-history.md) | You need the history of a finished pass |

## Passes

| Pass | Area |
|---|---|
| 1a-1d | `MongoDB.Bson` |
| 1e | `Core/*.cs` value types, exceptions, cursors |
| 1f | `Core/Misc`, `Core/Configuration`, `Core/Events` (public) |
| 1g | Topology, connections, sessions, authentication (public) |
| 1h | GeoJSON |
| 1i | Settings, credentials, URL, client sessions |
| 1j | Options, write models, results, errors |
| 1k | Definitions and builders |
| 1l | Client facades and fluent APIs |
| 1m | GridFS, Atlas Search, driver encryption types |
| 1n | Public LINQ surface and `Mql` |
| 1o | `MongoDB.Driver.Encryption` |
| 1p | `MongoDB.Driver.Authentication.AWS` |
| 2a | Driver root internals, `Support`, `Compression`, `Core/Misc` |
| 2b | `Core/Events`, `Core/Logging`, `Core/ConnectionPools` |
| 2c | `Core/Connections`, `Core/Servers`, `Core/Clusters` |
| 2d | `Core/Bindings`, `Core/WireProtocol` |
| 2e | `Core/Operations` |
| 2f | `Authentication` |
| 2g | `Linq3Implementation` except `Ast` and `Translators` |
| 2h | `Linq3Implementation/Ast` |
| 2i | `Linq3Implementation/Translators` |
| 3 | `MongoDB.Shared`, and nullable enabled for all of `src` instead of per file |

## Reading the moved text

- "Above", "below" and "the review list" refer to the original single-file layout. "Row N" refers to a decision log that isn't in the repository.
- "Pre-existing issue" references point to a bug list that is kept privately, outside this repository. Don't add bugs here.
- Line numbers were right when each pass was written and may have moved.

Delete this folder before the PR, once the rulings are reviewed and the release notes are used.
