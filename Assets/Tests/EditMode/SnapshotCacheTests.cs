using System;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class SnapshotCacheTests
    {
        [Test]
        public void CacheRetainsOnlyPayloadBearingSnapshotFamilies()
        {
            var cache = new SnapshotCache(3);
            var render = Record("render:1", 1, "snapshot.render", true);
            var field = Record("field:2", 2, "snapshot.field", true);
            var metric = Record("metric:3", 3, "metric.sample", true);
            var empty = Record("render:4", 4, "snapshot.render", false);

            Assert.IsTrue(cache.Add(render));
            Assert.IsTrue(cache.Add(field));
            Assert.IsFalse(cache.Add(metric));
            Assert.IsFalse(cache.Add(empty));
            Assert.IsTrue(cache.TryGet("render:1", out var retainedRender));
            Assert.AreNotSame(render.Payload, retainedRender.Payload);
            CollectionAssert.AreEqual(render.Payload["large"], retainedRender.Payload["large"]);
            Assert.IsTrue(cache.TryGet("field:2", out _));
            Assert.IsFalse(cache.TryGet("metric:3", out _));
            Assert.IsFalse(cache.TryGet("render:4", out _));
        }

        [Test]
        public void CacheDefensivelyCopiesInputAndOutput()
        {
            var cache = new SnapshotCache(2);
            var source = Record("render:1", 1, "snapshot.render", true);
            source.Subjects = new[] { TestProtocolFactory.Subject("creature", "7") };
            source.Links = new[] {
                TestProtocolFactory.Link("focus", TestProtocolFactory.Subject("creature", "7"))
            };
            source.Provenance = JObject.Parse("{\"producer\":{\"name\":\"sim\"}}");
            Assert.IsTrue(cache.Add(source));

            source.Subjects[0].Id = "mutated";
            source.Links[0].Subject.Id = "mutated";
            source.Payload["large"][0] = 99;
            source.Provenance["producer"]["name"] = "mutated";
            Assert.IsTrue(cache.TryGet("render:1", out var read));
            Assert.AreEqual("7", read.Subjects[0].Id);
            Assert.AreEqual("7", read.Links[0].Subject.Id);
            Assert.AreEqual(1, read.Payload["large"][0].ToObject<int>());
            Assert.AreEqual("sim", read.Provenance["producer"]["name"].ToObject<string>());

            read.Payload["large"][0] = 0;
            read.Subjects[0].Id = "output-mutation";
            Assert.IsTrue(cache.TryGet("render:1", out var reread));
            Assert.AreEqual(1, reread.Payload["large"][0].ToObject<int>());
            Assert.AreEqual("7", reread.Subjects[0].Id);
        }

        [Test]
        public void CacheValidatesAcceptedRecordBoundary()
        {
            var cache = new SnapshotCache();
            Assert.Throws<ArgumentException>(() => cache.Add(Record("", 1, "snapshot.render", true)));
            Assert.Throws<ArgumentException>(() => cache.Add(Record("render:1", 0, "snapshot.render", true)));
            var malformed = Record("render:2", 2, "snapshot.render", true);
            malformed.Links = new RecordLink[] { null };
            Assert.Throws<ArgumentException>(() => cache.Add(malformed));
            Assert.IsFalse(cache.TryGet("render:2", out _));
        }

        [Test]
        public void SixHundredAndFirstSnapshotEvictsOldestAndReportsBoundary()
        {
            var cache = new SnapshotCache(600);
            for (var sequence = 1; sequence <= 601; sequence++)
                Assert.IsTrue(cache.Add(Record("render:" + sequence, sequence, "snapshot.render", true)));

            Assert.IsFalse(cache.TryGet("render:1", out _));
            Assert.IsTrue(cache.TryGet("render:2", out _));
            Assert.AreEqual(2, cache.OldestRetainedSequence);
            Assert.IsTrue(cache.EvictionDiagnosticSet);
        }

        [Test]
        public void DefaultCapacityIsSixHundredSnapshots()
        {
            var cache = new SnapshotCache();
            for (var sequence = 1; sequence <= 601; sequence++)
                cache.Add(Record("field:" + sequence, sequence, "snapshot.field", true));

            Assert.IsFalse(cache.TryGet("field:1", out _));
            Assert.AreEqual(2, cache.OldestRetainedSequence);
        }

        private static RecordEnvelope Record(
            string recordId,
            long sequence,
            string recordType,
            bool withPayload)
        {
            var record = TestProtocolFactory.Record(recordId, sequence);
            record.RecordType = recordType;
            record.Payload = withPayload ? JObject.Parse("{\"large\":[1,2,3]}") : null;
            return record;
        }
    }
}
