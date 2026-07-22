using System;
using System.Collections.Generic;

namespace SirRobin.Viewer.Observability
{
    public sealed class SnapshotCache
    {
        private readonly int maxEntries;
        private readonly Dictionary<string, RecordEnvelope> records =
            new Dictionary<string, RecordEnvelope>(StringComparer.Ordinal);
        private readonly Queue<string> insertionOrder = new Queue<string>();

        public SnapshotCache(int maxEntries = 600)
        {
            if (maxEntries <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxEntries));
            this.maxEntries = maxEntries;
        }

        public long? OldestRetainedSequence
        {
            get
            {
                return insertionOrder.Count > 0
                    ? records[insertionOrder.Peek()].Sequence
                    : (long?)null;
            }
        }

        public bool EvictionDiagnosticSet { get; private set; }

        public bool Add(RecordEnvelope record)
        {
            if (record == null)
                throw new ArgumentNullException(nameof(record));
            if (string.IsNullOrEmpty(record.RecordId) || record.Sequence <= 0)
                throw new ArgumentException("Snapshot identity must be non-empty and its sequence positive.", nameof(record));
            if (!IsPayloadBearingSnapshot(record) || records.ContainsKey(record.RecordId))
                return false;

            records.Add(record.RecordId, RecordCopies.CloneRecord(record, true));
            insertionOrder.Enqueue(record.RecordId);
            if (records.Count > maxEntries)
            {
                records.Remove(insertionOrder.Dequeue());
                EvictionDiagnosticSet = true;
            }
            return true;
        }

        public bool TryGet(string recordId, out RecordEnvelope record)
        {
            if (records.TryGetValue(recordId, out var stored))
            {
                record = RecordCopies.CloneRecord(stored, true);
                return true;
            }
            record = null;
            return false;
        }

        private static bool IsPayloadBearingSnapshot(RecordEnvelope record)
        {
            var isSnapshot = string.Equals(record.RecordType, "snapshot.render", StringComparison.Ordinal) ||
                             string.Equals(record.RecordType, "snapshot.field", StringComparison.Ordinal);
            return isSnapshot && record.Payload != null;
        }
    }
}
