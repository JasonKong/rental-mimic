using RentalMimic.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

var app = builder.Build();

app.MapGroup("/api").MapHealth();

app.Run();
