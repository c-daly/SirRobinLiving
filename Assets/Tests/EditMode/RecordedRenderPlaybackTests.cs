using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class RecordedRenderPlaybackTests
    {
        [Test]
        public void AdvanceUsesRecordedTimeAndLoopsToFirstFrame()
        {
            var playback = new RecordedRenderPlayback();
            playback.Add(Render("render:first", 1, 10d, 1));
            playback.Add(Render("render:second", 2, 12d, 2));

            Assert.IsTrue(playback.Reset(out var first));
            Assert.AreEqual("render:first", first.RecordId);
            Assert.IsFalse(playback.Advance(1.99d, true, true, out _));
            Assert.IsTrue(playback.Advance(0.01d, true, true, out var second));
            Assert.AreEqual("render:second", second.RecordId);
            Assert.IsTrue(playback.Advance(0.01d, true, true, out var looped));
            Assert.AreEqual("render:first", looped.RecordId);
        }

        [Test]
        public void AdvanceDoesNotMoveWhilePaused()
        {
            var playback = new RecordedRenderPlayback();
            playback.Add(Render("render:first", 1, 0d, 1));
            playback.Add(Render("render:second", 2, 1d, 2));

            Assert.IsTrue(playback.Reset(out var first));
            Assert.IsFalse(playback.Advance(5d, false, true, out _));
            Assert.IsTrue(playback.Advance(1d, true, true, out var resumed));
            Assert.AreEqual("render:second", resumed.RecordId);
        }

        [Test]
        public void SingleFrameRecordingRemainsOnItsOnlyFrame()
        {
            var playback = new RecordedRenderPlayback();
            playback.Add(Render("render:only", 1, 4d, 1));

            Assert.IsTrue(playback.Reset(out var only));
            Assert.AreEqual("render:only", only.RecordId);
            Assert.IsFalse(playback.Advance(100d, true, true, out _));
        }

        [Test]
        public void CapacityEvictsOldestFrameBeforePlaybackStarts()
        {
            var playback = new RecordedRenderPlayback(2);
            playback.Add(Render("render:first", 1, 0d, 1));
            playback.Add(Render("render:second", 2, 1d, 2));
            playback.Add(Render("render:third", 3, 2d, 3));

            Assert.AreEqual(2, playback.Count);
            Assert.IsTrue(playback.Reset(out var firstRetained));
            Assert.AreEqual("render:second", firstRetained.RecordId);
        }

        private static RecordEnvelope Render(
            string recordId,
            long sequence,
            double timeS,
            int creatureX)
        {
            var record = TestProtocolFactory.Record(recordId, sequence);
            record.RecordType = "snapshot.render";
            record.TimeS = timeS;
            record.Payload = JObject.Parse(
                "{\"creatures\":[{\"id\":1,\"x\":" + creatureX + "}]}");
            return record;
        }
    }
}
