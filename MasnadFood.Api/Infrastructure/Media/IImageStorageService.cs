namespace MasnadFood.Api.Infrastructure.Media;

/// <summary>
/// Persistent, path-traversal-safe storage abstraction for processed menu images.
/// </summary>
public interface IImageStorageService
{
    Task<string> SaveAsync(
        string folder,
        ReadOnlyMemory<byte> content,
        string fileExtension,
        CancellationToken cancellationToken);

    Task<Stream?> TryOpenReadAsync(
        string relativePath,
        CancellationToken cancellationToken);

    Task DeleteIfExistsAsync(
        string? relativePath,
        CancellationToken cancellationToken);
}
