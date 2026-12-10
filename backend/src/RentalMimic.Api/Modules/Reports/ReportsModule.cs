namespace RentalMimic.Api.Modules.Reports;

/// <summary>
/// Management reports (M17): read-only views over what the other modules record, for region
/// managers and admins. It has no tables of its own and nothing calls it.
/// </summary>
public static class ReportsModule
{
    public static IServiceCollection AddReportsModule(this IServiceCollection services) => services;

    public static RouteGroupBuilder MapReportsModule(this RouteGroupBuilder api)
    {
        // Each report also answers `Accept: text/csv` with the same figures as a file; the spec describes the JSON.
        var reports = api.MapGroup("/reports").WithTags("Reports");
        reports.MapGet("/utilisation", UtilisationReport.GetAsync)
            .WithName("GetUtilisationReport")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem();
        reports.MapGet("/revenue", RevenueReport.GetAsync)
            .WithName("GetRevenueReport")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem();
        reports.MapGet("/repairs", RepairsReport.GetAsync)
            .WithName("GetRepairsReport")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem();
        reports.MapGet("/receivables", ReceivablesReport.GetAsync)
            .WithName("GetReceivablesReport")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }
}
