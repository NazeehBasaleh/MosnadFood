using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;

namespace MosnadFood.Web.Services.Employee;

public sealed record EmployeeCartLine(
    int FoodItemId,
    string Name,
    string Unit,
    decimal ExpectedUnitPrice,
    int Quantity,
    decimal? LatestMenuPrice = null,
    bool IsUnavailable = false)
{
    public decimal LineTotal => ExpectedUnitPrice * Quantity;
    public bool HasPriceChanged => LatestMenuPrice.HasValue && LatestMenuPrice.Value != ExpectedUnitPrice;
}

public sealed record EmployeeCartEstimate(
    decimal EstimatedTotal,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    decimal MaximumAllowedTotal,
    decimal EstimatedCompanyShare,
    decimal EstimatedEmployeeExcess,
    bool RequiresApproval,
    bool ExceedsMaxLimit);

/// <summary>
/// Circuit-scoped state coordinating the employee's daily session, active menu,
/// mutable cart items, server-synced countdown, and explicit price-change detection.
/// Financial authority always rests with backend DTO responses.
/// </summary>
public sealed class EmployeeCartState(TimeProvider timeProvider)
{
    private readonly List<EmployeeCartLine> _lines = [];
    private DateTimeOffset _sessionFetchedAtUtc;

    public CurrentDailySessionDto? Session { get; private set; }
    public ActiveMenuResponseDto? Menu { get; private set; }
    public MyTodayOrderDto? TodayOrder { get; private set; }
    public IReadOnlyList<EmployeeCartLine> Lines => _lines;

    public bool IsCartDirty { get; private set; }
    public bool HasPriceChanges => _lines.Any(l => l.HasPriceChanged);
    public bool HasUnavailableItems => _lines.Any(l => l.IsUnavailable);
    public bool RequiresUserConfirmationBeforeSubmit => HasPriceChanges || HasUnavailableItems;
    public int TotalItemCount => _lines.Sum(l => l.Quantity);

    public event Action? StateChanged;

    public void ApplyServerSnapshot(
        CurrentDailySessionDto session,
        MyTodayOrderDto? todayOrder,
        ActiveMenuResponseDto? menu,
        bool preserveDirtyCart = true)
    {
        ArgumentNullException.ThrowIfNull(session);

        Session = session;
        _sessionFetchedAtUtc = timeProvider.GetUtcNow();
        TodayOrder = todayOrder;
        Menu = menu;

        if (!preserveDirtyCart || !IsCartDirty)
        {
            HydrateLinesFromTodayOrder();
            IsCartDirty = false;
        }

        ReconcileWithLatestMenu();
        StateChanged?.Invoke();
    }

    public void UpdateOrderSnapshot(OrderDetailDto order, MyTodayOrderDto updatedTodayWrapper)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(updatedTodayWrapper);

        Session = updatedTodayWrapper.Session;
        _sessionFetchedAtUtc = timeProvider.GetUtcNow();
        TodayOrder = updatedTodayWrapper;

        HydrateLinesFromTodayOrder();
        IsCartDirty = false;
        ReconcileWithLatestMenu();
        StateChanged?.Invoke();
    }

    public int GetQuantity(int foodItemId) =>
        _lines.FirstOrDefault(l => l.FoodItemId == foodItemId)?.Quantity ?? 0;

    public void SetItemQuantity(MenuFoodItemDto item, int quantity)
    {
        ArgumentNullException.ThrowIfNull(item);
        var clamped = Math.Clamp(quantity, 0, 99);
        var index = _lines.FindIndex(l => l.FoodItemId == item.Id);

        if (clamped == 0)
        {
            if (index >= 0)
            {
                _lines.RemoveAt(index);
                IsCartDirty = true;
                StateChanged?.Invoke();
            }

            return;
        }

        var nextLine = new EmployeeCartLine(
            item.Id,
            item.Name,
            item.Unit,
            item.Price,
            clamped,
            LatestMenuPrice: item.Price,
            IsUnavailable: false);

        if (index >= 0)
        {
            _lines[index] = nextLine;
        }
        else
        {
            _lines.Add(nextLine);
        }

        IsCartDirty = true;
        StateChanged?.Invoke();
    }

    public void SetLineQuantity(int foodItemId, int quantity)
    {
        var index = _lines.FindIndex(l => l.FoodItemId == foodItemId);
        if (index < 0)
        {
            return;
        }

        var clamped = Math.Clamp(quantity, 0, 99);
        if (clamped == 0)
        {
            _lines.RemoveAt(index);
        }
        else
        {
            _lines[index] = _lines[index] with { Quantity = clamped };
        }

        IsCartDirty = true;
        StateChanged?.Invoke();
    }

    public void ClearCart()
    {
        if (_lines.Count == 0)
        {
            return;
        }

        _lines.Clear();
        IsCartDirty = true;
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Explicitly adopts updated menu prices after user confirmation.
    /// Never invoked automatically without explicit user action.
    /// </summary>
    public void AcceptUpdatedMenuPrices()
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (line.HasPriceChanged && line.LatestMenuPrice.HasValue)
            {
                _lines[i] = line with { ExpectedUnitPrice = line.LatestMenuPrice.Value };
            }
        }

        IsCartDirty = true;
        StateChanged?.Invoke();
    }

    public void RemoveUnavailableItems()
    {
        var removed = _lines.RemoveAll(l => l.IsUnavailable);
        if (removed > 0)
        {
            IsCartDirty = true;
            StateChanged?.Invoke();
        }
    }

    public void ResetToServerOrder()
    {
        HydrateLinesFromTodayOrder();
        IsCartDirty = false;
        ReconcileWithLatestMenu();
        StateChanged?.Invoke();
    }

    public IReadOnlyList<OrderLineInputDto> BuildOrderLineInputs() =>
        _lines
            .Where(l => !l.IsUnavailable && l.Quantity > 0)
            .Select(l => new OrderLineInputDto(l.FoodItemId, l.Quantity, l.ExpectedUnitPrice))
            .ToList();

    public EmployeeCartEstimate GetEstimate()
    {
        var total = _lines.Sum(l => l.LineTotal);
        var basic = Session?.BasicBudget ?? 0m;
        var excessCap = Session?.AllowedBudgetExcess ?? 0m;
        var maxTotal = basic + excessCap;
        var companyShare = Math.Min(total, basic);
        var employeeExcess = Math.Max(0m, total - basic);

        return new EmployeeCartEstimate(
            EstimatedTotal: total,
            BasicBudget: basic,
            AllowedBudgetExcess: excessCap,
            MaximumAllowedTotal: maxTotal,
            EstimatedCompanyShare: companyShare,
            EstimatedEmployeeExcess: employeeExcess,
            RequiresApproval: employeeExcess > 0m,
            ExceedsMaxLimit: maxTotal > 0m && total > maxTotal);
    }

    public int GetLiveRemainingSecondsToClose()
    {
        if (Session is null || !Session.IsOrderingOpenNow || Session.RemainingSecondsToClose <= 0)
        {
            return 0;
        }

        var elapsed = (int)Math.Floor((timeProvider.GetUtcNow() - _sessionFetchedAtUtc).TotalSeconds);
        return Math.Max(0, Session.RemainingSecondsToClose - Math.Max(0, elapsed));
    }

    private void HydrateLinesFromTodayOrder()
    {
        _lines.Clear();
        var serverItems = TodayOrder?.Order?.Items;
        if (serverItems is null)
        {
            return;
        }

        foreach (var item in serverItems)
        {
            _lines.Add(new EmployeeCartLine(
                item.FoodItemId,
                item.FoodItemNameSnapshot,
                item.UnitSnapshot,
                item.UnitPriceSnapshot,
                item.Quantity));
        }
    }

    private void ReconcileWithLatestMenu()
    {
        if (Menu is null || _lines.Count == 0)
        {
            return;
        }

        var menuLookup = Menu.Categories
            .SelectMany(c => c.Items)
            .ToDictionary(i => i.Id);

        for (var i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (menuLookup.TryGetValue(line.FoodItemId, out var latest))
            {
                _lines[i] = line with
                {
                    Name = latest.Name,
                    Unit = latest.Unit,
                    LatestMenuPrice = latest.Price,
                    IsUnavailable = false
                };
            }
            else
            {
                _lines[i] = line with
                {
                    LatestMenuPrice = null,
                    IsUnavailable = true
                };
            }
        }
    }
}
