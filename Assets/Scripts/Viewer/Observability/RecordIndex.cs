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
        private readonly Dictionary<string, List<RecordEnvelope>> metricSamplesByKey =
            new Dictionary<string, List<RecordEnvelope>>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<RecordLink>> linksByRecordId =
            new Dictionary<string, List<RecordLink>>(StringComparer.Ordinal);
        private readonly Dictionary<SubjectKey, List<TargetedRecordLink>> linksByTargetSubject =
            new Dictionary<SubjectKey, List<TargetedRecordLink>>();
        private readonly List<SequenceGap> sequenceGaps = new List<SequenceGap>();
        private long lastAcceptedSequence;

        public RecordIndex(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
                throw new ArgumentException("Session ID must be non-empty.", nameof(sessionId));
            this.sessionId = sessionId;
        }

        public IReadOnlyList<SequenceGap> SequenceGaps => sequenceGaps.AsReadOnly();

        public AddResult Add(RecordEnvelope record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            ValidateRecord(record);
            if (!string.Equals(record.SessionId, sessionId, StringComparison.Ordinal))
                return AddResult.RejectedSession;
            var hasId = recordsById.ContainsKey(record.RecordId);
            var hasSequence = recordIdsBySequence.TryGetValue(record.Sequence, out var sequenceRecordId);
            if (hasId || hasSequence)
            {
                var exactIdentity = hasId && hasSequence &&
                    string.Equals(sequenceRecordId, record.RecordId, StringComparison.Ordinal);
                var exactContent = exactIdentity &&
                    string.Equals(fingerprintsByRecordId[record.RecordId], Fingerprint(record), StringComparison.Ordinal);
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

            var indexedRecord = RecordCopies.CloneRecord(record, !IsSnapshot(record.RecordType));
            recordsById.Add(record.RecordId, indexedRecord);
            recordIdsBySequence.Add(record.Sequence, record.RecordId);
            fingerprintsByRecordId.Add(record.RecordId, Fingerprint(record));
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

            lastAcceptedSequence = record.Sequence;
            return result;
        }

        public bool TryGetRecord(string recordId, out RecordEnvelope record)
        {
            if (recordsById.TryGetValue(recordId, out var stored))
            {
                record = RecordCopies.CloneRecord(stored, stored.Payload != null);
                return true;
            }
            record = null;
            return false;
        }

        public IReadOnlyList<RecordEnvelope> RecordsForSubject(string kind, string id)
        {
            return ReadRecords(recordsBySubject, new SubjectKey(kind, id));
        }

        public IReadOnlyList<RecordEnvelope> RecordsOfType(string recordType)
        {
            return ReadRecords(recordsByType, recordType);
        }

        public IReadOnlyList<RecordEnvelope> MetricSamples(string metricKey)
        {
            return ReadRecords(metricSamplesByKey, metricKey);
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

        private static bool IsSnapshot(string recordType)
        {
            return string.Equals(recordType, "snapshot.render", StringComparison.Ordinal) ||
                   string.Equals(recordType, "snapshot.field", StringComparison.Ordinal);
        }

        private static IReadOnlyList<RecordEnvelope> ReadRecords<TKey>(
            Dictionary<TKey, List<RecordEnvelope>> index,
            TKey key)
        {
            if (!index.TryGetValue(key, out var values))
                return Array.Empty<RecordEnvelope>();
            var result = new RecordEnvelope[values.Count];
            for (var i = 0; i < values.Count; i++)
                result[i] = RecordCopies.CloneRecord(values[i], values[i].Payload != null);
            return Array.AsReadOnly(result);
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

        private static void ValidateRecord(RecordEnvelope record)
        {
            if (string.IsNullOrEmpty(record.SessionId) || string.IsNullOrEmpty(record.RecordId) ||
                string.IsNullOrEmpty(record.RecordType))
                throw new ArgumentException("Record identity fields must be non-empty.", nameof(record));
            if (record.Sequence <= 0)
                throw new ArgumentException("Record sequence must be positive.", nameof(record));
            if (record.Subjects == null || record.Links == null)
                throw new ArgumentException("Record subject and link arrays must be present.", nameof(record));
            foreach (var subject in record.Subjects)
            {
                if (subject == null || string.IsNullOrEmpty(subject.Kind) || string.IsNullOrEmpty(subject.Id))
                    throw new ArgumentException("Subject identity fields must be non-empty.", nameof(record));
            }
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
    }
}
