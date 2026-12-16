using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SupportFlow.Infrastructure;

namespace SupportFlow.Api.Controllers;

public sealed record CategoryInfo(int Id, string Name);

[ApiController, Route("api/v1/categories"), Authorize]
public sealed class CategoriesController(SupportFlowDb db) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<List<CategoryInfo>>(200)]
    [ProducesResponseType<ProblemDetails>(401)]
    public Task<List<CategoryInfo>> List(CancellationToken ct) =>
        db.Categories.Where(c => c.IsActive).OrderBy(c => c.Name)
            .Select(c => new CategoryInfo(c.Id, c.Name)).ToListAsync(ct);
}
