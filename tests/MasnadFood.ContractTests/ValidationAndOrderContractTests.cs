using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.ContractTests;

public sealed class ValidationAndOrderContractTests
{
    private static readonly string ValidRowVersion = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

    [Fact]
    public void LoginPassword_AllowsLeadingOrTrailingSpacesWithoutUnsafeTrimming_WhileRejectingEmpty()
    {
        var spacedPassword = new LoginRequestDto("user.one", "  SecretPass  ");
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(spacedPassword));

        var emptyPassword = new LoginRequestDto("user.one", "");
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(emptyPassword));

        var blankUsername = new LoginRequestDto("   ", "SecretPass");
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(blankUsername));
    }

    [Theory]
    [InlineData("1234567")]
    [InlineData("7777777")]
    [InlineData("abcdefg")]
    public void SimplifiedPasswordPolicy_AcceptsNumericOnlyAndSevenCharPasswords(string validPassword)
    {
        var changeDto = new ChangePasswordRequestDto("oldpass1", validPassword, validPassword);
        var createDto = new CreateEmployeeRequestDto("Ali", "ali.user", "777000111", null, Gender.Male, "Employee", validPassword);
        var resetDto = new ResetEmployeePasswordRequestDto(validPassword);

        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(changeDto));
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(createDto));
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(resetDto));
    }

    [Theory]
    [InlineData("123456")]       // < 7 chars
    [InlineData("كلمةمرور")]      // Arabic letters
    [InlineData("١٢٣٤٥٦٧")]     // Arabic-Indic digits
    [InlineData("۱۲۳۴۵۶۷")]     // Extended Arabic-Indic digits
    [InlineData("pass١234")]    // Mixed Arabic-Indic digit
    public void SimplifiedPasswordPolicy_RejectsTooShortArabicAndArabicIndicDigits(string invalidPassword)
    {
        var changeDto = new ChangePasswordRequestDto("oldpass1", invalidPassword, invalidPassword);
        var createDto = new CreateEmployeeRequestDto("Ali", "ali.user", "777000111", null, Gender.Male, "Employee", invalidPassword);
        var resetDto = new ResetEmployeePasswordRequestDto(invalidPassword);

        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(changeDto));
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(createDto));
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(resetDto));
    }

    [Theory]
    [InlineData("not-base64!")]
    [InlineData("AQIDBAUG")] // 6 bytes
    [InlineData("AQIDBAUGBwgJ")] // 9 bytes
    [InlineData("")]
    public void InvalidRowVersion_IsRejected(string badRowVersion)
    {
        var dto = new ConcurrencyCommandDto(badRowVersion);
        var errors = ContractValidationHelper.ValidateObjectGraph(dto);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void EmptyGuid_IsRejectedAcrossFinancialAndQueryContracts()
    {
        var badCollect = new CollectOrderExcessRequestDto(Guid.Empty, 1, ValidRowVersion, null);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badCollect));

        var badReverse = new ReverseOrderPaymentRequestDto(Guid.Empty, "Mistake");
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badReverse));

        var badQuery = new AuditLogsQueryDto(ActorUserId: Guid.Empty);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badQuery));
    }

    [Fact]
    public void EmptyDraft_IsAccepted_WhileEmptyRevision_IsRejected()
    {
        var emptyDraft = new UpsertMyTodayOrderRequestDto([], null);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(emptyDraft));

        var emptyRevise = new ReviseAndSubmitMyOrderRequestDto([], ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(emptyRevise));
    }

    [Fact]
    public void DuplicateFoodItemIds_AndNestedInvalidOrderLines_AreRejected()
    {
        var duplicateDraft = new UpsertMyTodayOrderRequestDto(
            [
                new OrderLineInputDto(10, 1, 2500m),
                new OrderLineInputDto(10, 2, 2500m)
            ],
            ValidRowVersion);

        var dupErrors = ContractValidationHelper.ValidateObjectGraph(duplicateDraft);
        Assert.Contains(dupErrors, e => e.ErrorMessage!.Contains("Duplicate FoodItemId 10"));

        var badNestedLine = new ReviseAndSubmitMyOrderRequestDto(
            [new OrderLineInputDto(0, 0, 100.123m)],
            ValidRowVersion);

        var nestedErrors = ContractValidationHelper.ValidateObjectGraph(badNestedLine);
        Assert.Equal(3, nestedErrors.Count);
    }

    [Fact]
    public void MonetaryPrecisionAndOverflow_AreRejectedWithoutRounding()
    {
        var badFraction = new CreateFoodItemRequestDto(1, "Mandi", "Plate", 400.001m);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badFraction));

        var overflowPrice = new UpdateFoodItemPriceRequestDto(10_000_000_000_000_000.00m, ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(overflowPrice));

        var lineOverflow = new UpsertMyTodayOrderRequestDto(
            [new OrderLineInputDto(1, 1000, 9_999_999_999_999_999.00m)],
            null);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(lineOverflow));
    }

    [Fact]
    public void ArbitraryQuantityAbove100_AndMoreThan50Items_ArePermittedContractually()
    {
        var manyLines = Enumerable.Range(1, 55)
            .Select(id => new OrderLineInputDto(id, 120, 10m))
            .ToArray();

        var dto = new ReviseAndSubmitMyOrderRequestDto(manyLines, ValidRowVersion);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(dto));
    }

    [Fact]
    public void InvalidDateRanges_AndMissingRequiredQueryDates_AreRejected()
    {
        var badPeriod = new PeriodFinancialReportQueryDto(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1));
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badPeriod));

        var missingDates = new PeriodFinancialReportQueryDto(null, null);
        Assert.Equal(2, ContractValidationHelper.ValidateObjectGraph(missingDates).Count);

        var badAudit = new AuditLogsQueryDto(
            FromUtc: new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            ToUtc: new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero));
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badAudit));

        var badSessions = new DailySessionsQueryDto(new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 6));
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badSessions));
    }

    [Fact]
    public void SystemSettings_RejectsInvalidWindowAndSubSecondTimePrecision()
    {
        var invalidOrder = new UpdateSystemSettingRequestDto(
            "Mosnad", "Kitchen", null, 5000m, 500m,
            new TimeOnly(10, 50, 0), new TimeOnly(10, 50, 0), ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(invalidOrder));

        var subSecond = new UpdateSystemSettingRequestDto(
            "Mosnad", "Kitchen", null, 5000m, 500m,
            new TimeOnly(8, 0, 0, 250), new TimeOnly(10, 50, 0), ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(subSecond));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("\u00A0\u2003\u3000")]
    public void ReversalReason_RejectsNullEmptyAndUnicodeWhitespace(string? badReason)
    {
        var dto = new ReverseOrderPaymentRequestDto(Guid.NewGuid(), badReason!);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(dto));
    }

    [Fact]
    public void ReversalReason_RejectsOver500Characters_WhileApprovalRejectionNoteIsOptionalUpTo500()
    {
        var tooLongReversal = new ReverseOrderPaymentRequestDto(Guid.NewGuid(), new string('R', 501));
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(tooLongReversal));

        var optionalReject = new OrderApprovalDecisionRequestDto(1, null, ValidRowVersion);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(optionalReject));

        var exactReject = new OrderApprovalDecisionRequestDto(1, new string('N', 500), ValidRowVersion);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(exactReject));

        var tooLongReject = new OrderApprovalDecisionRequestDto(1, new string('N', 501), ValidRowVersion);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(tooLongReject));
    }

    [Fact]
    public void UndefinedCSharpEnumCast_IsRejectedByDefinedEnumAttribute()
    {
        var badGender = new CreateEmployeeRequestDto(
            "Ali", "ali.test", "777111222", null, (Gender)99, "Employee", "Temp#1");
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(badGender));
    }
}
