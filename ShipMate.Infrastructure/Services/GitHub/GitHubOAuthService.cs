using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using ShipMate.Application.DTOs.Auth;
using ShipMate.Application.DTOs.Workspaces;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Infrastructure.Services.GitHub;

public class GitHubOAuthService : IGitHubOAuthService
{
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;

    public GitHubOAuthService(HttpClient httpClient, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _configuration = configuration;
    }

    public Task<GitHubTokenResult> ExchangeCodeAsync(string code) =>
        RequestTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _configuration["GitHub:ClientId"]!,
            ["client_secret"] = _configuration["GitHub:ClientSecret"]!,
            ["code"] = code,
            ["redirect_uri"] = _configuration["GitHub:RedirectUri"]!
        });

    public Task<GitHubTokenResult> RefreshTokenAsync(string refreshToken) =>
        RequestTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = _configuration["GitHub:ClientId"]!,
            ["client_secret"] = _configuration["GitHub:ClientSecret"]!,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken
        });

    private async Task<GitHubTokenResult> RequestTokenAsync(Dictionary<string, string> form)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "https://github.com/login/oauth/access_token")
        {
            Content = new FormUrlEncodedContent(form)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var response = await SendAsync(request);

        var payload = await response.Content.ReadFromJsonAsync<GitHubAccessTokenPayload>()
            ?? throw new InvalidOrExpiredTokenException();

        if (payload.Error is not null || payload.AccessToken is null)
        {
            throw new InvalidOrExpiredTokenException();
        }

        var now = DateTime.UtcNow;
        return new GitHubTokenResult
        {
            AccessToken = payload.AccessToken,
            Scope = payload.Scope ?? string.Empty,
            ExpiresAt = payload.ExpiresIn.HasValue ? now.AddSeconds(payload.ExpiresIn.Value) : null,
            RefreshToken = payload.RefreshToken,
            RefreshTokenExpiresAt = payload.RefreshTokenExpiresIn.HasValue
                ? now.AddSeconds(payload.RefreshTokenExpiresIn.Value)
                : null
        };
    }

    public async Task<GitHubProfileResult> GetUserProfileAsync(string accessToken)
    {
        var profile = await SendGitHubApiRequestAsync<GitHubUserPayload>("https://api.github.com/user", accessToken)
            ?? throw new InvalidOperationException("Empty response from GitHub user endpoint.");

        var email = profile.Email;
        if (string.IsNullOrEmpty(email))
        {
            var emails = await SendGitHubApiRequestAsync<List<GitHubEmailPayload>>(
                "https://api.github.com/user/emails", accessToken) ?? [];
            email = emails.FirstOrDefault(e => e.Primary && e.Verified)?.Email;
        }

        return new GitHubProfileResult
        {
            GitHubId = profile.Id.ToString(),
            Username = profile.Login,
            Email = email,
            AvatarUrl = profile.AvatarUrl,
            Name = profile.Name
        };
    }

    public async Task<List<GitHubRepoDto>> GetUserRepositoriesAsync(string accessToken)
    {
        // shortcut: at most 1000 repositories, raise the cap if a user has more
        const int pageSize = 100;
        const int maxPages = 10;

        var repos = new List<GitHubRepoPayload>();
        for (var page = 1; page <= maxPages; page++)
        {
            var batch = await SendGitHubApiRequestAsync<List<GitHubRepoPayload>>(
                $"https://api.github.com/user/repos?per_page={pageSize}&sort=updated&page={page}", accessToken) ?? [];
            repos.AddRange(batch);
            if (batch.Count < pageSize)
            {
                break;
            }
        }

        return repos.Select(r => new GitHubRepoDto
        {
            Owner = r.Owner.Login,
            Name = r.Name,
            IsPrivate = r.Private,
            DefaultBranch = r.DefaultBranch,
            IsAdmin = r.Permissions?.Admin == true
        }).ToList();
    }

    private async Task<T?> SendGitHubApiRequestAsync<T>(string url, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.UserAgent.ParseAdd("ShipMate");

        var response = await SendAsync(request);

        return await response.Content.ReadFromJsonAsync<T>();
    }

    // A GitHub failure is our caller's problem, not a bug in the server: never let it surface as a 500.
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        try
        {
            var response = await _httpClient.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new GitHubNotConnectedException();
            }

            response.EnsureSuccessStatusCode();
            return response;
        }
        catch (HttpRequestException)
        {
            throw new GitHubRequestFailedException();
        }
    }
}
