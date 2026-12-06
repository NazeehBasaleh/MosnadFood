using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client for restaurant export preview, PDF export, reproducible historical PDF download,
/// and atomic daily session completion.
/// </summary>
public interface IDailySessionSettlementApiClient
{
    Task<ApiResult<DailySessionExportPreviewDto>> GetExportPreviewAsync(
        int dailySessionId,
        CancellationToken cancellationToken = default);

    Task<ApiResult<BinaryFileResponse>> ExportSessionPdfAsync(
        int dailySessionId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<BinaryFileResponse>> DownloadExportedPdfAsync(
        int dailySessionId,
        CancellationToken cancellationToken = default);

    Task<ApiResult<DailySessionDetailDto>> CompleteSessionAsync(
        int dailySessionId,
        CompleteDailySessionRequestDto request,
        CancellationToken cancellationToken = default);
}
