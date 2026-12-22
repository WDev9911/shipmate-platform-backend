using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using ShipMate.Application.Exceptions;
using ShipMate.Infrastructure.Services.GitHub;

namespace ShipMate.Tests.Infrastructure;

public class GitHubOAuthServiceTests
{
    private sealed class Handler(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request.RequestUri!));
    }

    private static GitHubOAuthService Service(Func<Uri, HttpResponseMessage> answer) =>
        new(new HttpClient(new Handler(answer)), new ConfigurationBuilder().Build());

    private static HttpResponseMessage Repos(int from, int count) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            "[" + string.Join(",", Enumerable.Range(from, count).Select(i =>
                "{\"name\":\"repo" + i + "\",\"private\":false,\"default_branch\":\"main\",\"owner\":{\"login\":\"o\"}}")) + "]",
            Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task Repositories_PastTheFirstHundred_AreListedToo()
    {
        var service = Service(url => url.Query.EndsWith("page=1") ? Repos(0, 100) : Repos(100, 1));

        var repos = await service.GetUserRepositoriesAsync("token");

        Assert.Equal(101, repos.Count);
        Assert.Equal("repo100", repos[^1].Name);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, typeof(GitHubRequestFailedException))]
    [InlineData(HttpStatusCode.Forbidden, typeof(GitHubRequestFailedException))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(GitHubNotConnectedException))]
    public async Task AGitHubError_IsSaidAsOne(HttpStatusCode status, Type expected)
    {
        var service = Service(_ => new HttpResponseMessage(status));

        await Assert.ThrowsAsync(expected, () => service.GetUserRepositoriesAsync("token"));
    }
}
