using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DsgOmnichannel.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMQ";

    public string Host { get; set; } = "localhost";

    public string VirtualHost { get; set; } = "/";

    public string Username { get; set; } = "guest";

    public string Password { get; set; } = "guest";
}

public static class RabbitMqOptionsServiceCollectionExtensions
{
    /// <summary>
    /// Binds and validates the shared RabbitMQ settings used by both the Api and Worker hosts.
    /// </summary>
    public static IServiceCollection AddRabbitMqOptions(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .PostConfigure(options =>
            {
                if (string.IsNullOrWhiteSpace(options.VirtualHost))
                {
                    options.VirtualHost = "/";
                }
                else if (!options.VirtualHost.StartsWith('/'))
                {
                    options.VirtualHost = $"/{options.VirtualHost}";
                }
            })
            .Validate(options => !string.IsNullOrWhiteSpace(options.Host), "RabbitMQ:Host must not be empty.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Username), "RabbitMQ:Username must not be empty.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Password), "RabbitMQ:Password must not be empty.")
            .ValidateOnStart();

        return services;
    }
}
