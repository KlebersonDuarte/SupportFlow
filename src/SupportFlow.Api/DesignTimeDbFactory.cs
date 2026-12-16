using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using SupportFlow.Infrastructure;

namespace SupportFlow.Api;

public sealed class DesignTimeDbFactory : IDesignTimeDbContextFactory<SupportFlowDb>
{
    public SupportFlowDb CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<SupportFlowDb>()
            .UseSqlServer("Server=localhost,14339;Database=SupportFlow;Integrated Security=True")
            .Options);
}
