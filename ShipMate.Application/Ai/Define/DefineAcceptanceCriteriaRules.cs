using System.Text;
using System.Text.RegularExpressions;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Ai.Define;

/// <summary>What was changed or noticed while cleaning the acceptance criteria of one analysis.</summary>
public record DefineAcceptanceCriteriaReport(
    int EdgeCasesOnNotRequired,
    int ExtraEdgeCases,
    int LeakedEdgeCases,
    int OpeningsRewritten,
    int TooLong,
    int WrongLanguageLines,
    int FeaturesWithTechnicalWords)
{
    public bool IsClean =>
        EdgeCasesOnNotRequired == 0 && ExtraEdgeCases == 0 && LeakedEdgeCases == 0 && OpeningsRewritten == 0
        && TooLong == 0 && WrongLanguageLines == 0 && FeaturesWithTechnicalWords == 0;
}

/// <summary>
/// What the prompt can't make the AI do reliably about acceptance criteria, done on its answer before anything is
/// saved: at most one edge case, none on a feature that is not required, none about something deleted, cancelled,
/// invalid or past unless the customer brings it up, and every line opening with "When". Then the lines and the edge
/// case are put together into the text that is saved, each on a line of its own starting with "- ".
/// The language and technical words are only counted, never refused: a customer's own feature name may say "API".
/// </summary>
public static partial class DefineAcceptanceCriteriaRules
{
    public const string LinePrefix = "- ";
    public const string Opening = "When";

    // A line longer than this is still saved, only counted: the prompt asks for less, and so far the AI kept to it.
    public const int AdvisedMaxLength = 600;

    private const string VietnameseOpening = "Khi";
    private const string VietnameseSystemMust = "the system must";

    public static DefineAcceptanceCriteriaReport Apply(
        DefineAnalysisOutput output, string visionPrompt, IEnumerable<string> committedDescriptions)
    {
        var customerText = Canonical(string.Join('\n', committedDescriptions.Prepend(visionPrompt)));
        var vietnamese = VietnameseLetter().IsMatch(visionPrompt);

        int notRequired = 0, extra = 0, leaked = 0, openings = 0, tooLong = 0, wrongLanguage = 0, technical = 0;
        foreach (var feature in output.Features)
        {
            var edgeCase = feature.EdgeCases.FirstOrDefault();
            extra += Math.Max(0, feature.EdgeCases.Count - 1);

            if (edgeCase is not null && feature.AiAssessment.Verdict == AiVerdict.NotRequired)
            {
                notRequired++;
                edgeCase = null;
            }

            var edgeLine = edgeCase is null || OneLine(edgeCase.Text) is not { Length: > 0 } edgeText ? null : edgeText;
            if (edgeLine is not null && LeaksADataRule(edgeLine, customerText))
            {
                leaked++;
                edgeLine = null;
            }

            var lines = Lines(feature.AcceptanceCriteria);
            if (!string.IsNullOrEmpty(edgeLine))
            {
                lines.Add(edgeLine);
            }

            for (var i = 0; i < lines.Count; i++)
            {
                if (StartsWithWord(lines[i], VietnameseOpening))
                {
                    lines[i] = Opening + lines[i][VietnameseOpening.Length..];
                    openings++;
                }
                else if (StartsWithWord(lines[i], Opening) && !lines[i].StartsWith(Opening, StringComparison.Ordinal))
                {
                    lines[i] = Opening + lines[i][Opening.Length..];
                }

                if (vietnamese
                        ? lines[i].Contains(VietnameseSystemMust, StringComparison.OrdinalIgnoreCase)
                        : VietnameseLetter().IsMatch(lines[i]))
                {
                    wrongLanguage++;
                }
            }

            var text = string.Join('\n', lines.Select(line => LinePrefix + line));
            if (text.Length > AdvisedMaxLength)
            {
                tooLong++;
            }

            // Too long to save as the developer's own criteria could be: left for the developer to write.
            if (text.Length > FeatureConstraints.AcceptanceCriteriaMaxLength)
            {
                text = string.Empty;
            }

            if (TechnicalWord().IsMatch(feature.Name) || TechnicalWord().IsMatch(text))
            {
                technical++;
            }

            feature.AcceptanceCriteria = text;
            feature.EdgeCases = edgeLine is null ? [] : [new DefineEdgeCaseOutput { Kind = edgeCase!.Kind, Text = edgeLine }];
        }

        return new DefineAcceptanceCriteriaReport(notRequired, extra, leaked, openings, tooLong, wrongLanguage, technical);
    }

    // An edge case about something deleted, cancelled, invalid or expired is a rule of the data that the developer
    // decides, which the AI only guesses. It stays only when the customer talks about that very thing.
    private static bool LeaksADataRule(string edgeLine, string customerText) =>
        DataRuleWord().Matches(Canonical(edgeLine)).Any(match => !customerText.Contains(match.Value, StringComparison.Ordinal));

    private static List<string> Lines(string text) => text
        .Split('\n')
        .Select(OneLine)
        .Where(line => line.Length > 0)
        .ToList();

    // Without the bullet the AI may have put in front: the prefix is added back when the lines are joined.
    private static string OneLine(string text) =>
        text.Replace('\r', ' ').Replace('\n', ' ').Trim().TrimStart('-', '•', '*').Trim();

    private static bool StartsWithWord(string line, string word) =>
        line.Length > word.Length
        && line.StartsWith(word, StringComparison.OrdinalIgnoreCase)
        && !char.IsLetterOrDigit(line[word.Length]);

    // One spelling for the words matched below: composed accents, lower case, and the two ways Vietnamese places the
    // accent of "huỷ" and "xoá".
    private static string Canonical(string text) => text
        .Normalize(NormalizationForm.FormC)
        .ToLowerInvariant()
        .Replace("huỷ", "hủy")
        .Replace("xoá", "xóa");

    // Written after such lines were seen to slip through, so not proven to catch the next ones. "Sold out" is not here:
    // whether an item runs out is the customer's rule only when they keep stock.
    [GeneratedRegex("xóa|hủy|deleted|cancel|invalid|không hợp lệ|đã qua|expired|passed")]
    private static partial Regex DataRuleWord();

    [GeneratedRegex(@"\b(API|endpoint|database|backend|frontend|server|SQL)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TechnicalWord();

    [GeneratedRegex("[àáảãạăằắẳẵặâầấẩẫậèéẻẽẹêềếểễệìíỉĩịòóỏõọôồốổỗộơờớởỡợùúủũụưừứửữựỳýỷỹỵđ]", RegexOptions.IgnoreCase)]
    private static partial Regex VietnameseLetter();
}
