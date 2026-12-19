using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateUserRequest
{
    [Required, MaxLength(150)] public required string FullName { get; init; }
    [Required, EmailAddress, MaxLength(254)] public required string Email { get; init; }
    [Required] public required string Password { get; init; }
    [Required, EnumDataType(typeof(Role))] public required Role Role { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class EditUserRequest : IValidatableObject
{
    [MaxLength(150)]
    public string? FullName { get; init => field = value ?? throw new JsonException(); }

    [EmailAddress, MaxLength(254)]
    public string? Email { get; init => field = value ?? throw new JsonException(); }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (FullName is null && Email is null || FullName is not null && string.IsNullOrWhiteSpace(FullName))
            yield return new ValidationResult("Informe um nome válido ou um e-mail.", [nameof(FullName)]);
    }
}

public sealed record AdminUser(long Id, string FullName, string Email, Role Role, bool IsActive, DateTime CreatedAt)
{
    public static AdminUser From(User user) => new(user.Id, user.FullName, user.Email, user.Role, user.IsActive,
        DateTime.SpecifyKind(user.CreatedAt, DateTimeKind.Utc));
}

public sealed record UserPage(AdminUser[] Items, int Page, int PageSize, int TotalCount, int TotalPages);

[ApiController, Route("api/v1/admin/users"), Authorize(Roles = nameof(Role.Admin))]
[ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(401)]
[ProducesResponseType<ProblemDetails>(403)]
public sealed class AdminUsersController(IAdministrationStore store, CurrentAccount account,
    IPasswordHasher<User> hasher) : ControllerBase
{
    [HttpGet, ProducesResponseType<UserPage>(200)]
    public async Task<UserPage> List(CancellationToken ct, [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        var result = await store.UsersAsync(page, pageSize, ct);
        return new(result.Items.Select(AdminUser.From).ToArray(), page, pageSize, result.Total,
            (int)Math.Ceiling((double)result.Total / pageSize));
    }

    [HttpGet("{id}"), ProducesResponseType<AdminUser>(200), ProducesResponseType<ProblemDetails>(404)]
    public async Task<IActionResult> Get([Range(1, long.MaxValue)] long id, CancellationToken ct)
    {
        var user = await store.UserAsync(id, ct);
        if (user is null) return ApiErrors.Administration(HttpContext, AdminError.NotFound);
        return Ok(AdminUser.From(user));
    }

    [HttpPost, Consumes("application/json")]
    [ProducesResponseType<AdminUser>(201), ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Create(CreateUserRequest request, CancellationToken ct)
    {
        var user = new User
        {
            FullName = request.FullName.Trim(), Email = request.Email.Trim(), Role = request.Role
        };
        user.PasswordHash = hasher.HashPassword(user, request.Password);
        var result = await store.CreateUserAsync(account.User, user, ct);
        if (result.Error is { } error) return ApiErrors.Administration(HttpContext, error);
        var path = Url.Action(nameof(Get), new { id = user.Id })
            ?? throw new InvalidOperationException("User route not found.");
        return Created(path, AdminUser.From(user));
    }

    [HttpPatch("{id}"), Consumes("application/json")]
    [ProducesResponseType<AdminUser>(200), ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Edit([Range(1, long.MaxValue)] long id, EditUserRequest request,
        CancellationToken ct)
    {
        var result = await store.EditUserAsync(account.User, id, new(request.FullName, request.Email), ct);
        if (result.Error is { } error) return ApiErrors.Administration(HttpContext, error);
        return Ok(AdminUser.From(result.Value!));
    }

    [HttpPost("{id}/activate"), ProducesResponseType(204), ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public Task<IActionResult> Activate([Range(1, long.MaxValue)] long id, CancellationToken ct) =>
        SetActive(id, true, ct);

    [HttpPost("{id}/deactivate"), ProducesResponseType(204), ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public Task<IActionResult> Deactivate([Range(1, long.MaxValue)] long id, CancellationToken ct) =>
        SetActive(id, false, ct);

    private async Task<IActionResult> SetActive(long id, bool active, CancellationToken ct)
    {
        var result = await store.SetUserActiveAsync(account.User, id, active, ct);
        if (result.Error is { } error) return ApiErrors.Administration(HttpContext, error);
        return NoContent();
    }
}
