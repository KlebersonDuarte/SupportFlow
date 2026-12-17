using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupportFlow.Core;

namespace SupportFlow.Api.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateCategoryRequest
{
    [Required, MaxLength(100)] public required string Name { get; init; }
    [MaxLength(300)] public string? Description { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class EditCategoryRequest : IValidatableObject
{
    [MaxLength(100)]
    public string? Name { get; init => field = value ?? throw new JsonException(); }

    [JsonIgnore] public bool HasDescription { get; private set; }

    [MaxLength(300)]
    public string? Description
    {
        get;
        init
        {
            HasDescription = true;
            field = value;
        }
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Name is null && !HasDescription || Name is not null && string.IsNullOrWhiteSpace(Name))
            yield return new ValidationResult("O campo nome ou descrição deve ser informado.", [nameof(Name)]);
    }
}

public sealed record AdminCategory(int Id, string Name, string? Description, bool IsActive)
{
    public static AdminCategory From(Category category) =>
        new(category.Id, category.Name, category.Description, category.IsActive);
}

public sealed record CategoryPage(AdminCategory[] Items, int Page, int PageSize, int TotalCount, int TotalPages);

[ApiController, Route("api/v1/admin/categories"), Authorize(Roles = nameof(Role.Admin))]
[ProducesResponseType<ProblemDetails>(400), ProducesResponseType<ProblemDetails>(401)]
[ProducesResponseType<ProblemDetails>(403)]
public sealed class AdminCategoriesController(IAdministrationStore store, CurrentAccount account) : ControllerBase
{
    [HttpGet, ProducesResponseType<CategoryPage>(200)]
    public async Task<CategoryPage> List(CancellationToken ct, [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20)
    {
        var result = await store.CategoriesAsync(page, pageSize, ct);
        return new(result.Items.Select(AdminCategory.From).ToArray(), page, pageSize, result.Total,
            (int)Math.Ceiling((double)result.Total / pageSize));
    }

    [HttpPost, Consumes("application/json")]
    [ProducesResponseType<AdminCategory>(201), ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Create(CreateCategoryRequest request, CancellationToken ct)
    {
        var category = new Category { Name = request.Name.Trim(), Description = request.Description?.Trim() };
        var result = await store.CreateCategoryAsync(account.User, category, ct);
        if (result.Error is { } error) return ApiErrors.Administration(HttpContext, error);
        return StatusCode(201, AdminCategory.From(result.Value!));
    }

    [HttpPatch("{id}"), Consumes("application/json")]
    [ProducesResponseType<AdminCategory>(200), ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Edit([Range(1, int.MaxValue)] int id, EditCategoryRequest request,
        CancellationToken ct)
    {
        var result = await store.EditCategoryAsync(account.User, id,
            new(request.Name, request.HasDescription, request.Description), ct);
        if (result.Error is { } error) return ApiErrors.Administration(HttpContext, error);
        return Ok(AdminCategory.From(result.Value!));
    }

    [HttpPost("{id}/activate"), ProducesResponseType(204), ProducesResponseType<ProblemDetails>(404)]
    public Task<IActionResult> Activate([Range(1, int.MaxValue)] int id, CancellationToken ct) =>
        SetActive(id, true, ct);

    [HttpPost("{id}/deactivate"), ProducesResponseType(204), ProducesResponseType<ProblemDetails>(404)]
    public Task<IActionResult> Deactivate([Range(1, int.MaxValue)] int id, CancellationToken ct) =>
        SetActive(id, false, ct);

    private async Task<IActionResult> SetActive(int id, bool active, CancellationToken ct)
    {
        var result = await store.SetCategoryActiveAsync(account.User, id, active, ct);
        if (result.Error is { } error) return ApiErrors.Administration(HttpContext, error);
        return NoContent();
    }
}
