using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SirRobin.Viewer.Observability
{
    public sealed class PopulationMetricSample
    {
        internal PopulationMetricSample(long sequence, long? step, double? timeS, double value)
        {
            Sequence = sequence;
            Step = step;
            TimeS = timeS;
            Value = value;
        }

        public long Sequence { get; }
        public long? Step { get; }
        public double? TimeS { get; }
        public double Value { get; }
    }

    public sealed class PopulationMetricLane
    {
        internal PopulationMetricLane(
            string key,
            string label,
            string unit,
            IReadOnlyList<PopulationMetricSample> samples)
        {
            Key = key;
            Label = label;
            Unit = unit;
            Samples = samples;
        }

        public string Key { get; }
        public string Label { get; }
        public string Unit { get; }
        public IReadOnlyList<PopulationMetricSample> Samples { get; }
    }

    public sealed class PopulationRecordCategory
    {
        internal PopulationRecordCategory(
            string key,
            string label,
            int priority,
            IReadOnlyList<RecordEnvelope> records,
            int totalRecordCount = -1)
        {
            Key = key;
            Label = label;
            Priority = priority;
            Records = records;
            TotalRecordCount = totalRecordCount < 0 ? records.Count : totalRecordCount;
        }

        public string Key { get; }
        public string Label { get; }
        public int Priority { get; }
        public int TotalRecordCount { get; }
        public IReadOnlyList<RecordEnvelope> Records { get; }
    }

    public sealed class PopulationViewModel
    {
        private readonly MetricDefinition[] metricDefinitions;
        private readonly RecordTypeDefinition[] recordTypeDefinitions;
        private readonly RecordIndex index;
        private long metricLanesVersion = -1;
        private IReadOnlyList<PopulationMetricLane> metricLanesCache;
        private long categoryCacheVersion = -1;
        private double? categoryCacheLower;
        private double? categoryCacheUpper;
        private bool categoryCacheUsesTime;
        private int categoryCacheMaxRecords;
        private IReadOnlyList<PopulationRecordCategory> categoryCache;
        private long subjectCacheVersion = -1;
        private string subjectCacheKind;
        private string subjectCacheId;
        private int subjectCacheMaxRecords;
        private int subjectCacheTotal;
        private IReadOnlyList<RecordEnvelope> subjectCache;

        private string selectedRecordId;

        public PopulationViewModel(SessionDescriptor descriptor, RecordIndex index)
        {
            if (descriptor == null)
                throw new ArgumentNullException(nameof(descriptor));
            this.index = index ?? throw new ArgumentNullException(nameof(index));
            metricDefinitions = CopyMetricDefinitions(descriptor.Metrics);
            recordTypeDefinitions = CopyRecordTypeDefinitions(descriptor.RecordTypes);
        }

        public IReadOnlyList<PopulationMetricLane> MetricLanes
        {
            get
            {
                if (metricLanesCache != null && metricLanesVersion == index.Version)
                    return metricLanesCache;
                var lanes = new List<PopulationMetricLane>();
                foreach (var definition in metricDefinitions)
                {
                    var indexedSamples = index.MetricSamples(definition.Key);
                    var samples = new List<PopulationMetricSample>(indexedSamples.Count);
                    foreach (var record in indexedSamples)
                    {
                        var token = record.Payload?["values"]?[definition.Key];
                        if (!TryGetFiniteNumber(token, out var value))
                            continue;
                        samples.Add(new PopulationMetricSample(
                            record.Sequence,
                            record.Step,
                            record.TimeS,
                            value));
                    }
                    if (samples.Count == 0)
                        continue;
                    lanes.Add(new PopulationMetricLane(
                        definition.Key,
                        definition.Label,
                        definition.Unit,
                        samples.AsReadOnly()));
                }
                metricLanesCache = lanes.AsReadOnly();
                metricLanesVersion = index.Version;
                return metricLanesCache;
            }
        }

        public IReadOnlyList<PopulationRecordCategory> RecordCategories =>
            BuildRecordCategories(null, null, false, int.MaxValue);

        public IReadOnlyList<PopulationRecordCategory> RecordCategoriesPage(int maxRecordsPerCategory)
        {
            return BuildRecordCategories(null, null, false, maxRecordsPerCategory);
        }

        public IReadOnlyList<PopulationRecordCategory> RecordCategoriesInRange(
            double lower,
            double upper,
            bool usesTime,
            int maxRecordsPerCategory = int.MaxValue)
        {
            return BuildRecordCategories(lower, upper, usesTime, maxRecordsPerCategory);
        }

        public IReadOnlyList<RecordEnvelope> RecordsForSubject(string kind, string id)
        {
            return RecordsForSubject(kind, id, int.MaxValue, out _);
        }

        public IReadOnlyList<RecordEnvelope> RecordsForSubject(
            string kind, string id, int maxRecords, out int totalRecordCount)
        {
            if (subjectCache != null && subjectCacheVersion == index.Version &&
                subjectCacheMaxRecords == maxRecords &&
                string.Equals(subjectCacheKind, kind, StringComparison.Ordinal) &&
                string.Equals(subjectCacheId, id, StringComparison.Ordinal))
            {
                totalRecordCount = subjectCacheTotal;
                return CopyRecords(subjectCache);
            }

            subjectCache = index.RecordsForSubject(kind, id, maxRecords, out subjectCacheTotal);
            subjectCacheVersion = index.Version;
            subjectCacheKind = kind;
            subjectCacheId = id;
            subjectCacheMaxRecords = maxRecords;
            totalRecordCount = subjectCacheTotal;
            return CopyRecords(subjectCache);
        }

        private IReadOnlyList<PopulationRecordCategory> BuildRecordCategories(
            double? lower,
            double? upper,
            bool usesTime,
            int maxRecordsPerCategory)
        {
            if (categoryCache != null && categoryCacheVersion == index.Version &&
                categoryCacheLower == lower && categoryCacheUpper == upper &&
                categoryCacheUsesTime == usesTime && categoryCacheMaxRecords == maxRecordsPerCategory)
                return CopyCategories(categoryCache);

            var categories = new List<PopulationRecordCategory>();
            foreach (var definition in recordTypeDefinitions)
            {
                var records = index.RecordsOfTypePage(
                    definition.Key, lower, upper, usesTime, maxRecordsPerCategory, out var total);
                if (total == 0)
                    continue;
                categories.Add(new PopulationRecordCategory(
                    definition.Key, definition.Label, definition.Priority, records, total));
            }
            categoryCache = categories.AsReadOnly();
            categoryCacheVersion = index.Version;
            categoryCacheLower = lower;
            categoryCacheUpper = upper;
            categoryCacheUsesTime = usesTime;
            categoryCacheMaxRecords = maxRecordsPerCategory;
            return CopyCategories(categoryCache);
        }

        private static IReadOnlyList<PopulationRecordCategory> CopyCategories(
            IReadOnlyList<PopulationRecordCategory> source)
        {
            var categories = new PopulationRecordCategory[source.Count];
            for (var i = 0; i < source.Count; i++)
            {
                var records = CopyRecords(source[i].Records);
                categories[i] = new PopulationRecordCategory(
                    source[i].Key,
                    source[i].Label,
                    source[i].Priority,
                    records,
                    source[i].TotalRecordCount);
            }
            return Array.AsReadOnly(categories);
        }

        private static IReadOnlyList<RecordEnvelope> CopyRecords(IReadOnlyList<RecordEnvelope> source)
        {
            var records = new RecordEnvelope[source.Count];
            for (var i = 0; i < source.Count; i++)
                records[i] = RecordCopies.CloneRecord(source[i], source[i].Payload != null);
            return Array.AsReadOnly(records);
        }

        public IReadOnlyList<SequenceGap> SequenceGaps
        {
            get
            {
                var indexedGaps = index.SequenceGaps;
                var gaps = new SequenceGap[indexedGaps.Count];
                for (var i = 0; i < gaps.Length; i++)
                    gaps[i] = new SequenceGap(
                        indexedGaps[i].FirstMissingSequence,
                        indexedGaps[i].LastMissingSequence);
                return Array.AsReadOnly(gaps);
            }
        }

        public RecordEnvelope SelectedRecord
        {
            get
            {
                if (selectedRecordId != null && index.TryGetRecord(selectedRecordId, out var record))
                    return record;
                return null;
            }
        }

        public bool SelectRecord(string recordId)
        {
            if (string.IsNullOrEmpty(recordId) || !index.TryGetRecord(recordId, out _))
                return false;
            selectedRecordId = recordId;
            return true;
        }

        public void ClearSelection()
        {
            selectedRecordId = null;
        }

        private static MetricDefinition[] CopyMetricDefinitions(MetricDefinition[] definitions)
        {
            if (definitions == null)
                return Array.Empty<MetricDefinition>();
            var copies = new MetricDefinition[definitions.Length];
            for (var i = 0; i < copies.Length; i++)
            {
                var source = definitions[i] ?? throw new ArgumentException(
                    "Metric definitions must not contain null entries.",
                    nameof(definitions));
                copies[i] = new MetricDefinition
                {
                    Key = source.Key,
                    Label = source.Label,
                    Unit = source.Unit
                };
            }
            return copies;
        }

        private static RecordTypeDefinition[] CopyRecordTypeDefinitions(RecordTypeDefinition[] definitions)
        {
            if (definitions == null)
                return Array.Empty<RecordTypeDefinition>();
            var copies = new RecordTypeDefinition[definitions.Length];
            for (var i = 0; i < copies.Length; i++)
            {
                var source = definitions[i] ?? throw new ArgumentException(
                    "Record type definitions must not contain null entries.",
                    nameof(definitions));
                copies[i] = new RecordTypeDefinition
                {
                    Key = source.Key,
                    Label = source.Label,
                    Priority = source.Priority
                };
            }
            return copies;
        }

        private static bool TryGetFiniteNumber(JToken token, out double value)
        {
            if (token != null &&
                (token.Type == JTokenType.Integer || token.Type == JTokenType.Float))
            {
                value = token.Value<double>();
                if (!double.IsNaN(value) && !double.IsInfinity(value))
                    return true;
            }
            value = default;
            return false;
        }
    }
}
