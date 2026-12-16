using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

namespace SupportFlow.Api;

public sealed class CurrentAccount
{
    public User User { get; internal set; } = null!;
}

public sealed record LoginUser(long Id, string FullName, Role Role);
public sealed record LoginResponse(string AccessToken, string TokenType, DateTime ExpiresAt, LoginUser User);

public sealed class JwtTokens
{
    private const string Issuer = "SupportFlow";
    private const string Audience = "SupportFlow.Api";
    private readonly SymmetricSecurityKey key;

    public JwtTokens(IConfiguration config)
    {
        var secret = Convert.FromBase64String(config["Jwt:Key"]
            ?? throw new InvalidOperationException("Configure Jwt__Key."));
        if (secret.Length < 32) throw new InvalidOperationException("A chave JWT deve ter pelo menos 32 bytes.");
        key = new SymmetricSecurityKey(secret);
    }

    public LoginResponse Issue(User user)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(15);
        var token = new JwtSecurityToken(Issuer, Audience,
        [
            new Claim("sub", user.Id.ToString()),
            new Claim("sv", user.SecurityVersion.ToString()),
            new Claim("role", user.Role.ToString()),
            new Claim("jti", Guid.NewGuid().ToString("N"))
        ], now, expires, new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new(new JwtSecurityTokenHandler().WriteToken(token), "Bearer", token.ValidTo,
            new(user.Id, user.FullName, user.Role));
    }

    public void Configure(JwtBearerOptions options)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new()
        {
            ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = key,
            ValidateIssuerSigningKey = true, ValidateLifetime = true,
            RoleClaimType = "role", ClockSkew = TimeSpan.Zero,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256]
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = ValidateAccount,
            OnChallenge = context =>
            {
                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return ApiErrors.WriteAsync(context.HttpContext, 401, "INVALID_TOKEN", "Autenticação inválida ou expirada.");
            },
            OnForbidden = context => ApiErrors.WriteAsync(context.HttpContext, 403, "FORBIDDEN",
                "Você não tem permissão para esta ação.")
        };
    }

    private static async Task ValidateAccount(TokenValidatedContext context)
    {
        var principal = context.Principal!;
        if (!long.TryParse(principal.FindFirstValue("sub"), out var id) ||
            !int.TryParse(principal.FindFirstValue("sv"), out var version))
        {
            context.Fail("Token inválido.");
            return;
        }

        var services = context.HttpContext.RequestServices;
        var user = await services.GetRequiredService<SupportFlowDb>().Users
            .SingleOrDefaultAsync(u => u.Id == id && u.IsActive && u.SecurityVersion == version,
                context.HttpContext.RequestAborted);
        if (user is null || principal.FindFirstValue("role") != user.Role.ToString())
        {
            context.Fail("Conta indisponível.");
            return;
        }
        services.GetRequiredService<CurrentAccount>().User = user;
    }
}
