using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;

namespace MasnadFood.Api.Features.Orders;

public readonly record struct BudgetOrderLine(int Quantity, decimal UnitPriceSnapshot);

public sealed record BudgetCalculationResult(
    decimal OrderTotal,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    decimal MaximumAllowedTotal,
    decimal CompanyShare,
    decimal ProjectedEmployeeExcess,
    bool RequiresApproval,
    bool ExceedsMaxLimit,
    decimal ExcessOverMaxLimit);

/// <summary>
/// Deterministic financial calculator strictly bound to historical <c>DailySession</c> budget snapshots.
/// All arithmetic uses <c>checked</c> decimal operations without silent rounding or SQL overflow.
/// </summary>
public static class BudgetCalculator
{
    public static BudgetCalculationResult Calculate(
        IReadOnlyList<BudgetOrderLine> lines,
        decimal basicBudget,
        decimal allowedBudgetExcess)
    {
        ArgumentNullException.ThrowIfNull(lines);

        ValidateNonNegativeMoney(basicBudget, allowZero: false, nameof(basicBudget));
        ValidateNonNegativeMoney(allowedBudgetExcess, allowZero: true, nameof(allowedBudgetExcess));

        decimal maximumAllowedTotal;
        try
        {
            checked
            {
                maximumAllowedTotal = basicBudget + allowedBudgetExcess;
            }
        }
        catch (OverflowException)
        {
            throw new AppValidationException(
                "Session budget configuration exceeds decimal arithmetic range.",
                errorCode: ApiErrorCodes.ValidationError);
        }

        if (maximumAllowedTotal > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
        {
            throw new AppValidationException(
                "Session maximum allowed budget exceeds maximum supported decimal(18,2) range.");
        }

        decimal orderTotal = 0m;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Quantity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(lines), $"Line {i} quantity must be positive.");
            }

            ValidateNonNegativeMoney(line.UnitPriceSnapshot, allowZero: false, $"lines[{i}].UnitPriceSnapshot");

            try
            {
                checked
                {
                    var lineTotal = line.UnitPriceSnapshot * line.Quantity;
                    orderTotal += lineTotal;
                }
            }
            catch (OverflowException)
            {
                throw new AppValidationException(
                    "Order total causes arithmetic overflow beyond supported monetary range.");
            }

            if (orderTotal > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
            {
                throw new AppValidationException(
                    "Order total exceeds maximum supported decimal(18,2) limit.");
            }
        }

        return CalculateForTotal(orderTotal, basicBudget, allowedBudgetExcess, maximumAllowedTotal);
    }

    public static BudgetCalculationResult CalculateForTotal(
        decimal orderTotal,
        decimal basicBudget,
        decimal allowedBudgetExcess)
    {
        ValidateNonNegativeMoney(orderTotal, allowZero: true, nameof(orderTotal));
        ValidateNonNegativeMoney(basicBudget, allowZero: false, nameof(basicBudget));
        ValidateNonNegativeMoney(allowedBudgetExcess, allowZero: true, nameof(allowedBudgetExcess));

        decimal maximumAllowedTotal;
        try
        {
            checked
            {
                maximumAllowedTotal = basicBudget + allowedBudgetExcess;
            }
        }
        catch (OverflowException)
        {
            throw new AppValidationException(
                "Session budget configuration exceeds decimal arithmetic range.");
        }

        if (maximumAllowedTotal > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
        {
            throw new AppValidationException(
                "Session maximum allowed budget exceeds maximum supported decimal(18,2) range.");
        }

        return CalculateForTotal(orderTotal, basicBudget, allowedBudgetExcess, maximumAllowedTotal);
    }

    public static (decimal CompanyShare, decimal ProjectedEmployeeExcess) CalculateShares(
        decimal orderTotal,
        decimal basicBudget)
    {
        if (orderTotal <= 0m)
        {
            return (0m, 0m);
        }

        var companyShare = Math.Min(orderTotal, basicBudget);
        var projectedExcess = checked(orderTotal - companyShare);
        return (companyShare, projectedExcess);
    }

    public static void EnsureWithinMaxLimit(BudgetCalculationResult calculation, string currencyCode)
    {
        ArgumentNullException.ThrowIfNull(calculation);

        if (calculation.ExceedsMaxLimit)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.OrderExceedsMaxLimit,
                $"Order total ({calculation.OrderTotal:0.##} {currencyCode}) exceeds the session maximum allowed limit ({calculation.MaximumAllowedTotal:0.##} {currencyCode}).",
                statusCode: StatusCodes.Status422UnprocessableEntity,
                details: new BudgetLimitExceededErrorDetailDto(
                    calculation.OrderTotal,
                    calculation.MaximumAllowedTotal,
                    calculation.ExcessOverMaxLimit,
                    currencyCode));
        }
    }

    private static BudgetCalculationResult CalculateForTotal(
        decimal orderTotal,
        decimal basicBudget,
        decimal allowedBudgetExcess,
        decimal maximumAllowedTotal)
    {
        var (companyShare, projectedEmployeeExcess) = CalculateShares(orderTotal, basicBudget);
        var requiresApproval = orderTotal > basicBudget;
        var exceedsMaxLimit = orderTotal > maximumAllowedTotal;
        var excessOverMaxLimit = exceedsMaxLimit
            ? checked(orderTotal - maximumAllowedTotal)
            : 0m;

        return new BudgetCalculationResult(
            OrderTotal: orderTotal,
            BasicBudget: basicBudget,
            AllowedBudgetExcess: allowedBudgetExcess,
            MaximumAllowedTotal: maximumAllowedTotal,
            CompanyShare: companyShare,
            ProjectedEmployeeExcess: projectedEmployeeExcess,
            RequiresApproval: requiresApproval,
            ExceedsMaxLimit: exceedsMaxLimit,
            ExcessOverMaxLimit: excessOverMaxLimit);
    }

    private static void ValidateNonNegativeMoney(decimal value, bool allowZero, string paramName)
    {
        if (allowZero ? value < 0m : value <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                allowZero ? "Monetary value cannot be negative." : "Monetary value must be positive.");
        }

        if (value > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
        {
            throw new AppValidationException(
                $"Monetary value '{paramName}' exceeds maximum supported decimal(18,2) limit.");
        }

        if (decimal.Round(value, 2, MidpointRounding.ToZero) != value)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                "Monetary value cannot contain more than 2 decimal places.");
        }
    }
}
