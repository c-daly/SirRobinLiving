# Causal Observability for the SirRobin Unity Viewer

Date: 2026-07-21

Status: Approved design, pending implementation plan

## Context

SirRobin consists of two sibling projects:

- `C:\Users\cddal\SirRobin-Living`: the authoritative Python evolutionary simulation.
- `C:\Users\cddal\SirRobinLiving`: the Unity read client and visual front end.

The Python simulator owns state, time, mechanics, classifications, causal claims, and scientific meaning. Unity owns visual targets and presentation. Unity must display only facts and relationships supplied by the server. It must never infer a cause, species, mutation, classification, score, or missing value.

The current transport is a fixed `sirrobin-run3d/2` header followed by render frames. It is suitable for animation but loses structured lifecycle and causal information. Birth and death journals are flattened into display strings, much of the per-creature observation record is omitted, and the Unity DTO hard-codes a narrow set of fields. The current live connection also retains received frames in memory and does not provide sequence-based recovery.

## Goals

1. Keep the simulation view visually dominant and unobstructed when observability is closed.
2. Provide a whole-population entry point for births, deaths, server-defined lineage or species data, mutations, movement, resources, and conservation health.
3. Let the user follow supplied causal links from population-scale outcomes down to cohorts, lineages, creatures, events, transactions, fields, and source records.
4. Use the same record contract for live sessions and recorded replay.
5. Make available data discoverable without showing unsupported concepts or empty speculative panels.
6. Support TensorBoard-compatible scalar import and export without making Unity depend on TensorBoard internals.
7. Preserve a path to future pinned comparisons without implementing them in version one.

## Non-goals

- Unity will not define scientific semantics or derive simulation facts.
- Unity will not classify species or infer causal relationships.
- Version one will not provide multiple side-by-side drill-down branches.
- Version one will not build an arbitrary historical query service or telemetry database.
- TensorBoard scalar data will not gain causal links unless the source supplies those links separately.
- The design does not require permanent dashboard space beside the simulation.

## Design principles

### Server authority

The server decides which record types, metrics, labels, units, classifications, and relationships exist. Unity is a read-only renderer of those declarations and values.

Unity may:

- format supplied values and units;
- transform simulation coordinates into Unity coordinates;
- interpolate visual motion between supplied snapshots;
- filter, sort, and navigate supplied records;
- bind supplied stable IDs to Unity view targets.

Unity may not:

- calculate scientific classifications or causal claims;
- manufacture missing samples or relationships;
- treat visual interpolation as recorded data;
- silently coerce malformed or incompatible values.

### Focus and context

The world view is the overview. The interface exposes detail progressively:

`population -> time range -> outcome -> contributing records -> cohort or lineage -> creature -> causal inputs`

Complexity appears only when the user follows a link. Closing observability restores the unobstructed simulation.

### Honest absence

Unsupported data is absent. A drill-down path ends with an explicit `no further data supplied` state when the source contains no additional relationship. Unity must not replace absence with inference.

## Architecture

### Python observability components

The simulator side owns four components:

1. **Record projector**: copies authoritative state and journals into immutable observability records. It reads simulation authority but never participates in mechanics.
2. **Session writer**: appends the projected records to a durable session log.
3. **Live publisher**: sends those exact records to connected clients in sequence.
4. **TensorBoard adapters**: import or export compatible metric samples at the server boundary.

The session writer and live publisher receive the same record objects. Live and recorded modes therefore differ only by transport, not meaning.

### Unity observability components

Unity owns five components:

1. **Transport reader**: receives live records or reads a recorded session.
2. **Protocol decoder**: validates envelopes and payloads against server-declared capabilities.
3. **Record index**: indexes supplied records by session, sequence, time, record ID, subject ID, and relationship target.
4. **Causal navigator**: owns the active drill-down path, breadcrumbs, and back/forward history.
5. **Presentation layer and target registry**: renders population views and maps supplied IDs to scene objects, spatial regions, or other Unity view targets.

These components remain separate from simulation rendering. Existing creature and world presentation can register view targets without learning observability semantics.

## Protocol

### Session opening

Each connection or recording begins with a session descriptor containing:

- protocol name and version;
- session ID;
- simulation identity and optional run label;
- server capabilities;
- declared record and relationship types;
- declared metrics with labels and units;
- coordinate and time metadata;
- snapshot cadence and metric sampling metadata when supplied.

Capabilities are descriptive. Unity creates no interface for undeclared record types or metrics.

### Common record envelope

Every record has:

- `session_id`: stable session identity;
- `sequence`: monotonically increasing integer within the session;
- `record_id`: stable identity for hyperlink targets;
- `record_type`: server-declared type;
- `step`: simulation step when applicable;
- `time_s`: simulation time when applicable;
- `subjects`: supplied stable entity, cohort, lineage, field, or region references;
- `links`: typed relationships to records or subjects;
- `payload`: type-specific structured values;
- `provenance`: optional source or adapter metadata.

The server defines relationship semantics. Initial useful relationships include parent, child, member, location, caused-by, derived-from, and related-record, but the protocol does not require Unity to understand those names beyond their supplied display metadata and target IDs.

### Initial record families

The first protocol version supports only families backed by authoritative simulator data:

- periodic render snapshots;
- server-supplied population metric samples;
- typed birth records, including parent and child IDs and mutation status;
- typed death records, including cause, location, returned matter, and terminal kinematics;
- creature state and movement samples;
- genome fingerprints and full genome or developed-body records when supplied;
- feeding reports;
- axial and yaw actuation settlements;
- local sensed gradients when supplied;
- producer, dissolved, and zooplankton field snapshots;
- energy and matter ledger samples;
- world, economy, mobility, and mutation configuration provenance when supplied.

Species or speciation records appear only after the server emits an authoritative type and relationships for them.

## Data flow

### Live

1. The simulation advances independently of viewer connection state.
2. At declared observation boundaries, the projector produces records.
3. The session writer appends records durably.
4. The live publisher sends the same records in ascending sequence order.
5. Unity validates and indexes complete records.
6. The presentation layer updates only views affected by received records.
7. If the user is exploring historical data, incoming records continue buffering without changing the selected time range.
8. `Return to live` selects the newest complete sequence.

### Recorded

1. Unity opens the session descriptor and record stream.
2. It builds or loads a lightweight index.
3. The causal navigator and presenters consume the same decoded records used in live mode.

Live and recorded inputs must yield identical navigation results for the same record sequence.

## User experience

### Closed state

The simulation occupies the screen. Only a compact connection and recording indicator is visible. No permanent dashboard region is reserved.

### Peek state

A short, non-blocking event ribbon may surface important server-declared events. It uses only supplied event priority or presentation metadata. Unity does not decide scientific importance.

### Explore state

An intentional large overlay opens a population-level timeline. It includes only supplied series and event categories. The user can:

- select a time range;
- choose a supplied outcome or event category;
- open contributing records;
- follow supplied relationships;
- frame or highlight linked Unity view targets;
- move backward or forward through navigation history;
- close the overlay to restore the simulation view.

Version one has one active drill-down branch. Navigation state is immutable and serializable so pinned side-by-side branches can be added later without changing the server protocol.

### Visual encoding

- The scene provides spatial overview and context.
- Stable visual mappings are reused across views.
- Ordinary steady state recedes; salience is driven only by server-supplied priority or explicit user selection.
- Population density, distributions, flow, and cohorts replace individual labels at high population counts.
- Charts show raw server samples and declared aggregations.
- Missing samples remain gaps.
- Visual interpolation is never presented as a recorded metric.

## TensorBoard compatibility

TensorBoard handling lives outside Unity:

- Export converts server metric samples into TensorBoard-compatible scalar events.
- Import converts supported scalar series into the common record envelope with source provenance.
- Imported scalar series can appear in the population timeline.
- TensorBoard tags do not become causal relationships automatically.
- Unsupported TensorBoard data types are omitted with a visible adapter diagnostic rather than approximated.

This keeps Unity independent of protobuf and TensorBoard package details while allowing compatible logs to share the observability surface.

## Reliability and error handling

- Sequence gaps are detected and displayed.
- Reconnection requests or resumes after the last accepted sequence when the server supports it.
- Duplicate records are ignored by stable sequence and record identity.
- Malformed records are rejected with diagnostics and never partially applied.
- Unknown record types are skipped safely and counted in diagnostics.
- A protocol-version mismatch prevents misleading presentation and explains the incompatibility.
- Broken relationship targets remain visible as unresolved supplied links.
- Unity does not silently discard causal records. If capacity is exhausted, it reports the retention boundary.
- Snapshot memory is bounded independently from causal and metric retention.
- The server controls sampling and aggregation rates; Unity does not invent scientific downsampling.

## Performance and retention boundary

Version one is an append-only stream, not a query service. It supports rich navigation over records already received or present in a recording.

The boundary is explicit: if a hyperlink targets data that was neither sent nor retained, Unity cannot retrieve it. Arbitrary historical retrieval, large-scale server-side aggregation, concurrent client queries, and long-term indexed storage belong to a later query-service phase.

To delay that cliff without building a database:

- render snapshots use a bounded cache;
- causal records and relationship indexes remain compact;
- metric sampling and aggregation are server-declared;
- recordings may build local offset indexes for on-demand file reads;
- the session format supports segmentation without changing record identity.

## Testing strategy

### Python

- Contract tests for every envelope and initial payload type.
- Tests proving that projected records are copies and cannot affect mechanics.
- Sequence monotonicity and stable identity tests.
- Birth, death, mutation, movement, feeding, actuation, field, and ledger projection tests.
- Durable session round-trip tests.
- Live publisher versus recorded writer equivalence tests.
- TensorBoard adapter round-trip tests for supported scalar series.
- Tests proving unsupported or missing semantics are not fabricated.

### Unity

- Decoder tests using deterministic golden session logs.
- Capability-driven visibility tests.
- Record indexing and relationship traversal tests.
- Breadcrumb and back/forward history tests.
- Live versus recorded navigation equivalence tests.
- Reconnect, duplicate, gap, malformed-record, and unknown-type tests.
- Retention-boundary diagnostics.
- Target binding tests for creatures and spatial locations.
- Tests proving absent fields do not produce UI values or links.

### End to end

- Run a deterministic simulation, persist and stream the same session, and compare Unity navigation results.
- Select a population-level event range and follow supplied links to an individual record and Unity target.
- Disconnect and reconnect Unity without changing simulation authority or losing acknowledged sequence position.
- Import a supported TensorBoard scalar log and verify that it displays as scalar data without causal links.

## Acceptance criteria

The first implementation is complete when:

1. The simulation remains full-screen when observability is closed.
2. A recorded session and its live stream produce the same population timeline and causal links.
3. A user can start at whole-population births or deaths and hyperlink to supplied contributing records, then to linked creatures or locations.
4. Mutation status and parent-child relationships remain structured rather than flattened into text.
5. Unity shows no record type, metric, value, relationship, or classification that the server did not supply.
6. Missing relationships terminate honestly.
7. Sequence gaps and schema failures are visible.
8. At least one TensorBoard-compatible scalar series can be imported or exported through the server-side adapter.
9. Unity compile checks and deterministic protocol tests pass.

## Future extensions

- Pinned side-by-side drill-down branches.
- Server-side indexed historical queries.
- Authoritative species and speciation record types.
- Multi-run comparisons.
- Cohort and lineage topology views.
- Remote sessions and multiple simultaneous viewers.
- Additional TensorBoard data families when they can be represented without semantic loss.

