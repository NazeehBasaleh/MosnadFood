using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.EF.Seed;

/// <summary>
/// Idempotently seeds the fixed restaurant menu from the embedded Corniche menu JSON
/// without overwriting administrator edits or recreating archived items.
/// </summary>
public sealed class MenuSeeder
{
    internal const string EmbeddedResourceName = "MasnadFood.EF.Seed.menu.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ApplicationDbContext _dbContext;

    public MenuSeeder(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var prepared = LoadPreparedMenu();

        var existingCategories = await _dbContext.FoodCategories
            .AsNoTracking()
            .Select(c => new { c.Id, c.Name })
            .ToListAsync(cancellationToken);

        var categoryIdsByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in existingCategories)
        {
            var normalized = NormalizeName(existing.Name);
            if (!string.IsNullOrEmpty(normalized))
            {
                categoryIdsByName.TryAdd(normalized, existing.Id);
            }
        }

        var categoriesToAdd = new List<FoodCategory>();
        foreach (var categoryName in prepared.Categories)
        {
            if (categoryIdsByName.ContainsKey(categoryName))
            {
                continue;
            }

            categoriesToAdd.Add(new FoodCategory
            {
                Name = categoryName,
                IsActive = true
            });
        }

        if (categoriesToAdd.Count > 0)
        {
            _dbContext.FoodCategories.AddRange(categoriesToAdd);
            await _dbContext.SaveChangesAsync(cancellationToken);

            foreach (var added in categoriesToAdd)
            {
                categoryIdsByName[NormalizeName(added.Name)] = added.Id;
            }
        }

        // Load all items including archived ones so admin-archived entries are never recreated.
        var existingItems = await _dbContext.FoodItems
            .AsNoTracking()
            .Select(i => new { i.FoodCategoryId, i.Name })
            .ToListAsync(cancellationToken);

        var existingKeys = new HashSet<CategoryItemKey>();
        foreach (var existing in existingItems)
        {
            var normalized = NormalizeName(existing.Name);
            if (!string.IsNullOrEmpty(normalized))
            {
                existingKeys.Add(new CategoryItemKey(existing.FoodCategoryId, normalized));
            }
        }

        var itemsToAdd = new List<FoodItem>();
        foreach (var entry in prepared.Items)
        {
            var categoryId = categoryIdsByName[entry.CategoryName];
            var normalizedItemName = NormalizeName(entry.ItemName);
            var key = new CategoryItemKey(categoryId, normalizedItemName);

            if (!existingKeys.Add(key))
            {
                continue;
            }

            itemsToAdd.Add(new FoodItem
            {
                FoodCategoryId = categoryId,
                Name = normalizedItemName,
                Unit = prepared.Unit,
                Price = entry.Price,
                IsAvailable = true,
                IsArchived = false
            });
        }

        if (itemsToAdd.Count > 0)
        {
            _dbContext.FoodItems.AddRange(itemsToAdd);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    internal static PreparedMenu LoadPreparedMenu()
    {
        using var stream = typeof(MenuSeeder).Assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded menu resource '{EmbeddedResourceName}' could not be loaded.");

        var document = JsonSerializer.Deserialize<MenuDocument>(stream, JsonOptions)
            ?? throw new InvalidOperationException("Embedded menu JSON deserialized to null.");

        var unit = NormalizeName(document.Unit ?? string.Empty);
        if (string.IsNullOrWhiteSpace(unit) || unit.Length > FieldLengths.FoodUnitMaxLength)
        {
            throw new InvalidOperationException("Embedded menu JSON has an invalid unit value.");
        }

        if (document.Categories is null || document.Categories.Count == 0)
        {
            throw new InvalidOperationException("Embedded menu JSON contains no categories.");
        }

        var categoryOrder = new List<string>();
        var itemsByCategory = new Dictionary<string, Dictionary<string, List<decimal>>>(StringComparer.OrdinalIgnoreCase);

        foreach (var category in document.Categories)
        {
            var categoryName = NormalizeName(category.Name ?? string.Empty);
            if (string.IsNullOrWhiteSpace(categoryName) || categoryName.Length > FieldLengths.FoodCategoryNameMaxLength)
            {
                throw new InvalidOperationException($"Invalid category name in menu JSON: '{category.Name}'.");
            }

            if (!itemsByCategory.TryGetValue(categoryName, out var itemVariants))
            {
                itemVariants = new Dictionary<string, List<decimal>>(StringComparer.OrdinalIgnoreCase);
                itemsByCategory[categoryName] = itemVariants;
                categoryOrder.Add(categoryName);
            }

            if (category.Items is null)
            {
                continue;
            }

            foreach (var item in category.Items)
            {
                var itemName = NormalizeName(item.Name ?? string.Empty);
                if (string.IsNullOrWhiteSpace(itemName))
                {
                    throw new InvalidOperationException($"Menu item in category '{categoryName}' has an empty name.");
                }

                if (item.Price <= 0m)
                {
                    throw new InvalidOperationException(
                        $"Menu item '{itemName}' in category '{categoryName}' must have a positive price.");
                }

                if (!itemVariants.TryGetValue(itemName, out var prices))
                {
                    prices = [];
                    itemVariants[itemName] = prices;
                }

                if (!prices.Contains(item.Price))
                {
                    prices.Add(item.Price);
                }
            }
        }

        var entries = new List<PreparedMenuEntry>();
        foreach (var categoryName in categoryOrder)
        {
            foreach (var (baseName, prices) in itemsByCategory[categoryName])
            {
                foreach (var price in prices)
                {
                    var finalName = prices.Count == 1
                        ? baseName
                        : $"{baseName} ({FormatPrice(price)} ر.ي)";

                    if (finalName.Length > FieldLengths.FoodItemNameMaxLength)
                    {
                        throw new InvalidOperationException(
                            $"Prepared menu item name '{finalName}' exceeds max length {FieldLengths.FoodItemNameMaxLength}.");
                    }

                    entries.Add(new PreparedMenuEntry(categoryName, finalName, price));
                }
            }
        }

        return new PreparedMenu(unit, categoryOrder, entries);
    }

    internal static string NormalizeName(string value) =>
        string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string FormatPrice(decimal price) =>
        price.ToString("0.############################", CultureInfo.InvariantCulture);

    private readonly struct CategoryItemKey : IEquatable<CategoryItemKey>
    {
        public CategoryItemKey(int categoryId, string normalizedName)
        {
            CategoryId = categoryId;
            NormalizedName = normalizedName;
        }

        public int CategoryId { get; }
        public string NormalizedName { get; }

        public bool Equals(CategoryItemKey other) =>
            CategoryId == other.CategoryId
            && string.Equals(NormalizedName, other.NormalizedName, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object? obj) =>
            obj is CategoryItemKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(CategoryId, StringComparer.OrdinalIgnoreCase.GetHashCode(NormalizedName));
    }

    internal sealed record PreparedMenu(
        string Unit,
        IReadOnlyList<string> Categories,
        IReadOnlyList<PreparedMenuEntry> Items);

    internal sealed record PreparedMenuEntry(
        string CategoryName,
        string ItemName,
        decimal Price);

    private sealed record MenuDocument(
        string? Unit,
        IReadOnlyList<MenuCategoryRecord>? Categories);

    private sealed record MenuCategoryRecord(
        string? Name,
        IReadOnlyList<MenuItemRecord>? Items);

    private sealed record MenuItemRecord(
        string? Name,
        decimal Price);
}
