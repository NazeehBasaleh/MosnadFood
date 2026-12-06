using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Validation;

namespace MasnadFood.Api.Features.DailySessions;

public sealed record ConfirmedOrderItemAggregationInput(
    int OrderId,
    int OrderRevision,
    int FoodItemId,
    string FoodItemNameSnapshot,
    string UnitSnapshot,
    decimal UnitPriceSnapshot,
    long Quantity);

public sealed record ConfirmedOrderFingerprintInput(
    int OrderId,
    int OrderRevision,
    int? ApprovedApprovalId);

public sealed record RestaurantAggregationResult(
    IReadOnlyList<ExportAggregatedItemDto> Items,
    decimal TotalMealCost);

/// <summary>
/// Deterministic historical restaurant order aggregator and canonical export-snapshot fingerprinter.
/// Groups strictly by complete historical item snapshot identity and never inspects live menu prices.
/// </summary>
public static class RestaurantOrderAggregator
{
    private sealed record HistoricalItemKey(
        int FoodItemId,
        string FoodItemNameSnapshot,
        string UnitSnapshot,
        decimal UnitPriceSnapshot);

    public static RestaurantAggregationResult Aggregate(
        IReadOnlyList<ConfirmedOrderItemAggregationInput> confirmedItems)
    {
        ArgumentNullException.ThrowIfNull(confirmedItems);

        if (confirmedItems.Count == 0)
        {
            return new RestaurantAggregationResult(Array.Empty<ExportAggregatedItemDto>(), 0m);
        }

        var grouped = new Dictionary<HistoricalItemKey, long>();

        for (var i = 0; i < confirmedItems.Count; i++)
        {
            var row = confirmedItems[i];
            if (row.Quantity <= 0)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Confirmed order '{row.OrderId}' contains non-positive quantity '{row.Quantity}'.");
            }

            if (row.UnitPriceSnapshot <= 0m
                || row.UnitPriceSnapshot > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
                || decimal.Round(row.UnitPriceSnapshot, 2, MidpointRounding.ToZero) != row.UnitPriceSnapshot)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Confirmed order '{row.OrderId}' contains invalid historical unit price precision.");
            }

            if (string.IsNullOrWhiteSpace(row.FoodItemNameSnapshot) || string.IsNullOrWhiteSpace(row.UnitSnapshot))
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Confirmed order '{row.OrderId}' contains blank historical food item metadata.");
            }

            var key = new HistoricalItemKey(
                row.FoodItemId,
                row.FoodItemNameSnapshot,
                row.UnitSnapshot,
                row.UnitPriceSnapshot);

            try
            {
                checked
                {
                    grouped[key] = grouped.TryGetValue(key, out var existingQty)
                        ? existingQty + row.Quantity
                        : row.Quantity;
                }
            }
            catch (OverflowException)
            {
                throw new AppValidationException(
                    "Aggregated item quantity exceeds supported 64-bit integer range.",
                    errorCode: ApiErrorCodes.ValidationError);
            }
        }

        var aggregatedLines = new List<ExportAggregatedItemDto>(grouped.Count);
        decimal totalMealCost = 0m;

        foreach (var (key, totalQty) in grouped)
        {
            decimal lineTotal;
            try
            {
                checked
                {
                    lineTotal = key.UnitPriceSnapshot * totalQty;
                    totalMealCost += lineTotal;
                }
            }
            catch (OverflowException)
            {
                throw new AppValidationException(
                    "Aggregated meal total causes arithmetic overflow beyond supported monetary range.",
                    errorCode: ApiErrorCodes.ValidationError);
            }

            if (lineTotal > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
                || totalMealCost > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
                || decimal.Round(lineTotal, 2, MidpointRounding.ToZero) != lineTotal)
            {
                throw new AppValidationException(
                    "Aggregated meal total exceeds supported decimal(18,2) limit.",
                    errorCode: ApiErrorCodes.ValidationError);
            }

            aggregatedLines.Add(new ExportAggregatedItemDto(
                FoodItemId: key.FoodItemId,
                FoodItemNameSnapshot: key.FoodItemNameSnapshot,
                UnitSnapshot: key.UnitSnapshot,
                UnitPriceSnapshot: key.UnitPriceSnapshot,
                TotalQuantity: totalQty,
                LineTotal: lineTotal));
        }

        aggregatedLines.Sort(static (a, b) =>
        {
            var cmp = string.CompareOrdinal(a.FoodItemNameSnapshot, b.FoodItemNameSnapshot);
            if (cmp != 0) return cmp;
            cmp = string.CompareOrdinal(a.UnitSnapshot, b.UnitSnapshot);
            if (cmp != 0) return cmp;
            cmp = a.UnitPriceSnapshot.CompareTo(b.UnitPriceSnapshot);
            if (cmp != 0) return cmp;
            return a.FoodItemId.CompareTo(b.FoodItemId);
        });

        var recomputedSum = 0m;
        foreach (var line in aggregatedLines)
        {
            checked
            {
                recomputedSum += line.LineTotal;
            }
        }

        if (recomputedSum != totalMealCost)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                "Aggregated restaurant line totals failed summation consistency verification.");
        }

        return new RestaurantAggregationResult(aggregatedLines, totalMealCost);
    }

    /// <summary>
    /// Computes an immutable canonical SHA-256 hex digest over all restaurant-relevant export data.
    /// Volatile payment collection/reversal state is intentionally excluded so concurrent cash collection
    /// during PDF rendering does not invalidate restaurant meal preparation content.
    /// </summary>
    public static string ComputeExportFingerprint(
        int dailySessionId,
        DateOnly businessDate,
        string restaurantName,
        IReadOnlyList<ConfirmedOrderFingerprintInput> confirmedOrders,
        RestaurantAggregationResult aggregation)
    {
        ArgumentNullException.ThrowIfNull(confirmedOrders);
        ArgumentNullException.ThrowIfNull(aggregation);

        var sb = new StringBuilder(512);
        sb.Append("S|").Append(dailySessionId.ToString(CultureInfo.InvariantCulture))
          .Append('|').Append(businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
          .Append('|').Append(restaurantName.Trim())
          .Append('|').Append(confirmedOrders.Count.ToString(CultureInfo.InvariantCulture))
          .Append('|').Append(aggregation.TotalMealCost.ToString("0.00", CultureInfo.InvariantCulture))
          .AppendLine();

        foreach (var o in confirmedOrders.OrderBy(x => x.OrderId))
        {
            sb.Append("O|").Append(o.OrderId.ToString(CultureInfo.InvariantCulture))
              .Append('|').Append(o.OrderRevision.ToString(CultureInfo.InvariantCulture))
              .Append('|').Append(o.ApprovedApprovalId?.ToString(CultureInfo.InvariantCulture) ?? "null")
              .AppendLine();
        }

        foreach (var item in aggregation.Items)
        {
            sb.Append("I|").Append(item.FoodItemId.ToString(CultureInfo.InvariantCulture))
              .Append('|').Append(item.FoodItemNameSnapshot)
              .Append('|').Append(item.UnitSnapshot)
              .Append('|').Append(item.UnitPriceSnapshot.ToString("0.00", CultureInfo.InvariantCulture))
              .Append('|').Append(item.TotalQuantity.ToString(CultureInfo.InvariantCulture))
              .Append('|').Append(item.LineTotal.ToString("0.00", CultureInfo.InvariantCulture))
              .AppendLine();
        }

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hashBytes);
    }
}

