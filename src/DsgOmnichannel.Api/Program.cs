using DsgOmnichannel.Api.Endpoints;
using DsgOmnichannel.Api.Startup;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiCore();
builder.Services.AddApiConfiguration(builder.Configuration);
builder.Services.AddApiInfrastructure(builder.Configuration);
builder.Services.AddApiMessaging();
builder.Services.AddApiSecurity();

var app = builder.Build();

await app.UseApiDatabaseBootstrapAsync();
app.UseApiDeveloperExperience();
app.UseApiPipeline();
app.UseApiLifetimeSignals();
app.MapApiEndpoints();

app.Run();

// Required for WebApplicationFactory<Program> in integration tests
public partial class Program { }
