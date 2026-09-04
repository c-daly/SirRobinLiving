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
            Assert.AreEqual(7, decoded.Record.Payload["values"]["server.metric"].ToObject<int>());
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
        public void DecodeSessionAcceptsCurrentAndLegacyProtocolDefinitions()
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
            var current = ProtocolDecoder.DecodeLine(
                session.Replace("sirrobin-observability/1", ProtocolDecoder.Protocol));
            Assert.AreEqual(MessageKind.Session, decoded.Kind);
            Assert.AreEqual("population.count", decoded.Descriptor.Metrics[0].Key);
            Assert.AreEqual(ProtocolDecoder.Protocol, current.Descriptor.Protocol);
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

        [Test]
        public void DecodeRejectsJsonComments()
        {
            const string line = "{\"kind\":\"record\",/* not canonical JSON */\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{},\"provenance\":{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(line));
        }

        [Test]
        public void DecodeRejectsTrailingCommasInsideDynamicPayloads()
        {
            const string line = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{\"values\":[1,2,]},\"provenance\":{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(line));
        }

        [Test]
        public void DecodeRejectsSingleQuotedJsonStrings()
        {
            const string line = "{'kind':'record','session_id':'run','sequence':1," +
                "'record_id':'metric:0','record_type':'metric.sample','step':0,'time_s':0," +
                "'subjects':[],'links':[],'payload':{},'provenance':{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(line));
        }

        [Test]
        public void DecodeRejectsNonDecimalJsonNumbers()
        {
            const string hexadecimal = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{\"value\":0x10},\"provenance\":{}}";
            const string octalStyle = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{\"value\":012},\"provenance\":{}}";

            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(hexadecimal));
            Assert.Throws<ProtocolException>(() => ProtocolDecoder.DecodeLine(octalStyle));
        }

        [Test]
        public void DecodeKeepsStandardWhitespaceAndEscapedDynamicStringsValid()
        {
            const string line = " \r\n { \"kind\" : \"record\", \"session_id\" : \"run\", \"sequence\" : 1," +
                "\"record_id\":\"metric:0\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
                "\"subjects\":[],\"links\":[],\"payload\":{\"text\":\"a \\\"quote\\\", an 'apostrophe', and // text\"},\"provenance\":{} } \r\n ";

            var decoded = ProtocolDecoder.DecodeLine(line);
            Assert.AreEqual("a \"quote\", an 'apostrophe', and // text", decoded.Record.Payload["text"].ToObject<string>());
        }

        [Test]
        public void DecodeAcceptsWhitespaceOnlyNonEmptyIdentifiers()
        {
            const string line = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
                "\"session_id\":\"   \",\"simulation\":\"sim\",\"metrics\":[],\"record_types\":[]," +
                "\"relationship_types\":[],\"configuration\":{}}";

            var decoded = ProtocolDecoder.DecodeLine(line);
            Assert.AreEqual("   ", decoded.Descriptor.SessionId);
        }

        [Test]
        public void DecodeAcceptsCanonicalPythonEncodedGoldenLines()
        {
            const string descriptorLine = "{\"configuration\":{\"world\":{\"depth_m\":10.0,\"height_m\":20.0,\"width_m\":40.0}}," +
                "\"kind\":\"session\",\"metrics\":[{\"key\":\"population.count\",\"label\":\"Population\",\"unit\":\"creatures\"}]," +
                "\"protocol\":\"sirrobin-observability/1\",\"record_types\":[{\"key\":\"metric.sample\",\"label\":\"Metric sample\",\"priority\":0}]," +
                "\"relationship_types\":[{\"key\":\"parent\",\"label\":\"Parent\"}],\"session_id\":\"run-1\",\"simulation\":\"sirrobin-living\"}";
            const string recordLine = "{\"kind\":\"record\",\"links\":[{\"label\":\"Parent\",\"record_id\":null,\"rel\":\"parent\"," +
                "\"subject\":{\"id\":\"3\",\"kind\":\"creature\",\"label\":\"creature 3\"}}]," +
                "\"payload\":{\"values\":{\"population.count\":3.0}},\"provenance\":{},\"record_id\":\"metric:0\"," +
                "\"record_type\":\"metric.sample\",\"sequence\":1,\"session_id\":\"run-1\",\"step\":0,\"subjects\":[],\"time_s\":0.0}";

            var descriptor = ProtocolDecoder.DecodeLine(descriptorLine);
            var record = ProtocolDecoder.DecodeLine(recordLine);

            Assert.AreEqual("population.count", descriptor.Descriptor.Metrics[0].Key);
            Assert.AreEqual(40.0, descriptor.Descriptor.Configuration["world"]["width_m"].ToObject<double>());
            Assert.AreEqual(3.0, record.Record.Payload["values"]["population.count"].ToObject<double>());
            Assert.AreEqual("3", record.Record.Links[0].Subject.Id);
        }
    }
}
