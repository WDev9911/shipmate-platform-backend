using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Infrastructure.Services;

namespace ShipMate.Tests.Infrastructure;

public class BuildAnalysisWorkerTests
{
    [Fact]
    public async Task ManySubmissions_AreAnalysedAFewAtATime_AndAllOfThem()
    {
        var release = new TaskCompletionSource();
        var started = 0;
        var analysis = Substitute.For<IBuildAnalysisService>();
        analysis.AnalyzeAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            Interlocked.Increment(ref started);
            return release.Task;
        });
        var repository = Substitute.For<IBuildSubmissionRepository>();
        repository.GetAllAnalyzingAsync().Returns(_ => []);
        using var services = new ServiceCollection().AddSingleton(analysis).AddSingleton(repository).BuildServiceProvider();
        var queue = new BuildAnalysisQueue();
        var worker = new BuildAnalysisWorker(queue, services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<BuildAnalysisWorker>.Instance);
        var total = BuildAnalysisWorker.MaxParallelAnalyses + 2;
        for (var i = 0; i < total; i++)
        {
            queue.Enqueue(Guid.NewGuid(), Guid.NewGuid());
        }

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        var whileAllBusy = started;
        release.SetResult();
        await Task.Delay(300);
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(BuildAnalysisWorker.MaxParallelAnalyses, whileAllBusy);
        Assert.Equal(total, started);
    }
}
