using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Branches;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiInfrastructure(builder.Configuration, builder.Environment);
builder.Services.AddBranchesModule();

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

await app.MigrateDatabaseIfConfiguredAsync();
await app.RunAsync();
