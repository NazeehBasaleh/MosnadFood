using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class DailySessionSettlementApiClient(IApiClient apiClient) : IDailySessionSettlementApiClient
{
    public Task<ApiResult<DailySessionExportPreviewDto>> GetExportPreviewAsync(
        int dailySessionId,
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<DailySessionExportPreviewDto>(
            $"daily-sessions/{dailySessionId}/export/preview",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<BinaryFileResponse>> ExportSessionPdfAsync(
        int dailySessionId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return apiClient.PostBinaryAsync(
            $"daily-sessions/{dailySessionId}/export",
            request,
            expectedContentType: "application/pdf",
            defaultFileName: $"mosnad-food-restaurant-order-{dailySessionId}.pdf",
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<BinaryFileResponse>> DownloadExportedPdfAsync(
        int dailySessionId,
        CancellationToken cancellationToken = default) =>
        apiClient.GetBinaryAsync(
            $"daily-sessions/{dailySessionId}/export/pdf",
            expectedContentType: "application/pdf",
            defaultFileName: $"mosnad-food-restaurant-order-{dailySessionId}.pdf",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<DailySessionDetailDto>> CompleteSessionAsync(
        int dailySessionId,
        CompleteDailySessionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return apiClient.PostAsync<CompleteDailySessionRequestDto, DailySessionDetailDto>(
            $"daily-sessions/{dailySessionId}/complete",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }
}
