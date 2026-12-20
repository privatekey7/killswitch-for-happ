using System.Globalization;
using System.Text;

namespace HappKillSwitch;

/// <summary>
/// Log of runs without a console (the SYSTEM task at boot). One previous file is kept.
/// </summary>
public static class LogFile
{
    public const long DefaultMaxBytes = 1_000_000;

    /// <summary>
    /// The installer creates this folder writable only by SYSTEM and Administrators: a file that
    /// SYSTEM appends to must not live where a user could swap it for a link to a system file.
    /// </summary>
    public static readonly string DefaultPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HappKillSwitch", "killswitch.log");

    /// <summary>
    /// Opens <paramref name="path"/> for appending; when it has grown past <paramref name="maxBytes"/>
    /// it becomes <c>.1</c> first. Each line gets a timestamp.
    /// </summary>
    public static TextWriter OpenAppend(string path, long maxBytes = DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(path);
        var info = new FileInfo(path);
        if (info.Exists && info.Length > maxBytes)
        {
            File.Move(path, path + ".1", overwrite: true);
        }

        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
        return new TimestampWriter(new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true });
    }

    private sealed class TimestampWriter(TextWriter inner) : TextWriter
    {
        private bool lineStart = true;

        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value)
        {
            if (lineStart && value != '\r' && value != '\n')
            {
                inner.Write(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ", CultureInfo.InvariantCulture));
            }

            lineStart = value == '\n';
            inner.Write(value);
        }

        public override void Write(string? value)
        {
            foreach (char c in value ?? string.Empty)
            {
                Write(c);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>Writes everything to two writers: the console and the log.</summary>
public sealed class TeeWriter(TextWriter first, TextWriter second) : TextWriter
{
    public override Encoding Encoding => first.Encoding;

    public override void Write(char value)
    {
        first.Write(value);
        second.Write(value);
    }

    public override void Write(string? value)
    {
        first.Write(value);
        second.Write(value);
    }

    public override void Flush()
    {
        first.Flush();
        second.Flush();
    }
}
