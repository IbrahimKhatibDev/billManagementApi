using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Mappers;

public static class ExpenseMapper
{
    public static ExpenseDto ToDto(Expense entity) => new()
    {
        Id = entity.Id,
        Merchant = entity.Merchant,
        Date = entity.Date,
        Total = entity.Total,
        Category = entity.Category,
        Paid = entity.Paid,
        BillId = entity.BillId,
        Version = entity.Version,
        Items = entity.Items
            .OrderBy(i => i.Position)
            .Select(i => new ExpenseItemDto { Name = i.Name, Amount = i.Amount })
            .ToList(),
    };

    /// <summary>
    /// A new entity from a DTO. Id, Version, OwnerId and BillId are all
    /// server-owned and none of them is copied — see BillMapper.ToNewEntity for
    /// what a client-supplied Id does to a Postgres identity column.
    /// </summary>
    public static Expense ToNewEntity(ExpenseDto dto)
    {
        var entity = new Expense();
        ApplyEditableFields(dto, entity);
        return entity;
    }

    /// <summary>
    /// Copies what a client may change, and replaces the item list wholesale: an
    /// edit sends the receipt as it should now read, not a diff of it.
    /// </summary>
    public static void ApplyEditableFields(ExpenseDto dto, Expense entity)
    {
        entity.Merchant = dto.Merchant.Trim();

        // Validation guarantees a value. Normalised, then cut to the date: an
        // expense happened on a day, and a time of day would push it across a
        // month boundary for anyone filtering by month.
        entity.Date = UtcDateTime.Normalize(dto.Date!.Value).Date;

        entity.Total = dto.Total;
        entity.Category = dto.Category;
        entity.Paid = dto.Paid;

        entity.Items.Clear();
        entity.Items.AddRange((dto.Items ?? new List<ExpenseItemDto>()).Select((item, index) => new ExpenseItem
        {
            Position = index,
            Name = item.Name.Trim(),
            Amount = item.Amount,
        }));
    }
}
