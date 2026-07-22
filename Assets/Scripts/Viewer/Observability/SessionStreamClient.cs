using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SirRobin.Viewer.Observability
{
    public sealed class SessionStreamClient : IDisposable
    {
        private readonly string host;
        private readonly int port;
        private long afterSequence;
        private readonly ConcurrentQueue<QueuedLine> lines = new ConcurrentQueue<QueuedLine>();
        private readonly ConcurrentQueue<string> diagnostics = new ConcurrentQueue<string>();
        private readonly AutoResetEvent retrySignal = new AutoResetEvent(false);
        private readonly object lifecycleLock = new object();
        private readonly int maxQueuedLines;
        private readonly long maxQueuedUtf8Bytes;
        private Thread worker;
        private TcpClient activeClient;
        private volatile bool running;
        private volatile bool connected;
        private bool disposed;
        private string lastDiagnostic;
        private int queuedLineCount;
        private long queuedUtf8Bytes;

        public SessionStreamClient(
            string host,
            int port,
            long afterSequence = 0,
            int maxQueuedLines = 1024,
            long maxQueuedUtf8Bytes = 16L * 1024L * 1024L)
        {
            if (string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("A stream host must be provided.", nameof(host));
            if (port <= 0 || port > 65535)
                throw new ArgumentOutOfRangeException(nameof(port));
            if (afterSequence < 0)
                throw new ArgumentOutOfRangeException(nameof(afterSequence));
            if (maxQueuedLines <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxQueuedLines));
            if (maxQueuedUtf8Bytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxQueuedUtf8Bytes));
            this.host = host;
            this.port = port;
            this.afterSequence = afterSequence;
            this.maxQueuedLines = maxQueuedLines;
            this.maxQueuedUtf8Bytes = maxQueuedUtf8Bytes;
        }

        public bool Connected => connected;
        public int QueuedLineCount => Volatile.Read(ref queuedLineCount);

        public void Start()
        {
            lock (lifecycleLock)
            {
                if (disposed)
                    throw new ObjectDisposedException(nameof(SessionStreamClient));
                if (running)
                    return;
                if (worker != null && worker.IsAlive)
                    throw new InvalidOperationException("The previous stream worker is still stopping.");
                running = true;
                worker = new Thread(Run)
                {
                    IsBackground = true,
                    Name = "SirRobin observability stream"
                };
                worker.Start();
            }
        }

        public void Stop()
        {
            Thread thread;
            lock (lifecycleLock)
            {
                if (!running && worker == null)
                    return;
                running = false;
                connected = false;
                CloseActiveClient();
                if (!disposed)
                    retrySignal.Set();
                thread = worker;
            }

            if (thread != null && thread != Thread.CurrentThread)
                thread.Join(1000);
            lock (lifecycleLock)
            {
                if (worker == thread && (thread == null || !thread.IsAlive))
                    worker = null;
            }
        }

        public bool TryDequeue(out string line)
        {
            if (!lines.TryDequeue(out var queued))
            {
                line = null;
                return false;
            }
            Interlocked.Decrement(ref queuedLineCount);
            Interlocked.Add(ref queuedUtf8Bytes, -queued.Utf8Bytes);
            line = queued.Value;
            return true;
        }

        public bool TryDequeueDiagnostic(out string diagnostic)
        {
            return diagnostics.TryDequeue(out diagnostic);
        }

        public void AdvanceAfterSequence(long acceptedSequence)
        {
            if (acceptedSequence < 0)
                throw new ArgumentOutOfRangeException(nameof(acceptedSequence));
            while (true)
            {
                var current = Interlocked.Read(ref afterSequence);
                if (acceptedSequence <= current)
                    return;
                if (Interlocked.CompareExchange(ref afterSequence, acceptedSequence, current) == current)
                    return;
            }
        }

        public int DrainInto(ObservabilitySession session)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));
            var drained = 0;
            while (TryDequeue(out var line))
            {
                session.AcceptLine(line);
                AdvanceAfterSequence(session.LastAcceptedSequence);
                drained++;
            }
            return drained;
        }

        public void Dispose()
        {
            Stop();
            lock (lifecycleLock)
            {
                if (disposed)
                    return;
                disposed = true;
                retrySignal.Dispose();
            }
        }

        private void Run()
        {
            while (running)
            {
                try
                {
                    using (var client = new TcpClient())
                    {
                        lock (lifecycleLock)
                            activeClient = client;
                        client.Connect(host, port);
                        if (!running)
                            break;
                        connected = true;
                        using (var stream = client.GetStream())
                        {
                            var resumeSequence = Interlocked.Read(ref afterSequence);
                            var request = Encoding.UTF8.GetBytes(
                                "{\"after_sequence\":" + resumeSequence.ToString(CultureInfo.InvariantCulture) + "}\n");
                            stream.Write(request, 0, request.Length);
                            stream.Flush();
                            ReadCompleteLines(stream);
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException || exception is SocketException ||
                    exception is ObjectDisposedException || exception is DecoderFallbackException)
                {
                    if (running)
                        ReportDiagnostic("Observability stream unavailable: " + exception.Message);
                }
                finally
                {
                    connected = false;
                    lock (lifecycleLock)
                        activeClient = null;
                }

                if (running)
                    retrySignal.WaitOne(500);
            }
        }

        private void ReadCompleteLines(Stream stream)
        {
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 4096, true))
            {
                var line = new StringBuilder();
                long lineUtf8Bytes = 0;
                while (running)
                {
                    var value = reader.Read();
                    if (value < 0)
                        return;
                    if (value != '\n')
                    {
                        var character = (char)value;
                        lineUtf8Bytes += Utf8BytesFor(character);
                        if (lineUtf8Bytes + 1L > maxQueuedUtf8Bytes)
                            throw new IOException(
                                "Observability line exceeded the input retention boundary; reconnecting for durable replay.");
                        line.Append(character);
                        continue;
                    }

                    if (line.Length > 0 && line[line.Length - 1] == '\r')
                        line.Length--;
                    EnqueueCompleteLine(line.ToString());
                    lastDiagnostic = null;
                    line.Clear();
                    lineUtf8Bytes = 0;
                }
            }
        }

        private static int Utf8BytesFor(char value)
        {
            if (value <= 0x7f)
                return 1;
            if (value <= 0x7ff)
                return 2;
            if (char.IsHighSurrogate(value))
                return 0;
            if (char.IsLowSurrogate(value))
                return 4;
            return 3;
        }

        private void ReportDiagnostic(string diagnostic)
        {
            if (string.Equals(lastDiagnostic, diagnostic, StringComparison.Ordinal))
                return;
            lastDiagnostic = diagnostic;
            diagnostics.Enqueue(diagnostic);
        }

        private void EnqueueCompleteLine(string line)
        {
            var utf8Bytes = Encoding.UTF8.GetByteCount(line) + 1L;
            var lineCount = Interlocked.Increment(ref queuedLineCount);
            var byteCount = Interlocked.Add(ref queuedUtf8Bytes, utf8Bytes);
            if (lineCount > maxQueuedLines || byteCount > maxQueuedUtf8Bytes)
            {
                Interlocked.Decrement(ref queuedLineCount);
                Interlocked.Add(ref queuedUtf8Bytes, -utf8Bytes);
                throw new IOException(
                    "Observability input buffer reached its retention boundary; reconnecting for durable replay.");
            }
            lines.Enqueue(new QueuedLine(line, utf8Bytes));
        }

        private void CloseActiveClient()
        {
            try
            {
                activeClient?.Close();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private readonly struct QueuedLine
        {
            internal QueuedLine(string value, long utf8Bytes)
            {
                Value = value;
                Utf8Bytes = utf8Bytes;
            }

            internal string Value { get; }
            internal long Utf8Bytes { get; }
        }
    }
}
