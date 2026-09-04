using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SirRobin.Viewer.Observability;
using UnityEngine;
using UnityEngine.Rendering;

namespace SirRobin.Viewer
{
    // Read client: assembles an underwater scene and plays a SirRobin run.
    // Two modes (toggle `live`):
    //   * live  = true  -> TAIL a growing JSONL feed (stream.jsonl) the headless Python sim appends
    //                      to, following the newest frame as it arrives.
    //   * live  = false -> load a complete recording (run3d.json) and loop it (the original behaviour).
    // Attach to one GameObject in an empty scene (menu "SirRobin/Build Viewer Scene") and press Play.
    // Creatures are suspended at their true depth (sim z -> Unity -Y); the seabed floor and the
    // wireframe column bound a body of water from the surface (Y=0) to the seabed (Y=-depth_m).
    [DisallowMultipleComponent]
    public class RunViewer : MonoBehaviour
    {
        [Header("Mode")]
        [Tooltip("Tail a growing live feed (stream.jsonl) instead of loading a finished recording.")]
        public bool live = true;

        [Header("Data")]
        public string fileName = "run3d.json";        // static recording
        [Tooltip("Read an observability JSONL session instead of the legacy run3d recording when live is off.")]
        public bool observabilityRecording;
        public string observabilityFileName = "acceptance.srobs.jsonl";

        [Header("Live (socket)")]
        [Tooltip("Host/port of the headless Python `serve` socket. WSL2 forwards localhost to Windows.")]
        public string host = "127.0.0.1";
        public int port = 8765;

        [Header("Playback (recording mode)")]
        public float framesPerSecond = 20f;
        public bool loop = true;
        public bool playing = true;

        [Header("Camera")]
        public bool autoOrbit = true;
        public float orbitDegPerSec = 6f;

        [Header("Appearance")]
        [Tooltip("Body-size exaggeration so ~0.1 m creatures read in a 40 m world. Positions stay true.")]
        public float creatureScale = 35f;
        [Tooltip("Presentation-only interpolation time between authoritative live snapshots.")]
        public float liveSmoothingSeconds = 0.15f;

        Run3D _run;
        ProducerFloor _floor;
        Transform _worldRoot, _creatureRoot;
        OrbitCamera _cam;
        readonly Dictionary<int, CreatureView> _views = new Dictionary<int, CreatureView>();
        readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>();
        readonly List<int> _removeBuffer = new List<int>();

        static readonly Color WaterColor = new Color(0.03f, 0.09f, 0.13f);

        float _halfW, _halfH, _playhead;
        int _shownFrame = -1, _birthsCum, _deathsCum;
        bool _dragging;
        bool _worldBuilt;

        // ---- live socket state ----
        SessionStreamClient _client;
        ObservabilitySession _observabilitySession;
        PopulationViewModel _populationModel;
        readonly RecordedRenderPlayback _recordedPlayback = new RecordedRenderPlayback();
        readonly ObservabilityOverlay _observabilityOverlay = new ObservabilityOverlay();
        readonly ObservabilityOverlayContext _observabilityOverlayContext = new ObservabilityOverlayContext();
        readonly List<string> _observabilityDiagnostics = new List<string>();
        readonly HashSet<string> _previousLiveEvents = new HashSet<string>();
        readonly HashSet<int> _noticedMutationCreatureIds = new HashSet<int>();
        readonly ViewTargetRegistry _viewTargets = new ViewTargetRegistry();
        CreatureView _highlightedView;
        Frame3D _latestLiveFrame;
        JObject _pendingLiveRenderPayload;
        string _mutationNoticeTitle, _mutationNoticeDetail;
        Color _mutationNoticeColor;
        float _mutationNoticeUntil;
        bool _loadingObservabilityRecording;
        bool _streamReady;       // a header has been received + world built -> frames accepted
        bool _streamFollow = true; // follow the newest frame (false = held/scrubbing)
        float _foodMaterialMax = 1f; // running max of food-material cells -> live floor normalizer

        // ---- HUD time-series (one sample per received frame) ----
        readonly List<float> _popSeries = new List<float>();
        readonly List<float> _foodSeries = new List<float>();
        const int SeriesCap = 600;
        const float MutationNoticeDurationS = 8f;

        GUIStyle _hud, _badge, _small, _sec;
        bool _hudExpanded = true;
        static Texture2D _px;

        void Start()
        {
            if (live)
            {
                _streamFollow = true;
                InitializeObservabilitySession();
                _client = new SessionStreamClient(host, port);
                _client.Start();
                return;
            }

            if (observabilityRecording)
            {
                _streamFollow = true;
                InitializeObservabilitySession();
                var path = Path.Combine(Application.streamingAssetsPath, observabilityFileName);
                if (!File.Exists(path))
                {
                    AddObservabilityDiagnostic("Observability recording not found: " + path);
                    return;
                }
                try
                {
                    _loadingObservabilityRecording = true;
                    foreach (var line in SessionFileReader.ReadLines(path))
                        _observabilitySession.AcceptLine(line);
                }
                catch (IOException exception)
                {
                    AddObservabilityDiagnostic("Observability recording could not be read: " + exception.Message);
                }
                catch (System.Text.DecoderFallbackException exception)
                {
                    AddObservabilityDiagnostic("Observability recording is not valid UTF-8: " + exception.Message);
                }
                finally
                {
                    _loadingObservabilityRecording = false;
                }
                StartRecordedObservabilityPlayback();
                return;
            }

            _run = RunLoader.LoadFromStreamingAssets(fileName);
            if (_run == null) { enabled = false; return; }
            _halfW = _run.WidthM * 0.5f;
            _halfH = _run.HeightM * 0.5f;
            BuildWorld();
            BuildEnvironment();
            _worldBuilt = true;
            _playhead = 0f;
            ShowFrame(0);
        }

        void InitializeObservabilitySession()
        {
            _observabilitySession = new ObservabilitySession();
            _observabilitySession.DescriptorAccepted += ApplyDescriptor;
            _observabilitySession.RenderSnapshotAccepted += OnRenderSnapshotAccepted;
            _observabilitySession.DiagnosticRaised += AddObservabilityDiagnostic;
            _observabilityOverlayContext.SubjectSelected = FocusSubject;
            _observabilityOverlayContext.ReturnToLive = ReturnToLive;
        }

        bool UsesObservability => live || observabilityRecording;

        void OnRenderSnapshotAccepted(RecordEnvelope record)
        {
            if (_loadingObservabilityRecording)
            {
                try
                {
                    _recordedPlayback.Add(record);
                }
                catch (Exception exception) when (
                    exception is ArgumentException || exception is InvalidOperationException)
                {
                    AddObservabilityDiagnostic(
                        "Recorded render snapshot could not be scheduled: " + exception.Message);
                }
                return;
            }
            if (live)
            {
                LogLiveSnapshotEvents(record);
                RegisterStructuredMutationNotice(record?.Payload);
                // Render snapshots are replaceable observations. When the socket
                // outruns Unity, retain only the newest payload for this Update
                // instead of replaying stale transforms on the main thread.
                _pendingLiveRenderPayload = record.Payload;
                return;
            }
            ApplyRenderSnapshot(record.Payload);
        }

        void LogLiveSnapshotEvents(RecordEnvelope record)
        {
            var events = record?.Payload?["events"] as JArray;
            var time = (record.TimeS ?? 0d).ToString("0.0", CultureInfo.InvariantCulture);
            var currentEvents = new HashSet<string>();
            if (events != null)
            {
                foreach (var item in events)
                {
                    if (item.Type != JTokenType.String)
                        continue;
                    var message = item.Value<string>();
                    if (!currentEvents.Add(message) || _previousLiveEvents.Contains(message))
                        continue;
                    Debug.Log("SirRobin [sim " + time + "s] " + message);
                }
            }
            _previousLiveEvents.Clear();
            _previousLiveEvents.UnionWith(currentEvents);
        }

        void ApplyPendingLiveSnapshot()
        {
            var payload = _pendingLiveRenderPayload;
            _pendingLiveRenderPayload = null;
            if (payload != null)
                ApplyRenderSnapshot(payload);
        }

        void StartRecordedObservabilityPlayback()
        {
            if (_recordedPlayback.Reset(out var frame))
                ApplyRenderSnapshot(frame.Payload);
            else
                AddObservabilityDiagnostic(
                    "Observability recording supplied no timed render snapshots for playback.");
        }

        void AdvanceRecordedObservability(double deltaSeconds)
        {
            if (_recordedPlayback.Advance(deltaSeconds, playing, loop, out var frame))
                ApplyRenderSnapshot(frame.Payload);
        }

        public void ApplyDescriptor(SessionDescriptor descriptor)
        {
            var world = descriptor?.Configuration?["world"] as JObject;
            if (descriptor != null)
            {
                var index = _observabilitySession?.Index ?? new RecordIndex(descriptor.SessionId);
                _populationModel = new PopulationViewModel(descriptor, index);
            }
            if (!TryReadPositiveFloat(world, "width_m", out var width) ||
                !TryReadPositiveFloat(world, "height_m", out var height) ||
                !TryReadPositiveFloat(world, "depth_m", out var depth) ||
                !TryReadPositiveInt(world, "grid_cols", out var columns) ||
                !TryReadPositiveInt(world, "grid_rows", out var rows) ||
                !TryReadPositiveInt(world, "grid_layers", out var layers))
            {
                _streamReady = false;
                AddObservabilityDiagnostic("No render world was supplied by the session descriptor.");
                return;
            }

            _run = new Run3D
            {
                Format = ProtocolDecoder.Protocol,
                WidthM = width,
                HeightM = height,
                DepthM = depth,
                GridCols = columns,
                GridRows = rows,
                GridLayers = layers,
                Frames = new List<Frame3D>()
            };
            _halfW = _run.WidthM * 0.5f;
            _halfH = _run.HeightM * 0.5f;
            if (!_worldBuilt)
            {
                BuildWorld();
                BuildEnvironment();
                _worldBuilt = true;
            }
            _birthsCum = 0; _deathsCum = 0; _shownFrame = -1; _playhead = 0f;
            _popSeries.Clear(); _foodSeries.Clear();
            _latestLiveFrame = null;
            _pendingLiveRenderPayload = null;
            _previousLiveEvents.Clear();
            _noticedMutationCreatureIds.Clear();
            _mutationNoticeTitle = null;
            _mutationNoticeDetail = null;
            _mutationNoticeUntil = 0f;
            _foodMaterialMax = 1f;
            _streamFollow = true;
            _streamReady = true;
        }

        public void ApplyRenderSnapshot(JObject payload)
        {
            if (!_streamReady || payload == null)
                return;
            Frame3D frame;
            try
            {
                frame = payload.ToObject<Frame3D>();
            }
            catch (JsonException exception)
            {
                AddObservabilityDiagnostic("Render snapshot schema mismatch: " + exception.Message);
                return;
            }
            if (!ValidateFrameSceneData(frame, out var invalidReason))
            {
                AddObservabilityDiagnostic("Render snapshot has invalid scene data: " + invalidReason);
                return;
            }
            _latestLiveFrame = frame;
            if (_streamFollow)
                ShowFrame(frame);
        }

        void BuildWorld()
        {
            _worldRoot = new GameObject("World").transform;
            _worldRoot.SetParent(transform, false);
            _creatureRoot = new GameObject("Creatures").transform;
            _creatureRoot.SetParent(_worldRoot, false);

            float foodMaterialMax = (_run.Frames != null && _run.Frames.Count > 0)
                ? GlobalFoodMaterialMax(_run) : 1f; // live starts empty; floor renormalises on Update
            _floor = new ProducerFloor(_worldRoot, _run.WidthM, _run.HeightM, _run.DepthM,
                                       _run.GridCols, _run.GridRows, foodMaterialMax);
            BuildWaterColumn();
        }

        // A faint wireframe box framing the body of water: surface at Y=0, seabed at Y=-depth,
        // spanning the full world extent. Cheap and self-contained: one LineRenderer over 12 edges.
        void BuildWaterColumn()
        {
            float hw = _halfW, hh = _halfH, d = _run.DepthM;
            if (d <= 0f) return;

            var go = new GameObject("WaterColumn");
            go.transform.SetParent(_worldRoot, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = false;
            lr.widthMultiplier = Mathf.Max(0.05f, Mathf.Max(hw, hh) * 0.004f);
            lr.numCornerVertices = 0;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;

            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            var mat = new Material(shader);
            var edge = new Color(0.35f, 0.62f, 0.80f, 0.5f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", edge);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", edge);
            lr.material = mat;
            lr.startColor = lr.endColor = edge;

            // 8 corners: T = surface (Y=0), B = seabed (Y=-d).
            var T00 = new Vector3(-hw, 0f, -hh); var T10 = new Vector3(hw, 0f, -hh);
            var T11 = new Vector3(hw, 0f, hh);   var T01 = new Vector3(-hw, 0f, hh);
            var B00 = new Vector3(-hw, -d, -hh); var B10 = new Vector3(hw, -d, -hh);
            var B11 = new Vector3(hw, -d, hh);   var B01 = new Vector3(-hw, -d, hh);
            // One polyline over all 12 edges (a few retraced, which is invisible).
            var pts = new Vector3[]
            {
                T00, T10, T11, T01, T00,   // surface rim
                B00,                       // vertical @00
                B10, B11, B01, B00,        // seabed rim
                B10, T10,                  // vertical @10 (retrace B00->B10)
                T11, B11,                  // vertical @11 (retrace T10->T11)
                B01, T01                   // vertical @01 (retrace B11->B01)
            };
            lr.positionCount = pts.Length;
            lr.SetPositions(pts);
        }

        void BuildEnvironment()
        {
            // Underwater ambience: exp fog fading to the background, cool ambient fill.
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = WaterColor;
            RenderSettings.fogDensity = 0.018f;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.10f, 0.17f, 0.21f);

            var sun = new GameObject("Sun");
            sun.transform.SetParent(transform, false);
            var key = sun.AddComponent<Light>();
            key.type = LightType.Directional;
            key.color = new Color(1f, 0.97f, 0.88f);
            key.intensity = 1.1f;
            sun.transform.rotation = Quaternion.Euler(55f, -30f, 0f);

            var fillGo = new GameObject("Fill");
            fillGo.transform.SetParent(transform, false);
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.color = new Color(0.45f, 0.65f, 0.85f);   // cool underwater bounce
            fill.intensity = 0.4f;
            fillGo.transform.rotation = Quaternion.Euler(-18f, 150f, 0f);

            var camGo = new GameObject("ViewerCamera");
            camGo.transform.SetParent(transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.tag = "MainCamera";
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = WaterColor;
            cam.farClipPlane = 5000f;
            _cam = camGo.AddComponent<OrbitCamera>();
            _cam.target = new Vector3(0f, -_run.DepthM * 0.5f, 0f);   // aim at mid-column
            _cam.pitch = 40f;
            _cam.distance = Mathf.Max(_run.WidthM, _run.HeightM, _run.DepthM) * 1.3f;
            _cam.Init();
        }

        // ---- creature materials: hue from observed mutation branch; breeders brighter + emissive ----
        Material MaterialForCreature(Creature3D c)
        {
            string k = (c.Lineage ?? "?") + (c.Breeder ? "*" : "");
            if (!_mats.TryGetValue(k, out var m))
            {
                m = MakeCreatureMaterial(LineageColor(c.Lineage, c.Breeder), c.Breeder);
                _mats[k] = m;
            }
            return m;
        }

        static Material MakeCreatureMaterial(Color c, bool breeder)
        {
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            var m = new Material(shader);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.5f);
            if (breeder)
            {
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", c * 0.7f);
            }
            return m;
        }

        static Color LineageColor(string lineage, bool breeder)
        {
            int h = 0;
            if (!string.IsNullOrEmpty(lineage))
                for (int i = 0; i < lineage.Length; i++) h = (h * 31 + lineage[i]) & 0x7fffffff;
            float hue = (h % 360) / 360f;
            return Color.HSVToRGB(hue, 0.55f, breeder ? 1.0f : 0.72f);
        }

        static float GlobalFoodMaterialMax(Run3D run)
        {
            float mx = 0f;
            foreach (var f in run.Frames)
            {
                if (f == null)
                    continue;
                if (f.FoodMaterialGrid == null) continue;
                foreach (var row in f.FoodMaterialGrid)
                {
                    if (row == null)
                        continue;
                    foreach (var v in row)
                        if (v > mx) mx = v;
                }
            }
            return mx;
        }

        // Live food-material grids are normalized against the running maximum here,
        // so the unchanged ProducerFloor (built with globalMax = 1) renders a correct [0,1] gradient.
        static List<List<float>> NormalizeGrid(List<List<float>> grid, float max)
        {
            if (grid == null) return null;
            float inv = max > 1e-9f ? 1f / max : 0f;
            var outGrid = new List<List<float>>(grid.Count);
            foreach (var row in grid)
            {
                if (row == null) { outGrid.Add(null); continue; }
                var nr = new List<float>(row.Count);
                foreach (var v in row) nr.Add(v * inv);
                outGrid.Add(nr);
            }
            return outGrid;
        }

        void Update()
        {
            if (autoOrbit && !_dragging && _cam != null)
                _cam.yaw += orbitDegPerSec * Time.deltaTime;

            if (UsesObservability)
            {
                if (live)
                {
                    DrainObservability();
                    TickCreatureMotion(Time.deltaTime);
                }
                else if (observabilityRecording)
                    AdvanceRecordedObservability(Time.deltaTime);
                return;
            }

            // ---- recording playback (unchanged looping behaviour) ----
            if (_run == null) return;
            if (playing)
            {
                _playhead += Time.deltaTime * framesPerSecond;
                int last = _run.Frames.Count - 1;
                if (_playhead >= last + 0.9999f)
                {
                    if (loop) { _playhead = 0f; ResetCumulative(); }
                    else { _playhead = last; playing = false; }
                }
            }
            int idx = Mathf.Clamp(Mathf.FloorToInt(_playhead), 0, _run.Frames.Count - 1);
            if (idx != _shownFrame) ShowFrame(idx);
        }

        void DrainObservability()
        {
            if (_client == null) return;
            _client.DrainInto(_observabilitySession);
            ApplyPendingLiveSnapshot();
            while (_client.TryDequeueDiagnostic(out var diagnostic))
                AddObservabilityDiagnostic(diagnostic);
        }

        void OnDisable()
        {
            _client?.Stop();
            _client = null;
            _observabilitySession = null;
            _pendingLiveRenderPayload = null;
        }

        void RecordSeries(Frame3D f)
        {
            int pop = f.Creatures != null ? f.Creatures.Count : 0;
            float food = 0f;
            if (f.FoodMaterialGrid != null)
                foreach (var row in f.FoodMaterialGrid)
                    if (row != null)
                        foreach (var v in row) { food += v; if (v > _foodMaterialMax) _foodMaterialMax = v; }
            _popSeries.Add(pop);
            _foodSeries.Add(food);
            if (_popSeries.Count > SeriesCap) _popSeries.RemoveAt(0);
            if (_foodSeries.Count > SeriesCap) _foodSeries.RemoveAt(0);
        }

        void TickCreatureMotion(float deltaSeconds)
        {
            foreach (var view in _views.Values)
                view.Tick(deltaSeconds);
        }

        void ResetCumulative() { _birthsCum = 0; _deathsCum = 0; _shownFrame = -1; }

        void ShowFrame(int idx)
        {
            if (_run == null || _run.Frames == null || idx < 0 || idx >= _run.Frames.Count) return;
            var frame = _run.Frames[idx];
            if (!ValidateFrameSceneData(frame, out _))
                return;
            if (idx > _shownFrame)
            {
                _birthsCum += frame.Births;
                _deathsCum += frame.Deaths;
                RecordSeries(frame);
            }
            _shownFrame = idx;
            ShowFrame(frame);
        }

        void ShowFrame(Frame3D frame)
        {
            if (frame == null)
                return;

            if (UsesObservability && frame.FoodMaterialGrid != null)
                foreach (var row in frame.FoodMaterialGrid)
                    if (row != null)
                        foreach (var value in row)
                            if (value > _foodMaterialMax) _foodMaterialMax = value;
            if (_floor != null)
                _floor.Update(UsesObservability ? NormalizeGrid(frame.FoodMaterialGrid, _foodMaterialMax) : frame.FoodMaterialGrid);

            var present = new HashSet<int>();
            if (frame.Creatures != null)
            {
                foreach (var c in frame.Creatures)
                {
                    present.Add(c.Id);
                    if (_views.TryGetValue(c.Id, out var view))
                        view.SetTarget(c, live ? liveSmoothingSeconds : 0f);
                    else
                    {
                        view = new CreatureView(c, _creatureRoot, _halfW, _halfH,
                                                creatureScale, MaterialForCreature(c));
                        _views[c.Id] = view;
                        _viewTargets.Register(
                            new SubjectRef
                            {
                                Kind = "creature",
                                Id = c.Id.ToString(CultureInfo.InvariantCulture),
                                Label = "Creature " + c.Id.ToString(CultureInfo.InvariantCulture)
                            },
                            view.Root);
                    }
                }
            }
            _removeBuffer.Clear();
            foreach (var kv in _views) if (!present.Contains(kv.Key)) _removeBuffer.Add(kv.Key);
            foreach (var id in _removeBuffer)
            {
                var idText = id.ToString(CultureInfo.InvariantCulture);
                if (_highlightedView == _views[id])
                    _highlightedView = null;
                _viewTargets.Unregister(new SubjectRef { Kind = "creature", Id = idText, Label = idText });
                _views[id].Destroy();
                _views.Remove(id);
            }
        }

        public void FocusSubject(SubjectRef subject)
        {
            if (subject == null || !_viewTargets.TryGet(subject.Kind, subject.Id, out var target))
                return;
            _highlightedView?.SetHighlighted(false);
            _highlightedView = null;
            foreach (var view in _views.Values)
            {
                if (view.Root != target)
                    continue;
                _highlightedView = view;
                view.SetHighlighted(true);
                break;
            }
            if (_cam != null)
                _cam.target = target.transform.position;
        }

        // ---------------- HUD ----------------

        void OnGUI()
        {
            EnsureStyles();

            if (UsesObservability)
            {
                PopulateObservabilityOverlayContext();
                _observabilityOverlay.Draw(_observabilityOverlayContext);
                DrawMutationNotice();
                if (_observabilityOverlay.State == ObservabilityOverlayState.Explore)
                    return;
                HandleCameraEvents();
                return;
            }

            if (_run == null)
            {
                string msg = live
                    ? "Waiting for live feed...  run:  uv run python -m sirrobin.cli serve --fps 8"
                    : "run3d.json failed to load - place it in Assets/StreamingAssets.";
                GUI.Box(new Rect(8, 8, 780, 34), "");
                GUI.Label(new Rect(16, 13, 770, 24), msg, _hud);
                return;
            }

            HandleCameraEvents();

            int count = live ? (_latestLiveFrame == null ? 0 : 1) : (_run.Frames != null ? _run.Frames.Count : 0);
            bool haveFrame = count > 0;
            if (!live && _shownFrame >= count) _shownFrame = count - 1;
            Frame3D cur = live
                ? _latestLiveFrame
                : (haveFrame ? _run.Frames[Mathf.Clamp(_shownFrame, 0, count - 1)] : null);

            int pop = (cur != null && cur.Creatures != null) ? cur.Creatures.Count : 0;
            float food = 0f;
            if (cur != null && cur.FoodMaterialGrid != null)
                foreach (var row in cur.FoodMaterialGrid)
                    if (row != null)
                        foreach (var v in row) food += v;
            float tS = cur != null ? cur.TimeS : 0f;

            // ---- info overlay (press H or the +/- button to collapse) ----
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.H)
                _hudExpanded = !_hudExpanded;
            int breeders = 0, seg1 = 0, seg2 = 0, seg3 = 0, seg4 = 0;
            int generationMax = 0, mutationOrigins = 0, mutationBranchMembers = 0;
            float ageSum = 0f, ageMax = 0f, massSum = 0f;
            var lineages = new HashSet<string>();
            if (cur != null && cur.Creatures != null)
                foreach (var cr in cur.Creatures)
                {
                    if (cr.Breeder) breeders++;
                    if (cr.MutatedAtBirth) mutationOrigins++;
                    if (IsMutationBranch(cr)) mutationBranchMembers++;
                    if (cr.Generation > generationMax) generationMax = cr.Generation;
                    if (cr.Lineage != null) lineages.Add(cr.Lineage);
                    int m = cr.Modules != null ? cr.Modules.Count : 0;
                    if (m <= 1) seg1++; else if (m == 2) seg2++; else if (m == 3) seg3++; else seg4++;
                    ageSum += cr.AgeS; massSum += cr.Mass;
                    if (cr.AgeS > ageMax) ageMax = cr.AgeS;
                }
            float detrital = SumGrid(cur != null ? cur.DetritalMaterialGrid : null);
            float ageMeanYr = pop > 0 ? (ageSum / pop) / 31557600f : 0f;
            float ageMaxYr = ageMax / 31557600f;
            string lastEvent = (cur != null && cur.Events != null && cur.Events.Count > 0)
                ? cur.Events[cur.Events.Count - 1] : "";

            float px = 10f, py = 10f, pw = 360f;
            float ph = _hudExpanded ? 316f : 46f;
            DrawRect(new Rect(px, py, pw, ph), new Color(0f, 0f, 0f, 0.66f));
            Color badgeColor = live ? new Color(0.4f, 0.95f, 0.5f) : new Color(0.98f, 0.75f, 0.25f);
            string badgeTxt = live ? (_streamFollow ? "LIVE" : "LIVE (held)") : "RECORDING";
            Color prevc = _badge.normal.textColor;
            _badge.normal.textColor = badgeColor;
            GUI.Label(new Rect(px + 12, py + 9, 180, 28), badgeTxt, _badge);
            _badge.normal.textColor = prevc;
            GUI.Label(new Rect(px + 150, py + 12, 160, 24), $"t {tS / 3600f:0.00} h", _hud);
            if (GUI.Button(new Rect(px + pw - 34, py + 8, 26, 26), _hudExpanded ? "–" : "+"))
                _hudExpanded = !_hudExpanded;
            if (_hudExpanded)
            {
                float y = py + 44f, lh = 22f, lx = px + 12f, lw = pw - 22f;
                GUI.Label(new Rect(lx, y, lw, lh), "LIFE", _sec); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"pop {pop}    breeders {breeders}    lineages {lineages.Count}", _hud); y += lh;
                int shownBirths = live && cur != null ? cur.Births : _birthsCum;
                int shownDeaths = live && cur != null ? cur.Deaths : _deathsCum;
                GUI.Label(new Rect(lx, y, lw, lh), $"births {shownBirths}    deaths {shownDeaths}", _hud); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"age  mean {ageMeanYr:0.00} yr   oldest {ageMaxYr:0.00} yr", _hud); y += lh + 6f;
                GUI.Label(new Rect(lx, y, lw, lh), "GENETICS (segments per body)", _sec); y += lh;
                var mutation = cur?.Diagnostics?.ObservedSession;
                GUI.Label(new Rect(lx, y, lw, lh),
                    $"gen max {generationMax}   mutation branches {mutationBranchMembers}   origins {mutationOrigins}",
                    _hud); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh),
                    $"mutation events {mutation?.MutationEvents ?? 0} (P {mutation?.ParameterMutationEvents ?? 0} / T {mutation?.TopologyMutationEvents ?? 0})",
                    _hud); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"1:{seg1}  2:{seg2}  3:{seg3}  4+:{seg4}   mass {(pop > 0 ? massSum / pop * 1000f : 0f):0.0} g", _hud); y += lh + 6f;
                GUI.Label(new Rect(lx, y, lw, lh), "FOOD & ENERGY", _sec); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"food material {food:0.0e0}   detrital {detrital:0.0e0}", _hud); y += lh;
                if (cur != null && cur.Energy != null)
                    GUI.Label(new Rect(lx, y, lw, lh), BuildEnergyStatus(cur.Energy), _hud);
            }
            if (!string.IsNullOrEmpty(lastEvent))
            {
                DrawRect(new Rect(px, py + ph + 4f, 640f, 24f), new Color(0f, 0f, 0f, 0.5f));
                GUI.Label(new Rect(px + 8f, py + ph + 6f, 630f, 20f), lastEvent, _small);
            }

            // ---- time-series graph (bottom, full width) ----
            float ctrlY = Screen.height - 36f;
            float scrubY = Screen.height - 62f;
            float graphH = 88f;
            float graphY = scrubY - 8f - graphH;
            if (!live)
            {
                var panel = new Rect(12, graphY, Screen.width - 24, graphH);
                DrawRect(panel, new Color(0f, 0f, 0f, 0.55f));
                float pad = 6f;
                float laneH = (panel.height - pad * 3f) / 2f;
                var foodLane = new Rect(panel.x + pad, panel.y + pad, panel.width - pad * 2f, laneH);
                var popLane = new Rect(panel.x + pad, panel.y + pad * 2f + laneH, panel.width - pad * 2f, laneH);
                DrawSparkbars(foodLane, _foodSeries, new Color(0.35f, 0.85f, 0.45f), "food");
                DrawSparkbars(popLane, _popSeries, new Color(0.30f, 0.80f, 1.0f), "pop");
            }

            // ---- scrub slider ----
            if (haveFrame && !live)
            {
                float nv = GUI.HorizontalSlider(new Rect(12, scrubY, Screen.width - 24, 16),
                                                _shownFrame, 0, Mathf.Max(0, count - 1));
                int ni = Mathf.Clamp(Mathf.RoundToInt(nv), 0, count - 1);
                if (ni != _shownFrame)
                {
                    if (live) _streamFollow = false;   // scrubbing detaches from the tail
                    else _playhead = ni;
                    ShowFrame(ni);
                }
            }

            // ---- controls ----
            if (GUI.Button(new Rect(12, ctrlY, 92, 30), PauseLabel())) TogglePause();
            if (GUI.Button(new Rect(110, ctrlY, 44, 30), "<<")) framesPerSecond = Mathf.Max(1f, framesPerSecond * 0.5f);
            if (GUI.Button(new Rect(158, ctrlY, 44, 30), ">>")) framesPerSecond *= 2f;
            if (live)
            {
                if (GUI.Button(new Rect(206, ctrlY, 78, 30), "Live"))
                { _streamFollow = true; if (haveFrame) ShowFrame(_latestLiveFrame); }
            }
            else
            {
                if (GUI.Button(new Rect(206, ctrlY, 78, 30), "Restart")) { _playhead = 0f; ResetCumulative(); }
            }
            if (GUI.Button(new Rect(290, ctrlY, 96, 30), autoOrbit ? "Orbit: on" : "Orbit: off")) autoOrbit = !autoOrbit;
        }

        static string BuildEnergyStatus(EnergyInfo energy)
        {
            var canonical = energy.OrganismChemicalJ.HasValue ||
                energy.FoodInputJ.HasValue || energy.EnvironmentalOutputJ.HasValue;
            if (!canonical)
            {
                return string.Format(
                    CultureInfo.InvariantCulture,
                    "stored chemical {0:0.0e0}   light in {1:0.0e0}   dissipation {2:0.0e0}",
                    energy.LegacyStoredChemicalJ ?? 0d,
                    energy.LegacyLightInputJ ?? 0d,
                    energy.LegacyDissipationJ ?? 0d);
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "chemical {0:0.0e0}   food in {1:0.0e0}   output {2:0.0e0}",
                energy.OrganismChemicalJ ?? 0d,
                energy.FoodInputJ ?? 0d,
                energy.EnvironmentalOutputJ ?? 0d);
        }

        void PopulateObservabilityOverlayContext()
        {
            _observabilityOverlayContext.ConnectionLabel = BuildConnectionLabel();
            _observabilityOverlayContext.FrameStatus = BuildFrameStatus(_latestLiveFrame);
            _observabilityOverlayContext.WaitingCommand = live && _observabilitySession?.Descriptor == null
                ? "uv run python -m sirrobin.cli serve --fps 8"
                : null;
            _observabilityOverlayContext.Descriptor = _observabilitySession?.Descriptor;
            _observabilityOverlayContext.Index = _observabilitySession?.Index;
            _observabilityOverlayContext.Model = _populationModel;
            _observabilityOverlayContext.Snapshots = _observabilitySession?.Snapshots;
            _observabilityOverlayContext.Diagnostics = _observabilityDiagnostics;
        }

        static string BuildFrameStatus(Frame3D frame)
        {
            if (frame == null)
                return null;
            var status = string.Format(
                CultureInfo.InvariantCulture,
                "food material {0:0.0e0}   detrital {1:0.0e0}",
                SumGrid(frame.FoodMaterialGrid),
                SumGrid(frame.DetritalMaterialGrid));
            return frame.Energy == null ? status : status + "   " + BuildEnergyStatus(frame.Energy);
        }

        string BuildConnectionLabel()
        {
            var label = observabilityRecording
                ? "recording"
                : (_client != null && _client.Connected ? "live" : "reconnecting");
            var frame = _latestLiveFrame;
            if (frame?.Creatures == null)
                return label;
            var generationMax = 0;
            var mutationBranchMembers = 0;
            foreach (var creature in frame.Creatures)
            {
                if (creature.Generation > generationMax) generationMax = creature.Generation;
                if (IsMutationBranch(creature)) mutationBranchMembers++;
            }
            var mutation = frame.Diagnostics?.ObservedSession;
            return label + " · pop " + frame.Creatures.Count +
                " · gen " + generationMax +
                " · mutations " + (mutation?.MutationEvents ?? 0) +
                " (P " + (mutation?.ParameterMutationEvents ?? 0) +
                " / T " + (mutation?.TopologyMutationEvents ?? 0) + ")" +
                " · branch " + mutationBranchMembers;
        }

        static bool IsMutationBranch(Creature3D creature)
        {
            return creature != null && (creature.MutatedAtBirth || creature.MutationCount > 0);
        }

        static bool ValidateFrameSceneData(Frame3D frame, out string reason)
        {
            if (frame == null)
            {
                reason = "frame is null";
                return false;
            }
            if (frame.Creatures == null)
            {
                reason = "creatures are missing";
                return false;
            }
            for (var creatureIndex = 0; creatureIndex < frame.Creatures.Count; creatureIndex++)
            {
                var creature = frame.Creatures[creatureIndex];
                if (creature == null)
                {
                    reason = "creature " + creatureIndex + " is null";
                    return false;
                }
                if (creature.Modules == null)
                    continue;
                for (var moduleIndex = 0; moduleIndex < creature.Modules.Count; moduleIndex++)
                {
                    if (creature.Modules[moduleIndex] != null)
                        continue;
                    reason = "creature " + creatureIndex + " module " + moduleIndex + " is null";
                    return false;
                }
            }
            if (frame.FoodMaterialGrid == null)
            {
                reason = "food material grid is missing";
                return false;
            }
            for (var rowIndex = 0; rowIndex < frame.FoodMaterialGrid.Count; rowIndex++)
            {
                if (frame.FoodMaterialGrid[rowIndex] != null)
                    continue;
                reason = "food material grid row " + rowIndex + " is null";
                return false;
            }
            reason = null;
            return true;
        }

        void RegisterStructuredMutationNotice(JObject payload)
        {
            var creatures = payload?["creatures"] as JArray;
            if (creatures == null)
                return;
            foreach (var item in creatures)
            {
                var creature = item as JObject;
                var mutatedAtBirth = creature?["mutated_at_birth"];
                if (mutatedAtBirth == null || mutatedAtBirth.Type != JTokenType.Boolean ||
                    !mutatedAtBirth.Value<bool>())
                    continue;
                var idToken = creature["id"];
                if (idToken == null || idToken.Type != JTokenType.Integer)
                    continue;
                var id = idToken.Value<int>();
                if (!_noticedMutationCreatureIds.Add(id))
                    continue;
                var kind = creature.Value<string>("mutation_kind");
                var summary = creature.Value<string>("mutation_summary");
                var detail = "creature " + id.ToString(CultureInfo.InvariantCulture);
                if (!string.IsNullOrEmpty(kind))
                    detail += ": " + kind;
                if (!string.IsNullOrEmpty(summary))
                    detail += "; " + summary;
                RegisterMutationNotice(detail);
            }
        }

        void RegisterMutationNotice(string message)
        {
            _mutationNoticeTitle = "MUTATION";
            _mutationNoticeDetail = message;
            _mutationNoticeColor = new Color(0.55f, 0.16f, 0.68f, 0.92f);
            _mutationNoticeUntil = Time.unscaledTime + MutationNoticeDurationS;
        }

        void DrawMutationNotice()
        {
            if (string.IsNullOrEmpty(_mutationNoticeTitle))
                return;
            if (Time.unscaledTime >= _mutationNoticeUntil)
            {
                _mutationNoticeTitle = null;
                _mutationNoticeDetail = null;
                return;
            }
            var width = Mathf.Min(760f, Mathf.Max(280f, Screen.width - 40f));
            var panel = new Rect((Screen.width - width) * 0.5f, 66f, width, 54f);
            DrawRect(panel, _mutationNoticeColor);
            GUI.Label(
                new Rect(panel.x + 10f, panel.y + 4f, panel.width - 20f, 22f),
                _mutationNoticeTitle,
                _badge);
            GUI.Label(
                new Rect(panel.x + 10f, panel.y + 27f, panel.width - 20f, 20f),
                _mutationNoticeDetail,
                _small);
        }

        void HandleCameraEvents()
        {
            var e = Event.current;   // IMGUI events: handler-independent orbit/zoom/pause
            if (e.type == EventType.MouseDown && e.button == 0) _dragging = true;
            if (e.type == EventType.MouseUp && e.button == 0) _dragging = false;
            if (e.type == EventType.MouseDrag && e.button == 0 && _cam != null)
            {
                _cam.yaw += e.delta.x * 0.4f;
                _cam.pitch -= e.delta.y * 0.3f;
                e.Use();
            }
            if (e.type == EventType.ScrollWheel && _cam != null)
            {
                _cam.Zoom(1f + e.delta.y * 0.05f);
                e.Use();
            }
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Space)
            {
                TogglePause();
                e.Use();
            }
        }

        void TogglePause()
        {
            if (live)
            {
                _streamFollow = !_streamFollow;
                if (_streamFollow && _latestLiveFrame != null)
                    ShowFrame(_latestLiveFrame);
            }
            else playing = !playing;
        }

        void ReturnToLive()
        {
            _streamFollow = true;
            if (_latestLiveFrame != null)
                ShowFrame(_latestLiveFrame);
        }

        void AddObservabilityDiagnostic(string diagnostic)
        {
            if (string.IsNullOrEmpty(diagnostic))
                return;
            if (_observabilityDiagnostics.Count > 0 &&
                string.Equals(_observabilityDiagnostics[_observabilityDiagnostics.Count - 1], diagnostic,
                    System.StringComparison.Ordinal))
                return;
            _observabilityDiagnostics.Add(diagnostic);
            if (_observabilityDiagnostics.Count > 20)
                _observabilityDiagnostics.RemoveAt(0);
        }

        string PauseLabel()
        {
            if (UsesObservability) return _streamFollow ? "Pause" : "Resume";
            return playing ? "Pause" : "Play";
        }

        void EnsureStyles()
        {
            if (_hud != null) return;
            _hud = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            _hud.normal.textColor = Color.white;
            _badge = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold };
            _small = new GUIStyle(GUI.skin.label) { fontSize = 12 };
            _small.normal.textColor = new Color(0.85f, 0.90f, 0.96f);
            _sec = new GUIStyle(GUI.skin.label) { fontSize = 15, fontStyle = FontStyle.Bold };
            _sec.normal.textColor = new Color(0.55f, 0.85f, 1.0f);
        }

        static float SumGrid(List<List<float>> g)
        {
            float s = 0f;
            if (g != null)
                foreach (var row in g)
                    if (row != null)
                        foreach (var v in row) s += v;
            return s;
        }

        static bool TryReadPositiveFloat(JObject source, string field, out float value)
        {
            value = 0f;
            var token = source?[field];
            if (token == null || (token.Type != JTokenType.Integer && token.Type != JTokenType.Float))
                return false;
            var number = token.Value<double>();
            if (double.IsNaN(number) || double.IsInfinity(number) || number <= 0d || number > float.MaxValue)
                return false;
            value = (float)number;
            return true;
        }

        static bool TryReadPositiveInt(JObject source, string field, out int value)
        {
            value = 0;
            var token = source?[field];
            if (token == null || token.Type != JTokenType.Integer)
                return false;
            var number = token.Value<long>();
            if (number <= 0 || number > int.MaxValue)
                return false;
            value = (int)number;
            return true;
        }

        // One normalized lane of vertical bars, newest sample at the right edge.
        void DrawSparkbars(Rect lane, List<float> s, Color col, string label)
        {
            DrawRect(lane, new Color(0.05f, 0.06f, 0.08f, 0.85f));
            int n = s.Count;
            float mx = 0f;
            for (int i = 0; i < n; i++) if (s[i] > mx) mx = s[i];
            float inv = mx > 1e-6f ? 1f / mx : 0f;
            const float barW = 2f;
            int maxBars = Mathf.Max(1, (int)(lane.width / barW));
            int show = Mathf.Min(n, maxBars);
            float baseY = lane.yMax - 3f;
            float barSpan = lane.height - 22f;
            for (int i = 0; i < show; i++)
            {
                float v = s[n - show + i];
                float h = Mathf.Clamp01(v * inv) * barSpan;
                float x = lane.xMax - (show - i) * barW;
                DrawRect(new Rect(x, baseY - h, barW, h), col);
            }
            string txt = n > 0
                ? $"{label}   now {s[n - 1]:0.##}    max {mx:0.##}"
                : $"{label}   --";
            GUI.Label(new Rect(lane.x + 6, lane.y + 2, lane.width - 12, 18), txt, _small);
        }

        void DrawRect(Rect r, Color c)
        {
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, WhitePx());
            GUI.color = old;
        }

        static Texture2D WhitePx()
        {
            if (_px == null)
            {
                _px = new Texture2D(1, 1);
                _px.SetPixel(0, 0, Color.white);
                _px.Apply();
            }
            return _px;
        }
    }
}
