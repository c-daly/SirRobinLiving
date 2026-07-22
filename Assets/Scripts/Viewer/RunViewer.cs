using System.Collections.Generic;
using System.IO;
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
        StreamClient _client;    // background TCP read-client; hands whole lines to the main thread
        bool _streamReady;       // a header has been received + world built -> frames accepted
        bool _streamFollow = true; // follow the newest frame (false = held/scrubbing)
        float _producerMax = 1f;   // running max of producer-grid cells -> live floor normalizer

        // ---- HUD time-series (one sample per received frame) ----
        readonly List<float> _popSeries = new List<float>();
        readonly List<float> _foodSeries = new List<float>();
        const int SeriesCap = 600;

        GUIStyle _hud, _badge, _small, _sec;
        bool _hudExpanded = true;
        static Texture2D _px;

        void Start()
        {
            if (live)
            {
                _streamFollow = true;
                _client = new StreamClient(host, port);
                _client.Start();        // connects in the background; the header arrives as a line.
                return;                 // never disable in live mode: we wait for the feed.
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

        // Establish (or re-establish) the world from a received header line. A header arriving after
        // frames already flowed means the server restarted / we reconnected: drop the old views +
        // frames but keep the built world (world dimensions are stable across a reconnect).
        void EstablishFromHeader(string headerLine)
        {
            var header = RunLoader.ParseHeader(headerLine);
            if (header == null) return;
            bool reconnect = _streamReady;

            _run = header;                                 // header scalars + empty Frames list
            _halfW = _run.WidthM * 0.5f;
            _halfH = _run.HeightM * 0.5f;
            if (!_worldBuilt)
            {
                BuildWorld();
                BuildEnvironment();
                _worldBuilt = true;
            }
            if (reconnect)
            {
                foreach (var v in _views.Values) v.Destroy();
                _views.Clear();
            }
            _birthsCum = 0; _deathsCum = 0; _shownFrame = -1; _playhead = 0f;
            _popSeries.Clear(); _foodSeries.Clear();
            _producerMax = 1f;
            _streamFollow = true;
            _streamReady = true;
        }

        void BuildWorld()
        {
            _worldRoot = new GameObject("World").transform;
            _worldRoot.SetParent(transform, false);
            _creatureRoot = new GameObject("Creatures").transform;
            _creatureRoot.SetParent(_worldRoot, false);

            float producerMax = (_run.Frames != null && _run.Frames.Count > 0)
                ? GlobalProducerMax(_run) : 1f;   // live starts empty; ProducerFloor renormalises on Update
            _floor = new ProducerFloor(_worldRoot, _run.WidthM, _run.HeightM, _run.DepthM,
                                       _run.GridCols, _run.GridRows, producerMax);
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

        // ---- creature materials: hue from lineage (data-driven), breeders brighter + emissive ----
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

        static float GlobalProducerMax(Run3D run)
        {
            float mx = 0f;
            foreach (var f in run.Frames)
            {
                if (f.ProducerGrid == null) continue;
                foreach (var row in f.ProducerGrid)
                    foreach (var v in row)
                        if (v > mx) mx = v;
            }
            return mx;
        }

        // Live producer grids are pre-normalized against the running max here (cell values run ~1e7-1e8),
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

            if (live)
            {
                DrainStream();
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

        // Drain every whole line the background socket client has received since last frame. The first
        // line of each connection is the "sirrobin-run3d/2" header (rebuilds the world); every other
        // line is one frame. A fresh header mid-session = the server was restarted -> re-establish.
        void DrainStream()
        {
            if (_client == null) return;
            long appended = 0;
            while (_client.TryDequeue(out string line))
            {
                if (line.IndexOf("sirrobin-run3d", System.StringComparison.Ordinal) >= 0)
                {
                    EstablishFromHeader(line);   // (re)connection header
                    continue;
                }
                if (!_streamReady) continue;     // ignore frames until a header set the world up
                var frame = RunLoader.ParseFrame(line);
                if (frame == null) continue;
                _run.Frames.Add(frame);
                _birthsCum += frame.Births;   // live cumulative = running total over the feed
                _deathsCum += frame.Deaths;
                RecordSeries(frame);
                appended++;
            }
            if (appended > 0 && _streamFollow)
                ShowFrame(_run.Frames.Count - 1);   // follow the tail
        }

        void OnDisable()
        {
            _client?.Stop();
            _client = null;
        }

        void RecordSeries(Frame3D f)
        {
            int pop = f.Creatures != null ? f.Creatures.Count : 0;
            float food = 0f;
            if (f.ProducerGrid != null)
                foreach (var row in f.ProducerGrid)
                    if (row != null)
                        foreach (var v in row) { food += v; if (v > _producerMax) _producerMax = v; }
            _popSeries.Add(pop);
            _foodSeries.Add(food);
            if (_popSeries.Count > SeriesCap) _popSeries.RemoveAt(0);
            if (_foodSeries.Count > SeriesCap) _foodSeries.RemoveAt(0);
        }

        void ResetCumulative() { _birthsCum = 0; _deathsCum = 0; _shownFrame = -1; }

        void ShowFrame(int idx)
        {
            if (_run == null || _run.Frames == null || idx < 0 || idx >= _run.Frames.Count) return;
            var frame = _run.Frames[idx];
            // Recording mode owns cumulative births/deaths via frame advance; live owns it in the tailer.
            if (!live && idx > _shownFrame) { _birthsCum += frame.Births; _deathsCum += frame.Deaths; }
            _shownFrame = idx;

            if (_floor != null)
                _floor.Update(live ? NormalizeGrid(frame.ProducerGrid, _producerMax) : frame.ProducerGrid);

            var present = new HashSet<int>();
            if (frame.Creatures != null)
            {
                foreach (var c in frame.Creatures)
                {
                    present.Add(c.Id);
                    if (_views.TryGetValue(c.Id, out var view)) view.Apply(c);
                    else _views[c.Id] = new CreatureView(c, _creatureRoot, _halfW, _halfH,
                                                         creatureScale, MaterialForCreature(c));
                }
            }
            _removeBuffer.Clear();
            foreach (var kv in _views) if (!present.Contains(kv.Key)) _removeBuffer.Add(kv.Key);
            foreach (var id in _removeBuffer) { _views[id].Destroy(); _views.Remove(id); }
        }

        // ---------------- HUD ----------------

        void OnGUI()
        {
            EnsureStyles();

            if (_run == null)
            {
                string msg = live
                    ? "Waiting for live feed...  run:  uv run python -m sirrobin.cli stream --fps 8"
                    : "run3d.json failed to load - place it in Assets/StreamingAssets.";
                GUI.Box(new Rect(8, 8, 780, 34), "");
                GUI.Label(new Rect(16, 13, 770, 24), msg, _hud);
                return;
            }

            HandleCameraEvents();

            int count = _run.Frames != null ? _run.Frames.Count : 0;
            bool haveFrame = count > 0;
            if (_shownFrame >= count) _shownFrame = count - 1;
            Frame3D cur = haveFrame ? _run.Frames[Mathf.Clamp(_shownFrame, 0, count - 1)] : null;

            int pop = (cur != null && cur.Creatures != null) ? cur.Creatures.Count : 0;
            float food = 0f;
            if (cur != null && cur.ProducerGrid != null)
                foreach (var row in cur.ProducerGrid)
                    if (row != null)
                        foreach (var v in row) food += v;
            float tS = cur != null ? cur.TimeS : 0f;

            // ---- info overlay (press H or the +/- button to collapse) ----
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.H)
                _hudExpanded = !_hudExpanded;
            int breeders = 0, seg1 = 0, seg2 = 0, seg3 = 0, seg4 = 0;
            float ageSum = 0f, ageMax = 0f, massSum = 0f;
            var lineages = new HashSet<string>();
            if (cur != null && cur.Creatures != null)
                foreach (var cr in cur.Creatures)
                {
                    if (cr.Breeder) breeders++;
                    if (cr.Lineage != null) lineages.Add(cr.Lineage);
                    int m = cr.Modules != null ? cr.Modules.Count : 0;
                    if (m <= 1) seg1++; else if (m == 2) seg2++; else if (m == 3) seg3++; else seg4++;
                    ageSum += cr.AgeS; massSum += cr.Mass;
                    if (cr.AgeS > ageMax) ageMax = cr.AgeS;
                }
            float zoo = SumGrid(cur != null ? cur.ZooplanktonGrid : null);
            float diss = SumGrid(cur != null ? cur.DissolvedGrid : null);
            float ageMeanYr = pop > 0 ? (ageSum / pop) / 31557600f : 0f;
            float ageMaxYr = ageMax / 31557600f;
            string lastEvent = (cur != null && cur.Events != null && cur.Events.Count > 0)
                ? cur.Events[cur.Events.Count - 1] : "";

            float px = 10f, py = 10f, pw = 360f;
            float ph = _hudExpanded ? 272f : 46f;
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
                GUI.Label(new Rect(lx, y, lw, lh), $"births {_birthsCum}    deaths {_deathsCum}", _hud); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"age  mean {ageMeanYr:0.00} yr   oldest {ageMaxYr:0.00} yr", _hud); y += lh + 6f;
                GUI.Label(new Rect(lx, y, lw, lh), "GENETICS (segments per body)", _sec); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"1:{seg1}  2:{seg2}  3:{seg3}  4+:{seg4}   mass {(pop > 0 ? massSum / pop * 1000f : 0f):0.0} g", _hud); y += lh + 6f;
                GUI.Label(new Rect(lx, y, lw, lh), "FOOD & ENERGY", _sec); y += lh;
                GUI.Label(new Rect(lx, y, lw, lh), $"phyto {food:0.0e0}   zoo {zoo:0.0e0}   N {diss:0.0e0}", _hud); y += lh;
                if (cur != null && cur.Energy != null)
                    GUI.Label(new Rect(lx, y, lw, lh), $"light in {cur.Energy.LightInputJ:0.0e0}   dissip {cur.Energy.DissipationJ:0.0e0}", _hud);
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
            var panel = new Rect(12, graphY, Screen.width - 24, graphH);
            DrawRect(panel, new Color(0f, 0f, 0f, 0.55f));
            float pad = 6f;
            float laneH = (panel.height - pad * 3f) / 2f;
            var foodLane = new Rect(panel.x + pad, panel.y + pad, panel.width - pad * 2f, laneH);
            var popLane = new Rect(panel.x + pad, panel.y + pad * 2f + laneH, panel.width - pad * 2f, laneH);
            DrawSparkbars(foodLane, _foodSeries, new Color(0.35f, 0.85f, 0.45f), "food");
            DrawSparkbars(popLane, _popSeries, new Color(0.30f, 0.80f, 1.0f), "pop");

            // ---- scrub slider ----
            if (haveFrame)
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
                { _streamFollow = true; if (haveFrame) ShowFrame(count - 1); }
            }
            else
            {
                if (GUI.Button(new Rect(206, ctrlY, 78, 30), "Restart")) { _playhead = 0f; ResetCumulative(); }
            }
            if (GUI.Button(new Rect(290, ctrlY, 96, 30), autoOrbit ? "Orbit: on" : "Orbit: off")) autoOrbit = !autoOrbit;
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
                if (_streamFollow && _run != null && _run.Frames != null && _run.Frames.Count > 0)
                    ShowFrame(_run.Frames.Count - 1);
            }
            else playing = !playing;
        }

        string PauseLabel()
        {
            if (live) return _streamFollow ? "Pause" : "Resume";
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
