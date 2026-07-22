using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SirRobin.Viewer.Observability
{
    public static class SessionFileReader
    {
        public static IEnumerable<string> ReadLines(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("A session path must be provided.", nameof(path));

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
            {
                var line = new StringBuilder();
                while (true)
                {
                    var value = reader.Read();
                    if (value < 0)
                        yield break;
                    if (value != '\n')
                    {
                        line.Append((char)value);
                        continue;
                    }

                    if (line.Length > 0 && line[line.Length - 1] == '\r')
                        line.Length--;
                    yield return line.ToString();
                    line.Clear();
                }
            }
        }
    }
}
