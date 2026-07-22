using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace SirRobin.Viewer
{
    // Read-only loader. Editor/standalone read StreamingAssets directly from disk.
    //
    // Two shapes are supported:
    //   * a complete recording  (run3d.json)   -> LoadFromStreamingAssets / LoadFromPath
    //   * a growing live feed    (stream.jsonl) -> LoadHeaderFromStreamingAssets + ParseFrame,
    //     where line 1 is the "sirrobin-run3d/2" header object and every later line is one frame.
    public static class RunLoader
    {
        public const string DefaultFileName = "run3d.json";
        public const string DefaultStreamFileName = "stream.jsonl";

        public static Run3D LoadFromStreamingAssets(string fileName = DefaultFileName)
        {
            return LoadFromPath(Path.Combine(Application.streamingAssetsPath, fileName));
        }

        public static Run3D LoadFromPath(string path)
        {
            if (!File.Exists(path))
            {
                Debug.LogError($"[SirRobin] run file not found: {path}");
                return null;
            }
            var run = JsonConvert.DeserializeObject<Run3D>(File.ReadAllText(path));
            if (run == null || run.Frames == null || run.Frames.Count == 0)
            {
                Debug.LogError($"[SirRobin] run file parsed but empty: {path}");
                return null;
            }
            return run;
        }

        // ---- live streaming (stream.jsonl) ----

        // Read only the header (first complete line) of a growing JSONL feed. Returns a Run3D
        // carrying the header scalars and an EMPTY Frames list (the tailer appends into it), or
        // null if the feed doesn't exist yet or hasn't flushed a complete first line.
        public static Run3D LoadHeaderFromStreamingAssets(string fileName = DefaultStreamFileName)
        {
            return LoadHeaderFromPath(Path.Combine(Application.streamingAssetsPath, fileName));
        }

        public static Run3D LoadHeaderFromPath(string path)
        {
            string line = ReadFirstCompleteLine(path);
            if (string.IsNullOrWhiteSpace(line)) return null;
            Run3D run;
            try { run = JsonConvert.DeserializeObject<Run3D>(line); }
            catch (JsonException ex)
            {
                Debug.LogWarning($"[SirRobin] stream header parse failed: {ex.Message}");
                return null;
            }
            if (run == null) return null;
            run.Frames = new List<Frame3D>();   // header carries no frames; the tailer fills this in
            return run;
        }

        // Parse a header LINE (the "sirrobin-run3d/2" object) directly into a Run3D carrying the
        // header scalars and an empty Frames list. Used by the socket read-client, which receives the
        // header as the first line of each connection.
        public static Run3D ParseHeader(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            Run3D run;
            try { run = JsonConvert.DeserializeObject<Run3D>(line); }
            catch (JsonException ex)
            {
                Debug.LogWarning($"[SirRobin] stream header parse failed: {ex.Message}");
                return null;
            }
            if (run == null) return null;
            run.Frames = new List<Frame3D>();
            return run;
        }

        // Parse one JSONL frame line into a Frame3D; null on a blank line or malformed JSON.
        public static Frame3D ParseFrame(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            try { return JsonConvert.DeserializeObject<Frame3D>(line); }
            catch (JsonException ex)
            {
                Debug.LogWarning($"[SirRobin] stream frame parse failed: {ex.Message}");
                return null;
            }
        }

        // Byte offset just past the first newline-terminated line (the header, including its '\n'),
        // or -1 if no complete first line exists yet. Used to seed the frame tailer past the header.
        public static long HeaderByteLength(string path)
        {
            if (!File.Exists(path)) return -1;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long pos = 0;
                    int b;
                    while ((b = fs.ReadByte()) != -1)
                    {
                        pos++;
                        if (b == '\n') return pos;   // offset just past the header's newline
                    }
                    return -1;   // first line not terminated yet
                }
            }
            catch (IOException) { return -1; }
        }

        // First newline-terminated line of the feed (without the trailing CR/LF), or null if the
        // file is missing or the first line hasn't been flushed with a newline yet. Opened shared
        // ReadWrite so it never collides with the Python writer.
        static string ReadFirstCompleteLine(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var sb = new StringBuilder();
                    int b;
                    while ((b = fs.ReadByte()) != -1)
                    {
                        if (b == '\n')
                        {
                            // decode collected bytes as UTF-8, strip a trailing CR
                            string s = sb.ToString();
                            return s.EndsWith("\r") ? s.Substring(0, s.Length - 1) : s;
                        }
                        sb.Append((char)b);
                    }
                    return null;   // no complete first line yet
                }
            }
            catch (IOException) { return null; }
        }
    }
}
