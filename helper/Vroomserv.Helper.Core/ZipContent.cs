using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;

namespace Vroomserv.Helper.Core;

/// <summary>
/// A request body that writes a zip straight onto the connection, so it is never on disk or whole in memory.
/// </summary>
public sealed class ZipContent : HttpContent
{
    private readonly IReadOnlyList<ZipSource> _files;
    private readonly Action<long>? _sent;

    /// <summary>Why writing the zip stopped, if a file could not be read.</summary>
    public Exception? Failure { get; private set; }

    public ZipContent(IReadOnlyList<ZipSource> files, Action<long>? sent = null)
    {
        _files = files;
        _sent = sent;
        Headers.ContentType = new MediaTypeHeaderValue("application/zip");
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false; // sent in chunks
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancel)
    {
        // Deliberately no "using" around the zip or its entries: closing them after a failure would write
        // the end of the zip, and a broken download would look complete.
        var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var buffer = new byte[128 * 1024];
        foreach (var file in _files)
        {
            try
            {
                await using var source = ContentFiles.OpenRead(file.FilePath);
                var entry = zip.CreateEntry(file.EntryName, CompressionLevel.NoCompression);
                var modified = File.GetLastWriteTime(source.SafeFileHandle);
                if (modified.Year is >= 1980 and <= 2107) entry.LastWriteTime = modified;
                var target = entry.Open();
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    _sent?.Invoke(read);
                }
                target.Dispose();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Failure = e;
                throw;
            }
        }
        zip.Dispose(); // writes the list of files at the end
    }
}
