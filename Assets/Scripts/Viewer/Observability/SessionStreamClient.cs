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
        private readonly ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> diagnostics = new ConcurrentQueue<string>();
        private readonly AutoResetEvent retrySignal = new AutoResetEvent(false);
        private readonly object lifecycleLock = new object();
        private Thread worker;
        private TcpClient activeClient;
        private volatile bool running;
        private volatile bool connected;
        private bool disposed;
        private string lastDiagnostic;

        public SessionStreamClient(string host, int port, long afterSequence = 0)
        {
            if (string.IsNullOrWhiteSpace(host))
                throw new ArgumentException("A stream host must be provided.", nameof(host));
            if (port <= 0 || port > 65535)
                throw new ArgumentOutOfRangeException(nameof(port));
            if (afterSequence < 0)
                throw new ArgumentOutOfRangeException(nameof(afterSequence));
            this.host = host;
            this.port = port;
            this.afterSequence = afterSequence;
        }

        public bool Connected => connected;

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
            return lines.TryDequeue(out line);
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
                while (running)
                {
                    var value = reader.Read();
                    if (value < 0)
                        return;
                    if (value != '\n')
                    {
                        line.Append((char)value);
                        continue;
                    }

                    if (line.Length > 0 && line[line.Length - 1] == '\r')
                        line.Length--;
                    lines.Enqueue(line.ToString());
                    lastDiagnostic = null;
                    line.Clear();
                }
            }
        }

        private void ReportDiagnostic(string diagnostic)
        {
            if (string.Equals(lastDiagnostic, diagnostic, StringComparison.Ordinal))
                return;
            lastDiagnostic = diagnostic;
            diagnostics.Enqueue(diagnostic);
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
    }
}
