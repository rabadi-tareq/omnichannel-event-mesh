using DsgOmnichannel.Api.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace DsgOmnichannel.Api.Startup;

internal static class ApiApplicationBuilderExtensions
{
    internal static WebApplication UseApiDeveloperExperience(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        return app;
    }

    internal static WebApplication UseApiPipeline(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseHttpsRedirection();
        app.UseAuthentication();
        app.UseAuthorization();

        return app;
    }

    internal static WebApplication UseApiLifetimeSignals(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        var hubContext = app.Services.GetRequiredService<IHubContext<OrderHub>>();

        lifetime.ApplicationStarted.Register(() =>
            hubContext.Clients.All.SendAsync("ServerReady"));

        lifetime.ApplicationStopping.Register(() =>
            hubContext.Clients.All.SendAsync("ServerShuttingDown"));

        return app;
    }
}
