using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class SessionEquivalenceTests
    {
        private const string DescriptorLine = "{\"kind\":\"session\",\"protocol\":\"sirrobin-observability/1\"," +
            "\"session_id\":\"run\",\"simulation\":\"sim\",\"metrics\":[{\"key\":\"population.count\",\"label\":\"Population\",\"unit\":\"creatures\"}]," +
            "\"record_types\":[{\"key\":\"metric.sample\",\"label\":\"Metric\",\"priority\":0},{\"key\":\"event.birth\",\"label\":\"Birth\",\"priority\":1},{\"key\":\"snapshot.render\",\"label\":\"Render\",\"priority\":3}]," +
            "\"relationship_types\":[{\"key\":\"parent\",\"label\":\"Parent\"}],\"configuration\":{}}";
        private const string MetricLine = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":1,\"record_id\":\"metric:1\",\"record_type\":\"metric.sample\",\"step\":0,\"time_s\":0," +
            "\"subjects\":[],\"links\":[],\"payload\":{\"values\":{\"population.count\":3}},\"provenance\":{}}";
        private const string BirthLine = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":2,\"record_id\":\"birth:2\",\"record_type\":\"event.birth\",\"step\":1,\"time_s\":1," +
            "\"subjects\":[{\"kind\":\"creature\",\"id\":\"2\",\"label\":\"Creature 2\"}],\"links\":[{\"rel\":\"parent\",\"record_id\":null,\"subject\":{\"kind\":\"creature\",\"id\":\"1\",\"label\":\"Creature 1\"},\"label\":\"Parent\"}],\"payload\":{},\"provenance\":{}}";
        private const string RenderLine = "{\"kind\":\"record\",\"session_id\":\"run\",\"sequence\":3,\"record_id\":\"render:3\",\"record_type\":\"snapshot.render\",\"step\":1,\"time_s\":1," +
            "\"subjects\":[],\"links\":[],\"payload\":{\"creatures\":[{\"id\":\"2\"}]},\"provenance\":{}}";

        [Test]
        public void RecordedAndFakeLiveLinesProduceEquivalentSessions()
        {
            var path = Path.GetTempFileName();
            try
            {
                var lines = new[] { DescriptorLine, MetricLine, BirthLine, RenderLine };
                File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
                var recorded = new ObservabilitySession();
                foreach (var line in SessionFileReader.ReadLines(path))
                    recorded.AcceptLine(line);
                var live = new ObservabilitySession();
                foreach (var line in lines)
                    live.AcceptLine(line);

                Assert.AreEqual(recorded.Descriptor.SessionId, live.Descriptor.SessionId);
                Assert.AreEqual(recorded.LastAcceptedSequence, live.LastAcceptedSequence);
                CollectionAssert.AreEqual(
                    recorded.Index.MetricSamples("population.count").Select(item => item.RecordId),
                    live.Index.MetricSamples("population.count").Select(item => item.RecordId));
                var recordTypes = new[] { "metric.sample", "event.birth", "snapshot.render" };
                var recordedIds = recordTypes.SelectMany(recorded.Index.RecordsOfType)
                    .Select(item => item.RecordId).ToArray();
                var liveIds = recordTypes.SelectMany(live.Index.RecordsOfType)
                    .Select(item => item.RecordId).ToArray();
                CollectionAssert.AreEqual(new[] { "metric:1", "birth:2", "render:3" }, recordedIds);
                CollectionAssert.AreEqual(recordedIds, liveIds);
                Assert.AreEqual(recorded.Index.LinksFrom("birth:2")[0].Rel, live.Index.LinksFrom("birth:2")[0].Rel);
                var recordedNavigation = new NavigationHistory();
                var liveNavigation = new NavigationHistory();
                foreach (var recordId in recordedIds)
                    recordedNavigation.Open(recordId);
                foreach (var recordId in liveIds)
                    liveNavigation.Open(recordId);
                CollectionAssert.AreEqual(recordedNavigation.Breadcrumbs, liveNavigation.Breadcrumbs);
                Assert.AreEqual(recordedNavigation.Back(), liveNavigation.Back());
                Assert.AreEqual(recordedNavigation.Forward(), liveNavigation.Forward());
                Assert.IsTrue(recorded.Index.TryGetRecord("render:3", out var recordedRender));
                Assert.IsTrue(live.Index.TryGetRecord("render:3", out var liveRender));
                Assert.IsNull(recordedRender.Payload);
                Assert.IsNull(liveRender.Payload);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void DescriptorEventsAndPropertiesCannotMutateSessionAuthority()
        {
            var session = new ObservabilitySession();
            session.DescriptorAccepted += accepted =>
            {
                accepted.SessionId = "changed";
                accepted.Configuration["invented"] = true;
            };

            session.AcceptLine(DescriptorLine);
            var exposed = session.Descriptor;
            exposed.Metrics[0].Label = "changed";

            Assert.AreEqual("run", session.Descriptor.SessionId);
            Assert.AreEqual("Population", session.Descriptor.Metrics[0].Label);
            Assert.IsNull(session.Descriptor.Configuration["invented"]);
        }

        [Test]
        public void FileReaderYieldsOnlyNewlineTerminatedUtf8Lines()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, DescriptorLine + "\r\n" + MetricLine + "\n" + "incomplete", new UTF8Encoding(false));
                CollectionAssert.AreEqual(new[] { DescriptorLine, MetricLine }, SessionFileReader.ReadLines(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Test]
        public void ReconnectDescriptorAndExactRecordReplayAreIdempotent()
        {
            var session = new ObservabilitySession();
            var accepted = 0;
            session.RecordAccepted += _ => accepted++;
            session.AcceptLine(DescriptorLine);
            session.AcceptLine(MetricLine);
            session.AcceptLine(DescriptorLine);
            session.AcceptLine(MetricLine);

            Assert.AreEqual(1, accepted);
            Assert.AreEqual(1, session.LastAcceptedSequence);
            Assert.AreEqual(1, session.Index.RecordsOfType("metric.sample").Count);
        }

        [Test]
        public void CoordinatorRaisesDiagnosticsWithoutPartiallyApplyingBadOrderOrConflicts()
        {
            var session = new ObservabilitySession();
            var diagnostics = new List<string>();
            session.DiagnosticRaised += diagnostics.Add;
            session.AcceptLine(MetricLine);
            session.AcceptLine(DescriptorLine);
            session.AcceptLine(MetricLine);
            session.AcceptLine(MetricLine.Replace("\"population.count\":3", "\"population.count\":4"));
            session.AcceptLine(BirthLine.Replace("\"session_id\":\"run\"", "\"session_id\":\"other\""));

            Assert.GreaterOrEqual(diagnostics.Count, 3);
            Assert.AreEqual(1, session.LastAcceptedSequence);
            Assert.AreEqual(1, session.Index.RecordsOfType("metric.sample").Count);
        }

        [Test]
        public void RenderSnapshotUsesCacheAndFullPayloadEventWhileIndexStoresMetadata()
        {
            var session = new ObservabilitySession();
            RecordEnvelope rendered = null;
            session.RenderSnapshotAccepted += record => rendered = record;
            session.AcceptLine(DescriptorLine);
            session.AcceptLine(RenderLine);

            Assert.IsNotNull(rendered);
            Assert.IsNotNull(rendered.Payload["creatures"]);
            Assert.IsTrue(session.Snapshots.TryGet("render:3", out var cached));
            Assert.IsNotNull(cached.Payload);
            Assert.IsTrue(session.Index.TryGetRecord("render:3", out var metadata));
            Assert.IsNull(metadata.Payload);
            rendered.Payload["creatures"] = null;
            Assert.IsTrue(session.Snapshots.TryGet("render:3", out cached));
            Assert.IsNotNull(cached.Payload["creatures"]);
        }

        [Test]
        public void ExistingCacheEntryDoesNotSuppressAcceptedSnapshotMetadata()
        {
            var session = new ObservabilitySession();
            var snapshot = ProtocolDecoder.DecodeLine(RenderLine).Record;
            Assert.IsTrue(session.Snapshots.Add(snapshot));
            var accepted = 0;
            var rendered = 0;
            var diagnostics = 0;
            session.RecordAccepted += _ => accepted++;
            session.RenderSnapshotAccepted += _ => rendered++;
            session.DiagnosticRaised += _ => diagnostics++;

            session.AcceptLine(DescriptorLine);
            session.AcceptLine(RenderLine);

            Assert.AreEqual(3, session.LastAcceptedSequence);
            Assert.AreEqual(1, accepted);
            Assert.AreEqual(0, rendered);
            Assert.AreEqual(2, diagnostics);
            Assert.IsTrue(session.Index.TryGetRecord("render:3", out var metadata));
            Assert.IsNull(metadata.Payload);
        }

        [Test]
        public void StreamClientSendsResumeRequestQueuesCompleteLinesAndStopsPromptly()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            string request = null;
            var server = new Thread(() =>
            {
                using (var socket = listener.AcceptTcpClient())
                using (var stream = socket.GetStream())
                using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                {
                    request = reader.ReadLine();
                    var bytes = new UTF8Encoding(false).GetBytes(DescriptorLine + "\n" + MetricLine + "\npartial");
                    stream.Write(bytes, 0, bytes.Length);
                }
                listener.Stop();
            }) { IsBackground = true };
            server.Start();
            var client = new SessionStreamClient("127.0.0.1", endpoint.Port, 7);
            try
            {
                client.Start();
                var lines = new List<string>();
                Assert.IsTrue(SpinWait.SpinUntil(() =>
                {
                    while (client.TryDequeue(out var line))
                        lines.Add(line);
                    return lines.Count >= 2;
                }, 3000));
                CollectionAssert.AreEqual(new[] { DescriptorLine, MetricLine }, lines);
                Assert.AreEqual("{\"after_sequence\":7}", request);
                var timer = Stopwatch.StartNew();
                client.Stop();
                Assert.LessOrEqual(timer.ElapsedMilliseconds, 1200);
            }
            finally
            {
                client.Stop();
                listener.Stop();
            }
        }

        [Test]
        public void StreamClientUsesAdvancedAcceptedSequenceOnReconnect()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var requests = new ConcurrentQueue<string>();
            var allowReconnect = new ManualResetEventSlim(false);
            Exception serverFailure = null;
            var server = new Thread(() =>
            {
                try
                {
                    using (var first = listener.AcceptTcpClient())
                    using (var stream = first.GetStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                    {
                        requests.Enqueue(reader.ReadLine());
                        var bytes = Encoding.UTF8.GetBytes(DescriptorLine + "\n" + MetricLine + "\n");
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                        allowReconnect.Wait(3000);
                    }
                    using (var second = listener.AcceptTcpClient())
                    using (var stream = second.GetStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                        requests.Enqueue(reader.ReadLine());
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
            var client = new SessionStreamClient("127.0.0.1", endpoint.Port, 0);
            try
            {
                client.Start();
                var session = new ObservabilitySession();
                Assert.IsTrue(SpinWait.SpinUntil(() =>
                {
                    client.DrainInto(session);
                    return session.LastAcceptedSequence == 1;
                }, 3000));
                client.AdvanceAfterSequence(0);
                allowReconnect.Set();
                Assert.IsTrue(SpinWait.SpinUntil(() => requests.Count >= 2 || serverFailure != null, 3000));
                Assert.IsNull(serverFailure);
                CollectionAssert.AreEqual(
                    new[] { "{\"after_sequence\":0}", "{\"after_sequence\":1}" },
                    requests.ToArray());
            }
            finally
            {
                allowReconnect.Set();
                client.Stop();
                listener.Stop();
            }
        }

        [Test]
        public void StreamClientSurfacesInvalidUtf8WithoutTerminatingWorker()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var server = new Thread(() =>
            {
                try
                {
                    using (var socket = listener.AcceptTcpClient())
                    using (var stream = socket.GetStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                    {
                        reader.ReadLine();
                        stream.Write(new byte[] { 0xc3, 0x28, 0x0a }, 0, 3);
                    }
                }
                finally
                {
                    listener.Stop();
                }
            }) { IsBackground = true };
            server.Start();
            var client = new SessionStreamClient("127.0.0.1", endpoint.Port, 0);
            try
            {
                client.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => client.TryDequeueDiagnostic(out _), 3000));
            }
            finally
            {
                client.Stop();
                listener.Stop();
            }
        }

        [Test]
        public void StreamClientBoundsQueuedLinesAndDisconnectsForDurableReplay()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var server = new Thread(() =>
            {
                try
                {
                    using (var socket = listener.AcceptTcpClient())
                    using (var stream = socket.GetStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                    {
                        reader.ReadLine();
                        var bytes = Encoding.UTF8.GetBytes(
                            DescriptorLine + "\n" + MetricLine + "\n" + BirthLine + "\n");
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                }
                finally
                {
                    listener.Stop();
                }
            }) { IsBackground = true };
            server.Start();
            var client = new SessionStreamClient(
                "127.0.0.1", endpoint.Port, 0, maxQueuedLines: 2, maxQueuedUtf8Bytes: 1024 * 1024);
            try
            {
                client.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => client.TryDequeueDiagnostic(out _), 3000));
                Assert.LessOrEqual(client.QueuedLineCount, 2);
                var session = new ObservabilitySession();
                Assert.AreEqual(2, client.DrainInto(session));
                Assert.AreEqual(1, session.LastAcceptedSequence);
            }
            finally
            {
                client.Stop();
                listener.Stop();
            }
        }

        [Test]
        public void StreamClientBoundsAnUnterminatedOversizedLine()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var server = new Thread(() =>
            {
                try
                {
                    using (var socket = listener.AcceptTcpClient())
                    using (var stream = socket.GetStream())
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                    {
                        reader.ReadLine();
                        var bytes = Encoding.UTF8.GetBytes(new string('x', 64));
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush();
                    }
                }
                finally
                {
                    listener.Stop();
                }
            }) { IsBackground = true };
            server.Start();
            var client = new SessionStreamClient(
                "127.0.0.1", endpoint.Port, 0, maxQueuedLines: 2, maxQueuedUtf8Bytes: 16);
            try
            {
                client.Start();
                Assert.IsTrue(SpinWait.SpinUntil(() => client.TryDequeueDiagnostic(out _), 3000));
                Assert.AreEqual(0, client.QueuedLineCount);
                Assert.IsFalse(client.TryDequeue(out _));
            }
            finally
            {
                client.Stop();
                listener.Stop();
            }
        }

        [Test]
        public void UnsupportedAndMalformedRecordsAdvanceResumeWithoutEnteringPresentationIndexes()
        {
            var session = new ObservabilitySession();
            var diagnostics = new List<string>();
            var accepted = 0;
            session.DiagnosticRaised += diagnostics.Add;
            session.RecordAccepted += _ => accepted++;
            session.AcceptLine(DescriptorLine);

            var unsupported = MetricLine
                .Replace("\"record_id\":\"metric:1\"", "\"record_id\":\"unknown:1\"")
                .Replace("\"record_type\":\"metric.sample\"", "\"record_type\":\"event.unknown\"");
            var malformed = MetricLine
                .Replace("\"sequence\":1", "\"sequence\":2")
                .Replace("\"record_id\":\"metric:1\"", "\"record_id\":\"metric:2\"")
                .Replace("\"values\":{\"population.count\":3}", "\"values\":{}");
            var valid = BirthLine.Replace("\"sequence\":2", "\"sequence\":3");

            session.AcceptLine(unsupported);
            session.AcceptLine(malformed);
            session.AcceptLine(valid);

            Assert.AreEqual(3, session.LastAcceptedSequence);
            Assert.AreEqual(0, session.Index.RecordsOfType("event.unknown").Count);
            Assert.AreEqual(0, session.Index.RecordsOfType("metric.sample").Count);
            Assert.AreEqual(1, session.Index.RecordsOfType("event.birth").Count);
            Assert.AreEqual(1, accepted);
            Assert.AreEqual(2, diagnostics.Count);
        }
    }
}
