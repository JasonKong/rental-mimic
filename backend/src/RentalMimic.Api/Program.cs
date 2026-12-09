using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Reports;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.LiveBoard;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.Api.Modules.Transfers;
using RentalMimic.Api.Seed;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// seed-large builds a database of its own; the configured one is never opened.
if (args is [LargeSeedCommand.Name, ..])
{
    LargeSeedCommand.UseItsDatabase(builder.Configuration);
}

builder.Services.AddApiInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddAuthModule();
builder.Services.AddBranchesModule();
builder.Services.AddCatalogueModule();
builder.Services.AddAvailabilityModule();
builder.Services.AddCustomersModule();
builder.Services.AddPricingModule();
builder.Services.AddOrdersModule();
builder.Services.AddPaymentsModule();
builder.Services.AddBillingModule();
builder.Services.AddReportsModule();
builder.Services.AddTransfersModule();
builder.Services.AddLiveBoardModule();
builder.Services.AddShopModule();

var app = builder.Build();

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSpaFiles();
app.UseMiddleware<JsonOnlyMiddleware>();
app.UseRateLimiter();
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
api.MapPaymentsModule();
api.MapBillingModule();
api.MapReportsModule();
api.MapTransfersModule();
api.MapShopModule();
app.MapLiveBoardModule();
app.MapSpaFallback();

if (args is [LargeSeedCommand.Name, ..])
{
    Environment.ExitCode = await LargeSeedCommand.RunAsync(app.Services, Console.Out);
    return;
}

// migrate and reset do their own migrating, whatever Database:MigrateOnStartup says.
if (args is [MigrateCommand.Name, ..])
{
    Environment.ExitCode = await MigrateCommand.RunAsync(app.Services, Console.Out);
    return;
}

if (args is [ResetCommand.Name, ..])
{
    Environment.ExitCode = await ResetCommand.RunAsync(app.Services, Console.Out);
    return;
}

await app.MigrateDatabaseIfConfiguredAsync();

if (args is [SeedCommand.Name, ..])
{
    Environment.ExitCode = await SeedCommand.RunAsync(app.Services, Console.Out);
    return;
}

// The demo container seeds on start; a database that is already seeded gets nothing.
if (app.Configuration.GetValue<bool>(SeedCommand.OnStartupKey)
    && await SeedCommand.RunAsync(app.Services, Console.Out) is not 0 and var failed)
{
    Environment.ExitCode = failed;
    return;
}

await app.RunAsync();
