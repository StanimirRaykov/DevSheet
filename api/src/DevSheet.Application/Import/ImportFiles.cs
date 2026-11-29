using System.IO.Compression;
using System.Text;

namespace DevSheet.Application.Import;

/// <summary>Why an uploaded file could not be read, in words the person can act on.</summary>
public class ImportFileException(string message) : Exception(message);

/// <summary>
/// Reads the CSV files of an uploaded ZIP into memory, by file name. Nothing is written to disk and archive paths are
/// never used: an entry is known only by its own name ("Positions.csv"), so "../x" or a folder cannot point anywhere.
/// The sizes are checked while reading, not taken from the archive, which can lie about them (a zip bomb).
/// </summary>
public static class ImportFiles
{
    public const long MaxUploadBytes = 10 * 1024 * 1024;
    public const long MaxEntryBytes = 5 * 1024 * 1024;
    public const long MaxTotalBytes = 25 * 1024 * 1024;
    public const int MaxEntries = 500;

    /// <param name="wanted">The file names to read (case-insensitive); all other entries are skipped unread.</param>
    public static Dictionary<string, string> ReadCsvFiles(Stream upload, IReadOnlySet<string> wanted)
    {
        if (upload.CanSeek && upload.Length > MaxUploadBytes)
            throw new ImportFileException($"The file is larger than {MaxUploadBytes / 1024 / 1024} MB. A LinkedIn export is much smaller.");
        ZipArchive zip;
        try { zip = new ZipArchive(upload, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { throw new ImportFileException("This is not a ZIP file. Upload the ZIP that LinkedIn emailed you, without unpacking it."); }

        using (zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new ImportFileException("This ZIP has too many files to be a LinkedIn export.");

            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                var name = entry.Name; // the last part only: never a path
                if (!name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || !wanted.Contains(name) || files.ContainsKey(name)) continue;

                try
                {
                    using var stream = entry.Open();
                    var bytes = ReadCapped(stream, Math.Min(MaxEntryBytes, MaxTotalBytes - total), name);
                    total += bytes.Length;
                    files[name] = new UTF8Encoding(false).GetString(bytes);
                }
                catch (InvalidDataException) { throw new ImportFileException($"{name} in this ZIP is damaged. Download the export again."); }
            }
            return files;
        }
    }

    private static byte[] ReadCapped(Stream stream, long cap, string name)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memory.Length + read > cap) throw new ImportFileException($"{name} is too large once unpacked. A LinkedIn export is much smaller.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }
}
