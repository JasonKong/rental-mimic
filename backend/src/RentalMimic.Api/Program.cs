using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGroup("/api").MapHealth();

await app.MigrateDatabaseIfConfiguredAsync();
await app.RunAsync();
