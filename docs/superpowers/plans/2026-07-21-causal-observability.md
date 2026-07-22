# Causal Observability Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a server-authoritative, append-only observability stream and an on-demand Unity causal explorer that navigates from whole-population outcomes to supplied records and Unity view targets, with equivalent live and recorded behavior and TensorBoard scalar compatibility.

**Architecture:** The Python simulator projects immutable observation records, writes them to a durable JSONL session, and publishes those exact records live. Unity validates and indexes the supplied descriptor and records, renders an on-demand population overlay, follows only server-supplied links, and binds supplied subject IDs to scene targets. TensorBoard import/export remains in Python and produces or consumes the same metric record family.

**Tech Stack:** Python 3.12, dataclasses, JSONL, sockets, pytest, TensorBoard 2.20 optional dependency; Unity 6000.5.0f1, C#, Newtonsoft.Json 3.2.1, IMGUI, Unity Test Framework 1.7.0.

## Global Constraints

- Python authority root: `C:\Users\cddal\SirRobin-Living`.
- Unity viewer root: `C:\Users\cddal\SirRobinLiving`.
- Python owns state, time, mechanics, classifications, causal claims, scientific meaning, sampling, and aggregation.
- Unity displays only supplied facts, samples, labels, units, priorities, subjects, and relationships.
- Unity may format, filter, sort, navigate, transform coordinates, and interpolate visual motion; it may not infer scientific data or fill missing samples.
- The simulation remains full-screen when observability is closed; no permanent dashboard area is reserved.
- Version one has one active drill-down path with breadcrumbs and back/forward history.
- Live and recorded inputs must yield the same record index and navigation results for the same sequence.
- Existing `sirrobin-run3d/2` recording playback remains supported while live mode moves to `sirrobin-observability/1`.
- Do not add attribution trailers to commits.
- Before editing Python, obtain write permission for `C:\Users\cddal\SirRobin-Living`; it is outside the current writable workspace.
- After every C# edit, run the Coplay `check_compile_errors` tool and fix all errors before continuing.
- After runtime or scene changes, save `Assets/Scenes/Viewer.unity` and verify the serialized values persist.

---

## File structure

### Python project

- Create `src/sirrobin/observability/__init__.py`: public observability API.
- Create `src/sirrobin/observability/protocol.py`: descriptor, metric definition, subject, link, envelope, validation, and JSON conversion.
- Create `src/sirrobin/observability/projector.py`: stateful projection from `ObservationFrame` and lifecycle journals to sequenced records.
- Create `src/sirrobin/observability/session.py`: durable JSONL writer, reader, and offset index.
- Create `src/sirrobin/observability/live.py`: resumable single-viewer TCP publisher that never controls simulation stepping.
- Create `src/sirrobin/observability/tensorboard.py`: scalar event import/export adapter.
- Create `tests/test_observability_protocol.py`.
- Create `tests/test_observability_projector.py`.
- Create `tests/observability_samples.py`: deterministic protocol fixtures shared by session, socket, and TensorBoard tests.
- Create `tests/test_observability_session.py`.
- Create `tests/test_observability_live.py`.
- Create `tests/test_observability_tensorboard.py`.
- Modify `src/sirrobin/cli.py`: delegate `serve` to the observability session pipeline and add TensorBoard conversion commands.
- Modify `tests/test_cli.py`: cover session output and conversion commands.
- Modify `pyproject.toml`: add the optional `observability` dependency group with `tensorboard>=2.20,<3`.

### Unity project

- Create `Assets/Scripts/Viewer/SirRobin.Viewer.asmdef`: focused runtime assembly for viewer and observability code.
- Create `Assets/Tests/EditMode/SirRobin.Viewer.Tests.asmdef`: EditMode test assembly.
- Create `Assets/Tests/EditMode/TestProtocolFactory.cs`: complete descriptor/record factories shared by EditMode tests.
- Create `Assets/Tests/EditMode/ProtocolDecoderTests.cs`.
- Create `Assets/Tests/EditMode/RecordIndexTests.cs`.
- Create `Assets/Tests/EditMode/NavigationHistoryTests.cs`.
- Create `Assets/Tests/EditMode/SnapshotCacheTests.cs`.
- Create `Assets/Tests/EditMode/SessionEquivalenceTests.cs`.
- Create `Assets/Scripts/Viewer/Observability/ProtocolModels.cs`: C# mirrors of the dynamic protocol envelope.
- Create `Assets/Scripts/Viewer/Observability/ProtocolDecoder.cs`: strict line decoder.
- Create `Assets/Scripts/Viewer/Observability/RecordIndex.cs`: sequence, record, subject, link, and metric indexes.
- Create `Assets/Scripts/Viewer/Observability/NavigationHistory.cs`: one-branch immutable navigation trail.
- Create `Assets/Scripts/Viewer/Observability/SnapshotCache.cs`: bounded payload retention with an explicit oldest-retained sequence.
- Create `Assets/Scripts/Viewer/Observability/SessionStreamClient.cs`: resumable background TCP reader.
- Create `Assets/Scripts/Viewer/Observability/SessionFileReader.cs`: recorded JSONL reader.
- Create `Assets/Scripts/Viewer/Observability/ObservabilitySession.cs`: shared live/file ingest pipeline.
- Create `Assets/Scripts/Viewer/Observability/ViewTargetRegistry.cs`: supplied subject ID to Unity target mapping.
- Create `Assets/Scripts/Viewer/Observability/PopulationViewModel.cs`: descriptor-driven population lanes and event categories.
- Create `Assets/Scripts/Viewer/Observability/ObservabilityOverlay.cs`: closed/peek/explore IMGUI surface.
- Modify `Assets/Scripts/Viewer/RunViewer.cs`: consume render snapshots from `ObservabilitySession`, register creature targets, focus linked targets, and remove live-frame accumulation.
- Modify `Assets/Scripts/Viewer/CreatureView.cs`: expose highlight/focus behavior without learning protocol semantics.
- Modify `Assets/Scenes/Viewer.unity`: keep live mode at `127.0.0.1:8765`, add no permanent panel, and verify assembly serialization after asmdef import.

---

### Task 1: Python protocol model

**Files:**
- Create: `src/sirrobin/observability/__init__.py`
- Create: `src/sirrobin/observability/protocol.py`
- Test: `tests/test_observability_protocol.py`

**Interfaces:**
- Produces: `PROTOCOL = "sirrobin-observability/1"`, `SubjectRef`, `RecordLink`, `MetricDefinition`, `RecordTypeDefinition`, `RelationshipDefinition`, `SessionDescriptor`, `RecordEnvelope`, `decode_line`, and `encode_line`.
- All IDs are non-empty strings; sequences are positive integers; `step` is a non-negative integer or `None`; `time_s` is finite and non-negative or `None`.

- [ ] **Step 1: Write failing validation and round-trip tests**

```python
from __future__ import annotations

import json

import pytest

from sirrobin.observability.protocol import (
    MetricDefinition,
    RecordEnvelope,
    RecordLink,
    RecordTypeDefinition,
    RelationshipDefinition,
    SessionDescriptor,
    SubjectRef,
    decode_line,
    encode_line,
)


def test_descriptor_and_record_round_trip_without_semantic_inference() -> None:
    metric = MetricDefinition("population.count", "Population", "creatures")
    descriptor = SessionDescriptor(
        session_id="run-1",
        simulation="sirrobin-living",
        metrics=(metric,),
        record_types=(
            RecordTypeDefinition("metric.sample", "Metric sample", 0),
            RecordTypeDefinition("event.birth", "Birth", 1),
        ),
        relationship_types=(
            RelationshipDefinition("parent", "Parent"),
            RelationshipDefinition("child", "Child"),
        ),
        configuration={
            "world": {"width_m": 40.0, "height_m": 20.0, "depth_m": 10.0}
        },
    )
    subject = SubjectRef("creature", "7", "creature 7")
    record = RecordEnvelope(
        session_id="run-1",
        sequence=1,
        record_id="birth:7",
        record_type="event.birth",
        step=4,
        time_s=1.0,
        subjects=(subject,),
        links=(RecordLink("parent", subject=SubjectRef("creature", "3", "creature 3")),),
        payload={"mutated": True},
        provenance={},
    )

    assert decode_line(encode_line(descriptor)) == descriptor
    assert decode_line(encode_line(record)) == record
    assert json.loads(encode_line(record))["payload"] == {"mutated": True}


def test_protocol_rejects_invalid_sequence_and_nonfinite_time() -> None:
    with pytest.raises(ValueError, match="sequence"):
        RecordEnvelope("run", 0, "r", "metric.sample", 0, 0.0, (), (), {}, {})
    with pytest.raises(ValueError, match="time_s"):
        RecordEnvelope("run", 1, "r", "metric.sample", 0, float("nan"), (), (), {}, {})
```

- [ ] **Step 2: Run the focused test and verify it fails**

Run: `uv run pytest -q tests/test_observability_protocol.py`

Expected: collection fails with `ModuleNotFoundError: No module named 'sirrobin.observability'`.

- [ ] **Step 3: Implement the immutable protocol types and strict JSON conversion**

Implement `protocol.py` with frozen, slotted dataclasses and explicit `to_dict`/`from_dict` methods. Use a top-level `kind` field containing either `session` or `record`; retain `payload` and `provenance` as JSON objects without interpreting their keys. `decode_line` must reject unknown top-level kinds, extra required-field omissions, invalid types, and non-finite floats. `encode_line` must use compact, sorted JSON and append no newline.

```python
PROTOCOL = "sirrobin-observability/1"


@dataclass(frozen=True, slots=True)
class SubjectRef:
    kind: str
    id: str
    label: str


@dataclass(frozen=True, slots=True)
class RecordLink:
    rel: str
    record_id: str | None = None
    subject: SubjectRef | None = None
    label: str = ""


@dataclass(frozen=True, slots=True)
class MetricDefinition:
    key: str
    label: str
    unit: str


@dataclass(frozen=True, slots=True)
class RecordTypeDefinition:
    key: str
    label: str
    priority: int


@dataclass(frozen=True, slots=True)
class RelationshipDefinition:
    key: str
    label: str


@dataclass(frozen=True, slots=True)
class SessionDescriptor:
    session_id: str
    simulation: str
    metrics: tuple[MetricDefinition, ...]
    record_types: tuple[RecordTypeDefinition, ...]
    relationship_types: tuple[RelationshipDefinition, ...]
    configuration: dict[str, object]
    protocol: str = PROTOCOL


@dataclass(frozen=True, slots=True)
class RecordEnvelope:
    session_id: str
    sequence: int
    record_id: str
    record_type: str
    step: int | None
    time_s: float | None
    subjects: tuple[SubjectRef, ...]
    links: tuple[RecordLink, ...]
    payload: dict[str, object]
    provenance: dict[str, object]
```

- [ ] **Step 4: Run protocol tests and quality checks**

Run: `uv run pytest -q tests/test_observability_protocol.py`

Expected: all tests pass.

Run: `uv run ruff check src/sirrobin/observability tests/test_observability_protocol.py`

Expected: `All checks passed!`.

- [ ] **Step 5: Commit the protocol model**

```powershell
git add src/sirrobin/observability tests/test_observability_protocol.py
git commit -m "feat: define observability protocol records"
```

### Task 2: Authoritative projector and causal records

**Files:**
- Create: `src/sirrobin/observability/projector.py`
- Test: `tests/test_observability_projector.py`

**Interfaces:**
- Consumes: `SessionDescriptor`, `RecordEnvelope`, `ObservationFrame`, `World.birth_journal`, and `World.death_journal`.
- Produces: `ObservabilityProjector.open(world) -> SessionDescriptor` and `ObservabilityProjector.project(world, frame) -> tuple[RecordEnvelope, ...]`.
- New lifecycle records are emitted once using journal cursors; no journal is changed or cleared.

- [ ] **Step 1: Write failing projector tests**

```python
from sirrobin.observe import observe
from sirrobin.observability.projector import ObservabilityProjector
from sirrobin.world import World


def test_projector_emits_server_metrics_snapshot_and_creature_samples() -> None:
    world = World.living_demo()
    projector = ObservabilityProjector("run-1")
    descriptor = projector.open(world)
    records = projector.project(world, observe(world))

    assert descriptor.protocol == "sirrobin-observability/1"
    assert "population.count" in {metric.key for metric in descriptor.metrics}
    assert [record.sequence for record in records] == list(range(1, len(records) + 1))
    assert {record.record_type for record in records} >= {
        "metric.sample",
        "snapshot.render",
        "snapshot.field",
        "sample.creature",
    }
    metric = next(record for record in records if record.record_type == "metric.sample")
    assert metric.payload["values"]["population.count"] == world.state.creature_count


def test_projector_emits_each_birth_once_with_authoritative_links() -> None:
    world = World.living_demo()
    projector = ObservabilityProjector("run-1")
    projector.open(world)
    projector.project(world, observe(world))
    while not world.birth_journal:
        world.step(world.economy_config.physics_ticks_per_living_update)

    first = projector.project(world, observe(world))
    second = projector.project(world, observe(world))
    births = [record for record in first if record.record_type == "event.birth"]

    assert len(births) == len(world.birth_journal)
    assert not [record for record in second if record.record_type == "event.birth"]
    assert births[0].payload["mutated"] is world.birth_journal[0].mutated
    assert {link.rel for link in births[0].links} == {"parent", "child"}
```

- [ ] **Step 2: Run the tests and verify missing implementation failure**

Run: `uv run pytest -q tests/test_observability_projector.py`

Expected: collection fails because `sirrobin.observability.projector` does not exist.

- [ ] **Step 3: Implement descriptor declarations and sequenced projection**

Implement `ObservabilityProjector` with `_next_sequence`, `_birth_cursor`, and `_death_cursor`. Declare metric labels and units, record-type labels and priorities, relationship labels, and exact world/economy/mobility/mutation configuration dictionaries in the descriptor. Emit records in this stable order per observation: metric sample, render snapshot, full-depth field snapshot, creature samples sorted by stable ID, unseen birth records, unseen death records.

The metric sample must contain server-computed values for population count, cumulative births/deaths, unique genome fingerprints, producer/dissolved/zooplankton totals, matter residual, stored chemical energy, kinetic energy, total dissipation, and energy residual. The render snapshot payload is exactly `frame3d_of(frame)`. The field snapshot preserves the full `layers x rows x columns` producer, dissolved, and zooplankton grids rather than the renderer's depth-collapsed floor. Creature samples must copy position, both velocities, yaw, yaw rate, sideslip, drag dissipation, age, reserve/reproductive state, fingerprint, feeding report, axial settlement, yaw settlement, and local gradient when present.

Use deterministic record IDs:

```python
metric_id = f"metric:{frame.step_index}"
snapshot_id = f"snapshot:{frame.step_index}"
field_id = f"field:{frame.step_index}"
creature_id = f"creature:{creature.stable_id}:step:{frame.step_index}"
birth_id = f"birth:{record.child_stable_id}"
death_id = f"death:{record.stable_id}:step:{record.physics_step}"
```

- [ ] **Step 4: Prove projection is read-only and lifecycle deltas are stable**

Add a test that serializes `world.checkpoint().to_dict()` before and after two projections and asserts exact equality. Assert repeated projection at the same step produces new sampled records but no duplicate lifecycle records.

- [ ] **Step 5: Run focused and relevant simulator tests**

Run: `uv run pytest -q tests/test_observability_projector.py tests/test_render3d.py tests/test_lifecycle.py tests/test_mutation.py tests/test_turning.py`

Expected: all tests pass.

- [ ] **Step 6: Commit the projector**

```powershell
git add src/sirrobin/observability/projector.py tests/test_observability_projector.py
git commit -m "feat: project causal observability records"
```

### Task 3: Durable session log and replay index

**Files:**
- Create: `src/sirrobin/observability/session.py`
- Create: `tests/observability_samples.py`
- Test: `tests/test_observability_session.py`

**Interfaces:**
- Produces: `SessionWriter(path, descriptor)`, `SessionWriter.append(records)`, `SessionReader(path).descriptor`, `SessionReader.iter_after(sequence)`, and `SessionReader.offsets`.

- [ ] **Step 1: Write failing session round-trip and resume tests**

```python
from pathlib import Path

import pytest

from sirrobin.observability.protocol import (
    MetricDefinition,
    RecordEnvelope,
    RecordTypeDefinition,
    SessionDescriptor,
)
from sirrobin.observability.session import SessionReader, SessionWriter


def sample_session() -> tuple[SessionDescriptor, tuple[RecordEnvelope, ...]]:
    descriptor = SessionDescriptor(
        session_id="run-1",
        simulation="sirrobin-living",
        metrics=(MetricDefinition("population.count", "Population", "creatures"),),
        record_types=(RecordTypeDefinition("metric.sample", "Metric sample", 0),),
        relationship_types=(),
        configuration={
            "world": {"width_m": 40.0, "height_m": 20.0, "depth_m": 10.0}
        },
    )
    records = tuple(
        RecordEnvelope(
            session_id="run-1",
            sequence=sequence,
            record_id=f"metric:{sequence - 1}",
            record_type="metric.sample",
            step=sequence - 1,
            time_s=float(sequence - 1),
            subjects=(),
            links=(),
            payload={"values": {"population.count": float(value)}},
            provenance={},
        )
        for sequence, value in enumerate((3, 5, 4), start=1)
    )
    return descriptor, records


def test_session_round_trip_and_resume(tmp_path) -> None:
    descriptor, records = sample_session()
    path = tmp_path / "run.srobs.jsonl"
    with SessionWriter(path, descriptor) as writer:
        writer.append(records[:2])
        writer.append(records[2:])

    reader = SessionReader(path)
    assert reader.descriptor == descriptor
    assert list(reader.iter_after(0)) == records
    assert list(reader.iter_after(2)) == records[2:]
    assert set(reader.offsets) == {1, 2, 3}


def test_writer_rejects_sequence_gaps(tmp_path) -> None:
    descriptor, records = sample_session()
    with SessionWriter(tmp_path / "run.jsonl", descriptor) as writer:
        with pytest.raises(ValueError, match="expected sequence 1"):
            writer.append(records[1:2])
```

Place `sample_session` in `tests/observability_samples.py` and import it in the test file as `from tests.observability_samples import sample_session`; keep the test functions themselves in `tests/test_observability_session.py`.

- [ ] **Step 2: Run the focused test and verify failure**

Run: `uv run pytest -q tests/test_observability_session.py`

Expected: collection fails because `sirrobin.observability.session` does not exist.

- [ ] **Step 3: Implement newline-terminated, flushed JSONL persistence**

The descriptor is line one. Each record is one subsequent UTF-8 line. `append` validates session identity and exact next sequence, writes the whole batch, flushes, and records byte offsets. `SessionReader` scans once, rejects truncated or invalid complete lines, and exposes offset-based `iter_after` without loading payloads eagerly.

- [ ] **Step 4: Add malformed, duplicate, and truncated-line tests**

Cover wrong session IDs, duplicate sequences, a missing middle sequence, malformed JSON, and a final line without `\n`. The reader must report the final unterminated line as incomplete rather than applying it.

- [ ] **Step 5: Run tests and commit**

Run: `uv run pytest -q tests/test_observability_session.py tests/test_observability_protocol.py`

Expected: all tests pass.

```powershell
git add src/sirrobin/observability/session.py tests/test_observability_session.py
git commit -m "feat: persist resumable observability sessions"
```

### Task 4: Live publisher and non-blocking simulation CLI

**Files:**
- Create: `src/sirrobin/observability/live.py`
- Create: `tests/test_observability_live.py`
- Modify: `src/sirrobin/cli.py:182-212,255-328`
- Modify: `tests/test_cli.py`

**Interfaces:**
- Produces: `LiveSessionServer(descriptor, history_factory, host, port)`, `start()`, `publish(records)`, `stop()`, and `endpoint`. `history_factory` is `Callable[[], SessionReader]` so every reconnect sees all durably appended records.
- Client request line: `{"after_sequence": N}` followed by newline.
- Server response: descriptor line, replayed records with sequence greater than `N`, then newly published records.

- [ ] **Step 1: Write socket tests for resume and disconnected progress**

```python
from tests.observability_samples import sample_session


def test_live_server_replays_then_tails_without_controlling_producer(tmp_path) -> None:
    descriptor, records = sample_session()
    path = tmp_path / "run.jsonl"
    with SessionWriter(path, descriptor) as writer:
        writer.append(records[:2])
        server = LiveSessionServer(descriptor, lambda: SessionReader(path), "127.0.0.1", 0)
        server.start()
        host, port = server.endpoint
        with socket.create_connection((host, port), timeout=2.0) as client:
            client.sendall(b'{"after_sequence":1}\n')
            stream = client.makefile("r", encoding="utf-8")
            assert decode_line(stream.readline()).session_id == descriptor.session_id
            assert decode_line(stream.readline()).sequence == 2
            writer.append(records[2:])
            server.publish(records[2:])
            assert decode_line(stream.readline()).sequence == 3
        server.stop()
```

- [ ] **Step 2: Verify the test fails**

Run: `uv run pytest -q tests/test_observability_live.py`

Expected: collection fails because `sirrobin.observability.live` does not exist.

- [ ] **Step 3: Implement a single-viewer background publisher**

Use a background accept/read/write thread, a bounded queue for newly published batches, and socket timeouts. For each connection call `history_factory()` to obtain a fresh `SessionReader`. Subscribe before replay, capture the replay high-water sequence, replay through that sequence, then drain queued records above it to avoid a race. A slow or absent client may disconnect or miss live delivery, but never blocks `SessionWriter.append` or `world.step`; reconnect recovers from the durable log.

- [ ] **Step 4: Replace the `serve` frame loop with the session pipeline**

Add CLI arguments:

```python
serve_parser.add_argument("--out", type=Path, default=Path("sirrobin-session.srobs.jsonl"))
serve_parser.add_argument("--session-id", default=None)
```

The serve loop creates the world, descriptor, writer, and live server; projects and persists the initial observation; advances the world at the configured cadence regardless of viewer connection; and publishes every persisted batch. `--frames N` counts projected observation batches, not client sends. Keep `render3d` unchanged.

- [ ] **Step 5: Test CLI progress with no viewer**

Add a test invoking `main(["serve", "--frames", "3", "--fps", "0", "--out", str(path), "--session-id", "test-run"])`. Assert return code zero, the session contains three render snapshots, and the simulation completed without a TCP client.

- [ ] **Step 6: Run tests and commit**

Run: `uv run pytest -q tests/test_observability_live.py tests/test_cli.py tests/test_render3d.py`

Expected: all tests pass.

```powershell
git add src/sirrobin/observability/live.py src/sirrobin/cli.py tests/test_observability_live.py tests/test_cli.py
git commit -m "feat: stream durable observability sessions"
```

### Task 5: TensorBoard scalar adapters

**Files:**
- Modify: `pyproject.toml`
- Create: `src/sirrobin/observability/tensorboard.py`
- Create: `tests/test_observability_tensorboard.py`
- Modify: `src/sirrobin/cli.py`
- Modify: `tests/test_cli.py`

**Interfaces:**
- Produces: `export_scalars(session: SessionReader, log_dir: Path) -> Path` and `import_scalars(log_dir: Path, output: Path, session_id: str) -> Path`.

- [ ] **Step 1: Add the optional dependency and failing round-trip test**

```toml
[project.optional-dependencies]
dev = [
  "pytest>=8,<9",
  "ruff>=0.8,<1",
]
observability = [
  "tensorboard>=2.20,<3",
]
```

```python
from pathlib import Path

from sirrobin.observability.session import SessionReader, SessionWriter
from sirrobin.observability.tensorboard import export_scalars, import_scalars
from tests.observability_samples import sample_session


def write_metric_session(path: Path) -> Path:
    descriptor, records = sample_session()
    with SessionWriter(path, descriptor) as writer:
        writer.append(records[:2])
    return path


def test_tensorboard_scalar_export_and_import(tmp_path) -> None:
    session_path = write_metric_session(tmp_path / "source.jsonl")
    log_dir = export_scalars(SessionReader(session_path), tmp_path / "events")
    imported = import_scalars(log_dir, tmp_path / "imported.jsonl", "tb-import")
    reader = SessionReader(imported)
    records = list(reader.iter_after(0))

    assert {metric.key for metric in reader.descriptor.metrics} == {"population.count"}
    assert [record.payload["values"]["population.count"] for record in records] == [3.0, 5.0]
    assert all(record.provenance["source"] == "tensorboard" for record in records)
    assert all(not record.links for record in records)
```

- [ ] **Step 2: Sync the optional dependency and verify the test fails**

Run: `uv sync --extra dev --extra observability`

Expected: TensorBoard 2.20.x is installed.

Run: `uv run pytest -q tests/test_observability_tensorboard.py`

Expected: collection fails because the adapter does not exist.

- [ ] **Step 3: Implement scalar export and import**

Use `tensorboard.summary.writer.event_file_writer.EventFileWriter` plus TensorBoard protobuf event/summary types for export. Use `tensorboard.backend.event_processing.event_accumulator.EventAccumulator` for import. Export only numeric values declared by the descriptor. Import scalar tags as metric definitions, preserve TensorBoard step and wall-time provenance, assign new monotonically increasing record sequences, and create no subjects or links.

- [ ] **Step 4: Add CLI conversions**

Add commands:

```text
sirrobin tensorboard-export SESSION --out LOG_DIR
sirrobin tensorboard-import LOG_DIR --out SESSION --session-id ID
```

Tests must invoke both commands and read the outputs rather than checking only printed text.

- [ ] **Step 5: Run adapter, CLI, and full Python tests**

Run: `uv run pytest -q tests/test_observability_tensorboard.py tests/test_cli.py`

Expected: all tests pass.

Run: `uv run pytest -q`

Expected: full suite passes.

- [ ] **Step 6: Commit TensorBoard support**

```powershell
git add pyproject.toml uv.lock src/sirrobin/observability/tensorboard.py src/sirrobin/cli.py tests/test_observability_tensorboard.py tests/test_cli.py
git commit -m "feat: add tensorboard scalar adapters"
```

### Task 6: Unity protocol decoder and test assemblies

**Files:**
- Create: `Assets/Scripts/Viewer/SirRobin.Viewer.asmdef`
- Create: `Assets/Scripts/Viewer/Observability/ProtocolModels.cs`
- Create: `Assets/Scripts/Viewer/Observability/ProtocolDecoder.cs`
- Create: `Assets/Tests/EditMode/SirRobin.Viewer.Tests.asmdef`
- Create: `Assets/Tests/EditMode/TestProtocolFactory.cs`
- Create: `Assets/Tests/EditMode/ProtocolDecoderTests.cs`

**Interfaces:**
- Produces: `SessionDescriptor`, `MetricDefinition`, `RecordTypeDefinition`, `RelationshipDefinition`, `SubjectRef`, `RecordLink`, `RecordEnvelope`, `DecodedMessage`, and `ProtocolDecoder.DecodeLine(string)` in namespace `SirRobin.Viewer.Observability`.

- [ ] **Step 1: Add runtime and test assembly definitions**

```json
{
  "name": "SirRobin.Viewer",
  "rootNamespace": "SirRobin.Viewer",
  "references": ["Unity.Newtonsoft.Json"],
  "autoReferenced": true
}
```

```json
{
  "name": "SirRobin.Viewer.Tests",
  "rootNamespace": "SirRobin.Viewer.Tests",
  "references": ["SirRobin.Viewer", "Unity.Newtonsoft.Json"],
  "optionalUnityReferences": ["TestAssemblies"],
  "includePlatforms": ["Editor"]
}
```

- [ ] **Step 2: Write failing decoder tests**

```csharp
[Test]
public void TestFactoryBuildsValidRecords()
{
    var record = TestProtocolFactory.Record("metric:0", 1);
    Assert.AreEqual("run", record.SessionId);
    Assert.AreEqual(1, record.Sequence);
}

[Test]
public void DecodeRecordPreservesUnknownPayloadWithoutInventingFields()
{
    const string line = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
        "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0," +
        "\"time_s\":0.0,\"subjects\":[],\"links\":[]," +
        "\"payload\":{\"values\":{\"server.metric\":7}},\"provenance\":{}}";

    var decoded = ProtocolDecoder.DecodeLine(line);
    Assert.AreEqual(MessageKind.Record, decoded.Kind);
    Assert.AreEqual(7, decoded.Record.Payload["values"]["server.metric"].Value<int>());
    Assert.IsNull(decoded.Record.Payload["invented"]);
}

[Test]
public void DecodeRejectsNonPositiveSequence()
{
    var ex = Assert.Throws<ProtocolException>(() =>
        ProtocolDecoder.DecodeLine(TestProtocolFactory.RecordJson(sequence: 0)));
    StringAssert.Contains("sequence", ex.Message);
}
```

Create `TestProtocolFactory.cs` in the same step with these exact factories; later EditMode tests must reuse them rather than redefining protocol objects:

```csharp
using Newtonsoft.Json.Linq;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    internal static class TestProtocolFactory
    {
        internal static SubjectRef Subject(string kind, string id) => new SubjectRef
        {
            Kind = kind,
            Id = id,
            Label = kind + " " + id
        };

        internal static RecordLink Link(string rel, SubjectRef subject) => new RecordLink
        {
            Rel = rel,
            Subject = subject,
            Label = rel
        };

        internal static RecordEnvelope Record(
            string recordId,
            long sequence,
            RecordLink[] links = null) => new RecordEnvelope
        {
            SessionId = "run",
            Sequence = sequence,
            RecordId = recordId,
            RecordType = "metric.sample",
            Step = sequence - 1,
            TimeS = sequence - 1,
            Subjects = new SubjectRef[0],
            Links = links ?? new RecordLink[0],
            Payload = JObject.Parse("{\"values\":{\"population.count\":3}}"),
            Provenance = new JObject()
        };

        internal static string RecordJson(long sequence)
        {
            var json = JObject.FromObject(Record("metric:0", sequence));
            json.AddFirst(new JProperty("kind", "record"));
            return json.ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
```

- [ ] **Step 3: Run EditMode tests and verify failure**

Run through Unity Test Runner or batch mode:

```powershell
& 'C:\Program Files\Unity\Hub\Editor\6000.5.0f1\Editor\Unity.exe' -batchmode -quit -projectPath 'C:\Users\cddal\SirRobinLiving' -runTests -testPlatform EditMode -testResults 'C:\Users\cddal\SirRobinLiving\Logs\observability-editmode.xml'
```

Expected: tests fail to compile because protocol types are missing.

- [ ] **Step 4: Implement strict dynamic-payload models and decoder**

Use `[JsonProperty]` for fixed envelope fields and `JObject` for `Payload`, `Provenance`, and descriptor `Configuration`. Model metric definitions as key/label/unit, record definitions as key/label/priority, and relationship definitions as key/label. Validate protocol string, non-empty IDs/types, priority range 0 through 3, positive sequence, non-negative finite step/time, and exactly one top-level kind. Do not deserialize payloads into scientific DTOs in this layer.

- [ ] **Step 5: Check compile errors and run EditMode tests**

Run Coplay `check_compile_errors`.

Expected: no errors.

Run the Unity batch command from Step 3.

Expected: exit code 0 and all decoder tests pass.

- [ ] **Step 6: Verify scene script serialization after asmdef import**

Open `Assets/Scenes/Viewer.unity`, confirm the `RunViewer` component is not missing, save the scene, close and reopen it, and confirm the component persists.

### Task 7: Unity record index, navigation, and target registry

**Files:**
- Create: `Assets/Scripts/Viewer/Observability/RecordIndex.cs`
- Create: `Assets/Scripts/Viewer/Observability/NavigationHistory.cs`
- Create: `Assets/Scripts/Viewer/Observability/SnapshotCache.cs`
- Create: `Assets/Scripts/Viewer/Observability/ViewTargetRegistry.cs`
- Create: `Assets/Tests/EditMode/RecordIndexTests.cs`
- Create: `Assets/Tests/EditMode/NavigationHistoryTests.cs`
- Create: `Assets/Tests/EditMode/SnapshotCacheTests.cs`

**Interfaces:**
- Produces: `RecordIndex.Add(RecordEnvelope) -> AddResult`, `TryGetRecord`, `RecordsForSubject`, `RecordsOfType`, `MetricSamples`, `SequenceGaps`; `SnapshotCache(maxEntries)`, `Add`, `TryGet`, `OldestRetainedSequence`; `NavigationHistory.Open(recordId)`, `Back()`, `Forward()`, `Breadcrumbs`; `ViewTargetRegistry.Register(SubjectRef, GameObject)` and `TryGet`.

- [ ] **Step 1: Write failing index and navigation tests**

Test exact sequence acceptance, duplicate idempotence, gap diagnostics, subject history, supplied-link traversal, breadcrumb order, back/forward behavior, bounded snapshot eviction, and registry lookup. Include a test proving no reverse or causal link is generated unless it exists in `RecordEnvelope.Links`. `SnapshotCacheTests` must add 601 snapshots to a capacity-600 cache, assert sequence 1 is absent, sequence 2 is the oldest retained sequence, and the eviction diagnostic is set.

```csharp
[Test]
public void IndexDoesNotInventReverseLinks()
{
    var index = new RecordIndex("run");
    index.Add(TestProtocolFactory.Record(
        "birth:2",
        1,
        links: new[] {
            TestProtocolFactory.Link(
                "parent",
                TestProtocolFactory.Subject("creature", "1"))
        }));
    Assert.AreEqual(1, index.LinksFrom("birth:2").Count);
    Assert.AreEqual(0, index.LinksFromSubject("creature", "1").Count);
}
```

- [ ] **Step 2: Run EditMode tests and verify failure**

Expected: missing type compilation failures.

- [ ] **Step 3: Implement indexes and immutable single-branch history**

Use dictionaries keyed by record ID, `(kind,id)` subject key, record type, and metric key. Store only supplied links. `Add` returns `Added`, `Duplicate`, `Gap`, or `RejectedSession`; a gap records the missing inclusive sequence range but still accepts later valid records so the UI can expose partial data honestly.

- [ ] **Step 4: Implement target registry and cleanup**

Store weak Unity object references by subject key. Remove destroyed targets during lookup. The registry performs no parsing of subject IDs and no camera behavior.

Implement `SnapshotCache` as a dictionary plus FIFO queue. It retains payload-bearing `snapshot.render` and `snapshot.field` records only. `RecordIndex` retains their IDs, sequence, type, subjects, and links without the large payload. Capacity defaults to 600 records and eviction updates `OldestRetainedSequence`; the overlay must expose that boundary rather than implying older payloads remain available.

- [ ] **Step 5: Check compile and run tests**

Run Coplay `check_compile_errors`, then all EditMode tests.

Expected: no compile errors and all tests pass.

### Task 8: Shared live and recorded ingest

**Files:**
- Create: `Assets/Scripts/Viewer/Observability/SessionStreamClient.cs`
- Create: `Assets/Scripts/Viewer/Observability/SessionFileReader.cs`
- Create: `Assets/Scripts/Viewer/Observability/ObservabilitySession.cs`
- Create: `Assets/Tests/EditMode/SessionEquivalenceTests.cs`

**Interfaces:**
- `SessionStreamClient(host, port, afterSequence)` sends the resume request and queues complete lines.
- `SessionFileReader.ReadLines(path)` yields complete lines only.
- `ObservabilitySession.AcceptLine(line)` decodes and indexes; events: `DescriptorAccepted`, `RecordAccepted`, `RenderSnapshotAccepted`, `DiagnosticRaised`. Snapshot payloads go through `SnapshotCache`; lightweight metadata goes through `RecordIndex`.

- [ ] **Step 1: Write live/file equivalence tests**

Feed the same descriptor and records once through `SessionFileReader` and once through a fake live line source. Assert identical descriptor, last sequence, record IDs, metric samples, supplied links, and navigation results. Add incomplete-line and reconnect duplicate tests.

- [ ] **Step 2: Implement file and background socket readers**

Reuse the existing `StreamClient` threading pattern but send `{"after_sequence":N}` before reading. Queue whole UTF-8 lines. Stop must close the socket and join the background thread for at most one second. Surface connection exceptions as diagnostics without logging each retry.

- [ ] **Step 3: Implement the shared session ingest coordinator**

Require a descriptor before records. Reject cross-session records. Route `snapshot.render` payloads through `RenderSnapshotAccepted` without adding scientific interpretation. Keep `LastAcceptedSequence` for reconnect.

- [ ] **Step 4: Run compile checks and EditMode tests**

Run Coplay `check_compile_errors` and all EditMode tests.

Expected: no compile errors; live/file equivalence passes.

### Task 9: Population causal overlay and scene target integration

**Files:**
- Create: `Assets/Scripts/Viewer/Observability/PopulationViewModel.cs`
- Create: `Assets/Scripts/Viewer/Observability/ObservabilityOverlay.cs`
- Modify: `Assets/Scripts/Viewer/RunViewer.cs`
- Modify: `Assets/Scripts/Viewer/CreatureView.cs`
- Modify: `Assets/Scenes/Viewer.unity`
- Create: `Assets/Tests/EditMode/PopulationViewModelTests.cs`

**Interfaces:**
- `PopulationViewModel` exposes only descriptor-declared metric lanes and received record categories.
- `ObservabilityOverlay` has `Closed`, `Peek`, and `Explore` states and one `NavigationHistory`.
- `RunViewer.ApplyDescriptor(SessionDescriptor)`, `ApplyRenderSnapshot(JObject)`, and `FocusSubject(SubjectRef)` bridge records to existing rendering.

- [ ] **Step 1: Write view-model tests before UI code**

Test that undeclared metrics and absent event types produce no lanes or category buttons; declared received metrics do. Test raw sample gaps remain gaps. Test a selected event exposes only its supplied links.

- [ ] **Step 2: Extract render snapshot application from legacy live draining**

Refactor `RunViewer.EstablishFromHeader` to accept `descriptor.Configuration["world"]` and `ShowFrame` to accept a single `Frame3D` without appending it to `_run.Frames` in live mode. Keep legacy static `run3d.json` playback unchanged. Replace `_client` and `DrainStream` with `ObservabilitySession` events.

- [ ] **Step 3: Register and focus creature targets**

When creating `CreatureView`, register subject `("creature", id.ToString())`. When removing a creature, unregister it. Add `CreatureView.SetHighlighted(bool)` that preserves the normal body scale and changes only a presentation highlight. `RunViewer.FocusSubject` sets `OrbitCamera.target` to the target position and highlights the selected target; unknown supplied subjects remain navigable in the overlay without a scene action.

- [ ] **Step 4: Implement the non-reserving IMGUI overlay**

Closed state draws only a compact connection/recording indicator. `O` toggles Explore. Explore uses a large overlay drawn above the simulation and contains:

- descriptor-provided run identity and connection state;
- raw metric lanes from `PopulationViewModel`;
- server-provided event categories;
- selectable time range;
- breadcrumb buttons;
- record payload field/value rows;
- link buttons using supplied labels and targets;
- explicit `no further data supplied`, gap, schema, and retention diagnostics;
- `Return to live`.

Do not add empty panes, dormant comparison controls, or controls for undeclared concepts.

- [ ] **Step 5: Fix existing live HUD semantics**

Remove cumulative summing of cumulative birth/death frame fields. Display server metric samples instead. Keep the static recording HUD working from the legacy file contract. Ensure the displayed command is `uv run python -m sirrobin.cli serve --fps 8`.

- [ ] **Step 6: Check compile errors, run tests, and validate visually**

Run Coplay `check_compile_errors`.

Expected: no errors.

Run all EditMode tests.

Expected: all tests pass.

Start Unity Play Mode with a three-batch Python session. Capture the UI closed and Explore states. Verify the closed view reserves no dashboard space, the overlay shows only supplied lanes, and clicking a birth/death link focuses the supplied creature when a target exists.

- [ ] **Step 7: Save and persistence-check the scene**

Save `Assets/Scenes/Viewer.unity`, exit Play Mode, reopen the scene, and confirm live host `127.0.0.1`, port `8765`, and overlay default `Closed` persist.

### Task 10: End-to-end acceptance and documentation

**Files:**
- Modify: `C:\Users\cddal\SirRobin-Living\VIEWER_SETUP.md`
- Modify: `C:\Users\cddal\SirRobinLiving\docs\superpowers\specs\2026-07-21-causal-observability-design.md` only if implementation reveals a verified contradiction.

**Interfaces:**
- Uses the completed Python and Unity interfaces; produces no new protocol behavior.

- [ ] **Step 1: Generate deterministic golden sessions**

Run:

```powershell
uv run python -m sirrobin.cli serve --frames 20 --fps 0 --session-id acceptance --out C:\Users\cddal\SirRobinLiving\Assets\StreamingAssets\acceptance.srobs.jsonl
```

Expected: command exits zero without a connected viewer and writes 20 render snapshot records with no sequence gaps.

- [ ] **Step 2: Prove live and recorded equivalence**

Load the golden session from file and record the indexed record IDs and navigation path from population deaths to a supplied death record. Then run the same deterministic session live and assert the same IDs, metric samples, links, and breadcrumb path.

- [ ] **Step 3: Prove causal hyperlinking and honest absence**

Navigate from whole-population births to a mutated birth, follow parent and child links, and focus an available child target. Select a record with no links and verify the overlay says `no further data supplied`. Verify no speciation UI appears because the server descriptor does not declare it.

- [ ] **Step 4: Prove reconnect and gap visibility**

Disconnect Unity, allow Python to continue, reconnect using the last accepted sequence, and verify missed records replay from the durable log. Feed a deliberately gapped golden fixture and verify the gap appears in diagnostics without manufactured samples.

- [ ] **Step 5: Prove TensorBoard scalar compatibility**

Export the acceptance session to TensorBoard events, import it as a new session, and open the imported session in Unity. Verify scalar lanes appear, provenance says TensorBoard, and no causal link appears on imported scalar records.

- [ ] **Step 6: Run final verification**

Python:

```powershell
uv run ruff check .
uv run pytest -q
```

Expected: lint and full test suite pass.

Unity: run Coplay `check_compile_errors`, all EditMode tests, and inspect `get_unity_logs` after the live acceptance run.

Expected: no compile errors, test failures, exceptions, sequence gaps, or malformed-record warnings in the healthy run.

- [ ] **Step 7: Update operator documentation**

Document exact live, recorded, TensorBoard export, and TensorBoard import commands; the `O` overlay key; the server-authority rule; resume behavior; and the level-two boundary that links cannot retrieve unsent/unretained data.

- [ ] **Step 8: Commit documentation in the Python repository**

```powershell
git add VIEWER_SETUP.md
git commit -m "docs: explain causal observability workflow"
```
