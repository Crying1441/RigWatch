using System.Text;

namespace RigWatch.Core.Sessions;

/// <summary>Reads lines appended to a log another program is writing, without locking it.</summary>
internal sealed class LogTail
{
    private const int MaxChunk = 4 * 1024 * 1024;
    private readonly StringBuilder _partial = new();
    private long _position;

    /// <param name="fromStart">False skips what is already in the file.</param>
    public LogTail(string path, bool fromStart)
    {
        Path = path;
        _position = fromStart ? 0 : Length(path);
    }

    public string Path { get; }

    /// <summary>Complete lines written since the last call. Empty when the file can't be read right now.</summary>
    public List<string> ReadNew()
    {
        var lines = new List<string>();
        try
        {
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < _position)
            {
                // The program started its log over.
                _position = 0;
                _partial.Clear();
            }
            if (stream.Length - _position > MaxChunk)
            {
                _position = stream.Length - MaxChunk;
                _partial.Clear();
            }
            stream.Position = _position;
            var buffer = new byte[stream.Length - _position];
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            _position += read;
            // Only ASCII parts of a line are ever used, so a character split between two reads does no harm.
            foreach (var c in Encoding.UTF8.GetString(buffer, 0, read))
            {
                if (c != '\n')
                {
                    _partial.Append(c);
                    continue;
                }
                lines.Add(_partial.ToString().TrimEnd('\r'));
                _partial.Clear();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Rotated or gone; the next poll looks again.
        }
        return lines;
    }

    private static long Length(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (IOException) { return 0; }
    }
}
