using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>Whether a line of a repair's cost is something fitted or time worked.</summary>
public enum RepairLineKind
{
    Part,
    Labour,
}

/// <summary>
/// A line of what a repair cost (M22): parts fitted or hours worked, at a unit cost without tax in
/// the currency of the branch's region.
/// </summary>
public sealed record RepairLine(RepairLineKind Kind, string Description, decimal Quantity, decimal UnitCost)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>The line's amount, half away from zero, to the cent.</summary>
    public decimal Amount => Math.Round(Quantity * UnitCost, 2, MidpointRounding.AwayFromZero);

    public static string Write(IEnumerable<RepairLine> lines) => JsonSerializer.Serialize(lines, Json);

    public static IReadOnlyList<RepairLine> Read(string json) => JsonSerializer.Deserialize<List<RepairLine>>(json, Json) ?? [];
}

public sealed class RepairLineValidator : AbstractValidator<RepairLine>
{
    public const decimal MaxQuantity = 1_000m;

    public RepairLineValidator()
    {
        RuleFor(l => l.Kind).IsInEnum().WithMessage("Choose Part or Labour.");
        RuleFor(l => l.Description).NotEmpty().WithMessage("Say what it is.")
            .MaximumLength(RepairConfiguration.MaxRepairerLength).WithMessage($"Use at most {RepairConfiguration.MaxRepairerLength} characters.");
        RuleFor(l => l.Quantity).GreaterThan(0m).LessThanOrEqualTo(MaxQuantity)
            .Must(q => decimal.Round(q, 2) == q).WithMessage("Use more than 0, with at most two decimals.");
        RuleFor(l => l.UnitCost).InclusiveBetween(0m, RepairConfiguration.MaxCost)
            .Must(c => decimal.Round(c, 2) == c).WithMessage("Use at most two decimals.");
    }
}
