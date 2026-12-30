using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Domain.Entities;

namespace ShipMate.Tests;

// One product definition kept in memory, for the DEFINE analysis tests.
internal sealed class InMemoryDefinitions : IProductDefinitionRepository
{
    private readonly ProductDefinition _definition;
    private readonly bool _analyzedBefore;

    public InMemoryDefinitions(ProductDefinition definition, bool analyzedBefore)
    {
        _definition = definition;
        _analyzedBefore = analyzedBefore;
    }

    public List<AiAnalysisRun> Runs { get; } = new();
    public List<Feature> RemovedFeatures { get; } = new();
    public List<FeatureDependency> AddedDependencies { get; } = new();
    public List<FeatureDependency> RemovedDependencies { get; } = new();
    public int Saves { get; private set; }

    public Task<ProductDefinition?> GetByWorkspaceIdAsync(Guid workspaceId) => Task.FromResult<ProductDefinition?>(_definition);

    // After a successful run the next one is a re-analysis, as in the database.
    public Task<bool> HasSuccessfulAnalysisRunAsync(Guid productDefinitionId) =>
        Task.FromResult(_analyzedBefore || Runs.Any(r => r.Succeeded));

    public Task AddAsync(ProductDefinition productDefinition) => Task.CompletedTask;

    public Task AddFeatureAsync(Feature feature)
    {
        _definition.Features.Add(feature);
        return Task.CompletedTask;
    }

    public void RemoveFeature(Feature feature)
    {
        RemovedFeatures.Add(feature);
        _definition.Features.Remove(feature);
    }

    public Task AddDependencyAsync(FeatureDependency dependency)
    {
        AddedDependencies.Add(dependency);
        _definition.Features.Single(f => f.Id == dependency.FeatureId).Dependencies.Add(dependency);
        return Task.CompletedTask;
    }

    public void RemoveDependency(FeatureDependency dependency)
    {
        RemovedDependencies.Add(dependency);
        _definition.Features.Single(f => f.Id == dependency.FeatureId).Dependencies.Remove(dependency);
    }

    public Task AddAnalysisRunAsync(AiAnalysisRun run)
    {
        Runs.Add(run);
        return Task.CompletedTask;
    }

    public Task<string?> GetLatestSuccessfulRawResponseAsync(Guid productDefinitionId) =>
        Task.FromResult(Runs.LastOrDefault(r => r.ProductDefinitionId == productDefinitionId && r.Succeeded)?.RawResponse);

    public Task AddChangeLogAsync(FeatureChangeLog changeLog) => Task.CompletedTask;
    public Task AddSnapshotAsync(MvpSnapshot snapshot) => Task.CompletedTask;
    public Task<MvpSnapshot?> GetLatestSnapshotAsync(Guid workspaceId) => Task.FromResult<MvpSnapshot?>(null);
    public Task<List<FeatureChangeLog>> GetChangeLogsAsync(Guid featureId) => Task.FromResult(new List<FeatureChangeLog>());

    public Task<bool> SaveChangesAsync()
    {
        Saves++;
        return Task.FromResult(true);
    }
}
