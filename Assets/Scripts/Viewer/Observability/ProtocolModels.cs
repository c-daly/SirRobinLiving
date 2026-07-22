using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SirRobin.Viewer.Observability
{
    public enum MessageKind
    {
        Session,
        Record
    }

    public sealed class ProtocolException : Exception
    {
        public ProtocolException(string message) : base(message)
        {
        }

        public ProtocolException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }

    public sealed class MetricDefinition
    {
        [JsonProperty("key")]
        public string Key { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }

        [JsonProperty("unit")]
        public string Unit { get; set; }
    }

    public sealed class RecordTypeDefinition
    {
        [JsonProperty("key")]
        public string Key { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }

        [JsonProperty("priority")]
        public int Priority { get; set; }
    }

    public sealed class RelationshipDefinition
    {
        [JsonProperty("key")]
        public string Key { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }
    }

    public sealed class SubjectRef
    {
        [JsonProperty("kind")]
        public string Kind { get; set; }

        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }
    }

    public sealed class RecordLink
    {
        [JsonProperty("rel")]
        public string Rel { get; set; }

        [JsonProperty("record_id")]
        public string RecordId { get; set; }

        [JsonProperty("subject")]
        public SubjectRef Subject { get; set; }

        [JsonProperty("label")]
        public string Label { get; set; }
    }

    public sealed class SessionDescriptor
    {
        [JsonProperty("protocol")]
        public string Protocol { get; set; }

        [JsonProperty("session_id")]
        public string SessionId { get; set; }

        [JsonProperty("simulation")]
        public string Simulation { get; set; }

        [JsonProperty("metrics")]
        public MetricDefinition[] Metrics { get; set; }

        [JsonProperty("record_types")]
        public RecordTypeDefinition[] RecordTypes { get; set; }

        [JsonProperty("relationship_types")]
        public RelationshipDefinition[] RelationshipTypes { get; set; }

        [JsonProperty("configuration")]
        public JObject Configuration { get; set; }
    }

    public sealed class RecordEnvelope
    {
        [JsonProperty("session_id")]
        public string SessionId { get; set; }

        [JsonProperty("sequence")]
        public long Sequence { get; set; }

        [JsonProperty("record_id")]
        public string RecordId { get; set; }

        [JsonProperty("record_type")]
        public string RecordType { get; set; }

        [JsonProperty("step")]
        public long? Step { get; set; }

        [JsonProperty("time_s")]
        public double? TimeS { get; set; }

        [JsonProperty("subjects")]
        public SubjectRef[] Subjects { get; set; }

        [JsonProperty("links")]
        public RecordLink[] Links { get; set; }

        [JsonProperty("payload")]
        public JObject Payload { get; set; }

        [JsonProperty("provenance")]
        public JObject Provenance { get; set; }
    }

    public sealed class DecodedMessage
    {
        public MessageKind Kind { get; private set; }

        public SessionDescriptor Descriptor { get; private set; }

        public RecordEnvelope Record { get; private set; }

        internal static DecodedMessage FromDescriptor(SessionDescriptor descriptor)
        {
            return new DecodedMessage { Kind = MessageKind.Session, Descriptor = descriptor };
        }

        internal static DecodedMessage FromRecord(RecordEnvelope record)
        {
            return new DecodedMessage { Kind = MessageKind.Record, Record = record };
        }
    }
}
