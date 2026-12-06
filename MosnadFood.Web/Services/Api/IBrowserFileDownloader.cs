using Microsoft.JSInterop;

namespace MosnadFood.Web.Services.Api;

/// <summary>
/// Streams server-retrieved binary payloads directly to the browser download prompt
/// without exposing API URLs or credentials to client script.
/// </summary>
public interface IBrowserFileDownloader
{
    Task DownloadAsync(BinaryFileResponse file, CancellationToken cancellationToken = default);
}

public sealed class JsBrowserFileDownloader(IJSRuntime jsRuntime) : IBrowserFileDownloader
{
    public async Task DownloadAsync(BinaryFileResponse file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);

        await using var stream = new MemoryStream(file.Content, writable: false);
        using var streamReference = new DotNetStreamReference(stream);

        await jsRuntime.InvokeVoidAsync(
            "mosnadFiles.downloadFromStream",
            cancellationToken,
            file.FileName,
            file.ContentType,
            streamReference);
    }
}
