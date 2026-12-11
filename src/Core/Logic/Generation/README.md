# Offline generation planning

`GenerationPlanner.Build(package, machineJson, observed, options, pinnedParents?)`
expands format 1 into `GenerationPlanningResult`: a typed expected project model,
a canonical plan and immutable UTF-8 artifacts. It has no Siemens/MCP dependency
and does not dispatch tools. `StageArtifacts()` writes the artifacts to the
caller-selected absolute `ArtifactRoot`, verifies hashes and refuses replacement
of different files. Planning itself has no file side effects.

The host must supply complete, identity-bound readback. `ProjectModel` adapts
devices, groups, blocks, UDTs, external sources, tables/tags, network bindings,
alarm metadata, screen designs and widgets. Native fingerprint strings are
opaque: the host must establish correspondence with the expected normalized
interface/source/library evidence, using exports or a generation record whose
native fingerprints still match readback. **An artifact SHA-256 is not a Siemens
Code/Interface fingerprint.** Copying an old generation record without verifying
the current object is insufficient. Missing evidence produces a conflict;
partial readback and wrong project identity reject the whole request.

Names use the P8-31a parser, field paths and its existing function whitelist.
`naming.<id>` checks that exact rule; every generated object's name is also
checked against an alternative rule of its kind. Kind names are `project`,
`device`, `network`, `FB`, `FC`, `DB`, `OB`, `UDT`, `instanceDb`, `tagTable`, `tag`,
`externalSource`, `blockGroup`, `typeGroup`, `tagGroup`, `deviceGroup`, `hmiGroup`,
`alarm`, `screen`, `widget`, `screenItem`. Group paths check each segment.
Case conversion, numeric parsing, padding and ordering are invariant. Recursive
naming calls are bounded to eight; expanded fields to 4096 characters. Names
are checked, not silently sanitized.

Contexts expose `machine`, `options`, `station`, `device`, `parent`, `unit`,
`signals` (present roles), `signal` (the current signal or the role map), and
`item`. `unit.tagTable`, `unit.callBlock`, `unit.hmiDb` aliases use the explicit
corresponding naming rule ids. `forEach` visits signals, immediate topology
children of the device parent, devices, stations or flattened topology by
ordinal id. `when` supports existence, equality and membership. Omitted required
signals allocate automatically; optional signals are present only when listed
in device IO. Tags expand before calls regardless of emit order.

IO pools share the physical I/Q bit address space within a station. Explicit
addresses reserve first; automatic signals allocate in station/device/role
order, first free address in pool-id order. Bit/byte/word/double/long-word widths
come from the scalar type. Overlapping pools, physical overlaps, wrong direction,
out-of-range explicit assignments and exhaustion reject expansion. IPv4 pools
use a canonical CIDR network, prefix 1..30, with usable host endpoints; explicit
IPs reserve before automatic stations. Number pools are keyed by declared range
id and kind; `seq()` uses `sequence`, `seq(id)` uses that range, and repeated
evaluation for the same emit/item returns the same number. Alarm numbering adds
the `alarms` range and expands its numbering template. No step relies on a TIA
automatically returned number.

Inherited packages require explicitly supplied, uniquely pinned parents.
`EffectiveGenerationPackage.Resolve` walks the declared chain, replaces entries
by whole id (device rules by deviceType), retains resources under their owning
package/version, rewrites inherited resource/type references and validates the
effective package again. Its content hash binds all parent manifests/resources.
Dependency discovery and version solving remain package-management work. A type
selects the **first declared matching implementation**; a later library variant
does not silently override an earlier SCL fallback.

SCL implementation files must contain named FB/FC/DB/UDT declarations. Files are
split at declaration boundaries so an identical existing object is never
reimported as part of another missing object. The primary logical type must have
one declaration of its kind. Comments/string literals cannot invent declarations;
quoted type/call/global references resolve in the expected model. Generated
instance DBs and call FCs use deterministic LF SCL. Bindings permit literals,
absolute I/Q addresses and quoted symbolic member paths, with no expressions or
injected statements. Interface roles resolve to parameter names; OUT uses `=>`,
IN/IN_OUT use `:=`. Calls depend on their types/instances and bound tags/blocks.

Comparison is by a case-insensitive station/kind/name key (PLC-wide tag names
include table placement in the comparison). Missing objects create; identical
objects skip; differing/unverified objects conflict. Unrelated occupied IO,
slot, IP, block/alarm numbers also conflict. No update/overwrite operation is
generated. External-source readback permits replanning after import succeeded
but generation failed. A completely matching existing snapshot yields no steps.

Dependencies use the same MIT `ImportDependencyPlanner` as
`PlanArtifactImportOrder`. Its tool API keeps the 256-item bound; the separately
compiled generation namespace admits 10000 graph nodes. Dependency ordering
overrides phase priority (call FCs depend on the later `plcTags` phase). Stable
step ids, `dependsOn`, canonical argument digests and artifact hashes are included
in the P8-31a plan hash. Plan id derives from package/machine/readback/options;
neither clock, random ids, OS paths nor current culture are consulted.

Availability reads the embedded explicit release rosters and behavior family
tables; it neither guesses by name nor promotes tool presence to native
acceptance. A needed unavailable tool or unresolved mapping blocks its entire
phase, then dependent phases. Conflicting prerequisites likewise block dependent
phases. Existing identical prerequisites remain usable. New projects explicitly
create; existing V20/V21 plans archive the saved project before changes. The
archive preserves the target binding, unlike SaveProjectCopy. Compile and save
are explicit final actions. Apply must preview/preflight and verify every digest
and identity again; it is not implemented here.

Mappings with insufficient format-1 information are reported in `unavailable`,
with their expected objects retained: IP/PROFINET writes need exact writable
attributes; non-PLC group categories need bindings; organization blocks need
concrete event interfaces; alarm metadata needs Program_Alarm or HMI tag/class
bindings and an import resource; widgets need a complete screen layout/interface
design. A `hmi.screen` emit with complete `screen`/`items` JSON expands/checks all
item names and maps Ensure + Apply. Mode metadata is descriptive; unit rules emit
its implementation/data types and calls. Static HMI definitions are referenced by
device emits rather than instantiated without a station/unit binding.

Library placement (P8-31f) uses the existing instantiate tools. A `globalLibrary`
FB/FC maps to `ManageLibraryTypeVersion(action=instantiate)` and a `masterCopy`
FB/FC to `ManageLibraryMasterCopy(action=instantiate, targetKind=block)`, both
with their own WritePreview and `planHash` inside the one approved run; library
UDTs map to `ManagePlcDocuments(createFromLibraryType|createFromMasterCopy,
objectKind=type, name)`, which only V20/V21 have. Library UDTs have their own
phase `plcLibraryTypes` between `plcTypes` and `plcLibrary`, listed in a plan only
when it is used, so an unavailable library UDT never blocks SCL UDTs; dependent
library blocks become unavailable through their dependencies. A type's `requires`
become step dependencies (UDT -> callee -> caller); a required type that no device
emits is placed at the root, and a `requires` edge that closes a cycle (also through
SCL calls) makes its library entry unavailable with the cycle named. The planner
lists the libraries it needs in `LibraryRequests`; the host then reads
`ManageGlobalLibrary(action=list)`, `GetLibraryType` and
`ManageLibraryMasterCopy(action=read)` and plans again. The
list read has no file paths, so an open library matches when its name equals the
file name of `fileNames[release]` without extension; several matches are refused.
The version is the highest `Committed` one inside `versionRange`. It is a step
argument, so it changes the plan hash, but neither it nor the library name is part
of the object fingerprint: placed objects stay owned when the library is closed
or a newer version appears. For master copies the host reads `GetLibraryOverview`
once per library; each master copy must contain exactly the expected block. A
library that is not open, a missing type, version or master copy makes the entry
unavailable with the read and the fix; generation never opens, upgrades, saves or
archives a library, and `copyMode`/`updatePathsMode` stay empty.

The planning host must call `StageArtifacts` before approval. StageImportFiles
returns an execution-created identity, so it cannot
be inserted into a fixed plan and fed into later arguments without replanning.
P8-31d/e must integrate these files with session-owned staging/cleanup and bind
native import previews, backup prerequisites and target paths before Apply.
