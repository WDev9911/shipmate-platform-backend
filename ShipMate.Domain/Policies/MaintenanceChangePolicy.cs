using ShipMate.Domain.ValueObjects;

namespace ShipMate.Domain.Policies;

/// <summary>
/// BUILD Rule Engine (layer 1): when new commits are only maintenance, the AI is skipped. A commit message alone never
/// qualifies: the diff must also contain no executable code, so a "refactor" message can't hide new logic.
/// </summary>
public static class MaintenanceChangePolicy
{
    /// <summary>The words in use until an administrator sets others; also what the settings row starts with.</summary>
    public static readonly IReadOnlyList<string> DefaultPatterns = ["fix typo", "refactor", "bump version", "format code"];

    // These start real code too (#include, *ptr, --counter), so only count when a space or the end follows.
    private static readonly string[] SpacedCommentMarks = ["#", "*", "--"];

    public static bool IsMaintenanceOnly(
        IReadOnlyCollection<string> commitMessages, IReadOnlyCollection<ChangedFile> files, IReadOnlyCollection<string> patterns) =>
        commitMessages.Count > 0
        && commitMessages.All(message => IsMaintenanceMessage(message, patterns))
        && files.All(HasNoLogicChange);

    /// <summary>A message counts when it contains one of the patterns, whatever the case: "fix" matches every message with "fix".</summary>
    private static bool IsMaintenanceMessage(string message, IReadOnlyCollection<string> patterns) =>
        patterns.Any(pattern => message.Contains(pattern, StringComparison.OrdinalIgnoreCase));

    private static bool HasNoLogicChange(ChangedFile file) =>
        IsConfigOrDocPath(file.Path) || (file.Patch is not null && IsOnlyWhitespaceOrComments(file.Patch));

    private static bool IsComment(string content) =>
        content.StartsWith("//", StringComparison.Ordinal)
        || content is "*/" or "-->"
        || IsBlockComment(content, "/*", "*/")
        || IsBlockComment(content, "<!--", "-->")
        || SpacedCommentMarks.Any(mark =>
            content == mark || content.StartsWith(mark + " ", StringComparison.Ordinal));

    // A line that opens a block comment is a comment only if nothing else is on it: "/* x */ run();" is code.
    private static bool IsBlockComment(string content, string open, string close)
    {
        if (!content.StartsWith(open, StringComparison.Ordinal))
        {
            return false;
        }

        var end = content.IndexOf(close, open.Length, StringComparison.Ordinal);
        return end < 0 || end + close.Length == content.Length;
    }

    // Only a file that cannot run counts: "README.exe" or "docs/build.js" is still code.
    private static bool IsConfigOrDocPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        var name = normalized[(normalized.LastIndexOf('/') + 1)..];
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var isTextDoc = extension is ".md" or ".markdown" or ".txt" or ".rst";

        return name == ".gitignore"
            || ((name.StartsWith("README", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase))
                && (extension.Length == 0 || isTextDoc))
            || (normalized.StartsWith("docs/", StringComparison.OrdinalIgnoreCase)
                && (isTextDoc || extension is ".png" or ".jpg" or ".jpeg" or ".gif"));
    }

    // Blank lines and comment lines are ignored; what remains must read the same before and after once whitespace
    // is removed, so re-indenting or reflowing code passes but changing a token doesn't.
    private static bool IsOnlyWhitespaceOrComments(string patch)
    {
        var removed = new System.Text.StringBuilder();
        var added = new System.Text.StringBuilder();

        foreach (var line in patch.Split('\n'))
        {
            if (line.Length == 0 || line[0] is not ('+' or '-'))
            {
                continue;
            }

            var content = line[1..].Trim();
            if (content.Length == 0 || IsComment(content))
            {
                continue;
            }

            (line[0] == '-' ? removed : added).Append(string.Concat(content.Where(c => !char.IsWhiteSpace(c))));
        }

        return removed.ToString() == added.ToString();
    }
}
