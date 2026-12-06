namespace RentalMimic.Api.Modules.Branches;

public static class BranchesModule
{
    public static IServiceCollection AddBranchesModule(this IServiceCollection services) =>
        services.AddScoped<IBranchCalendar, BranchCalendarService>();

    public static RouteGroupBuilder MapBranchesModule(this RouteGroupBuilder api) =>
        api.MapRegions().MapBranches().MapBranchSchedules();
}
