using NSubstitute;
using ShipMate.Application.Ai.Build;
using ShipMate.Application.Ai.Lock;
using ShipMate.Application.Ai.Verify;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;

namespace ShipMate.Tests.Application;

/// <summary>What is sent to the AI reads as it was written, not as \uXXXX codes.</summary>
public class AiPromptEncodingTests
{
    private const string Vietnamese = "Huỷ lịch đã đặt";
    private static readonly string Escape = (char)92 + "u";

    // The answer is not what is tested here: the client refuses it after the prompt has been sent.
    private static async Task<string> PromptSentBy(Func<IAiGateway, Task> call)
    {
        var gateway = Substitute.For<IAiGateway>();
        var prompt = string.Empty;
        gateway.GenerateJsonAsync(Arg.Do<AiJsonRequest>(r => prompt = r.UserPrompt), Arg.Any<CancellationToken>())
            .Returns(new AiJsonResponse { Json = "not json", Model = "m" });

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => call(gateway));
        return prompt;
    }

    private static void ReadsAsWritten(string prompt)
    {
        Assert.Contains(Vietnamese, prompt);
        Assert.DoesNotContain(Escape, prompt);
    }

    [Fact]
    public async Task Verify() => ReadsAsWritten(await PromptSentBy(gateway => VerificationCategoryClient.SortAsync(
        gateway, [new SnapshotFeature { FeatureId = Guid.NewGuid(), Name = Vietnamese }], CancellationToken.None)));

    [Fact]
    public async Task PersonaConflict() => ReadsAsWritten(await PromptSentBy(gateway => PersonaConflictClient.CheckAsync(
        gateway, new PersonaConflictInput { Feature = new PersonaConflictFeatureInput { Name = Vietnamese } },
        CancellationToken.None)));

    [Fact]
    public async Task ChallengeDraft() => ReadsAsWritten(await PromptSentBy(gateway => ChallengeDraftClient.DraftAsync(
        gateway, new ChallengeDraftInput { Name = Vietnamese }, CancellationToken.None)));

    [Fact]
    public async Task BuildAnalysis_AlsoSendsTheCodeAsItIs()
    {
        const string patch = "+ if (a < b && c > 0) { return \"x\"; }";

        var prompt = await PromptSentBy(gateway => BuildAnalysisClient.AnalyzeAsync(
            gateway,
            new BuildAnalysisInput
            {
                Feature = new BuildFeatureInput { Id = "1", Name = Vietnamese },
                Diff = [new BuildDiffFileInput { File = "a.cs", Status = "modified", Patch = patch }]
            },
            CancellationToken.None));

        ReadsAsWritten(prompt);
        Assert.Contains("a < b && c > 0", prompt);
    }
}
