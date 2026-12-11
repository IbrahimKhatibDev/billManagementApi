using System.ComponentModel.DataAnnotations;

namespace BillsMinimalApi.Dtos;

/// <summary>
/// A total that is not zero. Negative is allowed: a refund is money back, and
/// lowers its category's spending.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NonZeroAttribute : ValidationAttribute
{
    public const string Message = "The total can't be zero.";

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
        value is decimal amount && amount == 0m
            ? new ValidationResult(
                Message,
                validationContext.MemberName is { } member ? new[] { member } : null)
            : ValidationResult.Success;
}
