using System.ComponentModel.DataAnnotations;

namespace BillsMinimalApi.Dtos;

/// <summary>
/// The one change a person may make to an expense a bill recorded: the day it
/// counts as spent. Paying a bill late can put it in the wrong month.
/// </summary>
public class ExpenseDateDto
{
    /// <summary>Nullable so a missing date is a 400 rather than 1 January of
    /// the year 1, as on <see cref="ExpenseDto"/>.</summary>
    [Required(ErrorMessage = "Please enter the date.")]
    public DateTime? Date { get; set; }

    /// <summary>The version the client read; a mismatch is a 409.</summary>
    public int Version { get; set; }
}
