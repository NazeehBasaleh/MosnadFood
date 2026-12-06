using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public sealed record RestaurantPdfDownloadResult(
    byte[] Content,
    string FileName);

public interface IDailySessionExportService
{
    Task<DailySessionExportPreviewDto> GetExportPreviewAsync(
        int dailySessionId,
        CancellationToken cancellationToken);

    Task<RestaurantPdfDownloadResult> ExportSessionAsync(
        Guid actorAdminId,
        int dailySessionId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken);

    Task<RestaurantPdfDownloadResult> DownloadExportedPdfAsync(
        int dailySessionId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Implements read-only restaurant export previews, two-phase transactionally safe restaurant PDF export
/// (short TX capture -> out-of-transaction PDF rendering -> short TX revalidation + fingerprint verification),
/// and reproducible historical PDF downloads without live menu lookups or state mutations.
/// </summary>
public sealed class DailySessionExportService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IRestaurantOrderPdfRenderer pdfRenderer,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IDailySessionExportService
{
    public async Task<DailySessionExportPreviewDto> GetExportPreviewAsync(
        int dailySessionId,
        CancellationToken cancellationToken)
    {
        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.Id == dailySessionId)
            .Select(s => new
            {
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.ClosingTime
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

        var eval = await SessionTransactionFinancialEvaluator.EvaluateAsync(
            dbContext,
            session.Id,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            cancellationToken);

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var orderingWindowEnded = IsOrderingWindowEnded(companyNow, session.BusinessDate, session.ClosingTime);

        var (canExport, blockedReason) = EvaluatePreviewEligibility(
            session.Status,
            orderingWindowEnded,
            eval.PendingApprovalOrdersCount,
            eval.ConfirmedOrdersCount);

        return new DailySessionExportPreviewDto(
            DailySessionId: session.Id,
            BusinessDate: session.BusinessDate,
            Status: session.Status,
            RestaurantName: session.RestaurantName,
            ConfirmedOrdersCount: eval.ConfirmedOrdersCount,
            PendingApprovalsCount: eval.PendingApprovalOrdersCount,
            TotalMealCost: eval.TotalMealCost,
            CanExport: canExport,
            ExportBlockedReason: blockedReason,
            CurrencyCode: SystemDefaults.CurrencyCode,
            AggregatedItems: eval.Aggregation.Items);
    }

    public async Task<RestaurantPdfDownloadResult> ExportSessionAsync(
        Guid actorAdminId,
        int dailySessionId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var expectedRowVersion = Convert.FromBase64String(request.RowVersion);

        DateOnly sessionBusinessDate;
        string capturedFingerprint;
        RestaurantOrderPdfModel pdfModel;

        // ------------------------------------------------------------------
        // Phase A: Short DB transaction (capture & validate authoritative snapshot)
        // ------------------------------------------------------------------
        await using (var txA = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            await AppLockHelper.AcquireSharedTransactionLockAsync(
                dbContext,
                AppLockResources.UserSecurity(actorAdminId),
                cancellationToken);

            await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

            var businessDateLookup = await dbContext.DailySessions
                .AsNoTracking()
                .Where(s => s.Id == dailySessionId)
                .Select(s => (DateOnly?)s.BusinessDate)
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

            sessionBusinessDate = businessDateLookup;

            await AppLockHelper.AcquireExclusiveTransactionLockAsync(
                dbContext,
                AppLockResources.DailySession(sessionBusinessDate),
                cancellationToken);

            var session = await dbContext.DailySessions
                .AsNoTracking()
                .Where(s => s.Id == dailySessionId)
                .Select(s => new
                {
                    s.Id,
                    s.BusinessDate,
                    s.Status,
                    s.RestaurantName,
                    s.BasicBudget,
                    s.AllowedBudgetExcess,
                    s.ClosingTime,
                    s.RowVersion
                })
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

            var eval = await ValidateAndEvaluateForExportAsync(
                session.Id,
                session.BusinessDate,
                session.Status,
                session.BasicBudget,
                session.AllowedBudgetExcess,
                session.ClosingTime,
                session.RowVersion,
                expectedRowVersion,
                cancellationToken);

            capturedFingerprint = RestaurantOrderAggregator.ComputeExportFingerprint(
                session.Id,
                session.BusinessDate,
                session.RestaurantName,
                eval.ConfirmedFingerprints,
                eval.Aggregation);

            var companyName = await ResolveCompanyNameAsync(cancellationToken);

            pdfModel = new RestaurantOrderPdfModel(
                CompanyName: companyName,
                RestaurantName: session.RestaurantName,
                BusinessDate: session.BusinessDate,
                DailySessionId: session.Id,
                ExportReference: BuildExportReference(session.BusinessDate, session.Id),
                ConfirmedOrdersCount: eval.ConfirmedOrdersCount,
                AggregatedItems: eval.Aggregation.Items,
                TotalMealCost: eval.TotalMealCost,
                CurrencyCode: SystemDefaults.CurrencyCode);

            await txA.CommitAsync(cancellationToken);
        }

        // ------------------------------------------------------------------
        // Phase B: Render PDF strictly outside any SQL transaction or lock
        // ------------------------------------------------------------------
        var pdfBytes = pdfRenderer.Render(pdfModel, cancellationToken);

        // ------------------------------------------------------------------
        // Phase C: New short DB transaction (revalidate actor + snapshot + commit)
        // ------------------------------------------------------------------
        await using var txC = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.DailySession(sessionBusinessDate),
            cancellationToken);

        var trackedSession = await dbContext.DailySessions
            .SingleOrDefaultAsync(s => s.Id == dailySessionId, cancellationToken)
            ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

        var liveEval = await ValidateAndEvaluateForExportAsync(
            trackedSession.Id,
            trackedSession.BusinessDate,
            trackedSession.Status,
            trackedSession.BasicBudget,
            trackedSession.AllowedBudgetExcess,
            trackedSession.ClosingTime,
            trackedSession.RowVersion,
            expectedRowVersion,
            cancellationToken);

        var liveFingerprint = RestaurantOrderAggregator.ComputeExportFingerprint(
            trackedSession.Id,
            trackedSession.BusinessDate,
            trackedSession.RestaurantName,
            liveEval.ConfirmedFingerprints,
            liveEval.Aggregation);

        if (!string.Equals(capturedFingerprint, liveFingerprint, StringComparison.Ordinal))
        {
            throw new ConflictException(
                ApiErrorCodes.ExportSnapshotChanged,
                "Export-relevant order data changed while generating the restaurant PDF. Please retry export.");
        }

        var commitNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        trackedSession.Status = DailySessionStatus.Exported;
        trackedSession.ExportedAtUtc = commitNow.UtcNow;
        trackedSession.ExportedByUserId = actorAdminId;
        trackedSession.UpdatedAtUtc = commitNow.UtcNow;

        auditWriter.StageUserEvent(
            actorAdminId,
            "DailySessionExported",
            nameof(DailySession),
            trackedSession.Id.ToString(),
            newValues: new
            {
                dailySessionId = trackedSession.Id,
                businessDate = trackedSession.BusinessDate,
                exportedByUserId = actorAdminId,
                exportedAtUtc = commitNow.UtcNow,
                confirmedOrdersCount = liveEval.ConfirmedOrdersCount,
                aggregatedItems = liveEval.Aggregation.Items.Select(i => new
                {
                    foodItemId = i.FoodItemId,
                    foodItemNameSnapshot = i.FoodItemNameSnapshot,
                    unitSnapshot = i.UnitSnapshot,
                    unitPriceSnapshot = i.UnitPriceSnapshot,
                    totalQuantity = i.TotalQuantity,
                    lineTotal = i.LineTotal
                }),
                totalMealCost = liveEval.TotalMealCost,
                exportFingerprint = liveFingerprint
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await txC.CommitAsync(cancellationToken);

        return new RestaurantPdfDownloadResult(
            Content: pdfBytes,
            FileName: BuildPdfFileName(trackedSession.BusinessDate));
    }

    public async Task<RestaurantPdfDownloadResult> DownloadExportedPdfAsync(
        int dailySessionId,
        CancellationToken cancellationToken)
    {
        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.Id == dailySessionId)
            .Select(s => new
            {
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.ExportedAtUtc,
                s.ExportedByUserId
            })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

        if (session.Status is not (DailySessionStatus.Exported or DailySessionStatus.Completed)
            || !session.ExportedAtUtc.HasValue
            || !session.ExportedByUserId.HasValue)
        {
            throw new ConflictException(
                ApiErrorCodes.HistoricalExportUnavailable,
                $"Session '{dailySessionId}' does not have an exported restaurant order document.");
        }

        var eval = await SessionTransactionFinancialEvaluator.EvaluateAsync(
            dbContext,
            session.Id,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            cancellationToken);

        if (eval.ConfirmedOrdersCount == 0 || eval.Aggregation.Items.Count == 0)
        {
            throw new ConflictException(
                ApiErrorCodes.HistoricalExportUnavailable,
                $"Session '{dailySessionId}' has no confirmed historical restaurant order items to export.");
        }

        var companyName = await ResolveCompanyNameAsync(cancellationToken);

        var model = new RestaurantOrderPdfModel(
            CompanyName: companyName,
            RestaurantName: session.RestaurantName,
            BusinessDate: session.BusinessDate,
            DailySessionId: session.Id,
            ExportReference: BuildExportReference(session.BusinessDate, session.Id),
            ConfirmedOrdersCount: eval.ConfirmedOrdersCount,
            AggregatedItems: eval.Aggregation.Items,
            TotalMealCost: eval.TotalMealCost,
            CurrencyCode: SystemDefaults.CurrencyCode);

        var bytes = pdfRenderer.Render(model, cancellationToken);
        return new RestaurantPdfDownloadResult(
            Content: bytes,
            FileName: BuildPdfFileName(session.BusinessDate));
    }

    private async Task<SingleSessionEvaluationResult> ValidateAndEvaluateForExportAsync(
        int sessionId,
        DateOnly businessDate,
        DailySessionStatus status,
        decimal basicBudget,
        decimal allowedBudgetExcess,
        TimeOnly closingTime,
        byte[] currentRowVersion,
        byte[] expectedRowVersion,
        CancellationToken cancellationToken)
    {
        if (status != DailySessionStatus.Closed)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Session '{sessionId}' cannot be exported when status is '{status}'. Only Closed sessions after cutoff can be exported.");
        }

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        if (!IsOrderingWindowEnded(companyNow, businessDate, closingTime))
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Session '{sessionId}' cannot be exported before the ordering cutoff time ({closingTime:HH\\:mm\\:ss}).");
        }

        if (!currentRowVersion.SequenceEqual(expectedRowVersion))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The daily session was modified concurrently. Please reload and retry.");
        }

        var eval = await SessionTransactionFinancialEvaluator.EvaluateAsync(
            dbContext,
            sessionId,
            basicBudget,
            allowedBudgetExcess,
            cancellationToken);

        if (eval.PendingApprovalOrdersCount > 0)
        {
            throw new ConflictException(
                ApiErrorCodes.SessionExportBlockedPendingApprovals,
                $"Cannot export session '{sessionId}' while {eval.PendingApprovalOrdersCount} pending excess approval(s) remain unresolved.");
        }

        if (eval.ConfirmedOrdersCount == 0 || eval.Aggregation.Items.Count == 0)
        {
            throw new ConflictException(
                ApiErrorCodes.ExportNoConfirmedOrders,
                $"Session '{sessionId}' contains zero confirmed orders. Complete it using ZeroOrder completion mode instead.");
        }

        return eval;
    }

    private async Task<string> ResolveCompanyNameAsync(CancellationToken cancellationToken)
    {
        var configured = await dbContext.SystemSettings
            .AsNoTracking()
            .Where(s => s.Id == SystemDefaults.SystemSettingId)
            .Select(s => s.CompanyName)
            .SingleOrDefaultAsync(cancellationToken);

        return string.IsNullOrWhiteSpace(configured)
            ? SystemDefaults.CompanyName
            : configured.Trim();
    }

    private static (bool CanExport, string? BlockedReason) EvaluatePreviewEligibility(
        DailySessionStatus status,
        bool orderingWindowEnded,
        int pendingApprovalsCount,
        int confirmedOrdersCount)
    {
        if (status is DailySessionStatus.Exported or DailySessionStatus.Completed)
        {
            return (false, $"Session is already '{status}'.");
        }

        if (status == DailySessionStatus.Scheduled)
        {
            return (false, "Daily session has not opened yet.");
        }

        if (status == DailySessionStatus.Open || !orderingWindowEnded)
        {
            return (false, "Ordering window has not closed yet.");
        }

        if (pendingApprovalsCount > 0)
        {
            return (false, $"{pendingApprovalsCount} pending excess order approval(s) must be resolved before exporting.");
        }

        if (confirmedOrdersCount == 0)
        {
            return (false, "No confirmed orders are available for restaurant export; use ZeroOrder completion.");
        }

        return (true, null);
    }

    private static bool IsOrderingWindowEnded(
        (DateOnly BusinessDate, TimeOnly LocalTime, DateTimeOffset LocalNow, DateTime UtcNow) companyNow,
        DateOnly sessionBusinessDate,
        TimeOnly closingTime) =>
        companyNow.BusinessDate > sessionBusinessDate
        || (companyNow.BusinessDate == sessionBusinessDate && companyNow.LocalTime >= closingTime);

    private static string BuildExportReference(DateOnly businessDate, int dailySessionId) =>
        $"MF-{businessDate:yyyyMMdd}-{dailySessionId:D4}";

    private static string BuildPdfFileName(DateOnly businessDate) =>
        $"mosnad-food-restaurant-order-{businessDate:yyyy-MM-dd}.pdf";
}

