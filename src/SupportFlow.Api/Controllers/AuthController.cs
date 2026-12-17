using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

namespace SupportFlow.Api.Controllers;

public sealed class LoginRequest
{
    [Required, EmailAddress, MaxLength(254)] public required string Email { get; init; }
    [Required] public required string Password { get; init; }
}

public sealed record Profile(long Id, string FullName, string Email, Role Role);

[ApiController, Route("api/v1/auth"), Authorize]
public sealed class AuthController(SupportFlowDb db, IPasswordHasher<User> hasher,
    JwtTokens tokens, CurrentAccount account) : ControllerBase
{
    [HttpPost("login"), AllowAnonymous]
    [ProducesResponseType<LoginResponse>(200)]
    [ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(401)]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Email == request.Email.Trim(), ct);
        if (user is null || !user.IsActive ||
            hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
            return ApiErrors.Result(HttpContext, 401, "INVALID_CREDENTIALS", "E-mail ou senha inválidos.");

        return tokens.Issue(user);
    }

    [HttpGet("me")]
    [ProducesResponseType<Profile>(200)]
    [ProducesResponseType<ProblemDetails>(401)]
    public Profile Me() => new(account.User.Id, account.User.FullName, account.User.Email, account.User.Role);

    [HttpPost("logout")]
    [ProducesResponseType(204), ProducesResponseType<ProblemDetails>(401)]
    public async Task<IActionResult> Logout([FromServices] IAdministrationStore accounts, CancellationToken ct)
    {
        if (!await accounts.LogoutAsync(account.User, ct))
            return ApiErrors.Result(HttpContext, 401, "INVALID_TOKEN", "Autenticação inválida ou expirada.");
        return NoContent();
    }
}
