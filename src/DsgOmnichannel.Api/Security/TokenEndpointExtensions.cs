using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DsgOmnichannel.Api.Security;

internal sealed record TokenRequest(string? UserId);

internal static class TokenEndpointExtensions
{
    /// <summary>
    /// Development-only token issuer so the POC can exercise JWT authentication without an identity provider.
    /// </summary>
    internal static IEndpointRouteBuilder MapDevelopmentTokenEndpoint(this IEndpointRouteBuilder endpoints)
    {
        var environment = endpoints.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        if (!environment.IsDevelopment())
            return endpoints;

        endpoints.MapPost("/api/auth/token", (TokenRequest? request, IOptions<JwtOptions> jwtOptions) =>
        {
            var options = jwtOptions.Value;
            var userId = string.IsNullOrWhiteSpace(request?.UserId) ? "customer-001" : request.UserId;

            var token = new JwtSecurityToken(
                options.Issuer,
                options.Audience,
                [new Claim("sub", userId), new Claim(ClaimTypes.Role, "Customer")],
                expires: DateTime.UtcNow.AddHours(8),
                signingCredentials: new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey)),
                    SecurityAlgorithms.HmacSha256));

            return Results.Ok(new { access_token = new JwtSecurityTokenHandler().WriteToken(token) });
        }).AllowAnonymous();

        return endpoints;
    }
}
