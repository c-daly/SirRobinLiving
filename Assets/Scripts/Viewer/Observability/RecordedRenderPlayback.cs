using System;
using System.Collections.Generic;

namespace SirRobin.Viewer.Observability
{
    public sealed class RecordedRenderPlayback
    {
        private readonly int maxFrames;
        private readonly List<RecordEnvelope> frames = new List<RecordEnvelope>();
        private double elapsedSeconds;
        private int currentIndex = -1;

        public RecordedRenderPlayback(int maxFrames = 600)
        {
            if (maxFrames <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxFrames));
            this.maxFrames = maxFrames;
        }

        public int Count => frames.Count;

        public void Add(RecordEnvelope record)
        {
            RecordCopies.ValidateRecord(record, true);
            if (!string.Equals(record.RecordType, "snapshot.render", StringComparison.Ordinal))
                throw new ArgumentException("Recorded playback accepts only snapshot.render records.", nameof(record));
            if (!record.TimeS.HasValue)
                throw new ArgumentException("Recorded render snapshots require time_s for playback.", nameof(record));
            if (frames.Count > 0 && record.TimeS.Value < frames[frames.Count - 1].TimeS.Value)
                throw new ArgumentException("Recorded render snapshot times must be non-decreasing.", nameof(record));
            if (currentIndex >= 0)
                throw new InvalidOperationException("Cannot add frames after recorded playback has started.");

            frames.Add(RecordCopies.CloneRecord(record, true));
            if (frames.Count > maxFrames)
                frames.RemoveAt(0);
        }

        public bool Reset(out RecordEnvelope frame)
        {
            elapsedSeconds = 0d;
            if (frames.Count == 0)
            {
                currentIndex = -1;
                frame = null;
                return false;
            }

            currentIndex = 0;
            frame = RecordCopies.CloneRecord(frames[0], true);
            return true;
        }

        public bool Advance(
            double deltaSeconds,
            bool playing,
            bool loop,
            out RecordEnvelope frame)
        {
            if (double.IsNaN(deltaSeconds) || double.IsInfinity(deltaSeconds) || deltaSeconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(deltaSeconds));

            frame = null;
            if (!playing || frames.Count <= 1)
                return false;
            if (currentIndex < 0 && !Reset(out _))
                return false;

            elapsedSeconds += deltaSeconds;
            var firstTime = frames[0].TimeS.Value;
            var duration = frames[frames.Count - 1].TimeS.Value - firstTime;
            if (duration <= 0d)
                return false;
            if (elapsedSeconds > duration)
                elapsedSeconds = loop ? elapsedSeconds % duration : duration;

            var selectedIndex = 0;
            for (var index = 1; index < frames.Count; index++)
            {
                if (frames[index].TimeS.Value - firstTime > elapsedSeconds)
                    break;
                selectedIndex = index;
            }
            if (selectedIndex == currentIndex)
                return false;

            currentIndex = selectedIndex;
            frame = RecordCopies.CloneRecord(frames[currentIndex], true);
            return true;
        }
    }
}
