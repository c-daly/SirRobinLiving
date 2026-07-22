using NUnit.Framework;
using Newtonsoft.Json.Linq;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class ProtocolDecoderTests
    {
        [Test]
        public void TestFactoryBuildsValidRecords()
        {
            var record = TestProtocolFactory.Record("metric:0", 1);
            Assert.AreEqual("run", record.SessionId);
            Assert.AreEqual(1, record.Sequence);
        }

        [Test]
        public void DecodeRecordPreservesUnknownPayloadWithoutInventingFields()
        {
            const string line = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0," +
                "\"time_s\":0.0,\"subjects\":[],\"links\":[]," +
                "\"payload\":{\"values\":{\"server.metric\":7}},\"provenance\":{}}";

            var decoded = ProtocolDecoder.DecodeLine(line);
            Assert.AreEqual(MessageKind.Record, decoded.Kind);
            Assert.AreEqual(7, decoded.Record.Payload["values"]["server.metric"].Value<int>());
            Assert.IsNull(decoded.Record.Payload["invented"]);
        }

        [Test]
        public void DecodeRejectsNonPositiveSequence()
        {
            var ex = Assert.Throws<ProtocolException>(() =>
                ProtocolDecoder.DecodeLine(TestProtocolFactory.RecordJson(sequence: 0)));
            StringAssert.Contains("sequence", ex.Message);
        }

        [Test]
        public void DecodeRejectsUnknownOrDuplicateEnvelopeFields()
        {
            const string unknown = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{},\"provenance\":{},\"derived\":true}";
            const string duplicate = "{\"kind\":\"record\",\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{},\"provenance\":{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(unknown));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(duplicate));
        }

        [Test]
        public void DecodeRejectsInvalidFiniteFieldsAndNullNestedValues()
        {
            const string negativeStep = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":-1,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{},\"provenance\":{}}";
            const string nullSubject = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[null],\"links\":[],\"payload\":{},\"provenance\":{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(negativeStep));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(nullSubject));
        }

        [Test]
        public void DecodeSessionRequiresExactProtocolAndDefinitions()
        {
            const string session = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
                "\"session_id\":\"run\",\"simulation\":\"sirrobin-living\"," +
                "\"metrics\":[{\"key\":\"population.count\",\"label\":\"Population\",\"unit\":\"creatures\"}]," +
                "\"record_types\":[{\"key\":\"metric.sample\",\"label\":\"Metric\",\"priority\":3}]," +
                "\"relationship_types\":[{\"key\":\"parent\",\"label\":\"Parent\"}],\"configuration\":{\"world\":{}}}";
            const string badPriority = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
                "\"session_id\":\"run\",\"simulation\":\"sirrobin-living\",\"metrics\":[]," +
                "\"record_types\":[{\"key\":\"metric.sample\",\"label\":\"Metric\",\"priority\":4}]," +
                "\"relationship_types\":[],\"configuration\":{}}";

            var decoded = ProtocolDecoder.DecodeLine(session);
            Assert.AreEqual(MessageKind.Session, decoded.Kind);
            Assert.AreEqual("population.count", decoded.Descriptor.Metrics[0].Key);
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(badPriority));
        }

        [Test]
        public void DecodeLinkRequiresAllFixedFieldsButAllowsNullRecordTargetAndEmptyLabel()
        {
            const string valid = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"event:1\",\"record_type\":\"event.birth\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[{\"rel\":\"child\",\"record_id\":null," +
                "\"subject\":{\"kind\":\"creature\",\"id\":\"7\",\"label\":\"Creature 7\"},\"label\":\"\"}]," +
                "\"payload\":{},\"provenance\":{}}";
            const string missingRecordId = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"event:1\",\"record_type\":\"event.birth\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[{\"rel\":\"child\",\"subject\":{\"kind\":\"creature\",\"id\":\"7\",\"label\":\"Creature 7\"},\"label\":\"\"}]," +
                "\"payload\":{},\"provenance\":{}}";
            const string extraField = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"event:1\",\"record_type\":\"event.birth\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[{\"rel\":\"child\",\"record_id\":null," +
                "\"subject\":{\"kind\":\"creature\",\"id\":\"7\",\"label\":\"Creature 7\"},\"label\":\"\",\"derived\":true}]," +
                "\"payload\":{},\"provenance\":{}}";

            var decoded = ProtocolDecoder.DecodeLine(valid);
            Assert.IsNull(decoded.Record.Links[0].RecordId);
            Assert.AreEqual(string.Empty, decoded.Record.Links[0].Label);
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(missingRecordId));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(extraField));
        }

        [Test]
        public void DecodeRequiresNonEmptyDescriptorSubjectLabelsAndMetricUnits()
        {
            const string emptyMetricLabel = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
                "\"session_id\":\"run\",\"simulation\":\"sim\",\"metrics\":[{\"key\":\"population.count\",\"label\":\"\",\"unit\":\"creatures\"}]," +
                "\"record_types\":[],\"relationship_types\":[],\"configuration\":{}}";
            const string emptyMetricUnit = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
                "\"session_id\":\"run\",\"simulation\":\"sim\",\"metrics\":[{\"key\":\"population.count\",\"label\":\"Population\",\"unit\":\"\"}]," +
                "\"record_types\":[],\"relationship_types\":[],\"configuration\":{}}";
            const string emptySubjectLabel = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[{\"kind\":\"creature\",\"id\":\"7\",\"label\":\"\"}],\"links\":[],\"payload\":{},\"provenance\":{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(emptyMetricLabel));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(emptyMetricUnit));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(emptySubjectLabel));
        }

        [Test]
        public void DecodeRejectsNonFiniteValuesInsideOpaqueObjects()
        {
            const string nonFiniteConfiguration = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
                "\"session_id\":\"run\",\"simulation\":\"sim\",\"metrics\":[],\"record_types\":[],\"relationship_types\":[]," +
                "\"configuration\":{\"world\":[{\"width\":NaN}]}}";
            const string nonFinitePayload = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{\"values\":[Infinity]},\"provenance\":{}}";
            const string nonFiniteProvenance = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{},\"provenance\":{\"source\":{\"time\":-Infinity}}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(nonFiniteConfiguration));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(nonFinitePayload));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(nonFiniteProvenance));
        }
    }
}
