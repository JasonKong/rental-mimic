using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.UnitTests.Infrastructure;

public sealed class ValidationTests
{
    public sealed record Sample(string Name, IReadOnlyList<Line> Lines);

    public sealed record Line(int Quantity);

    private sealed class SampleValidator : AbstractValidator<Sample>
    {
        public SampleValidator()
        {
            RuleFor(s => s.Name).NotEmpty().WithMessage("Enter a name.");
            RuleForEach(s => s.Lines).ChildRules(line =>
                line.RuleFor(l => l.Quantity).GreaterThan(0).WithMessage("Quantity must be at least 1."));
        }
    }

    [Theory]
    [InlineData("Name", "name")]
    [InlineData("OpeningHours[0].OpensAt", "openingHours[0].opensAt")]
    [InlineData("id", "id")]
    [InlineData("", "")]
    public void Property_paths_become_camel_case(string path, string expected)
    {
        Assert.Equal(expected, JsonPath.ToCamelCase(path));
    }

    [Fact]
    public async Task Invalid_input_returns_400_with_field_errors_and_code()
    {
        var filter = new ValidationFilter<Sample>(new SampleValidator());
        var context = new DefaultEndpointFilterInvocationContext(
            new DefaultHttpContext(), new Sample("", [new Line(2), new Line(0)]));

        var result = await filter.InvokeAsync(context, _ => ValueTask.FromResult<object?>("next"));

        var problem = Assert.IsType<ValidationProblem>(result);
        Assert.Equal(StatusCodes.Status400BadRequest, problem.StatusCode);
        Assert.Equal(ErrorCodes.ValidationFailed, problem.ProblemDetails.Extensions[ApiProblem.CodeKey]);
        Assert.Equal(["Enter a name."], problem.ProblemDetails.Errors["name"]);
        Assert.Equal(["Quantity must be at least 1."], problem.ProblemDetails.Errors["lines[1].quantity"]);
    }

    [Fact]
    public async Task Valid_input_reaches_the_endpoint()
    {
        var filter = new ValidationFilter<Sample>(new SampleValidator());
        var context = new DefaultEndpointFilterInvocationContext(new DefaultHttpContext(), new Sample("ok", []));

        var result = await filter.InvokeAsync(context, _ => ValueTask.FromResult<object?>("next"));

        Assert.Equal("next", result);
    }
}
