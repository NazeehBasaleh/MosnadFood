using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MasnadFood.Core.Constants;

namespace MasnadFood.Api.Infrastructure.Media;

public sealed partial class LocalDiskImageStorageService : IImageStorageService
{
    private static readonly HashSet<string> AllowedFolders = new(StringComparer.Ordinal)
    {
        ImageUploadDefaults.CategoriesFolder,
        ImageUploadDefaults.ItemsFolder
    };

    private readonly string _canonicalRootWithSeparator;
    private readonly ILogger<LocalDiskImageStorageService> _logger;

    public LocalDiskImageStorageService(
        IOptions<ImageStorageOptions> optionsAccessor,
        IHostEnvironment hostEnvironment,
        ILogger<LocalDiskImageStorageService> logger)
    {
        _logger = logger;
        var configuredRoot = optionsAccessor.Value.RootPath.Trim();
        var combinedRoot = Path.IsPathRooted(configuredRoot)
            ? configuredRoot
            : Path.Combine(hostEnvironment.ContentRootPath, configuredRoot);

        var canonical = Path.GetFullPath(combinedRoot);
        _canonicalRootWithSeparator = canonical.EndsWith(Path.DirectorySeparatorChar)
            ? canonical
            : canonical + Path.DirectorySeparatorChar;
    }

    public async Task<string> SaveAsync(
        string folder,
        ReadOnlyMemory<byte> content,
        string fileExtension,
        CancellationToken cancellationToken)
    {
        if (!AllowedFolders.Contains(folder))
        {
            throw new ArgumentException("Invalid storage folder.", nameof(folder));
        }

        if (!string.Equals(fileExtension, ".webp", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only .webp optimized output files may be stored.", nameof(fileExtension));
        }

        var folderPath = ResolveContainedPath(folder);
        Directory.CreateDirectory(folderPath);

        var fileName = $"{Guid.NewGuid():N}.webp";
        var relativePath = $"{folder}/{fileName}";
        var targetPath = ResolveContainedPath(relativePath);
        var tempPath = ResolveContainedPath($"{folder}/.{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await fs.WriteAsync(content, cancellationToken);
                await fs.FlushAsync(cancellationToken);
            }

            File.Move(tempPath, targetPath, overwrite: false);
            return relativePath;
        }
        catch
        {
            TryDeleteFileQuietly(tempPath);
            throw;
        }
    }

    public Task<Stream?> TryOpenReadAsync(string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsSafeRelativeImagePath(relativePath))
        {
            return Task.FromResult<Stream?>(null);
        }

        var fullPath = ResolveContainedPath(relativePath);
        if (!File.Exists(fullPath))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteIfExistsAsync(string? relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(relativePath) || !IsSafeRelativeImagePath(relativePath))
        {
            return Task.CompletedTask;
        }

        var fullPath = ResolveContainedPath(relativePath);
        TryDeleteFileQuietly(fullPath);
        return Task.CompletedTask;
    }

    public static bool IsSafeRelativeImagePath(string? relativePath) =>
        !string.IsNullOrWhiteSpace(relativePath) && SafeRelativePathRegex().IsMatch(relativePath);

    private string ResolveContainedPath(string relativeSegment)
    {
        var osRelative = relativeSegment.Replace('/', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(_canonicalRootWithSeparator, osRelative));
        if (!fullPath.StartsWith(_canonicalRootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Resolved storage path escapes the configured storage root.");
        }

        return fullPath;
    }

    private void TryDeleteFileQuietly(string fullPath)
    {
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to delete obsolete image file at {Path}", Path.GetFileName(fullPath));
        }
    }

    [GeneratedRegex(@"^(categories|items)/[0-9a-f]{32}\.webp$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRelativePathRegex();
}
