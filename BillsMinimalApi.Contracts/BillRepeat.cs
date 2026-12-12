namespace BillsMinimalApi.Contracts;

/// <summary>
/// How a bill repeats, as the API reports it on every bill read — null when the
/// bill doesn't repeat — and as <c>POST /restapi/BillDtos</c> takes it to start
/// a series with the bill.
/// </summary>
public sealed class BillRepeat
{
    public RepeatUnit Unit { get; set; }

    public int Every { get; set; }

    public bool PaysItself { get; set; }

    public string? PaidByUserId { get; set; }

    public string? PaidByName { get; set; }

    /// <summary>Read-only: the date of the next bill the series will make.
    /// Ignored on POST.</summary>
    public DateTime NextDueDate { get; set; }

    /// <summary>The series' version, which <c>PUT /{id}/repeat</c> checks.
    /// Ignored on POST.</summary>
    public int Version { get; set; }

    public RepeatSchedule Schedule() => new(Unit, Every);
}

/// <summary>Body of <c>PUT /restapi/BillDtos/{id}/repeat</c>.</summary>
public sealed class RepeatRequest
{
    public RepeatUnit Unit { get; set; }

    public int Every { get; set; }

    public bool PaysItself { get; set; }

    public string? PaidByUserId { get; set; }

    /// <summary>The series' version when the bill already repeats; null when
    /// this starts a series.</summary>
    public int? Version { get; set; }
}
