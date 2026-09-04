using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SirRobin.Viewer.Observability
{
    public enum ObservabilityOverlayState
    {
        Closed,
        Peek,
        Explore
    }

    /// <summary>
    /// Immediate-mode presentation for supplied observability data.  The caller owns
    /// transport, selection effects, and layout integration; this class only renders
    /// the declared descriptor and records already present in the supplied index.
    /// </summary>
    public sealed class ObservabilityOverlay
    {
        private const float Margin = 12f;
        private readonly NavigationHistory navigation = new NavigationHistory();
        private Vector2 scroll;
        private float rangeStart;
        private float rangeEnd = 1f;
        private bool hasRange;
        private bool rangeUsesTime;
        private SubjectRef selectedSubject;

        public ObservabilityOverlayState State { get; private set; }
        public NavigationHistory Navigation => navigation;

        public void ToggleExplore()
        {
            State = State == ObservabilityOverlayState.Explore
                ? ObservabilityOverlayState.Closed
                : ObservabilityOverlayState.Explore;
        }

        public void SetState(ObservabilityOverlayState state)
        {
            State = state;
        }

        public void Draw(ObservabilityOverlayContext context)
        {
            if (context == null)
                throw new ArgumentNullException(nameof(context));

            var current = Event.current;
            if (current != null && current.type == EventType.KeyDown && current.keyCode == KeyCode.O)
            {
                ToggleExplore();
                current.Use();
            }

            if (State == ObservabilityOverlayState.Closed)
            {
                DrawIndicator(context, "O: explore");
                return;
            }

            if (State == ObservabilityOverlayState.Peek)
            {
                DrawIndicator(context, "O: explore");
                return;
            }

            DrawExplore(context);
        }

        private void DrawIndicator(ObservabilityOverlayContext context, string instruction)
        {
            var connection = string.IsNullOrEmpty(context.ConnectionLabel)
                ? "observability"
                : context.ConnectionLabel;
            var run = context.Descriptor == null ? "waiting for descriptor" : context.Descriptor.SessionId;
            var waiting = context.Descriptor == null && !string.IsNullOrEmpty(context.WaitingCommand)
                ? context.WaitingCommand + " · " + instruction
                : instruction;
            var hasFrameStatus = !string.IsNullOrEmpty(context.FrameStatus);
            var width = Mathf.Min(720f, Mathf.Max(300f, Screen.width - Margin * 2f));
            var x = Mathf.Max(Margin, Screen.width - Margin - width);
            GUI.Box(new Rect(x, Margin, width, hasFrameStatus ? 64f : 46f), GUIContent.none);
            GUI.Label(new Rect(x + 8f, Margin + 5f, width - 16f, 18f), connection + " · " + run);
            GUI.Label(new Rect(x + 8f, Margin + 24f, width - 16f, 17f), waiting);
            if (hasFrameStatus)
                GUI.Label(new Rect(x + 8f, Margin + 42f, width - 16f, 17f), context.FrameStatus);
        }

        private void DrawExplore(ObservabilityOverlayContext context)
        {
            var area = new Rect(Margin, Margin, Mathf.Max(300f, Screen.width - Margin * 2f),
                Mathf.Max(220f, Screen.height - Margin * 2f));
            GUI.Box(area, GUIContent.none);
            GUILayout.BeginArea(new Rect(area.x + 10f, area.y + 8f, area.width - 20f, area.height - 16f));
            GUILayout.BeginHorizontal();
            GUILayout.Label("OBSERVABILITY", GUI.skin.label);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Return to live", GUILayout.Width(112f)))
            {
                hasRange = false;
                selectedSubject = null;
                State = ObservabilityOverlayState.Closed;
                context.ReturnToLive?.Invoke();
            }
            if (GUILayout.Button("Close", GUILayout.Width(62f)))
                State = ObservabilityOverlayState.Closed;
            GUILayout.EndHorizontal();

            if (context.Descriptor == null || context.Index == null || context.Model == null)
            {
                GUILayout.Label("Schema diagnostic: no accepted session descriptor is available.");
                DrawDiagnostics(context, null);
                GUILayout.EndArea();
                return;
            }

            GUILayout.Label(BuildRunIdentity(context));
            if (!string.IsNullOrEmpty(context.FrameStatus))
                GUILayout.Label(context.FrameStatus);
            DrawBreadcrumbs(context);

            scroll = GUILayout.BeginScrollView(scroll);
            DrawMetricLanes(context);
            DrawReceivedCategories(context);
            DrawSelectedRecord(context);
            DrawDiagnostics(context, context.Model);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private static string BuildRunIdentity(ObservabilityOverlayContext context)
        {
            var descriptor = context.Descriptor;
            var connection = string.IsNullOrEmpty(context.ConnectionLabel)
                ? "observability"
                : context.ConnectionLabel;
            return connection + " · run " + descriptor.SessionId + " · " + descriptor.Simulation;
        }

        private void DrawBreadcrumbs(ObservabilityOverlayContext context)
        {
            var breadcrumbs = navigation.Breadcrumbs;
            if (breadcrumbs.Count == 0)
                return;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Path:", GUILayout.Width(36f));
            for (var i = 0; i < breadcrumbs.Count; i++)
            {
                var recordId = breadcrumbs[i];
                if (GUILayout.Button(recordId, GUILayout.ExpandWidth(false)))
                {
                    while (!string.Equals(navigation.CurrentRecordId, recordId, StringComparison.Ordinal) &&
                           navigation.Back() != null)
                    {
                    }
                    selectedSubject = null;
                }
            }
            if (GUILayout.Button("Back", GUILayout.Width(48f)))
            {
                navigation.Back();
                selectedSubject = null;
            }
            if (GUILayout.Button("Forward", GUILayout.Width(58f)))
            {
                navigation.Forward();
                selectedSubject = null;
            }
            GUILayout.EndHorizontal();
        }

        private void DrawMetricLanes(ObservabilityOverlayContext context)
        {
            var lanes = context.Model.MetricLanes;
            if (lanes.Count == 0)
                return;

            GUILayout.Space(6f);
            GUILayout.Label("Received metric samples");
            DrawRangeControl(lanes);
            foreach (var lane in lanes)
                DrawMetricLane(lane);
        }

        private void DrawRangeControl(IReadOnlyList<PopulationMetricLane> lanes)
        {
            if (!TryGetRange(lanes, out var lower, out var upper, out var usesTime))
                return;
            if (!hasRange || rangeStart < lower || rangeEnd > upper || rangeStart > rangeEnd)
            {
                rangeStart = (float)lower;
                rangeEnd = (float)upper;
                hasRange = true;
            }
            rangeUsesTime = usesTime;
            if (Math.Abs(upper - lower) < double.Epsilon)
            {
                GUILayout.Label((usesTime ? "time" : "step") + ": " + lower.ToString("0.###"));
                return;
            }

            GUILayout.Label((usesTime ? "time range" : "step range") + ": " +
                rangeStart.ToString("0.###") + " – " + rangeEnd.ToString("0.###"));
            rangeStart = GUI.HorizontalSlider(GUILayoutUtility.GetRect(120f, 18f), rangeStart, (float)lower,
                (float)Math.Max(lower, rangeEnd));
            rangeEnd = GUI.HorizontalSlider(GUILayoutUtility.GetRect(120f, 18f), rangeEnd,
                (float)Math.Min(upper, rangeStart), (float)upper);
        }

        private void DrawMetricLane(PopulationMetricLane lane)
        {
            var visible = new List<PopulationMetricSample>();
            for (var i = 0; i < lane.Samples.Count; i++)
            {
                var sample = lane.Samples[i];
                if (!IsInSelectedRange(sample))
                    continue;
                visible.Add(sample);
            }
            if (visible.Count == 0)
                return;
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label(lane.Label + " (" + lane.Unit + ")");
            DrawMetricPlot(visible);
            var firstTail = Math.Max(0, visible.Count - 6);
            var tail = new string[visible.Count - firstTail];
            for (var i = firstTail; i < visible.Count; i++)
                tail[i - firstTail] = FormatSample(visible[i]);
            GUILayout.Label(string.Join("   ", tail));
            GUILayout.EndVertical();
        }

        private void DrawMetricPlot(IReadOnlyList<PopulationMetricSample> samples)
        {
            var plot = GUILayoutUtility.GetRect(120f, 48f, GUILayout.ExpandWidth(true));
            GUI.Box(plot, GUIContent.none);
            var minValue = double.PositiveInfinity;
            var maxValue = double.NegativeInfinity;
            var minCoordinate = double.PositiveInfinity;
            var maxCoordinate = double.NegativeInfinity;
            for (var i = 0; i < samples.Count; i++)
            {
                minValue = Math.Min(minValue, samples[i].Value);
                maxValue = Math.Max(maxValue, samples[i].Value);
                var coordinate = CoordinateOf(samples[i]);
                minCoordinate = Math.Min(minCoordinate, coordinate);
                maxCoordinate = Math.Max(maxCoordinate, coordinate);
            }

            var valueSpan = maxValue - minValue;
            var coordinateSpan = maxCoordinate - minCoordinate;
            var stride = Math.Max(1, (int)Math.Ceiling(samples.Count / 1000d));
            var priorColor = GUI.color;
            GUI.color = new Color(0.25f, 0.82f, 1f, 0.95f);
            for (var i = 0; i < samples.Count; i += stride)
            {
                var normalizedX = coordinateSpan <= double.Epsilon
                    ? 0.5d
                    : (CoordinateOf(samples[i]) - minCoordinate) / coordinateSpan;
                var normalizedY = valueSpan <= double.Epsilon
                    ? 0.5d
                    : (samples[i].Value - minValue) / valueSpan;
                var x = plot.x + 2f + (float)normalizedX *
                    Math.Max(1f, plot.width - 4f);
                var y = plot.yMax - 3f - (float)normalizedY *
                    Math.Max(1f, plot.height - 6f);
                GUI.DrawTexture(new Rect(x - 1f, y - 1f, 2f, 2f), Texture2D.whiteTexture);
            }
            GUI.color = priorColor;
            GUILayout.Label("samples " + samples.Count + "   min " + minValue.ToString("0.###") +
                "   max " + maxValue.ToString("0.###") +
                (stride > 1 ? "   displayed every " + stride + "th supplied sample" : string.Empty));
        }

        private double CoordinateOf(PopulationMetricSample sample)
        {
            if (rangeUsesTime && sample.TimeS.HasValue)
                return sample.TimeS.Value;
            if (!rangeUsesTime && sample.Step.HasValue)
                return sample.Step.Value;
            return sample.Sequence;
        }

        private void DrawReceivedCategories(ObservabilityOverlayContext context)
        {
            var categories = hasRange
                ? context.Model.RecordCategoriesInRange(rangeStart, rangeEnd, rangeUsesTime, 50)
                : context.Model.RecordCategoriesPage(50);
            if (categories.Count == 0)
                return;

            GUILayout.Space(6f);
            GUILayout.Label("Received record categories");
            GUILayout.BeginVertical();
            foreach (var category in categories)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                GUILayout.Label(category.Label + " (" + category.TotalRecordCount + ")");
                var omitted = category.TotalRecordCount - category.Records.Count;
                if (omitted > 0)
                    GUILayout.Label(omitted + " older matching records omitted from this list");
                for (var i = category.Records.Count - 1; i >= 0; i--)
                {
                    var record = category.Records[i];
                    if (!GUILayout.Button(record.RecordId, GUILayout.ExpandWidth(false)))
                        continue;
                    navigation.Open(record.RecordId);
                    selectedSubject = null;
                }
                GUILayout.EndVertical();
            }
            GUILayout.EndVertical();
        }

        private void DrawSelectedRecord(ObservabilityOverlayContext context)
        {
            var selected = navigation.CurrentRecordId;
            if (string.IsNullOrEmpty(selected))
            {
                DrawSelectedSubject(context);
                return;
            }
            if (!context.Model.SelectRecord(selected))
            {
                GUILayout.Label("Schema diagnostic: selected record is no longer available.");
                return;
            }
            var record = context.Model.SelectedRecord;
            if (record.Payload == null && context.Snapshots != null &&
                context.Snapshots.TryGet(record.RecordId, out var retainedSnapshot))
                record = retainedSnapshot;

            GUILayout.Space(6f);
            GUILayout.Label("Record " + record.RecordId + " · " + record.RecordType);
            DrawJsonRows(record.Payload, "payload");
            DrawJsonRows(record.Provenance, "provenance");
            var links = record.Links ?? Array.Empty<RecordLink>();
            if (links.Length == 0)
            {
                GUILayout.Label("no supplied links");
            }
            GUILayout.Label("Supplied links");
            foreach (var link in links)
            {
                var label = string.IsNullOrEmpty(link.Label) ? link.Rel : link.Label;
                if (!GUILayout.Button(label, GUILayout.ExpandWidth(false)))
                    continue;
                if (!string.IsNullOrEmpty(link.RecordId))
                {
                    navigation.Open(link.RecordId);
                    selectedSubject = null;
                }
                else if (link.Subject != null)
                {
                    selectedSubject = CloneSubject(link.Subject);
                    context.SubjectSelected?.Invoke(link.Subject);
                }
            }
            DrawSelectedSubject(context);
        }

        private void DrawSelectedSubject(ObservabilityOverlayContext context)
        {
            if (selectedSubject == null)
                return;
            GUILayout.Space(4f);
            GUILayout.Label("Subject " + selectedSubject.Label + " · " + selectedSubject.Kind + ":" + selectedSubject.Id);
            var records = context.Model.RecordsForSubject(
                selectedSubject.Kind, selectedSubject.Id, 50, out var totalRecordCount);
            if (records.Count == 0)
            {
                GUILayout.Label("no further data supplied");
                return;
            }
            GUILayout.Label("Supplied subject records");
            var omitted = totalRecordCount - records.Count;
            if (omitted > 0)
                GUILayout.Label(omitted + " older subject records omitted from this list");
            for (var i = records.Count - 1; i >= 0; i--)
            {
                var record = records[i];
                if (!GUILayout.Button(record.RecordId + " - " + record.RecordType, GUILayout.ExpandWidth(false)))
                    continue;
                navigation.Open(record.RecordId);
                selectedSubject = null;
            }
        }

        private static SubjectRef CloneSubject(SubjectRef source)
        {
            return new SubjectRef { Kind = source.Kind, Id = source.Id, Label = source.Label };
        }

        public static IReadOnlyList<string> BuildJsonRows(
            JToken value,
            string root,
            int maxRows = 64,
            int maxDepth = 6,
            int maxArrayItems = 32,
            int maxCharactersPerRow = 512)
        {
            if (maxRows <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxRows));
            if (maxDepth <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxDepth));
            if (maxArrayItems <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxArrayItems));
            if (maxCharactersPerRow <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxCharactersPerRow));
            if (value == null)
                return Array.Empty<string>();

            var rows = new List<string>(Math.Min(maxRows, 64));
            var truncated = false;
            var maxPathCharacters = Math.Max(32, maxCharactersPerRow / 2);
            AppendJsonRows(value, TruncateJsonText(root, maxPathCharacters, "... <path truncated>"),
                0, maxRows, maxDepth, maxArrayItems, maxCharactersPerRow, rows, ref truncated);
            if (truncated)
            {
                const string omission = "... additional supplied data omitted";
                if (rows.Count == maxRows)
                    rows[rows.Count - 1] = omission;
                else
                    rows.Add(omission);
            }
            for (var i = 0; i < rows.Count; i++)
                rows[i] = TruncateJsonRow(rows[i], maxCharactersPerRow);
            return rows.AsReadOnly();
        }

        private static void AppendJsonRows(
            JToken token,
            string path,
            int depth,
            int maxRows,
            int maxDepth,
            int maxArrayItems,
            int maxCharactersPerRow,
            List<string> rows,
            ref bool truncated)
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                return;
            }
            if (depth >= maxDepth)
            {
                AddJsonRow(path + " = <" + token.Type + " contents omitted>", maxRows, rows, ref truncated);
                return;
            }

            if (token is JObject objectValue)
            {
                foreach (var property in objectValue.Properties())
                {
                    var childPath = AppendJsonPath(
                        path, ".", property.Name, Math.Max(32, maxCharactersPerRow / 2));
                    AppendJsonRows(property.Value, childPath, depth + 1,
                        maxRows, maxDepth, maxArrayItems, maxCharactersPerRow, rows, ref truncated);
                    if (rows.Count >= maxRows)
                        break;
                }
                return;
            }
            if (token is JArray array)
            {
                var shown = Math.Min(array.Count, maxArrayItems);
                for (var i = 0; i < shown; i++)
                {
                    var childPath = AppendJsonPath(
                        path, "[", i + "]", Math.Max(32, maxCharactersPerRow / 2));
                    AppendJsonRows(array[i], childPath, depth + 1,
                        maxRows, maxDepth, maxArrayItems, maxCharactersPerRow, rows, ref truncated);
                    if (rows.Count >= maxRows)
                        break;
                }
                if (array.Count > shown)
                    AddJsonRow(path + " = <" + (array.Count - shown) + " array items omitted>",
                        maxRows, rows, ref truncated);
                return;
            }
            var scalar = FormatScalar(token, maxCharactersPerRow);
            AddJsonRow(path + " = " + scalar, maxRows, rows, ref truncated);
        }

        private static void AddJsonRow(string row, int maxRows, List<string> rows, ref bool truncated)
        {
            if (rows.Count >= maxRows)
            {
                truncated = true;
                return;
            }
            rows.Add(row);
        }
        private static string AppendJsonPath(
            string path, string separator, string component, int maxPathCharacters)
        {
            path = TruncateJsonText(path, maxPathCharacters, "... <path truncated>");
            var available = maxPathCharacters - path.Length - separator.Length;
            if (available <= 0)
                return path;
            var boundedComponent = TruncateJsonText(component, available, "... <path truncated>");
            return path + separator + boundedComponent;
        }

        private static string FormatScalar(JToken token, int maxCharacters)
        {
            if (token.Type == JTokenType.String)
            {
                var value = token.Value<string>() ?? string.Empty;
                return JsonConvert.ToString(
                    TruncateJsonText(value, maxCharacters, "... <truncated>"));
            }
            return TruncateJsonText(token.ToString(Formatting.None), maxCharacters, "... <truncated>");
        }

        private static string TruncateJsonText(string value, int maxCharacters, string suffix)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxCharacters)
                return value ?? string.Empty;
            if (maxCharacters <= suffix.Length)
                return suffix.Substring(0, maxCharacters);
            return value.Substring(0, maxCharacters - suffix.Length) + suffix;
        }


        private static string TruncateJsonRow(string row, int maxCharactersPerRow)
        {
            if (row.Length <= maxCharactersPerRow)
                return row;
            const string suffix = "... <truncated>";
            if (maxCharactersPerRow <= suffix.Length)
                return suffix.Substring(0, maxCharactersPerRow);
            return row.Substring(0, maxCharactersPerRow - suffix.Length) + suffix;
        }

        private static void DrawJsonRows(JToken value, string root)
        {
            if (value == null)
                return;
            foreach (var row in BuildJsonRows(value, root))
                GUILayout.Label(row);
        }

        private static void DrawDiagnostics(ObservabilityOverlayContext context, PopulationViewModel model)
        {
            var hasDiagnostics = false;
            if (context.Diagnostics != null)
            {
                foreach (var diagnostic in context.Diagnostics)
                {
                    if (string.IsNullOrEmpty(diagnostic))
                        continue;
                    hasDiagnostics = true;
                    GUILayout.Label("Diagnostic: " + diagnostic);
                }
            }
            if (model != null)
            {
                foreach (var gap in model.SequenceGaps)
                {
                    hasDiagnostics = true;
                    GUILayout.Label("Gap: records " + gap.FirstMissingSequence + " through " +
                        gap.LastMissingSequence + " were not supplied.");
                }
            }
            if (context.Snapshots != null && context.Snapshots.EvictionDiagnosticSet)
            {
                hasDiagnostics = true;
                var oldest = context.Snapshots.OldestRetainedSequence;
                GUILayout.Label("Retention: snapshot payloads before sequence " +
                    (oldest.HasValue ? oldest.Value.ToString() : "unknown") + " are unavailable.");
            }
            if (context.Index != null && context.Index.MetricPayloadsEvicted)
            {
                hasDiagnostics = true;
                GUILayout.Label("Retention: only the newest " + context.Index.MetricPayloadCapacity +
                    " metric payloads are available; older record metadata remains selectable.");
            }
            if (context.Index != null && context.Index.CreatureSamplePayloadsEvicted)
            {
                hasDiagnostics = true;
                GUILayout.Label("Retention: only the newest " + context.Index.CreatureSamplePayloadCapacity +
                    " creature-sample payloads are available; older record metadata remains selectable.");
            }
            if (hasDiagnostics)
                GUILayout.Space(4f);
        }

        private bool IsInSelectedRange(PopulationMetricSample sample)
        {
            if (!hasRange)
                return true;
            if (rangeUsesTime && !sample.TimeS.HasValue)
                return false;
            if (!rangeUsesTime && !sample.Step.HasValue)
                return false;
            var coordinate = rangeUsesTime ? sample.TimeS.Value : sample.Step.Value;
            return coordinate >= rangeStart && coordinate <= rangeEnd;
        }

        private static bool TryGetRange(
            IReadOnlyList<PopulationMetricLane> lanes,
            out double lower,
            out double upper,
            out bool usesTime)
        {
            lower = double.PositiveInfinity;
            upper = double.NegativeInfinity;
            usesTime = false;
            var foundTime = false;
            foreach (var lane in lanes)
            {
                for (var i = 0; i < lane.Samples.Count; i++)
                {
                    if (!lane.Samples[i].TimeS.HasValue)
                        continue;
                    foundTime = true;
                    lower = Math.Min(lower, lane.Samples[i].TimeS.Value);
                    upper = Math.Max(upper, lane.Samples[i].TimeS.Value);
                }
            }
            if (foundTime)
            {
                usesTime = true;
                return true;
            }
            foreach (var lane in lanes)
            {
                for (var i = 0; i < lane.Samples.Count; i++)
                {
                    if (!lane.Samples[i].Step.HasValue)
                        continue;
                    lower = Math.Min(lower, lane.Samples[i].Step.Value);
                    upper = Math.Max(upper, lane.Samples[i].Step.Value);
                }
            }
            return !double.IsPositiveInfinity(lower);
        }

        private static string FormatSample(PopulationMetricSample sample)
        {
            var value = sample.Value.ToString("0.###");
            if (sample.TimeS.HasValue)
                return "t=" + sample.TimeS.Value.ToString("0.###") + ": " + value;
            if (sample.Step.HasValue)
                return "step=" + sample.Step.Value + ": " + value;
            return value;
        }
    }

    /// <summary>Data and callbacks supplied by the runtime that hosts the overlay.</summary>
    public sealed class ObservabilityOverlayContext
    {
        public string ConnectionLabel { get; set; }
        public string FrameStatus { get; set; }
        public string WaitingCommand { get; set; }
        public SessionDescriptor Descriptor { get; set; }
        public RecordIndex Index { get; set; }
        public PopulationViewModel Model { get; set; }
        public SnapshotCache Snapshots { get; set; }
        public IReadOnlyList<string> Diagnostics { get; set; }
        public Action<SubjectRef> SubjectSelected { get; set; }
        public Action ReturnToLive { get; set; }
    }
}
