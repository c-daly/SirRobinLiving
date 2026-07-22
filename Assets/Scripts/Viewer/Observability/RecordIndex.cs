using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace SirRobin.Viewer.Observability
{
    public enum AddResult
    {
        Added,
        Duplicate,
        Gap,
        RejectedSession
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
        private readonly Dictionary<SubjectKey, List<RecordEnvelope>> recordsBySubject =
            new Dictionary<SubjectKey, List<RecordEnvelope>>();
        private readonly Dictionary<string, List<RecordEnvelope>> recordsByType =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordEnvelope>> metricSamplesByKey =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordLink>> linksByRecordId =
            new Dictionary<string, List<RecordLink>>(StringComparer.Ordinal);
        private readonly Dictionary<SubjectKey, List<RecordLink>> linksByOriginatingSubject =
            new Dictionary<SubjectKey, List<RecordLink>>();
        private readonly List<SequenceGap> sequenceGaps = new List<SequenceGap>();
        private long lastAcceptedSequence;

        public RecordIndex(string sessionId)
        {
            if (sessionId == null)
                throw new ArgumentNullException(nameof(sessionId));
            this.sessionId = sessionId;
        }

        public IReadOnlyList<SequenceGap> SequenceGaps => sequenceGaps.AsReadOnly();

        public AddResult Add(RecordEnvelope record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (!string.Equals(record.SessionId, sessionId, StringComparison.Ordinal))
                return AddResult.RejectedSession;
            if (recordsById.ContainsKey(record.RecordId) || recordIdsBySequence.ContainsKey(record.Sequence))
                return AddResult.Duplicate;
            if (record.Sequence <= lastAcceptedSequence)
                return AddResult.Duplicate;

            var result = AddResult.Added;
            var expectedSequence = lastAcceptedSequence + 1;
            if (record.Sequence > expectedSequence)
            {
                sequenceGaps.Add(new SequenceGap(expectedSequence, record.Sequence - 1));
                result = AddResult.Gap;
            }

            var indexedRecord = IsSnapshot(record.RecordType) ? WithoutPayload(record) : record;
            recordsById.Add(record.RecordId, indexedRecord);
            recordIdsBySequence.Add(record.Sequence, record.RecordId);
            AddTo(recordsByType, record.RecordType, indexedRecord);

            var subjects = record.Subjects ?? Array.Empty<SubjectRef>();
            var suppliedLinks = record.Links ?? Array.Empty<RecordLink>();
            linksByRecordId.Add(record.RecordId, new List<RecordLink>(suppliedLinks));
            foreach (var subject in subjects)
            {
                if (subject == null)
                    continue;
                var key = new SubjectKey(subject.Kind, subject.Id);
                AddTo(recordsBySubject, key, indexedRecord);
                foreach (var link in suppliedLinks)
                    AddTo(linksByOriginatingSubject, key, link);
            }

            if (string.Equals(record.RecordType, "metric.sample", StringComparison.Ordinal))
                IndexMetricSamples(record, indexedRecord);

            lastAcceptedSequence = record.Sequence;
            return result;
        }

        public bool TryGetRecord(string recordId, out RecordEnvelope record)
        {
            return recordsById.TryGetValue(recordId, out record);
        }

        public IReadOnlyList<RecordEnvelope> RecordsForSubject(string kind, string id)
        {
            return Read(recordsBySubject, new SubjectKey(kind, id));
        }

        public IReadOnlyList<RecordEnvelope> RecordsOfType(string recordType)
        {
            return Read(recordsByType, recordType);
        }

        public IReadOnlyList<RecordEnvelope> MetricSamples(string metricKey)
        {
            return Read(metricSamplesByKey, metricKey);
        }

        public IReadOnlyList<RecordLink> LinksFrom(string recordId)
        {
            return Read(linksByRecordId, recordId);
        }

        public IReadOnlyList<RecordLink> LinksFromSubject(string kind, string id)
        {
            return Read(linksByOriginatingSubject, new SubjectKey(kind, id));
        }

        private void IndexMetricSamples(RecordEnvelope source, RecordEnvelope indexedRecord)
        {
            var values = source.Payload?["values"] as JObject;
            if (values == null)
                return;
            foreach (var property in values.Properties())
                AddTo(metricSamplesByKey, property.Name, indexedRecord);
        }

        private static bool IsSnapshot(string recordType)
        {
            return string.Equals(recordType, "snapshot.render", StringComparison.Ordinal) ||
                   string.Equals(recordType, "snapshot.field", StringComparison.Ordinal);
        }

        private static RecordEnvelope WithoutPayload(RecordEnvelope source)
        {
            return new RecordEnvelope
            {
                SessionId = source.SessionId,
                Sequence = source.Sequence,
                RecordId = source.RecordId,
                RecordType = source.RecordType,
                Step = source.Step,
                TimeS = source.TimeS,
                Subjects = source.Subjects,
                Links = source.Links,
                Payload = null,
                Provenance = source.Provenance
            };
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

        private static IReadOnlyList<TValue> Read<TKey, TValue>(Dictionary<TKey, List<TValue>> index, TKey key)
        {
            return index.TryGetValue(key, out var values)
                ? values.AsReadOnly()
                : Array.Empty<TValue>();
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
}
