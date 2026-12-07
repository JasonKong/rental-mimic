using FluentValidation;

namespace RentalMimic.Api.Infrastructure.Validation;

public static class SlugRules
{
    /// <summary>A slug that is left out passes; one that is given must follow <see cref="Slugs.Rule"/>.</summary>
    public static IRuleBuilderOptions<T, string?> ValidSlug<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(slug => slug is null || Slugs.IsValid(slug)).WithMessage(Slugs.Rule);
}
