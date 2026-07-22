using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace SirRobin.Viewer
{
    // Background TCP read-client for the headless Python `serve` socket. It connects to host:port,
    // reads newline-delimited JSON (the "sirrobin-run3d/2" header, then one frame per line) on a
    // worker thread, and hands whole lines to the main thread through a lock-free queue. The sim is
    // the server and never knows we exist; we only consume frames. It auto-reconnects while running,
    // so starting the viewer before the sim (or restarting the sim) just works.
    public sealed class StreamClient
    {
        readonly string _host;
        readonly int _port;
        readonly ConcurrentQueue<string> _lines = new ConcurrentQueue<string>();
        Thread _thread;
        TcpClient _socket;
        volatile bool _running;
        volatile bool _connected;

        public StreamClient(string host, int port) { _host = host; _port = port; }

        public bool Connected => _connected;

        // Hand off one received line to the caller (main thread). False when the queue is empty.
        public bool TryDequeue(out string line) => _lines.TryDequeue(out line);

        public void Start()
        {
            if (_thread != null) return;
            _running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "SirRobinStreamClient" };
            _thread.Start();
        }

        public void Stop()
        {
            _running = false;
            try { _socket?.Close(); } catch { }   // unblock a ReadLine() parked on the socket
            _socket = null;
            _thread = null;
        }

        void Run()
        {
            while (_running)
            {
                try
                {
                    using (var socket = new TcpClient())
                    {
                        _socket = socket;
                        socket.Connect(_host, _port);   // throws if the server isn't up yet
                        socket.NoDelay = true;
                        _connected = true;
                        using (var stream = socket.GetStream())
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            string line;
                            while (_running && (line = reader.ReadLine()) != null)
                                _lines.Enqueue(line);
                        }
                    }
                }
                catch (Exception)
                {
                    // server not up yet / connection reset / closed on Stop() -> fall through to retry
                }
                finally
                {
                    _connected = false;
                    _socket = null;
                }
                if (_running) Thread.Sleep(500);   // brief backoff before reconnecting
            }
        }
    }
}
