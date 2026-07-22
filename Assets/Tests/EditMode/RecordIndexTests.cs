using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;
using UnityEngine;

namespace SirRobin.Viewer.Tests
{
    public sealed class RecordIndexTests
    {
        [Test]
        public void AddAcceptsExactSequenceAndExactDuplicateIsIdempotent()
        {
            var index = new RecordIndex("run");
            var record = Record("metric:1", 1);

            Assert.AreEqual(AddResult.Added, index.Add(record));
            Assert.AreEqual(AddResult.Duplicate, index.Add(record));
            Assert.IsTrue(index.TryGetRecord("metric:1", out var stored));
            Assert.AreEqual(1, stored.Sequence);
            Assert.AreEqual(1, index.RecordsOfType("metric.sample").Count);
        }

        [Test]
        public void AddRejectsAnotherSessionWithoutMutatingTheIndex()
        {
            var index = new RecordIndex("run");
            var record = Record("metric:1", 1);
            record.SessionId = "another-run";

            Assert.AreEqual(AddResult.RejectedSession, index.Add(record));
            Assert.IsFalse(index.TryGetRecord("metric:1", out _));
            Assert.AreEqual(0, index.SequenceGaps.Count);
        }

        [Test]
        public void AddAcceptsLaterRecordAndReportsInclusiveSequenceGap()
        {
            var index = new RecordIndex("run");
            Assert.AreEqual(AddResult.Added, index.Add(Record("metric:1", 1)));

            Assert.AreEqual(AddResult.Gap, index.Add(Record("metric:4", 4)));

            Assert.AreEqual(1, index.SequenceGaps.Count);
            Assert.AreEqual(2, index.SequenceGaps[0].FirstMissingSequence);
            Assert.AreEqual(3, index.SequenceGaps[0].LastMissingSequence);
            Assert.IsTrue(index.TryGetRecord("metric:4", out _));
        }

        [Test]
        public void IndexesSubjectsTypesAndMetricKeysUsingSuppliedData()
        {
            var index = new RecordIndex("run");
            var creature = TestProtocolFactory.Subject("creature", "7");
            var first = Record("metric:1", 1, subjects: new[] { creature },
                payload: JObject.Parse("{\"values\":{\"population.count\":3,\"energy.total\":12.5}}"));
            var second = Record("birth:2", 2, "event.birth", new[] { creature });

            index.Add(first);
            index.Add(second);

            CollectionAssert.AreEqual(new[] { "metric:1", "birth:2" },
                index.RecordsForSubject("creature", "7").Select(record => record.RecordId));
            CollectionAssert.AreEqual(new[] { "birth:2" },
                index.RecordsOfType("event.birth").Select(record => record.RecordId));
            CollectionAssert.AreEqual(new[] { "metric:1" },
                index.MetricSamples("population.count").Select(record => record.RecordId));
            CollectionAssert.AreEqual(new[] { "metric:1" },
                index.MetricSamples("energy.total").Select(record => record.RecordId));
            Assert.AreEqual(0, index.MetricSamples("not.supplied").Count);
        }

        [Test]
        public void IndexDoesNotInventReverseLinks()
        {
            var index = new RecordIndex("run");
            index.Add(Record(
                "birth:2",
                1,
                "event.birth",
                links: new[] {
                    TestProtocolFactory.Link(
                        "parent",
                        TestProtocolFactory.Subject("creature", "1"))
                }));

            Assert.AreEqual(1, index.LinksFrom("birth:2").Count);
            Assert.AreEqual(0, index.LinksFromSubject("creature", "1").Count);
        }

        [Test]
        public void SubjectOriginatedLinksContainOnlyLinksExplicitlySuppliedOnThatSubjectRecord()
        {
            var index = new RecordIndex("run");
            var child = TestProtocolFactory.Subject("creature", "2");
            var link = TestProtocolFactory.Link("caused-by", TestProtocolFactory.Subject("field", "oxygen"));
            index.Add(Record("state:2", 1, "state.creature", new[] { child }, new[] { link }));

            var links = index.LinksFromSubject("creature", "2");
            Assert.AreEqual(1, links.Count);
            Assert.AreSame(link, links[0]);
            Assert.AreEqual(0, index.LinksFromSubject("field", "oxygen").Count);
        }

        [Test]
        public void SnapshotMetadataIsIndexedWithoutItsLargePayload()
        {
            var index = new RecordIndex("run");
            var snapshot = Record("render:1", 1, "snapshot.render",
                payload: JObject.Parse("{\"creatures\":[{\"id\":\"1\"}]}"));

            index.Add(snapshot);

            Assert.IsTrue(index.TryGetRecord("render:1", out var metadata));
            Assert.IsNull(metadata.Payload);
            Assert.IsNotNull(snapshot.Payload);
        }

        [Test]
        public void TargetRegistryLooksUpExactSubjectAndCleansDestroyedTargets()
        {
            var registry = new ViewTargetRegistry();
            var subject = TestProtocolFactory.Subject("creature", "007");
            var target = new GameObject("creature-007");
            try
            {
                registry.Register(subject, target);
                Assert.IsTrue(registry.TryGet("creature", "007", out var found));
                Assert.AreSame(target, found);
                Assert.IsFalse(registry.TryGet("creature", "7", out _));

                Object.DestroyImmediate(target);
                Assert.IsFalse(registry.TryGet("creature", "007", out _));
            }
            finally
            {
                if (target != null)
                    Object.DestroyImmediate(target);
            }
        }

        private static RecordEnvelope Record(
            string recordId,
            long sequence,
            string recordType = "metric.sample",
            SubjectRef[] subjects = null,
            RecordLink[] links = null,
            JObject payload = null)
        {
            var record = TestProtocolFactory.Record(recordId, sequence, links);
            record.RecordType = recordType;
            record.Subjects = subjects ?? new SubjectRef[0];
            if (payload != null)
                record.Payload = payload;
            return record;
        }
    }
}
