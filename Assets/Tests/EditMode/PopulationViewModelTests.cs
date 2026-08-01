using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class PopulationViewModelTests
    {
        [Test]
        public void ExposesOnlyDeclaredLanesAndReceivedDeclaredCategories()
        {
            var descriptor = Descriptor();
            var index = new RecordIndex("run");
            index.Add(Record(
                "metric:1",
                1,
                "metric.sample",
                JObject.Parse("{\"values\":{\"population.count\":3,\"undeclared.temperature\":99}}")));
            index.Add(Record("birth:2", 2, "event.birth", new JObject()));
            index.Add(Record("mutation:3", 3, "event.mutation", new JObject()));
            var model = new PopulationViewModel(descriptor, index);

            CollectionAssert.AreEqual(
                new[] { "population.count" },
                model.MetricLanes.Select(lane => lane.Key));
            CollectionAssert.AreEqual(
                new[] { "metric.sample", "event.birth" },
                model.RecordCategories.Select(category => category.Key));
            Assert.AreEqual("Population", model.MetricLanes[0].Label);
            Assert.AreEqual("creatures", model.MetricLanes[0].Unit);
            Assert.AreEqual("Birth", model.RecordCategories[1].Label);
        }

        [Test]
        public void MetricLanePreservesRawSamplesAndSequenceGapsWithoutInterpolation()
        {
            var index = new RecordIndex("run");
            var first = Record(
                "metric:2",
                2,
                "metric.sample",
                JObject.Parse("{\"values\":{\"population.count\":3}}"));
            first.Step = 11;
            first.TimeS = 1.25;
            var second = Record(
                "metric:5",
                5,
                "metric.sample",
                JObject.Parse("{\"values\":{\"population.count\":8}}"));
            second.Step = 20;
            second.TimeS = null;
            index.Add(first);
            index.Add(second);
            var model = new PopulationViewModel(Descriptor(), index);

            var samples = model.MetricLanes.Single().Samples;
            Assert.AreEqual(2, samples.Count);
            Assert.AreEqual(2, samples[0].Sequence);
            Assert.AreEqual(11, samples[0].Step);
            Assert.AreEqual(1.25, samples[0].TimeS);
            Assert.AreEqual(3d, samples[0].Value);
            Assert.AreEqual(5, samples[1].Sequence);
            Assert.AreEqual(20, samples[1].Step);
            Assert.IsNull(samples[1].TimeS);
            Assert.AreEqual(8d, samples[1].Value);
            Assert.AreEqual(2, model.SequenceGaps.Count);
            Assert.AreEqual(1, model.SequenceGaps[0].FirstMissingSequence);
            Assert.AreEqual(1, model.SequenceGaps[0].LastMissingSequence);
            Assert.AreEqual(3, model.SequenceGaps[1].FirstMissingSequence);
            Assert.AreEqual(4, model.SequenceGaps[1].LastMissingSequence);
        }

        [Test]
        public void SelectedRecordExposesOnlySuppliedPayloadAndLinks()
        {
            var index = new RecordIndex("run");
            index.Add(Record(
                "birth:1",
                1,
                "event.birth",
                JObject.Parse("{\"mutation\":{\"kind\":\"color\"}}"),
                new[]
                {
                    new RecordLink
                    {
                        Rel = "parent",
                        Subject = TestProtocolFactory.Subject("creature", "7"),
                        Label = "Parent 7"
                    },
                    new RecordLink
                    {
                        Rel = "caused-by",
                        RecordId = "mutation:0",
                        Label = "Mutation record"
                    }
                },
                new[] { TestProtocolFactory.Subject("creature", "8") }));
            var model = new PopulationViewModel(Descriptor(), index);

            Assert.IsTrue(model.SelectRecord("birth:1"));
            var selected = model.SelectedRecord;
            Assert.AreEqual("color", selected.Payload["mutation"]["kind"].ToObject<string>());
            CollectionAssert.AreEqual(
                new[] { "parent", "caused-by" },
                selected.Links.Select(link => link.Rel));
            Assert.AreEqual("7", selected.Links[0].Subject.Id);
            Assert.AreEqual("mutation:0", selected.Links[1].RecordId);

            selected.Links[0].Rel = "invented";
            selected.Links[0].Subject.Id = "invented";
            selected.Payload["mutation"]["kind"] = "invented";
            var reread = model.SelectedRecord;
            Assert.AreEqual("parent", reread.Links[0].Rel);
            Assert.AreEqual("7", reread.Links[0].Subject.Id);
            Assert.AreEqual("color", reread.Payload["mutation"]["kind"].ToObject<string>());

            model.ClearSelection();
            Assert.IsNull(model.SelectedRecord);
        }

        [Test]
        public void ReturnedCategoryRecordsAndDescriptorDefinitionsAreDefensive()
        {
            var descriptor = Descriptor();
            var index = new RecordIndex("run");
            index.Add(Record("birth:1", 1, "event.birth", JObject.Parse("{\"count\":1}")));
            var model = new PopulationViewModel(descriptor, index);

            descriptor.RecordTypes[1].Label = "changed";
            var firstRead = model.RecordCategories.Single();
            firstRead.Records[0].Payload["count"] = 99;

            var secondRead = model.RecordCategories.Single();
            Assert.AreEqual("Birth", secondRead.Label);
            Assert.AreEqual(1, secondRead.Records[0].Payload["count"].ToObject<int>());
        }

        [Test]
        public void RangeAndSubjectQueriesExposeOnlySuppliedMatchingRecords()
        {
            var index = new RecordIndex("run");
            var first = Record("birth:1", 1, "event.birth", new JObject(),
                subjects: new[] { TestProtocolFactory.Subject("creature", "7") });
            first.TimeS = 1d;
            var second = Record("birth:2", 2, "event.birth", new JObject(),
                subjects: new[] { TestProtocolFactory.Subject("creature", "8") });
            second.TimeS = 2d;
            var third = Record("birth:3", 3, "event.birth", new JObject(),
                subjects: new[] { TestProtocolFactory.Subject("creature", "7") });
            third.TimeS = 3d;
            index.Add(first);
            index.Add(second);
            index.Add(third);
            var model = new PopulationViewModel(Descriptor(), index);

            var ranged = model.RecordCategoriesInRange(1.5d, 2.5d, true);
            CollectionAssert.AreEqual(
                new[] { "birth:2" },
                ranged.Single(category => category.Key == "event.birth").Records.Select(record => record.RecordId));
            CollectionAssert.AreEqual(
                new[] { "birth:1", "birth:3" },
                model.RecordsForSubject("creature", "7").Select(record => record.RecordId));

            var rangedPage = model.RecordCategoriesInRange(
                0d, 4d, true, maxRecordsPerCategory: 2).Single(category => category.Key == "event.birth");
            Assert.AreEqual(3, rangedPage.TotalRecordCount);
            CollectionAssert.AreEqual(
                new[] { "birth:2", "birth:3" },
                rangedPage.Records.Select(record => record.RecordId));
            var subjectPage = model.RecordsForSubject("creature", "7", 1, out var subjectTotal);
            Assert.AreEqual(2, subjectTotal);
            CollectionAssert.AreEqual(new[] { "birth:3" }, subjectPage.Select(record => record.RecordId));

            var firstLanes = model.MetricLanes;
            Assert.AreSame(firstLanes, model.MetricLanes);
            index.Add(Record(
                "metric:4", 4, "metric.sample", JObject.Parse("{\"values\":{\"population.count\":4}}")));
            Assert.AreNotSame(firstLanes, model.MetricLanes);
        }

        [Test]
        public void JsonProjectionBoundsRowsDepthArrayExpansionAndTextLength()
        {
            var payload = new JObject
            {
                ["items"] = new JArray(Enumerable.Range(0, 1000)),
                [new string('p', 1000)] = new string('v', 1000)
            };

            var rows = ObservabilityOverlay.BuildJsonRows(
                payload, "payload", maxRows: 10, maxDepth: 4, maxArrayItems: 4, maxCharactersPerRow: 128);

            Assert.LessOrEqual(rows.Count, 10);
            Assert.IsTrue(rows.Any(row => row.Contains("omitted")));
            Assert.IsTrue(rows.Any(row => row.Contains("truncated")));
            Assert.IsTrue(rows.All(row => row.Length <= 128));
        }

        private static SessionDescriptor Descriptor()
        {
            return new SessionDescriptor
            {
                Protocol = "sirrobin-observability/1",
                SessionId = "run",
                Simulation = "sim",
                Metrics = new[]
                {
                    new MetricDefinition
                    {
                        Key = "population.count",
                        Label = "Population",
                        Unit = "creatures"
                    },
                    new MetricDefinition
                    {
                        Key = "energy.total",
                        Label = "Energy",
                        Unit = "joules"
                    }
                },
                RecordTypes = new[]
                {
                    new RecordTypeDefinition { Key = "metric.sample", Label = "Metric", Priority = 0 },
                    new RecordTypeDefinition { Key = "event.birth", Label = "Birth", Priority = 1 },
                    new RecordTypeDefinition { Key = "event.death", Label = "Death", Priority = 1 }
                },
                RelationshipTypes = Array.Empty<RelationshipDefinition>(),
                Configuration = new JObject()
            };
        }

        private static RecordEnvelope Record(
            string recordId,
            long sequence,
            string recordType,
            JObject payload,
            RecordLink[] links = null,
            SubjectRef[] subjects = null)
        {
            return new RecordEnvelope
            {
                SessionId = "run",
                Sequence = sequence,
                RecordId = recordId,
                RecordType = recordType,
                Step = sequence,
                TimeS = sequence,
                Subjects = subjects ?? Array.Empty<SubjectRef>(),
                Links = links ?? Array.Empty<RecordLink>(),
                Payload = payload,
                Provenance = new JObject()
            };
        }
    }
}
