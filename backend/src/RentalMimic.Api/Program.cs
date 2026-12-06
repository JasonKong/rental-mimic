using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Auth;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiInfrastructure(builder.Configuration, builder.Environment);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMiddleware<JsonOnlyMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

var api = app.MapGroup("/api");
api.MapHealth();
api.MapAuth();

await app.MigrateDatabaseIfConfiguredAsync();
await app.RunAsync();
