using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Infrastructure.Services.Ai;

namespace ShipMate.Tests.Infrastructure;

// Every way out of a Gemini call leaves exactly one log line with the right outcome, and a cancellation stays a
// cancellation (it is not turned into "provider unavailable", so BUILD can run the analysis again after a restart).
public class GeminiAiGatewayTests
{
    private const string Model = "gemini-configured";
    private readonly List<AiCallLog> _logged = [];
    private readonly IAiCallLogWriter _writer = Substitute.For<IAiCallLogWriter>();

    public GeminiAiGatewayTests()
    {
        _writer.WriteAsync(Arg.Do<AiCallLog>(_logged.Add)).Returns(Task.CompletedTask);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            answer(request, cancellationToken);
    }

    // Waits no time at all, and remembers how long it was asked to wait. With OnWait set, the wait never ends by itself.
    private sealed class InstantTimeProvider : TimeProvider
    {
        public List<TimeSpan> Waits { get; } = [];
        public Action? OnWait { get; set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Waits.Add(dueTime);
            if (OnWait is null)
            {
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }
            else
            {
                OnWait();
            }

            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private readonly InstantTimeProvider _time = new();

    private GeminiAiGateway Gateway(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) =>
        new(new HttpClient(new FakeHandler(answer)) { BaseAddress = new Uri("https://gemini.test/") },
            Options.Create(new GeminiOptions { Model = Model, ApiKey = "k" }), _writer, Substitute.For<ILogger<GeminiAiGateway>>(),
            _time);

    // Answers each call with the next status of the list; the last one again once the list runs out.
    private GeminiAiGateway AnsweringInTurn(params HttpStatusCode[] statuses)
    {
        var calls = 0;
        return Gateway((_, _) =>
        {
            var status = statuses[Math.Min(calls++, statuses.Length - 1)];
            var body = status == HttpStatusCode.OK ? Good : "{\"error\":\"x\"}";
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        });
    }

    private GeminiAiGateway Answering(HttpStatusCode status, string body) =>
        Gateway((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") }));

    private static AiJsonRequest Request(AiCallPurpose purpose = AiCallPurpose.BuildAnalysis) =>
        new() { Purpose = purpose, SystemInstruction = "s", UserPrompt = "u", JsonSchema = "{\"type\":\"object\"}" };

    private const string Good = """
        {
          "candidates": [ { "content": { "parts": [ { "text": "thinking", "thought": true }, { "text": "{\"ok\":true}" } ] }, "finishReason": "STOP" } ],
          "modelVersion": "gemini-2.5-flash-001",
          "usageMetadata": { "promptTokenCount": 120, "candidatesTokenCount": 30, "thoughtsTokenCount": 15 }
        }
        """;

    [Fact]
    public async Task Success_ReturnsTheJson_AndLogsTheModelTokensAndPurpose()
    {
        var response = await Answering(HttpStatusCode.OK, Good).GenerateJsonAsync(Request(AiCallPurpose.ComplexityScoring));

        Assert.Equal("{\"ok\":true}", response.Json);
        var log = Assert.Single(_logged);
        Assert.Equal(AiCallOutcome.Succeeded, log.Outcome);
        Assert.Equal(AiCallPurpose.ComplexityScoring, log.Purpose);
        Assert.Equal("gemini-2.5-flash-001", log.Model);
        Assert.Equal(120, log.InputTokens);
        Assert.Equal(30, log.OutputTokens);
        Assert.Equal(15, log.ThinkingTokens);
        Assert.True(log.DurationMs >= 0);
    }

    [Fact]
    public async Task Success_WithoutUsageOrModelVersion_LogsTheConfiguredModelAndNoTokens()
    {
        const string bare = """{ "candidates": [ { "content": { "parts": [ { "text": "{}" } ] }, "finishReason": "STOP" } ] }""";

        await Answering(HttpStatusCode.OK, bare).GenerateJsonAsync(Request());

        var log = Assert.Single(_logged);
        Assert.Equal(Model, log.Model);
        Assert.Null(log.InputTokens);
        Assert.Null(log.OutputTokens);
        Assert.Null(log.ThinkingTokens);
    }

    [Fact]
    public async Task TooManyRequests_IsRateLimited()
    {
        await Assert.ThrowsAsync<AiRateLimitedException>(() =>
            Answering(HttpStatusCode.TooManyRequests, "{}").GenerateJsonAsync(Request()));

        var log = Assert.Single(_logged);
        Assert.Equal(AiCallOutcome.RateLimited, log.Outcome);
        Assert.Equal(Model, log.Model);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task AnErrorStatus_IsProviderUnavailable(HttpStatusCode status)
    {
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() =>
            Answering(status, "{\"error\":\"x\"}").GenerateJsonAsync(Request()));

        Assert.Equal(AiCallOutcome.ProviderUnavailable, Assert.Single(_logged).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, true)]
    [InlineData(HttpStatusCode.BadGateway, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.GatewayTimeout, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    public async Task OnlyAServerError_IsTransient(HttpStatusCode status, bool transient)
    {
        var ex = await Assert.ThrowsAsync<AiProviderUnavailableException>(() =>
            Answering(status, "{\"error\":\"x\"}").GenerateJsonAsync(Request()));

        Assert.Equal(transient, ex.Transient);
    }

    // ---------- trying again after a server error (DEFINE only) ----------

    [Fact]
    public async Task Define_AServerErrorThenAnAnswer_TriesAgainAndReturnsTheAnswer()
    {
        var response = await AnsweringInTurn(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)
            .GenerateJsonAsync(Request(AiCallPurpose.DefineAnalysis));

        Assert.Equal("{\"ok\":true}", response.Json);
        Assert.Equal([AiCallOutcome.ProviderUnavailable, AiCallOutcome.Succeeded], _logged.Select(l => l.Outcome));
        Assert.Equal([TimeSpan.FromSeconds(10)], _time.Waits);
    }

    [Fact]
    public async Task Define_ServerErrorsEveryTime_GivesUpAfterTwoMoreTries_WaitingLongerEachTime()
    {
        var ex = await Assert.ThrowsAsync<AiProviderUnavailableException>(() =>
            AnsweringInTurn(HttpStatusCode.ServiceUnavailable).GenerateJsonAsync(Request(AiCallPurpose.DefineAnalysis)));

        Assert.True(ex.Transient);
        Assert.Equal(3, _logged.Count);
        Assert.All(_logged, l => Assert.Equal(AiCallOutcome.ProviderUnavailable, l.Outcome));
        Assert.Equal([TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)], _time.Waits);
        Assert.True(_time.Waits.Sum(w => w.TotalSeconds) <= 60);
    }

    [Fact]
    public async Task Define_AnErrorThatIsNotTransient_IsNotTriedAgain()
    {
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() =>
            AnsweringInTurn(HttpStatusCode.BadRequest, HttpStatusCode.OK).GenerateJsonAsync(Request(AiCallPurpose.DefineAnalysis)));

        Assert.Single(_logged);
        Assert.Empty(_time.Waits);
    }

    [Fact]
    public async Task Define_TheProvidersRateLimit_IsNotTriedAgain()
    {
        await Assert.ThrowsAsync<AiRateLimitedException>(() =>
            AnsweringInTurn(HttpStatusCode.TooManyRequests, HttpStatusCode.OK).GenerateJsonAsync(Request(AiCallPurpose.DefineAnalysis)));

        Assert.Equal(AiCallOutcome.RateLimited, Assert.Single(_logged).Outcome);
        Assert.Empty(_time.Waits);
    }

    [Fact]
    public async Task Define_ATimeout_IsNotTriedAgain()
    {
        var calls = 0;
        var gateway = Gateway((_, _) =>
        {
            calls++;
            throw new TaskCanceledException("HttpClient.Timeout");
        });

        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => gateway.GenerateJsonAsync(Request(AiCallPurpose.DefineAnalysis)));

        Assert.Equal(1, calls);
        Assert.Empty(_time.Waits);
    }

    [Theory]
    [InlineData(AiCallPurpose.BuildAnalysis)]
    [InlineData(AiCallPurpose.ComplexityScoring)]
    [InlineData(AiCallPurpose.PersonaConflict)]
    [InlineData(AiCallPurpose.VerifyCategory)]
    public async Task OtherFlows_AServerError_IsNotTriedAgain(AiCallPurpose purpose)
    {
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() =>
            AnsweringInTurn(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK).GenerateJsonAsync(Request(purpose)));

        Assert.Single(_logged);
        Assert.Empty(_time.Waits);
    }

    [Fact]
    public async Task Define_CancelledWhileWaitingToTryAgain_StaysACancellation_WithoutAnotherCall()
    {
        using var cancel = new CancellationTokenSource();
        _time.OnWait = cancel.Cancel;

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AnsweringInTurn(HttpStatusCode.ServiceUnavailable).GenerateJsonAsync(Request(AiCallPurpose.DefineAnalysis), cancel.Token));

        Assert.IsNotType<AiProviderUnavailableException>(ex);
        Assert.Equal(AiCallOutcome.ProviderUnavailable, Assert.Single(_logged).Outcome);
    }

    [Fact]
    public async Task ANetworkError_IsProviderUnavailable()
    {
        var gateway = Gateway((_, _) => throw new HttpRequestException("connection refused"));

        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => gateway.GenerateJsonAsync(Request()));

        Assert.Equal(AiCallOutcome.ProviderUnavailable, Assert.Single(_logged).Outcome);
    }

    [Fact]
    public async Task ATimeout_NobodyCancelled_IsProviderUnavailable()
    {
        var gateway = Gateway((_, _) => throw new TaskCanceledException("HttpClient.Timeout"));

        await Assert.ThrowsAsync<AiProviderUnavailableException>(() => gateway.GenerateJsonAsync(Request()));

        Assert.Equal(AiCallOutcome.ProviderUnavailable, Assert.Single(_logged).Outcome);
    }

    // L9: shutting down the app in the middle of a BUILD analysis used to mark the submission Failed.
    [Fact]
    public async Task ACancellationAskedForByTheCaller_StaysACancellation_AndIsLoggedAsCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var gateway = Gateway(async (_, token) =>
        {
            cancel.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gateway.GenerateJsonAsync(Request(), cancel.Token));

        Assert.IsNotType<AiProviderUnavailableException>(ex);
        Assert.Equal(AiCallOutcome.Cancelled, Assert.Single(_logged).Outcome);
    }

    [Fact]
    public async Task ABodyThatIsNotJson_IsProviderUnavailable_NotARawJsonError()
    {
        await Assert.ThrowsAsync<AiProviderUnavailableException>(() =>
            Answering(HttpStatusCode.OK, "<html>bad gateway</html>").GenerateJsonAsync(Request()));

        Assert.Equal(AiCallOutcome.ProviderUnavailable, Assert.Single(_logged).Outcome);
    }

    [Theory]
    [InlineData("""{ "candidates": [ { "content": { "parts": [ { "text": "{\"cut" } ] }, "finishReason": "MAX_TOKENS" } ], "usageMetadata": { "promptTokenCount": 9 } }""")]
    [InlineData("""{ "candidates": [ { "content": { "parts": [ { "text": "  " } ] }, "finishReason": "STOP" } ] }""")]
    [InlineData("""{ "promptFeedback": { "blockReason": "SAFETY" } }""")]
    public async Task NoUsableOutput_IsInvalidOutput(string body)
    {
        await Assert.ThrowsAsync<AiOutputInvalidException>(() => Answering(HttpStatusCode.OK, body).GenerateJsonAsync(Request()));

        Assert.Equal(AiCallOutcome.InvalidOutput, Assert.Single(_logged).Outcome);
    }

    [Fact]
    public async Task InvalidOutput_StillKeepsTheTokensItCost()
    {
        const string body = """{ "candidates": [ { "content": { "parts": [ { "text": "{\"cut" } ] }, "finishReason": "MAX_TOKENS" } ], "usageMetadata": { "promptTokenCount": 9, "candidatesTokenCount": 4000 } }""";

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => Answering(HttpStatusCode.OK, body).GenerateJsonAsync(Request()));

        var log = Assert.Single(_logged);
        Assert.Equal(9, log.InputTokens);
        Assert.Equal(4000, log.OutputTokens);
    }

    [Fact]
    public async Task TheLogHoldsNoPromptNoAnswerAndNoWorkspace()
    {
        await Answering(HttpStatusCode.OK, Good).GenerateJsonAsync(Request());

        var properties = typeof(AiCallLog).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(properties, p => p.Contains("Prompt") || p.Contains("Json") || p.Contains("Workspace") || p.Contains("User"));
    }

    // ---------- the writer ----------

    [Fact]
    public async Task Writer_WhenTheDatabaseFails_SwallowsTheErrorSoTheCallIsNotFailed()
    {
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ => throw new InvalidOperationException("database down"));
        var writer = new AiCallLogWriter(scopes, Substitute.For<ILogger<AiCallLogWriter>>());

        await writer.WriteAsync(new AiCallLog { Purpose = AiCallPurpose.BuildAnalysis, Model = Model });
    }
}
