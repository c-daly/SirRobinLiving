using System;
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
        public void AddReportsConflictForIdentityOrContentMismatch()
        {
            var index = new RecordIndex("run");
            var accepted = Record("metric:1", 1,
                payload: JObject.Parse("{\"values\":{\"population.count\":3}}"));
            Assert.AreEqual(AddResult.Added, index.Add(accepted));

            Assert.AreEqual(AddResult.Conflict, index.Add(Record("metric:other", 1)));
            Assert.AreEqual(AddResult.Conflict, index.Add(Record("metric:1", 2)));
            var changed = Record("metric:1", 1,
                payload: JObject.Parse("{\"values\":{\"population.count\":4}}"));
            Assert.AreEqual(AddResult.Conflict, index.Add(changed));
            Assert.AreEqual(AddResult.Duplicate, index.Add(Record("metric:1", 1,
                payload: JObject.Parse("{\"values\":{\"population.count\":3}}"))));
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
        public void MultiSubjectRecordDoesNotInventOriginsAndTargetIndexPreservesDirection()
        {
            var index = new RecordIndex("run");
            var first = TestProtocolFactory.Subject("creature", "2");
            var second = TestProtocolFactory.Subject("location", "3,4");
            var target = TestProtocolFactory.Subject("field", "oxygen");
            var link = TestProtocolFactory.Link("caused-by", target);
            index.Add(Record("state:2", 1, "state.creature", new[] { first, second }, new[] { link }));

            Assert.AreEqual(0, index.LinksFromSubject("creature", "2").Count);
            Assert.AreEqual(0, index.LinksFromSubject("location", "3,4").Count);
            Assert.AreEqual(0, index.LinksFromSubject("field", "oxygen").Count);
            var targeted = index.LinksTargetingSubject("field", "oxygen");
            Assert.AreEqual(1, targeted.Count);
            Assert.AreEqual("state:2", targeted[0].SourceRecordId);
            Assert.AreEqual("caused-by", targeted[0].Link.Rel);
            Assert.AreEqual("oxygen", targeted[0].Link.Subject.Id);
        }

        [Test]
        public void AcceptedAndReturnedRecordsAndLinksAreDefensiveDeepCopies()
        {
            var index = new RecordIndex("run");
            var source = Record("state:1", 1, "state.creature",
                new[] { TestProtocolFactory.Subject("creature", "7") },
                new[] { TestProtocolFactory.Link("parent", TestProtocolFactory.Subject("creature", "1")) },
                JObject.Parse("{\"nested\":{\"value\":4}}"));
            source.Provenance = JObject.Parse("{\"source\":{\"name\":\"sim\"}}");
            index.Add(source);

            source.Subjects[0].Id = "mutated";
            source.Links[0].Rel = "mutated";
            source.Links[0].Subject.Id = "mutated";
            source.Payload["nested"]["value"] = 99;
            source.Provenance["source"]["name"] = "mutated";

            Assert.IsTrue(index.TryGetRecord("state:1", out var firstRead));
            Assert.AreEqual("7", firstRead.Subjects[0].Id);
            Assert.AreEqual("parent", firstRead.Links[0].Rel);
            Assert.AreEqual("1", firstRead.Links[0].Subject.Id);
            Assert.AreEqual(4, firstRead.Payload["nested"]["value"].ToObject<int>());
            Assert.AreEqual("sim", firstRead.Provenance["source"]["name"].ToObject<string>());

            firstRead.Subjects[0].Id = "output-mutation";
            firstRead.Links[0].Subject.Id = "output-mutation";
            firstRead.Payload["nested"]["value"] = 0;
            index.LinksFrom("state:1")[0].Rel = "output-mutation";
            index.LinksTargetingSubject("creature", "1")[0].Link.Subject.Id = "output-mutation";

            Assert.IsTrue(index.TryGetRecord("state:1", out var secondRead));
            Assert.AreEqual("7", secondRead.Subjects[0].Id);
            Assert.AreEqual("1", secondRead.Links[0].Subject.Id);
            Assert.AreEqual(4, secondRead.Payload["nested"]["value"].ToObject<int>());
            Assert.AreEqual("parent", index.LinksFrom("state:1")[0].Rel);
            Assert.AreEqual("1", index.LinksTargetingSubject("creature", "1")[0].Link.Subject.Id);
        }

        [Test]
        public void AddValidatesPublicRecordBoundary()
        {
            Assert.Throws<ArgumentException>(() => new RecordIndex(""));
            var index = new RecordIndex(" ");
            Assert.Throws<ArgumentException>(() => index.Add(Record("", 1)));
            Assert.Throws<ArgumentException>(() => index.Add(Record("id", 0)));
            Assert.Throws<ArgumentException>(() => index.Add(Record("id", 1, "")));
            Assert.Throws<ArgumentException>(() => index.Add(Record("id", 1,
                subjects: new[] { TestProtocolFactory.Subject("", "1") })));
            var whitespace = Record(" ", 1, " ",
                subjects: new[] { TestProtocolFactory.Subject(" ", " ") });
            whitespace.SessionId = " ";
            Assert.AreEqual(AddResult.Added, index.Add(whitespace));
        }

        [Test]
        public void MalformedLinkIsRejectedWithoutPartiallyMutatingAnyIndex()
        {
            var index = new RecordIndex("run");
            var malformed = Record("bad:1", 3, "event.bad",
                subjects: new[] { TestProtocolFactory.Subject("creature", "7") });
            malformed.Links = new RecordLink[] { null };

            Assert.Throws<ArgumentException>(() => index.Add(malformed));
            Assert.IsFalse(index.TryGetRecord("bad:1", out _));
            Assert.AreEqual(0, index.RecordsOfType("event.bad").Count);
            Assert.AreEqual(0, index.RecordsForSubject("creature", "7").Count);
            Assert.AreEqual(0, index.LinksFrom("bad:1").Count);
            Assert.AreEqual(0, index.SequenceGaps.Count);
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

                UnityEngine.Object.DestroyImmediate(target);
                Assert.IsFalse(registry.TryGet("creature", "007", out _));
            }
            finally
            {
                if (target != null)
                    UnityEngine.Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void TargetRegistryReplacesAndUnregistersOnlyTheExactKey()
        {
            var registry = new ViewTargetRegistry();
            var firstSubject = TestProtocolFactory.Subject("creature", "7");
            var otherSubject = TestProtocolFactory.Subject("creature", "8");
            var first = new GameObject("first");
            var replacement = new GameObject("replacement");
            var other = new GameObject("other");
            try
            {
                registry.Register(firstSubject, first);
                registry.Register(otherSubject, other);
                registry.Register(firstSubject, replacement);
                Assert.IsTrue(registry.TryGet("creature", "7", out var found));
                Assert.AreSame(replacement, found);
                Assert.IsTrue(registry.Unregister(firstSubject));
                Assert.IsFalse(registry.Unregister(firstSubject));
                Assert.IsFalse(registry.TryGet("creature", "7", out _));
                Assert.IsTrue(registry.TryGet("creature", "8", out found));
                Assert.AreSame(other, found);
                Assert.Throws<ArgumentException>(() => registry.Register(
                    TestProtocolFactory.Subject("", "1"), replacement));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(replacement);
                UnityEngine.Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void HighVolumePayloadRetentionIsBoundedWithoutDroppingMetadata()
        {
            var index = new RecordIndex(
                "run", metricPayloadCapacity: 600, creatureSamplePayloadCapacity: 600);
            index.Add(Record(
                "metric:1",
                1,
                "metric.sample",
                payload: JObject.Parse("{\"values\":{\"population.count\":3}}")));
            for (var sequence = 2; sequence <= 602; sequence++)
            {
                index.Add(Record(
                    "creature:" + sequence,
                    sequence,
                    "sample.creature",
                    payload: JObject.Parse("{\"position\":[1,2,3],\"reserve\":42}")));
            }

            Assert.AreEqual(601, index.RecordsOfType("sample.creature").Count);
            Assert.IsTrue(index.TryGetRecord("metric:1", out var metric));
            Assert.IsNotNull(metric.Payload);
            Assert.IsTrue(index.TryGetRecord("creature:2", out var evicted));
            Assert.IsNull(evicted.Payload);
            Assert.IsTrue(index.TryGetRecord("creature:3", out var oldestRetained));
            Assert.IsNotNull(oldestRetained.Payload);
            Assert.IsTrue(index.TryGetRecord("creature:602", out var newest));
            Assert.IsNotNull(newest.Payload);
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
