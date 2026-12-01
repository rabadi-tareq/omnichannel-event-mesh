using DsgOmnichannel.Api.Security;
using DsgOmnichannel.Infrastructure.Messaging;

namespace DsgOmnichannel.Api.Configuration;

internal static class OptionsServiceCollectionExtensions
{
    internal static IServiceCollection AddApiOptions(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services
            .AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(options => !string.IsNullOrWhiteSpace(options.Issuer), "Jwt:Issuer must not be empty.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.Audience), "Jwt:Audience must not be empty.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.SigningKey), "Jwt:SigningKey must not be empty.")
            .ValidateOnStart();

        services.AddRabbitMqOptions(configuration);

        return services;
    }
}
