using System.Text.Json;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;

namespace ShipMate.Application.Services;

public class DirectPushDetector : IDirectPushDetector
{
    private const string NoPullRequest = "NO_PULL_REQUEST";

    private readonly IGitHubAppService _gitHubAppService;
    private readonly IAuditTrail _auditTrail;
    private readonly IFeatureAssignmentRepository _assignmentRepository;
    private readonly IAuditTrailRepository _auditTrailRepository;

    public DirectPushDetector(
        IGitHubAppService gitHubAppService, IAuditTrail auditTrail, IFeatureAssignmentRepository assignmentRepository,
        IAuditTrailRepository auditTrailRepository)
    {
        _auditTrailRepository = auditTrailRepository;
        _gitHubAppService = gitHubAppService;
        _auditTrail = auditTrail;
        _assignmentRepository = assignmentRepository;
    }

    public async Task DetectAsync(Workspace workspace, FeatureAssignment assignment)
    {
        var repo = RepoOf(workspace);

        try
        {
            var defaultBranch = await _gitHubAppService.GetDefaultBranchAsync(repo.InstallationId, repo.Owner, repo.Name);
            await CheckFeatureBranchAsync(workspace, assignment, repo, defaultBranch);
        }
        catch (AppException)
        {
            // GitHub didn't answer or the App is gone (submit handles that): look again at the next submit.
        }
    }

    public async Task<MainCheck?> CheckMainAsync(Workspace workspace, MainCheck check)
    {
        var repo = RepoOf(workspace);

        try
        {
            var defaultBranch = await _gitHubAppService.GetDefaultBranchAsync(repo.InstallationId, repo.Owner, repo.Name);
            return await CheckDefaultBranchAsync(workspace, repo, defaultBranch, check);
        }
        catch (AppException)
        {
            // The bookmark only moves once every commit was looked at, so the next check covers the same commits again.
            return null;
        }
    }

    // Only the Bot moves a feature branch, so a head other than the last approved commit was pushed around it.
    private async Task CheckFeatureBranchAsync(Workspace workspace, FeatureAssignment assignment, Repo repo, string defaultBranch)
    {
        var head = await _gitHubAppService.GetBranchHeadShaAsync(repo.InstallationId, repo.Owner, repo.Name, assignment.BranchName);
        if (head is null || Same(head, assignment.LastApprovedSha) || Same(head, assignment.FlaggedHeadSha))
        {
            return;
        }

        // Nothing approved yet: the branch should still sit on the commit of the default branch it was cut from,
        // which is somewhere in main's history. Any commit beyond main's history was put there by hand.
        if (assignment.LastApprovedSha is null)
        {
            var beyondMain = await _gitHubAppService.CompareAsync(
                repo.InstallationId, repo.Owner, repo.Name, defaultBranch, head);
            if (beyondMain?.CommitShas is not { Count: > 0 })
            {
                return;
            }

            // Approved before the workspace moved to another repository and back, which forgets the approved commit.
            // Approval puts our check on a commit before it moves the branch.
            if (await _gitHubAppService.HasPassingScopeCheckAsync(repo.InstallationId, repo.Owner, repo.Name, head))
            {
                return;
            }
        }

        // The assignment was loaded before the calls to GitHub. An approval that finished meanwhile moved the branch
        // to its own commit: that is the Bot, not a push around it, and a record written now could never be taken back.
        if (Same(head, await _assignmentRepository.GetLastApprovedShaAsync(assignment.Id)))
        {
            return;
        }

        await _auditTrail.AppendAsync(workspace.Id, AuditTypes.DirectPushDetected, null, new
        {
            branch = assignment.BranchName,
            featureId = assignment.FeatureId,
            headSha = head,
            expectedSha = assignment.LastApprovedSha
        });
        assignment.FlaggedHeadSha = head;
    }

    // Everything new on the default branch must have come in through a merged pull request carrying the ShipMate check.
    private async Task<MainCheck?> CheckDefaultBranchAsync(Workspace workspace, Repo repo, string defaultBranch, MainCheck check)
    {
        // A retry looks no further than the first look did. A pull request merged after that has had no time yet to be
        // linked to its commit; the push that brought it has a check and a wait of its own.
        var head = check.IsRetry
            ? check.HeadSha
            : await _gitHubAppService.GetBranchHeadShaAsync(repo.InstallationId, repo.Owner, repo.Name, defaultBranch);
        if (head is null || Same(head, workspace.LastAuditedMainSha))
        {
            return null;
        }

        if (workspace.LastAuditedMainSha is null)
        {
            // On a retry the bookmark was forgotten meanwhile (the repository was unlinked or moved), so the commit the
            // first look saw may not even be in the repository linked now.
            var start = check.IsRetry ? null : StartingPoint(check, head);
            if (start is null)
            {
                return null;
            }

            // Kept even when the check has to wait: a submit in the meantime would otherwise start at the head and
            // never look at the commits this push brought.
            workspace.LastAuditedMainSha = start;
            if (Same(head, start))
            {
                return null;
            }
        }

        var since = await _gitHubAppService.CompareAsync(
            repo.InstallationId, repo.Owner, repo.Name, workspace.LastAuditedMainSha, head);
        if (since is null && check.IsRetry)
        {
            // Not a sure sign of rewritten history this time: the repository may have changed since the first look. A
            // check of the branch as it is now finds out.
            return null;
        }

        if (since is null)
        {
            // The commit we stopped at is gone: the history was rewritten.
            await _auditTrail.AppendAsync(workspace.Id, AuditTypes.DirectPushDetected, null, new
            {
                branch = defaultBranch,
                reason = "HISTORY_REWRITTEN",
                fromSha = workspace.LastAuditedMainSha,
                headSha = head
            });
            workspace.LastAuditedMainSha = head;
            return null;
        }

        // Nothing past the bookmark: a check that ran in between already went beyond this head. Moving the bookmark
        // back to it would have those commits checked, and recorded, a second time.
        var commits = since.CommitShas ?? [];
        if (commits.Count == 0)
        {
            return null;
        }

        var checkedPullRequests = new Dictionary<string, bool>();
        var findings = new List<(string Commit, string Reason)>();
        foreach (var commit in commits)
        {
            var reason = await WhyNotReviewedAsync(repo, commit, checkedPullRequests);
            if (reason is not null)
            {
                findings.Add((commit, reason));
            }
        }

        // GitHub links a merged pull request to its commits a moment after the merge, so a commit seen right then may
        // look like it came without one. A record can never be taken back: write nothing yet, leave the bookmark where
        // it is, and look again later.
        if (!check.IsRetry && findings.Any(f => f.Reason == NoPullRequest))
        {
            return check with { IsRetry = true, HeadSha = head };
        }

        // A check that overlapped an unlink can leave the bookmark behind what it already recorded.
        var recorded = findings.Count > 0 ? await RecordedCommitsAsync(workspace.Id) : [];

        // Written only once every commit has been looked at, so a failure half way leaves nothing to report twice.
        foreach (var (commit, reason) in findings.Where(f => !recorded.Contains(f.Commit)))
        {
            await _auditTrail.AppendAsync(workspace.Id, AuditTypes.DirectPushDetected, null, new
            {
                branch = defaultBranch,
                commitSha = commit,
                reason
            });
        }

        // Past what GitHub would list, the next look carries on from the last commit that was examined.
        workspace.LastAuditedMainSha = since.Truncated ? commits[^1] : head;
        return null;
    }

    private async Task<HashSet<string>> RecordedCommitsAsync(Guid workspaceId)
    {
        var commits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in await _auditTrailRepository.GetByTypeAsync(workspaceId, AuditTypes.DirectPushDetected))
        {
            using var payload = JsonDocument.Parse(entry.Payload);
            if (payload.RootElement.TryGetProperty("commitSha", out var sha) && sha.GetString() is { } value)
            {
                commits.Add(value);
            }
        }

        return commits;
    }

    // The very first check has no bookmark to start from, and what came before ShipMate can't be judged: a submit starts
    // at the head it sees. A push tells what the branch was just before it, so the push itself is judged. A merged pull
    // request tells nothing of the kind, and starting at the head would let through whatever came in with it: it leaves
    // the start to the push or submit that follows.
    private static string? StartingPoint(MainCheck check, string head) => check.Trigger switch
    {
        MainCheckTrigger.Submit => head,
        MainCheckTrigger.Push when IsCommit(check.Before) => check.Before,
        _ => null
    };

    // Forty zeros stand for no commit at all: the push created the branch.
    private static bool IsCommit(string? sha) => !string.IsNullOrEmpty(sha) && sha.Any(c => c != '0');

    private async Task<string?> WhyNotReviewedAsync(Repo repo, string commit, Dictionary<string, bool> passingByPullRequestHead)
    {
        var pulls = await _gitHubAppService.GetMergedPullRequestsOfCommitAsync(
            repo.InstallationId, repo.Owner, repo.Name, commit);
        if (pulls.Count == 0)
        {
            return NoPullRequest;
        }

        foreach (var pull in pulls)
        {
            if (!passingByPullRequestHead.TryGetValue(pull.HeadSha, out var passing))
            {
                passing = await _gitHubAppService.HasPassingScopeCheckAsync(
                    repo.InstallationId, repo.Owner, repo.Name, pull.HeadSha);
                passingByPullRequestHead[pull.HeadSha] = passing;
            }

            if (passing)
            {
                return null;
            }
        }

        return "NO_SCOPE_CHECK";
    }

    private static Repo RepoOf(Workspace workspace) =>
        new(workspace.GitHubInstallationId!.Value, workspace.GitHubRepoOwner!, workspace.GitHubRepoName!);

    private static bool Same(string? left, string? right) =>
        right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed record Repo(long InstallationId, string Owner, string Name);
}
