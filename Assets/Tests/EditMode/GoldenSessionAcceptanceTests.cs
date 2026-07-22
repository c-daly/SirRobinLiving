using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class GoldenSessionAcceptanceTests
    {
        [Test]
        public void GoldenSessionIsEquivalentThroughRecordedAndSocketTransports()
        {
            var path = Path.GetFullPath(Path.Combine(
                "Assets", "StreamingAssets", "acceptance.srobs.jsonl"));
            Assert.IsTrue(File.Exists(path), path);
            var recorded = new ObservabilitySession();
            foreach (var line in SessionFileReader.ReadLines(path))
                recorded.AcceptLine(line);

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            string request = null;
            Exception serverFailure = null;
            var server = new Thread(() =>
            {
                try
                {
                    using (var socket = listener.AcceptTcpClient())
                    using (var stream = socket.GetStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                    {
                        request = reader.ReadLine();
                        var bytes = File.ReadAllBytes(path);
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                }
                catch (Exception exception)
                {
                    serverFailure = exception;
                }
                finally
                {
                    listener.Stop();
                }
            }) { IsBackground = true };
            server.Start();

            var live = new ObservabilitySession();
            var client = new SessionStreamClient("127.0.0.1", endpoint.Port, 0);
            try
            {
                client.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() =>
                {
                    client.DrainInto(live);
                    return live.LastAcceptedSequence == recorded.LastAcceptedSequence || serverFailure != null;
                }, 5000));
                Assert.IsNull(serverFailure);
                Assert.AreEqual("{\"after_sequence\":0}", request);
                Assert.AreEqual(recorded.Descriptor.SessionId, live.Descriptor.SessionId);
                Assert.AreEqual(recorded.LastAcceptedSequence, live.LastAcceptedSequence);
                Assert.AreEqual(248, live.LastAcceptedSequence);
                Assert.AreEqual(0, live.Index.SequenceGaps.Count);
                Assert.AreEqual(20, live.Index.RecordsOfType("metric.sample").Count);
                Assert.AreEqual(20, live.Index.RecordsOfType("snapshot.render").Count);
                Assert.AreEqual(20, live.Index.RecordsOfType("snapshot.field").Count);
                Assert.AreEqual(184, live.Index.RecordsOfType("sample.creature").Count);
                Assert.AreEqual(4, live.Index.RecordsOfType("event.birth").Count);

                foreach (var recordType in recorded.Descriptor.RecordTypes)
                    CollectionAssert.AreEqual(
                        recorded.Index.RecordsOfType(recordType.Key).Select(item => item.RecordId),
                        live.Index.RecordsOfType(recordType.Key).Select(item => item.RecordId),
                        recordType.Key);
                foreach (var metric in recorded.Descriptor.Metrics)
                    CollectionAssert.AreEqual(
                        recorded.Index.MetricSamples(metric.Key).Select(item => item.RecordId),
                        live.Index.MetricSamples(metric.Key).Select(item => item.RecordId),
                        metric.Key);

                var birth = live.Index.RecordsOfType("event.birth").First();
                Assert.AreEqual("birth:7", birth.RecordId);
                Assert.IsTrue(birth.Payload["mutated"].ToObject<bool>());
                CollectionAssert.AreEqual(
                    new[] { "parent", "child" },
                    birth.Links.Select(link => link.Rel));
                CollectionAssert.AreEqual(
                    new[] { "1", "7" },
                    birth.Links.Select(link => link.Subject.Id));

                var population = new PopulationViewModel(live.Descriptor, live.Index);
                var births = population.RecordCategories.Single(category => category.Key == "event.birth");
                CollectionAssert.AreEqual(
                    new[] { "birth:7", "birth:8", "birth:9", "birth:10" },
                    births.Records.Select(record => record.RecordId));
                Assert.IsTrue(population.SelectRecord("birth:7"));
                Assert.AreEqual("birth:7", population.SelectedRecord.RecordId);
                Assert.IsTrue(live.Index.RecordsForSubject("creature", "7").Any(record =>
                    record.RecordType == "sample.creature"));
                Assert.IsTrue(live.Descriptor.RecordTypes.Any(type => type.Key == "event.death"));
                Assert.IsFalse(population.RecordCategories.Any(category => category.Key == "event.death"));
                Assert.IsFalse(live.Descriptor.RecordTypes.Any(type =>
                    type.Key.IndexOf("speciation", StringComparison.OrdinalIgnoreCase) >= 0));
                Assert.AreEqual(0, live.Index.RecordsOfType("metric.sample").First().Links.Length);
            }
            finally
            {
                client.Stop();
                listener.Stop();
            }
        }
    }
}
