using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Branches;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddBranchesModule();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMiddleware<JsonOnlyMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api");
api.MapHealth();
api.MapAuth();
api.MapBranchesModule();

await app.MigrateDatabaseIfConfiguredAsync();
await app.RunAsync();
