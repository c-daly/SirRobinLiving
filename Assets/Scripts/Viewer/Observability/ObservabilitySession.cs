using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SirRobin.Viewer.Observability
{
    public sealed class ObservabilitySession
    {
        private SessionDescriptor descriptor;

        public ObservabilitySession(int snapshotCapacity = 600)
        {
            Snapshots = new SnapshotCache(snapshotCapacity);
        }

        public SessionDescriptor Descriptor => CloneDescriptor(descriptor);
        public RecordIndex Index { get; private set; }
        public SnapshotCache Snapshots { get; }
        public long LastAcceptedSequence { get; private set; }

        public event Action<SessionDescriptor> DescriptorAccepted;
        public event Action<RecordEnvelope> RecordAccepted;
        public event Action<RecordEnvelope> RenderSnapshotAccepted;
        public event Action<string> DiagnosticRaised;

        public void AcceptLine(string line)
        {
            DecodedMessage message;
            try
            {
                message = ProtocolDecoder.DecodeLine(line);
            }
            catch (Exception exception) when (exception is ProtocolException || exception is ArgumentException)
            {
                RaiseDiagnostic("Rejected protocol line: " + exception.Message);
                return;
            }

            if (message.Kind == MessageKind.Session)
                AcceptDescriptor(message.Descriptor);
            else
                AcceptRecord(message.Record);
        }

        private void AcceptDescriptor(SessionDescriptor candidate)
        {
            if (descriptor != null)
            {
                if (!DescriptorsEqual(descriptor, candidate))
                    RaiseDiagnostic("Rejected conflicting descriptor for session '" + descriptor.SessionId + "'.");
                return;
            }

            descriptor = CloneDescriptor(candidate);
            Index = new RecordIndex(descriptor.SessionId);
            DescriptorAccepted?.Invoke(CloneDescriptor(descriptor));
        }

        private void AcceptRecord(RecordEnvelope record)
        {
            if (descriptor == null)
            {
                RaiseDiagnostic("Rejected record before the session descriptor.");
                return;
            }
            if (!string.Equals(record.SessionId, descriptor.SessionId, StringComparison.Ordinal))
            {
                RaiseDiagnostic("Rejected record from session '" + record.SessionId + "'.");
                return;
            }

            var presentationRejection = GetPresentationRejection(record);
            AddResult result;
            try
            {
                result = presentationRejection == null
                    ? Index.Add(record)
                    : Index.SkipPresentation(record);
            }
            catch (ArgumentException exception)
            {
                RaiseDiagnostic("Rejected invalid record: " + exception.Message);
                return;
            }

            if (result == AddResult.Duplicate)
                return;
            if (result == AddResult.Conflict)
            {
                RaiseDiagnostic("Rejected conflicting record '" + record.RecordId + "'.");
                return;
            }
            if (result == AddResult.RejectedSession)
            {
                RaiseDiagnostic("Rejected record from session '" + record.SessionId + "'.");
                return;
            }

            LastAcceptedSequence = record.Sequence;
            if (result == AddResult.Gap)
                RaiseDiagnostic("Sequence gap detected before record '" + record.RecordId + "'.");

            if (presentationRejection != null)
            {
                RaiseDiagnostic("Skipped record '" + record.RecordId + "': " + presentationRejection);
                return;
            }
            if (IsSnapshot(record.RecordType))
            {
                var retained = Snapshots.Add(record);
                if (!retained)
                    RaiseDiagnostic("Snapshot payload was not retained for record '" + record.RecordId + "'.");
                else if (string.Equals(record.RecordType, "snapshot.render", StringComparison.Ordinal) &&
                    Snapshots.TryGet(record.RecordId, out var renderRecord))
                    RenderSnapshotAccepted?.Invoke(renderRecord);
            }

            if (Index.TryGetRecord(record.RecordId, out var indexedRecord))
                RecordAccepted?.Invoke(indexedRecord);
        }

        private string GetPresentationRejection(RecordEnvelope record)
        {
            var recordTypeDeclared = false;
            foreach (var definition in descriptor.RecordTypes)
            {
                if (string.Equals(definition.Key, record.RecordType, StringComparison.Ordinal))
                {
                    recordTypeDeclared = true;
                    break;
                }
            }
            if (!recordTypeDeclared)
                return "record type '" + record.RecordType + "' is not declared by the session descriptor.";
            if (!string.Equals(record.RecordType, "metric.sample", StringComparison.Ordinal))
                return null;

            var values = record.Payload?["values"] as JObject;
            if (values == null || !values.HasValues)
                return "metric.sample payload must contain non-empty values.";
            foreach (var property in values.Properties())
            {
                var metricDeclared = false;
                foreach (var definition in descriptor.Metrics)
                {
                    if (string.Equals(definition.Key, property.Name, StringComparison.Ordinal))
                    {
                        metricDeclared = true;
                        break;
                    }
                }
                if (!metricDeclared)
                    return "metric '" + property.Name + "' is not declared by the session descriptor.";
                if (property.Value.Type != JTokenType.Integer && property.Value.Type != JTokenType.Float)
                    return "metric '" + property.Name + "' must have a numeric value.";
            }

            return null;
        }
        private void RaiseDiagnostic(string diagnostic)
        {
            DiagnosticRaised?.Invoke(diagnostic);
        }

        private static bool IsSnapshot(string recordType)
        {
            return string.Equals(recordType, "snapshot.render", StringComparison.Ordinal) ||
                   string.Equals(recordType, "snapshot.field", StringComparison.Ordinal);
        }

        private static bool DescriptorsEqual(SessionDescriptor left, SessionDescriptor right)
        {
            return JToken.DeepEquals(JObject.FromObject(left), JObject.FromObject(right));
        }

        private static SessionDescriptor CloneDescriptor(SessionDescriptor source)
        {
            if (source == null)
                return null;
            return JsonConvert.DeserializeObject<SessionDescriptor>(JsonConvert.SerializeObject(source));
        }
    }
}
