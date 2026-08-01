# Recorded Observability Playback Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make a recorded `sirrobin-observability/1` session visibly replay all retained render snapshots according to authoritative record time.

**Architecture:** Add a small pure C# playback cursor that owns an ordered list of render records and selects frames from elapsed recorded time. `RunViewer` will populate it while ingesting a recording and apply selected payloads during `Update`; live ingest and the record index remain unchanged.

**Tech Stack:** Unity 6.5, C#, Newtonsoft.Json, NUnit EditMode tests.

## Global Constraints

- Work only in the SirRobinLiving Unity repository.
- Preserve the `sirrobin-observability/1` live contract.
- Use supplied `time_s`; do not invent simulation values.
- Preserve existing pause and loop controls.
- Run Coplay `check_compile_errors` after each C# edit.

---

### Task 1: Recorded render playback cursor

**Files:**
- Create: `Assets/Scripts/Viewer/Observability/RecordedRenderPlayback.cs`
- Create: `Assets/Tests/EditMode/RecordedRenderPlaybackTests.cs`

**Interfaces:**
- Consumes: accepted `RecordEnvelope` values with `record_type == "snapshot.render"`, non-null `time_s`, and payload.
- Produces: `Add(RecordEnvelope)`, `Reset()`, and `Advance(double deltaSeconds, bool playing, bool loop, out RecordEnvelope frame)`.

- [ ] **Step 1: Write failing tests**

Test that the cursor returns the first supplied frame at reset, advances at recorded timestamps, remains fixed while paused, loops at the recording duration, and holds a single-frame recording.

- [ ] **Step 2: Run focused EditMode tests and verify RED**

Run the Unity EditMode test assembly and confirm failures are caused by the missing `RecordedRenderPlayback` production type.

- [ ] **Step 3: Implement the minimal cursor**

Defensively copy accepted render records, preserve ingestion order, normalize elapsed time against the first snapshot, and return a frame only when the selected index changes.

- [ ] **Step 4: Run focused tests and verify GREEN**

Run the EditMode suite and confirm the playback tests pass without regressions.

### Task 2: Integrate playback with RunViewer

**Files:**
- Modify: `Assets/Scripts/Viewer/RunViewer.cs`
- Modify: `Assets/Tests/EditMode/RunViewerObservabilityTests.cs`

**Interfaces:**
- Consumes: `RecordedRenderPlayback` populated by `OnRenderSnapshotAccepted` while a recording is loading.
- Produces: recorded-mode frame progression from `Update`, using existing `playing` and `loop` fields.

- [ ] **Step 1: Write a failing integration test**

Load two render records into a recording-mode viewer, advance playback time, and assert the visible creature transform moves to the second supplied position.

- [ ] **Step 2: Run focused EditMode tests and verify RED**

Confirm the creature remains at the first position before the integration exists.

- [ ] **Step 3: Implement minimal RunViewer integration**

Collect recording render records during ingest, display the first snapshot after loading, and advance the cursor from `Update` only when `observabilityRecording` is true.

- [ ] **Step 4: Verify compilation and tests**

Run Coplay compile checks followed by the full EditMode test suite.

- [ ] **Step 5: Runtime acceptance**

Open `Assets/Scenes/Viewer.unity`, run with `live=false`, `observabilityRecording=true`, and `acceptance.srobs.jsonl`, then verify a creature transform changes while the camera remains valid.

- [ ] **Step 6: Commit**

Stage only the playback source, tests, plan, and Unity metadata; commit without attribution trailers.
