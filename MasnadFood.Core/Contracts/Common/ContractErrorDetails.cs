namespace MasnadFood.Core.Contracts.Common;

public sealed record MenuPriceChangeItemDto(
    int FoodItemId,
    string FoodItemName,
    decimal ExpectedUnitPrice,
    decimal CurrentUnitPrice);

public sealed record MenuPriceChangedErrorDetailDto(
    IReadOnlyList<MenuPriceChangeItemDto> PriceChanges);

public sealed record UnavailableFoodItemsErrorDetailDto(
    IReadOnlyList<int> UnavailableFoodItemIds);

public sealed record BudgetLimitExceededErrorDetailDto(
    decimal OrderTotal,
    decimal MaximumAllowedTotal,
    decimal ExcessOverLimit,
    string CurrencyCode);

public sealed record OutstandingExcessErrorDetailDto(
    decimal OutstandingAmount,
    int AffectedEmployeesCount,
    IReadOnlyList<int> UnpaidOrderIds);

public sealed record OrderRevisionConflictErrorDetailDto(
    int ExpectedOrderRevision,
    int ActualOrderRevision);
