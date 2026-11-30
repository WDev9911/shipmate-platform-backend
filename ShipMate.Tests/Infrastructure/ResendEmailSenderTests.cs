using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Infrastructure;
using ShipMate.Infrastructure.Services;

namespace ShipMate.Tests.Infrastructure;

public class ResendEmailSenderTests
{
    private sealed class FixedStatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("network down");
    }

    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("never reached");
        }
    }

    private static ResendEmailSender Sender(
        HttpMessageHandler handler, ILogger<ResendEmailSender>? logger = null, TimeSpan? timeout = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://resend.test/"), Timeout = timeout ?? TimeSpan.FromSeconds(10) },
            new ConfigurationBuilder().Build(),
            logger ?? NullLogger<ResendEmailSender>.Instance);

    [Fact]
    public async Task TrySend_ReturnsTrue_WhenResendAccepts() =>
        Assert.True(await Sender(new FixedStatusHandler(HttpStatusCode.OK)).TrySendAsync("a@b.com", "s", "<p>x</p>"));

    [Fact]
    public async Task TrySend_ReturnsFalseWithoutThrowing_WhenResendRejects() =>
        Assert.False(await Sender(new FixedStatusHandler((HttpStatusCode)422)).TrySendAsync("a@example.com", "s", "<p>x</p>"));

    [Fact]
    public async Task TrySend_ReturnsFalseWithoutThrowing_WhenNetworkFails() =>
        Assert.False(await Sender(new ThrowingHandler()).TrySendAsync("a@b.com", "s", "<p>x</p>"));

    [Fact]
    public async Task TrySend_ReturnsFalseWithoutThrowing_WhenResendDoesNotAnswer() =>
        Assert.False(await Sender(new SilentHandler(), timeout: TimeSpan.FromMilliseconds(200)).TrySendAsync("a@b.com", "s", "<p>x</p>"));

    [Fact]
    public async Task Send_StillThrowsAndLogsWhy_WhenResendDoesNotAnswer()
    {
        var logger = Substitute.For<ILogger<ResendEmailSender>>();

        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            Sender(new SilentHandler(), logger, TimeSpan.FromMilliseconds(200)).SendAsync("a@b.com", "s", "<p>x</p>"));

        var log = Assert.Single(logger.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(ILogger.Log));
        Assert.Equal(LogLevel.Warning, log.GetArguments()[0]);
        var message = log.GetArguments()[2]!.ToString()!;
        Assert.Contains("did not answer", message);
        Assert.DoesNotContain("a@b.com", message);
    }

    // The frontend gives up after 30 seconds, so the answer about a silent Resend has to come well before that.
    [Fact]
    public void Client_GivesUpOnResendAfterTenSeconds()
    {
        using var services = new ServiceCollection()
            .AddInfrastructure(new ConfigurationBuilder().Build())
            .BuildServiceProvider();

        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(IEmailSender));

        Assert.Equal(new Uri("https://api.resend.com/"), client.BaseAddress);
        Assert.Equal(TimeSpan.FromSeconds(10), client.Timeout);
    }

    // The sender still throws on a refused mail; AuthService turns that into EMAIL_DELIVERY_FAILED for verification codes.
    [Fact]
    public async Task Send_StillThrows_WhenResendRejects() =>
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Sender(new FixedStatusHandler((HttpStatusCode)422)).SendAsync("a@example.com", "s", "<p>x</p>"));
}
