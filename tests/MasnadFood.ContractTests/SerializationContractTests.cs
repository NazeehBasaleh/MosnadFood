using System.Text.Json;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.ContractTests;

public sealed class SerializationContractTests
{
    private static readonly string ValidRowVersion = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

    [Fact]
    public void MissingRequiredJsonBoolean_ThrowsJsonException_RatherThanDefaultingFalse()
    {
        const string json = "{}";
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<SetEmployeeStatusRequestDto>(json, ContractJsonSerializerOptions.Default));
    }

    [Fact]
    public void ExplicitFalseBoolean_DeserializesCorrectly()
    {
        const string json = """{"isActive":false}""";
        var dto = JsonSerializer.Deserialize<SetEmployeeStatusRequestDto>(json, ContractJsonSerializerOptions.Default);

        Assert.NotNull(dto);
        Assert.False(dto.IsActive);
    }

    [Fact]
    public void MissingRequiredJsonDecimal_ThrowsJsonException_RatherThanDefaultingZero()
    {
        var json = $$"""
            {
              "companyName": "Mosnad",
              "restaurantName": "Al-Saeed",
              "restaurantPhone": "0123456",
              "openingTime": "08:00:00",
              "closingTime": "10:50:00",
              "rowVersion": "{{ValidRowVersion}}"
            }
            """;

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<UpdateSystemSettingRequestDto>(json, ContractJsonSerializerOptions.Default));
    }

    [Fact]
    public void ExplicitZeroAllowedExcess_DeserializesAndValidates_DistinctFromNull()
    {
        var zeroJson = $$"""
            {
              "companyName": "Mosnad",
              "restaurantName": "Al-Saeed",
              "restaurantPhone": null,
              "dailyBudget": 5000.00,
              "allowedBudgetExcess": 0.00,
              "openingTime": "08:00:00",
              "closingTime": "10:50:00",
              "rowVersion": "{{ValidRowVersion}}"
            }
            """;

        var dto = JsonSerializer.Deserialize<UpdateSystemSettingRequestDto>(zeroJson, ContractJsonSerializerOptions.Default);
        Assert.NotNull(dto);
        Assert.Equal(0m, dto.AllowedBudgetExcess);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(dto));
    }

    [Fact]
    public void NumericAndUndefinedEnumValues_AreRejectedStrictStringOnly()
    {
        var numericJson = """
            {
              "fullName": "Test User",
              "userName": "test.user",
              "phoneNumber": "777123456",
              "email": null,
              "gender": 1,
              "role": "Employee",
              "temporaryPassword": "Password#1"
            }
            """;

        var undefinedStringJson = """
            {
              "fullName": "Test User",
              "userName": "test.user",
              "phoneNumber": "777123456",
              "email": null,
              "gender": "Unknown",
              "role": "Employee",
              "temporaryPassword": "Password#1"
            }
            """;

        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<CreateEmployeeRequestDto>(numericJson, ContractJsonSerializerOptions.Default));
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<CreateEmployeeRequestDto>(undefinedStringJson, ContractJsonSerializerOptions.Default));
    }

    [Fact]
    public void RoundTripSerialization_UsesCamelCaseStringEnumsIsoDatesAndUtcOffsets()
    {
        var dto = new CurrentDailySessionDto(
            SessionOperationalStatus.Open,
            SessionExists: true,
            DailySessionId: 42,
            BusinessDate: new DateOnly(2026, 12, 6),
            ServerUtcNow: new DateTimeOffset(2026, 12, 6, 7, 15, 0, TimeSpan.Zero),
            Status: DailySessionStatus.Open,
            IsOrderingOpenNow: true,
            IsCurrentUserEligible: true,
            CanOrder: true,
            RemainingSecondsToClose: 2100,
            IsSystemConfigured: true,
            RestaurantName: "Mosnad Kitchen",
            BasicBudget: 5000m,
            AllowedBudgetExcess: 500m,
            OpeningTime: new TimeOnly(8, 0, 0),
            ClosingTime: new TimeOnly(10, 50, 0),
            TimeZoneId: SystemDefaults.TimeZoneId,
            CurrencyCode: SystemDefaults.CurrencyCode,
            MyOrderStatus: OrderStatus.PendingApproval,
            MyOrderId: 99);

        var json = JsonSerializer.Serialize(dto, ContractJsonSerializerOptions.Default);

        Assert.Contains("\"operationalStatus\":\"Open\"", json);
        Assert.Contains("\"businessDate\":\"2026-12-06\"", json);
        Assert.Contains("\"openingTime\":\"08:00:00\"", json);
        Assert.Contains("\"serverUtcNow\":\"2026-12-06T07:15:00+00:00\"", json);
        Assert.Contains("\"myOrderStatus\":\"PendingApproval\"", json);

        var roundTripped = JsonSerializer.Deserialize<CurrentDailySessionDto>(json, ContractJsonSerializerOptions.Default);
        Assert.Equal(dto, roundTripped);
    }

    [Fact]
    public void UtcDateTimeHelper_RestoresUtcForUnspecified_AndRejectsLocal()
    {
        var unspecFromSql = new DateTime(2026, 12, 6, 7, 50, 0, DateTimeKind.Unspecified);
        var restored = ContractValidationHelper.FromUtcDateTime(unspecFromSql);
        Assert.Equal(TimeSpan.Zero, restored.Offset);
        Assert.Equal(2026, restored.Year);
        Assert.Equal(7, restored.Hour);

        var localTime = new DateTime(2026, 12, 6, 10, 50, 0, DateTimeKind.Local);
        Assert.Throws<ArgumentException>(() => ContractValidationHelper.FromUtcDateTime(localTime));
    }

    [Fact]
    public void NullableExcessPaymentStatus_SerializesAsNullForNonConfirmedOrders()
    {
        var summary = new OrderFinancialSummaryDto(
            OrderTotal: 5300m,
            BasicBudget: 5000m,
            AllowedBudgetExcess: 500m,
            MaximumAllowedTotal: 5500m,
            CompanyShare: 5000m,
            ProjectedEmployeeExcess: 300m,
            EmployeeShare: 0m,
            RequiresApproval: true,
            ExceedsMaxLimit: false,
            ExcessPaymentStatus: null,
            CollectedExcessAmount: 0m,
            OutstandingExcessAmount: 0m,
            CollectedAtUtc: null,
            CanCollect: false,
            CanReverse: false,
            CurrencyCode: SystemDefaults.CurrencyCode);

        var json = JsonSerializer.Serialize(summary, ContractJsonSerializerOptions.Default);
        Assert.Contains("\"excessPaymentStatus\":null", json);
        Assert.Contains("\"projectedEmployeeExcess\":300", json);
        Assert.Contains("\"employeeShare\":0", json);
    }

    [Fact]
    public void EmployeeResponses_DoNotExposeOperationIdsAuditMetadataOrInternalPaymentNotes()
    {
        var detail = new OrderDetailDto(
            Id: 10,
            DailySessionId: 1,
            BusinessDate: new DateOnly(2026, 12, 6),
            SessionStatus: DailySessionStatus.Closed,
            EmployeeUserId: Guid.NewGuid(),
            EmployeeFullNameSnapshot: "Employee Name",
            Status: OrderStatus.Confirmed,
            OrderRevision: 1,
            FinancialSummary: new OrderFinancialSummaryDto(
                5300m, 5000m, 500m, 5500m, 5000m, 300m, 300m, true, false,
                ExcessPaymentStatus.Paid, 300m, 0m, DateTimeOffset.UtcNow, false, true, "YER"),
            Items: [new OrderItemDto(1, 5, "Mandi", "Plate", 5300m, 1, 5300m)],
            ApprovalHistory: [],
            SubmittedAtUtc: DateTimeOffset.UtcNow,
            CancelledAtUtc: null,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            RowVersion: ValidRowVersion);

        var orderJson = JsonSerializer.Serialize(detail, ContractJsonSerializerOptions.Default);
        Assert.DoesNotContain("operationId", orderJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("securityStamp", orderJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwordHash", orderJson, StringComparison.OrdinalIgnoreCase);

        var userJson = JsonSerializer.Serialize(
            new CurrentUserDto(Guid.NewGuid(), "emp", "Emp", "777", null, Gender.Male, ["Employee"], true, false),
            ContractJsonSerializerOptions.Default);
        Assert.DoesNotContain("securityStamp", userJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("passwordHash", userJson, StringComparison.OrdinalIgnoreCase);

        var menuJson = JsonSerializer.Serialize(
            new ActiveMenuResponseDto([new MenuCategoryGroupDto(1, "Mains", [new MenuFoodItemDto(1, "Mandi", "Plate", 4500m)])], "YER"),
            ContractJsonSerializerOptions.Default);
        Assert.DoesNotContain("rowVersion", menuJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("isArchived", menuJson, StringComparison.OrdinalIgnoreCase);
    }
}
