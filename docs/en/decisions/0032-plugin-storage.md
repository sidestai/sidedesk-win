# ADR-0032: Plugin storage isolation (per-plugin SQLite .db)

- Date: 2026-10-07
- Status: **S1 landed (#406: sidecar store.* persistence + uninstall cleanup); S2 landed (#414: HTML json to .db migration + native IPluginStorage) - storage isolation fully complete**
- Related: issues #406, #414; ADR-0018 (module sidecar runtime), ADR-0025 (composition root - this ADR reuses its process-exclusive resource standing exception), ADR-0031 (command bus - communication tiering, complementary to storage tiering)

> Chinese version is the single source of truth: [docs/decisions/0032-plugin-storage.md](../../decisions/0032-plugin-storage.md).

## Background

User decision (2026-10-07): **one .db file per plugin, one .db for the core; uninstall deletes the file directly - file isolation is the cleanest; cross-plugin queries use ATTACH DATABASE (be careful with cross-db write transactions); table prefixes only suit a handful of first-party plugins.**

The status quo did not match:

| Layer | Status (before S1) | Problem |
|---|---|---|
| Sidecar store.* (built into ModuleApiBus) | In-process Dictionary + moduleId/ prefix | Lost on restart (code comment admitted persistence in a later batch); prefix = a variant of table prefixes |
| HTML plugins | plugin-data/<id>.json read/written whole | Not SQLite; S2 migration |
| Native plugins | No host storage API (self-managed files) | No uninstall cleanup semantics; S2 |
| Uninstall chain | Deleted only the plugin directory | **Data residue bug**: reinstalling the same ID resurrected old data |

## Decision

### 1. The database is the namespace

One independent SQLite file per plugin/module: %LocalAppData%\SideDesk\plugin-data\<id>.db (PluginDatabaseService, KV table plugin_kv(key, value, updated_at), short-lived connections + WAL + **Pooling=false** - pooled handles make file deletion fail on Windows, and deletability is the very foundation of this architecture).

- **No table prefixes**: the db file isolates naturally; the same key in different plugins is invisible to each other
- **Core databases untouched**: sidedesk.db (15 local_* tables) and memory.db (with cross-process read-only sharing) stay as-is
- Static class (same family as LocalDbService / MemoryStoreService / ModuleApiBus.Default - the existing ADR-0025 exception for process-exclusive resources)

### 2. Uninstall deletes the file

Delete plugin (PluginSettingsViewModel.Delete, via IPluginAdminSeam.DeletePluginData) deletes <id>.db (including -wal/-shm) and the legacy <id>.json. **Reinstalling the same ID (PluginInstallPipeline) preserves data** - that is continuity, not residue.

### 3. The store.* capability family upgraded

store.set/get moved from a dictionary to per-plugin .db: behavior upgraded to **persistence** (visible across restarts; the ADR explicitly documented no compatibility - the original semantics were a stopgap that dies on restart); keys no longer get prefixed; store.delete / store.keys added (both covered by the same store.* capability declaration). Missing parameters return 3001 (no throw - a handler exception would take down the frame pump).

### 4. Cross-plugin queries: ATTACH reserved, not implemented

Cross-plugin read-only queries go through ATTACH DATABASE (safe for cross-db **reads** under WAL; **cross-db write transactions are not done** - SQLite cross-db transactions are non-atomic, an explicit no-go zone). No API until a consumption scenario exists; when it does, hang it on ModuleApiBus as a new capability family (e.g. db.attach) with the authorization gate reusing ModuleAuthorizationStore.

### 5. S2 (#414): HTML migration and native storage interface

- **HTML**: HtmlPluginDataStore's backing store switched to per-plugin .db (the whole JObject stored under the fixed key html.config, same db as the sidecar store.* raw keys but a different key space); bridge shape (getConfig/setConfig) unchanged; the legacy <id>.json is imported once into the .db on first read and then deleted (no data loss, no duplicate copy left)
- **Native**: optional interface IPluginStorageUser (same precedent as ICommandProvider; the ISideDeskPlugin contract stays unbroken) - the host injects an IPluginStorage (Get/Set/Delete/Keys) locked to the pluginId before OnLoaded, and reclaims the handle on uninstall

## Consequences

- store.* module-side semantics changed: persistence (an upgrade), keys without prefixes (transparent - modules see bare keys)
- New public class PluginDatabaseService registered in registry.json; logCategories reuses PluginLoader
- Uninstall chain behavior changed: deleting a plugin deletes its data too (within user expectations - the uninstall-deletes-the-file decision)
