using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Seed;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddBranchesModule();
builder.Services.AddCatalogueModule();
builder.Services.AddAvailabilityModule();
builder.Services.AddCustomersModule();
builder.Services.AddPricingModule();
builder.Services.AddOrdersModule();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMiddleware<JsonOnlyMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

var api = app.MapGroup("/api").ProducesUnauthenticatedWhenSignInRequired();
api.MapHealth();
api.MapAuth();
api.MapBranchesModule();
api.MapCatalogueModule();
api.MapAvailabilityModule();
api.MapCustomersModule();
api.MapPricingModule();
api.MapOrdersModule();

await app.MigrateDatabaseIfConfiguredAsync();

if (args is [SeedCommand.Name, ..])
{
    Environment.ExitCode = await SeedCommand.RunAsync(app.Services, Console.Out);
    return;
}

await app.RunAsync();
