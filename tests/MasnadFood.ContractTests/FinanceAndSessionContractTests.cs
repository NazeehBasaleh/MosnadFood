using System.Text.Json;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.ContractTests;

public sealed class FinanceAndSessionContractTests
{
    private static readonly string ValidRowVersion = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

    [Fact]
    public void NormalCompletion_RequiresBothConfirmations_AndAllowsZeroOrPositiveDeliveryFee()
    {
        var validNormal = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.Normal,
            ReceiptConfirmed: true,
            RestaurantSettlementConfirmed: true,
            DeliveryFee: 1000m,
            RowVersion: ValidRowVersion);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(validNormal));

        var validNormalZeroDelivery = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.Normal,
            ReceiptConfirmed: true,
            RestaurantSettlementConfirmed: true,
            DeliveryFee: 0m,
            RowVersion: ValidRowVersion);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(validNormalZeroDelivery));

        var missingSettlement = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.Normal,
            ReceiptConfirmed: true,
            RestaurantSettlementConfirmed: false,
            DeliveryFee: 0m,
            RowVersion: ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(missingSettlement));
    }

    [Fact]
    public void CompleteDailySessionRequestDto_RejectsMissingRequiredFields_AndInvalidCompletionMode()
    {
        var missingModeJson = $$"""{"receiptConfirmed":true,"restaurantSettlementConfirmed":true,"deliveryFee":0.00,"rowVersion":"{{ValidRowVersion}}"}""";
        var missingFeeJson = $$"""{"completionMode":"Normal","receiptConfirmed":true,"restaurantSettlementConfirmed":true,"rowVersion":"{{ValidRowVersion}}"}""";
        var invalidStringModeJson = $$"""{"completionMode":"UnknownMode","deliveryFee":0.00,"rowVersion":"{{ValidRowVersion}}"}""";
        var numericModeJson = $$"""{"completionMode":2,"deliveryFee":0.00,"rowVersion":"{{ValidRowVersion}}"}""";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CompleteDailySessionRequestDto>(missingModeJson, ContractJsonSerializerOptions.Default));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CompleteDailySessionRequestDto>(missingFeeJson, ContractJsonSerializerOptions.Default));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CompleteDailySessionRequestDto>(invalidStringModeJson, ContractJsonSerializerOptions.Default));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CompleteDailySessionRequestDto>(numericModeJson, ContractJsonSerializerOptions.Default));

        var invalidEnumCast = new CompleteDailySessionRequestDto(
            (DailySessionCompletionMode)99,
            null,
            null,
            0m,
            ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(invalidEnumCast));
    }

    [Fact]
    public void ZeroOrderCompletion_RequiresZeroDeliveryFee_AndForbidsFabricatedConfirmations()
    {
        var validZeroOrder = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.ZeroOrder,
            ReceiptConfirmed: null,
            RestaurantSettlementConfirmed: null,
            DeliveryFee: 0m,
            RowVersion: ValidRowVersion);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(validZeroOrder));

        var badZeroOrderFee = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.ZeroOrder,
            ReceiptConfirmed: null,
            RestaurantSettlementConfirmed: null,
            DeliveryFee: 500m,
            RowVersion: ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badZeroOrderFee));

        var fabricatedReceipt = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.ZeroOrder,
            ReceiptConfirmed: true,
            RestaurantSettlementConfirmed: false,
            DeliveryFee: 0m,
            RowVersion: ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(fabricatedReceipt));
    }

    [Fact]
    public void CollectionAndReversalContracts_PreserveIdempotencyRetrySeparation()
    {
        var tx = new OrderPaymentSummaryDto(
            Id: 101,
            OperationId: Guid.NewGuid(),
            OrderRevision: 1,
            Amount: 300m,
            TransactionType: PaymentTransactionType.Collection,
            ReversedPaymentId: null,
            PerformedByUserId: Guid.NewGuid(),
            PerformedByFullName: "Admin",
            OccurredAtUtc: DateTimeOffset.UtcNow,
            Note: "Cash",
            IsReversed: true,
            CanReverse: false);

        var retryResult = new OrderPaymentOperationResultDto(
            Transaction: tx,
            OrderId: 50,
            CurrentOrderRevision: 1,
            CurrentPaymentStatus: ExcessPaymentStatus.Unpaid,
            CompanyShare: 5000m,
            EmployeeShare: 300m,
            CollectedExcessAmount: 0m,
            OutstandingExcessAmount: 300m,
            CollectedAtUtc: null,
            CanCollect: true,
            CanReverse: false,
            IsIdempotentRetry: true);

        var json = JsonSerializer.Serialize(retryResult, ContractJsonSerializerOptions.Default);
        Assert.Contains("\"currentPaymentStatus\":\"Unpaid\"", json);
        Assert.Contains("\"isIdempotentRetry\":true", json);
        Assert.Contains("\"isReversed\":true", json);
    }
}
