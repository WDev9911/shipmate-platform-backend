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

    [Fact]
    public void AnsweredQuestions_AreOneJsonColumn()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=unused").Options;
        using var context = new AppDbContext(options);

        var navigation = context.Model.FindEntityType(typeof(ProductDefinition))!
            .FindNavigation(nameof(ProductDefinition.AnsweredQuestions))!;

        Assert.Equal("answered_questions", navigation.TargetEntityType.GetContainerColumnName());
    }

    // A purpose without a database name is swallowed by the log writer, and the call never reaches the usage report.
    [Fact]
    public void EveryAiCallPurpose_HasADatabaseName()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql("Host=localhost;Database=unused").Options;
        using var context = new AppDbContext(options);
        var converter = context.Model.FindEntityType(typeof(ShipMate.Domain.Entities.AiCallLog))!
            .FindProperty(nameof(ShipMate.Domain.Entities.AiCallLog.Purpose))!.GetValueConverter()!;

        foreach (var purpose in Enum.GetValues<ShipMate.Domain.Enums.AiCallPurpose>())
        {
            Assert.NotNull(converter.ConvertToProvider(purpose));
        }
    }
}
