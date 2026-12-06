using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;

namespace MasnadFood.Api.Features.DailySessions;

public interface IDailySessionsService
{
    Task<CurrentDailySessionDto> GetCurrentAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<PagedResponseDto<DailySessionSummaryDto>> GetPagedAsync(
        DailySessionsQueryDto query,
        CancellationToken cancellationToken);

    Task<DailySessionDetailDto> GetByIdAsync(
        int dailySessionId,
        CancellationToken cancellationToken);
}
