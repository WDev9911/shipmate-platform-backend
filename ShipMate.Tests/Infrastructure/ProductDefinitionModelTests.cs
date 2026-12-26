using Microsoft.EntityFrameworkCore;
using ShipMate.Domain.Entities;
using ShipMate.Infrastructure.Persistence;
using Xunit;

namespace ShipMate.Tests.Infrastructure;

public class ProductDefinitionModelTests
{
    // Without it a slow analysis saves Draft over a Lock that happened while the AI was still running.
    [Fact]
    public void Status_IsAConcurrencyToken()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=unused").Options;
        using var context = new AppDbContext(options);

        var status = context.Model.FindEntityType(typeof(ProductDefinition))!.FindProperty(nameof(ProductDefinition.Status))!;

        Assert.True(status.IsConcurrencyToken);
    }
}
