using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SirRobin.Viewer.Observability
{
    public enum AddResult
    {
        Added,
        Duplicate,
        Conflict,
        Gap,
        RejectedSession
    }

    public sealed class TargetedRecordLink
    {
        public string SourceRecordId { get; }
        public RecordLink Link { get; }

        internal TargetedRecordLink(string sourceRecordId, RecordLink link)
        {
            SourceRecordId = sourceRecordId;
            Link = link;
        }
    }

    public sealed class SequenceGap
    {
        public long FirstMissingSequence { get; }
        public long LastMissingSequence { get; }

        internal SequenceGap(long firstMissingSequence, long lastMissingSequence)
        {
            FirstMissingSequence = firstMissingSequence;
            LastMissingSequence = lastMissingSequence;
        }
    }

    public sealed class RecordIndex
    {
        private readonly string sessionId;
        private readonly Dictionary<string, RecordEnvelope> recordsById =
            new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
        private readonly Dictionary<long, string> recordIdsBySequence = new Dictionary<long, string>();
        private readonly Dictionary<string, string> fingerprintsByRecordId =
            new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<SubjectKey, List<RecordEnvelope>> recordsBySubject =
            new Dictionary<SubjectKey, List<RecordEnvelope>>();
        private readonly Dictionary<string, List<RecordEnvelope>> recordsByType =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordEnvelope>> recordsByTypeTime =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordEnvelope>> recordsByTypeStep =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordEnvelope>> metricSamplesByKey =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordLink>> linksByRecordId =
            new Dictionary<string, List<RecordLink>>(StringComparer.Ordinal);
        private readonly Dictionary<SubjectKey, List<TargetedRecordLink>> linksByTargetSubject =
            new Dictionary<SubjectKey, List<TargetedRecordLink>>();
        private readonly List<SequenceGap> sequenceGaps = new List<SequenceGap>();
        private readonly PayloadRetentionPool metricPayloads;
        private readonly PayloadRetentionPool creatureSamplePayloads;
        private long lastAcceptedSequence;

        public RecordIndex(
            string sessionId,
            int metricPayloadCapacity = 600,
            int creatureSamplePayloadCapacity = 600)
        {
            if (string.IsNullOrEmpty(sessionId))
                throw new ArgumentException("Session ID must be non-empty.", nameof(sessionId));
            this.sessionId = sessionId;
            metricPayloads = new PayloadRetentionPool(metricPayloadCapacity, nameof(metricPayloadCapacity));
            creatureSamplePayloads = new PayloadRetentionPool(
                creatureSamplePayloadCapacity, nameof(creatureSamplePayloadCapacity));
        }

        public IReadOnlyList<SequenceGap> SequenceGaps => sequenceGaps.AsReadOnly();
        public long Version { get; private set; }

        public int MetricPayloadCapacity => metricPayloads.Capacity;

        public int CreatureSamplePayloadCapacity => creatureSamplePayloads.Capacity;

        public bool MetricPayloadsEvicted => metricPayloads.Evicted;

        public bool CreatureSamplePayloadsEvicted => creatureSamplePayloads.Evicted;

        public AddResult Add(RecordEnvelope record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            RecordCopies.ValidateRecord(record, true);
            if (!string.Equals(record.SessionId, sessionId, StringComparison.Ordinal))
                return AddResult.RejectedSession;
            var fingerprint = Fingerprint(record);
            var hasId = fingerprintsByRecordId.ContainsKey(record.RecordId);
            var hasSequence = recordIdsBySequence.TryGetValue(record.Sequence, out var sequenceRecordId);
            if (hasId || hasSequence)
            {
                var exactIdentity = hasId && hasSequence &&
                    string.Equals(sequenceRecordId, record.RecordId, StringComparison.Ordinal);
                var exactContent = exactIdentity &&
                    string.Equals(fingerprintsByRecordId[record.RecordId], fingerprint, StringComparison.Ordinal);
                return exactContent ? AddResult.Duplicate : AddResult.Conflict;
            }
            if (record.Sequence <= lastAcceptedSequence)
                return AddResult.Conflict;

            var highVolume = IsHighVolume(record.RecordType);
            var indexedRecord = RecordCopies.CloneRecord(
                record,
                !IsSnapshot(record.RecordType) && !highVolume);
            if (highVolume)
                RetainHighVolumePayload(record);

            var result = AddResult.Added;
            var expectedSequence = lastAcceptedSequence + 1;
            if (record.Sequence > expectedSequence)
            {
                sequenceGaps.Add(new SequenceGap(expectedSequence, record.Sequence - 1));
                result = AddResult.Gap;
            }

            recordsById.Add(record.RecordId, indexedRecord);
            recordIdsBySequence.Add(record.Sequence, record.RecordId);
            fingerprintsByRecordId.Add(record.RecordId, fingerprint);
            if (indexedRecord.TimeS.HasValue)
                AddByCoordinate(recordsByTypeTime, record.RecordType, indexedRecord, true);
            if (indexedRecord.Step.HasValue)
                AddByCoordinate(recordsByTypeStep, record.RecordType, indexedRecord, false);
            AddTo(recordsByType, record.RecordType, indexedRecord);

            var subjects = indexedRecord.Subjects;
            var suppliedLinks = indexedRecord.Links;
            linksByRecordId.Add(record.RecordId, new List<RecordLink>(suppliedLinks));
            foreach (var subject in subjects)
            {
                var key = new SubjectKey(subject.Kind, subject.Id);
                AddTo(recordsBySubject, key, indexedRecord);
            }
            foreach (var link in suppliedLinks)
            {
                if (link.Subject != null)
                    AddTo(
                        linksByTargetSubject,
                        new SubjectKey(link.Subject.Kind, link.Subject.Id),
                        new TargetedRecordLink(record.RecordId, link));
            }

            if (string.Equals(record.RecordType, "metric.sample", StringComparison.Ordinal))
                IndexMetricSamples(record, indexedRecord);

            Version++;
            lastAcceptedSequence = record.Sequence;
            return result;
        }

        public AddResult SkipPresentation(RecordEnvelope record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            RecordCopies.ValidateRecord(record, true);
            if (!string.Equals(record.SessionId, sessionId, StringComparison.Ordinal))
                return AddResult.RejectedSession;
            var fingerprint = Fingerprint(record);
            var hasId = fingerprintsByRecordId.ContainsKey(record.RecordId);
            var hasSequence = recordIdsBySequence.TryGetValue(record.Sequence, out var sequenceRecordId);
            if (hasId || hasSequence)
            {
                var exactIdentity = hasId && hasSequence &&
                    string.Equals(sequenceRecordId, record.RecordId, StringComparison.Ordinal);
                var exactContent = exactIdentity &&
                    string.Equals(fingerprintsByRecordId[record.RecordId], fingerprint, StringComparison.Ordinal);
                return exactContent ? AddResult.Duplicate : AddResult.Conflict;
            }
            if (record.Sequence <= lastAcceptedSequence)
                return AddResult.Conflict;

            var result = AddResult.Added;
            var expectedSequence = lastAcceptedSequence + 1;
            if (record.Sequence > expectedSequence)
            {
                sequenceGaps.Add(new SequenceGap(expectedSequence, record.Sequence - 1));
                result = AddResult.Gap;
            }
            recordIdsBySequence.Add(record.Sequence, record.RecordId);
            fingerprintsByRecordId.Add(record.RecordId, fingerprint);
            lastAcceptedSequence = record.Sequence;
            return result;
        }

        public bool TryGetRecord(string recordId, out RecordEnvelope record)
        {
            if (recordsById.TryGetValue(recordId, out var stored))
            {
                record = HydrateClone(stored);
                return true;
            }
            record = null;
            return false;
        }

        public IReadOnlyList<RecordEnvelope> RecordsForSubject(string kind, string id)
        {
            return RecordsForSubject(kind, id, int.MaxValue, out _);
        }

        public IReadOnlyList<RecordEnvelope> RecordsForSubject(
            string kind, string id, int maxRecords, out int totalRecordCount)
        {
            if (!recordsBySubject.TryGetValue(new SubjectKey(kind, id), out var values))
            {
                totalRecordCount = 0;
                return Array.Empty<RecordEnvelope>();
            }
            return ReadPage(values, 0, values.Count, maxRecords, out totalRecordCount);
        }

        public IReadOnlyList<RecordEnvelope> RecordsOfType(string recordType)
        {
            return RecordsOfTypePage(recordType, null, null, false, int.MaxValue, out _);
        }

        public IReadOnlyList<RecordEnvelope> RecordsOfTypePage(
            string recordType,
            double? lower,
            double? upper,
            bool usesTime,
            int maxRecords,
            out int totalRecordCount)
        {
            if (lower.HasValue != upper.HasValue)
                throw new ArgumentException("Range bounds must both be supplied or both be absent.");
            if (lower.HasValue &&
                (double.IsNaN(lower.Value) || double.IsInfinity(lower.Value) ||
                 double.IsNaN(upper.Value) || double.IsInfinity(upper.Value) || lower.Value > upper.Value))
                throw new ArgumentOutOfRangeException(nameof(lower));

            var source = lower.HasValue
                ? usesTime ? recordsByTypeTime : recordsByTypeStep
                : recordsByType;
            if (!source.TryGetValue(recordType, out var values))
            {
                totalRecordCount = 0;
                return Array.Empty<RecordEnvelope>();
            }
            var first = lower.HasValue ? LowerBound(values, lower.Value, usesTime) : 0;
            var end = upper.HasValue ? UpperBound(values, upper.Value, usesTime) : values.Count;
            return ReadPage(values, first, end, maxRecords, out totalRecordCount);
        }

        public IReadOnlyList<RecordEnvelope> MetricSamples(string metricKey)
        {
            if (!metricSamplesByKey.TryGetValue(metricKey, out var values))
                return Array.Empty<RecordEnvelope>();
            return ReadPage(values, 0, values.Count, metricPayloads.Capacity, out _);
        }

        public IReadOnlyList<RecordLink> LinksFrom(string recordId)
        {
            if (!linksByRecordId.TryGetValue(recordId, out var values))
                return Array.Empty<RecordLink>();
            var result = new RecordLink[values.Count];
            for (var i = 0; i < values.Count; i++)
                result[i] = RecordCopies.CloneLink(values[i]);
            return Array.AsReadOnly(result);
        }

        public IReadOnlyList<RecordLink> LinksFromSubject(string kind, string id)
        {
            return Array.Empty<RecordLink>();
        }

        public IReadOnlyList<TargetedRecordLink> LinksTargetingSubject(string kind, string id)
        {
            if (!linksByTargetSubject.TryGetValue(new SubjectKey(kind, id), out var values))
                return Array.Empty<TargetedRecordLink>();
            var result = new TargetedRecordLink[values.Count];
            for (var i = 0; i < values.Count; i++)
                result[i] = new TargetedRecordLink(
                    values[i].SourceRecordId,
                    RecordCopies.CloneLink(values[i].Link));
            return Array.AsReadOnly(result);
        }

        private void IndexMetricSamples(RecordEnvelope source, RecordEnvelope indexedRecord)
        {
            var values = source.Payload?["values"] as JObject;
            if (values == null)
                return;
            foreach (var property in values.Properties())
                AddTo(metricSamplesByKey, property.Name, indexedRecord);
        }

        private void RetainHighVolumePayload(RecordEnvelope record)
        {
            if (string.Equals(record.RecordType, "metric.sample", StringComparison.Ordinal))
                metricPayloads.Retain(record);
            else
                creatureSamplePayloads.Retain(record);
        }

        private RecordEnvelope HydrateClone(RecordEnvelope stored)
        {
            var clone = RecordCopies.CloneRecord(stored, stored.Payload != null);
            if (clone.Payload != null)
                return clone;
            if (metricPayloads.TryGet(stored.RecordId, out var retainedPayload) ||
                creatureSamplePayloads.TryGet(stored.RecordId, out retainedPayload))
                clone.Payload = (JObject)retainedPayload.DeepClone();
            return clone;
        }

        private static bool IsHighVolume(string recordType)
        {
            return string.Equals(recordType, "metric.sample", StringComparison.Ordinal) ||
                   string.Equals(recordType, "sample.creature", StringComparison.Ordinal);
        }

        private static bool IsSnapshot(string recordType)
        {
            return string.Equals(recordType, "snapshot.render", StringComparison.Ordinal) ||
                   string.Equals(recordType, "snapshot.field", StringComparison.Ordinal);
        }

        private IReadOnlyList<RecordEnvelope> ReadPage(
            List<RecordEnvelope> values,
            int first,
            int end,
            int maxRecords,
            out int totalRecordCount)
        {
            if (maxRecords <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxRecords));
            totalRecordCount = Math.Max(0, end - first);
            var count = Math.Min(totalRecordCount, maxRecords);
            var pageFirst = end - count;
            var result = new RecordEnvelope[count];
            for (var i = 0; i < count; i++)
                result[i] = HydrateClone(values[pageFirst + i]);
            return Array.AsReadOnly(result);
        }

        private static void AddByCoordinate(
            Dictionary<string, List<RecordEnvelope>> index,
            string recordType,
            RecordEnvelope record,
            bool usesTime)
        {
            if (!index.TryGetValue(recordType, out var values))
            {
                values = new List<RecordEnvelope>();
                index.Add(recordType, values);
            }
            var first = 0;
            var end = values.Count;
            var coordinate = Coordinate(record, usesTime);
            while (first < end)
            {
                var middle = first + (end - first) / 2;
                var comparison = Coordinate(values[middle], usesTime).CompareTo(coordinate);
                if (comparison < 0 || comparison == 0 && values[middle].Sequence <= record.Sequence)
                    first = middle + 1;
                else
                    end = middle;
            }
            values.Insert(first, record);
        }

        private static int LowerBound(List<RecordEnvelope> values, double target, bool usesTime)
        {
            var first = 0;
            var end = values.Count;
            while (first < end)
            {
                var middle = first + (end - first) / 2;
                if (Coordinate(values[middle], usesTime) < target)
                    first = middle + 1;
                else
                    end = middle;
            }
            return first;
        }

        private static int UpperBound(List<RecordEnvelope> values, double target, bool usesTime)
        {
            var first = 0;
            var end = values.Count;
            while (first < end)
            {
                var middle = first + (end - first) / 2;
                if (Coordinate(values[middle], usesTime) <= target)
                    first = middle + 1;
                else
                    end = middle;
            }
            return first;
        }

        private static double Coordinate(RecordEnvelope record, bool usesTime)
        {
            return usesTime ? record.TimeS.Value : record.Step.Value;
        }

        private static void AddTo<TKey, TValue>(Dictionary<TKey, List<TValue>> index, TKey key, TValue value)
        {
            if (!index.TryGetValue(key, out var values))
            {
                values = new List<TValue>();
                index.Add(key, values);
            }
            values.Add(value);
        }

        private static string Fingerprint(RecordEnvelope record)
        {
            var json = JObject.FromObject(record).ToString(Formatting.None);
            using (var algorithm = SHA256.Create())
            {
                var hash = algorithm.ComputeHash(Encoding.UTF8.GetBytes(json));
                return Convert.ToBase64String(hash);
            }
        }

        private sealed class PayloadRetentionPool
        {
            private readonly Dictionary<string, JObject> payloads =
                new Dictionary<string, JObject>(StringComparer.Ordinal);
            private readonly Queue<string> order = new Queue<string>();

            internal PayloadRetentionPool(int capacity, string parameterName)
            {
                if (capacity <= 0)
                    throw new ArgumentOutOfRangeException(parameterName);
                Capacity = capacity;
            }

            internal int Capacity { get; }
            internal bool Evicted { get; private set; }

            internal void Retain(RecordEnvelope record)
            {
                payloads.Add(record.RecordId, (JObject)record.Payload.DeepClone());
                order.Enqueue(record.RecordId);
                while (order.Count > Capacity)
                {
                    payloads.Remove(order.Dequeue());
                    Evicted = true;
                }
            }

            internal bool TryGet(string recordId, out JObject payload)
            {
                return payloads.TryGetValue(recordId, out payload);
            }
        }

        private readonly struct SubjectKey : IEquatable<SubjectKey>
        {
            private readonly string kind;
            private readonly string id;

            internal SubjectKey(string kind, string id)
            {
                this.kind = kind;
                this.id = id;
            }

            public bool Equals(SubjectKey other)
            {
                return string.Equals(kind, other.kind, StringComparison.Ordinal) &&
                       string.Equals(id, other.id, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is SubjectKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return ((kind != null ? StringComparer.Ordinal.GetHashCode(kind) : 0) * 397) ^
                           (id != null ? StringComparer.Ordinal.GetHashCode(id) : 0);
                }
            }
        }
    }

    internal static class RecordCopies
    {
        internal static void ValidateRecord(RecordEnvelope record, bool requirePayload)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (string.IsNullOrEmpty(record.SessionId) || string.IsNullOrEmpty(record.RecordId) ||
                string.IsNullOrEmpty(record.RecordType))
                throw new ArgumentException("Record identity fields must be non-empty.", nameof(record));
            if (record.Sequence <= 0 || record.Step < 0)
                throw new ArgumentException("Record sequence must be positive and step non-negative.", nameof(record));
            if (record.TimeS.HasValue &&
                (double.IsNaN(record.TimeS.Value) || double.IsInfinity(record.TimeS.Value) || record.TimeS.Value < 0d))
                throw new ArgumentException("Record time must be finite and non-negative.", nameof(record));
            if (record.Subjects == null || record.Links == null)
                throw new ArgumentException("Record subject and link arrays must be present.", nameof(record));
            foreach (var subject in record.Subjects)
                ValidateSubject(subject, nameof(record));
            foreach (var link in record.Links)
            {
                if (link == null || string.IsNullOrEmpty(link.Rel) || link.Label == null)
                    throw new ArgumentException("Links must be non-null with relationship and label fields.", nameof(record));
                if (link.RecordId != null && string.IsNullOrEmpty(link.RecordId))
                    throw new ArgumentException("Link record targets must be non-empty or null.", nameof(record));
                if (link.Subject != null)
                    ValidateSubject(link.Subject, nameof(record));
                if (link.RecordId == null && link.Subject == null)
                    throw new ArgumentException("Links must have a supplied target.", nameof(record));
            }
            if (requirePayload && record.Payload == null)
                throw new ArgumentException("Record payload must be present.", nameof(record));
            if (record.Provenance == null)
                throw new ArgumentException("Record provenance must be present.", nameof(record));
            if (record.Payload != null)
                ValidateFiniteJson(record.Payload, nameof(record));
            ValidateFiniteJson(record.Provenance, nameof(record));
        }

        internal static RecordEnvelope CloneRecord(RecordEnvelope source, bool includePayload)
        {
            var subjects = source.Subjects ?? Array.Empty<SubjectRef>();
            var links = source.Links ?? Array.Empty<RecordLink>();
            var subjectCopies = new SubjectRef[subjects.Length];
            var linkCopies = new RecordLink[links.Length];
            for (var i = 0; i < subjects.Length; i++)
                subjectCopies[i] = CloneSubject(subjects[i]);
            for (var i = 0; i < links.Length; i++)
                linkCopies[i] = CloneLink(links[i]);
            return new RecordEnvelope
            {
                SessionId = source.SessionId,
                Sequence = source.Sequence,
                RecordId = source.RecordId,
                RecordType = source.RecordType,
                Step = source.Step,
                TimeS = source.TimeS,
                Subjects = subjectCopies,
                Links = linkCopies,
                Payload = includePayload && source.Payload != null
                    ? (JObject)source.Payload.DeepClone()
                    : null,
                Provenance = source.Provenance == null
                    ? null
                    : (JObject)source.Provenance.DeepClone()
            };
        }

        internal static RecordLink CloneLink(RecordLink source)
        {
            if (source == null)
                return null;
            return new RecordLink
            {
                Rel = source.Rel,
                RecordId = source.RecordId,
                Subject = CloneSubject(source.Subject),
                Label = source.Label
            };
        }

        private static SubjectRef CloneSubject(SubjectRef source)
        {
            if (source == null)
                return null;
            return new SubjectRef { Kind = source.Kind, Id = source.Id, Label = source.Label };
        }

        private static void ValidateSubject(SubjectRef subject, string parameterName)
        {
            if (subject == null || string.IsNullOrEmpty(subject.Kind) ||
                string.IsNullOrEmpty(subject.Id) || string.IsNullOrEmpty(subject.Label))
                throw new ArgumentException("Subject fields must be non-empty.", parameterName);
        }

        private static void ValidateFiniteJson(JToken token, string parameterName)
        {
            if (token.Type == JTokenType.Float)
            {
                var value = token.Value<double>();
                if (double.IsNaN(value) || double.IsInfinity(value))
                    throw new ArgumentException("JSON values must be finite.", parameterName);
            }
            foreach (var child in token.Children())
                ValidateFiniteJson(child, parameterName);
        }
    }
}
