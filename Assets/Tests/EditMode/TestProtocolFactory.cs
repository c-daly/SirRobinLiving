using Newtonsoft.Json.Linq;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    internal static class TestProtocolFactory
    {
        internal static SubjectRef Subject(string kind, string id) => new SubjectRef
        {
            Kind = kind,
            Id = id,
            Label = kind + " " + id
        };

        internal static RecordLink Link(string rel, SubjectRef subject) => new RecordLink
        {
            Rel = rel,
            Subject = subject,
            Label = rel
        };

        internal static RecordEnvelope Record(
            string recordId,
            long sequence,
            RecordLink[] links = null) => new RecordEnvelope
        {
            SessionId = "run",
            Sequence = sequence,
            RecordId = recordId,
            RecordType = "metric.sample",
            Step = sequence - 1,
            TimeS = sequence - 1,
            Subjects = new SubjectRef[0],
            Links = links ?? new RecordLink[0],
            Payload = JObject.Parse("{\"values\":{\"population.count\":3}}"),
            Provenance = new JObject()
        };

        internal static string RecordJson(long sequence)
        {
            var json = JObject.FromObject(Record("metric:0", sequence));
            json.AddFirst(new JProperty("kind", "record"));
            return json.ToString(Newtonsoft.Json.Formatting.None);
        }
    }
}
