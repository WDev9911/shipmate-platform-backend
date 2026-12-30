using System.Text.Json;
using System.Text.RegularExpressions;
using ShipMate.Domain.Constants;

namespace ShipMate.Application.Ai.Define;

/// <summary>
/// Keeps the clarifying questions of an analysis to what the developer can answer and send back: at most five, each
/// short enough to be sent back whole, never one the developer has just answered, with unique ids and two to four short
/// suggested answers. A question is kept even when no suggestion survives: the developer can always type an answer.
/// </summary>
public static partial class DefineClarifyingQuestionRules
{
    public const int MaxQuestions = AiAnalysisRunConstraints.AnsweredQuestionsMaxCount;
    public const int MaxSuggestedAnswers = 4;

    // Short enough to fit on a button.
    public const int SuggestedAnswerMaxLength = 59;

    /// <returns>How many questions were left out.</returns>
    public static int Clean(DefineAnalysisOutput output, IEnumerable<string> answeredQuestions)
    {
        var answered = new HashSet<string>(answeredQuestions.Select(q => q.Trim()), StringComparer.OrdinalIgnoreCase);
        var kept = new List<DefineClarifyingQuestionOutput>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var question in output.ClarifyingQuestions)
        {
            var text = question.Question.Trim();
            if (text.Length == 0 || text.Length > AiAnalysisRunConstraints.AnsweredQuestionTextMaxLength
                || !answered.Add(text))
            {
                continue;
            }

            if (kept.Count == MaxQuestions)
            {
                continue;
            }

            var id = question.Id.Trim();
            if (id.Length == 0 || ids.Contains(id))
            {
                id = NextFreeId(ids);
            }

            ids.Add(id);
            kept.Add(new DefineClarifyingQuestionOutput
            {
                Id = id,
                Question = text,
                FeatureName = question.FeatureName.Trim(),
                Assumption = string.IsNullOrWhiteSpace(question.Assumption) ? null : question.Assumption.Trim(),
                SuggestedAnswers = question.SuggestedAnswers
                    .Select(answer => answer.Trim())
                    .Where(answer => answer.Length > 0 && answer.Length <= SuggestedAnswerMaxLength)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(MaxSuggestedAnswers)
                    .ToList()
            });
        }

        var dropped = output.ClarifyingQuestions.Count - kept.Count;
        output.ClarifyingQuestions = kept;
        return dropped;
    }

    /// <summary>
    /// Leaves out the questions and suggestions about how the product is built: the developer decides what it does. A word the idea
    /// itself uses is the product's own subject and stays.
    /// </summary>
    /// <returns>How many questions were left out.</returns>
    public static int DropTechnical(DefineAnalysisOutput output, string visionPrompt)
    {
        bool Technical(string? text) => TechnicalWord().Matches(text ?? string.Empty)
            .Any(match => !visionPrompt.Contains(match.Value, StringComparison.OrdinalIgnoreCase));

        var before = output.ClarifyingQuestions.Count;
        output.ClarifyingQuestions = output.ClarifyingQuestions.Where(q => !Technical(q.Question)).ToList();
        foreach (var question in output.ClarifyingQuestions)
        {
            question.SuggestedAnswers = question.SuggestedAnswers?.Where(a => !Technical(a)).ToList() ?? [];
        }

        return before - output.ClarifyingQuestions.Count;
    }

    // Not "server": in English it is also the person who serves a table.
    [GeneratedRegex(@"\b(API|endpoint|database|backend|frontend|SQL)\b|cơ sở dữ liệu|máy chủ|mã nguồn", RegexOptions.IgnoreCase)]
    private static partial Regex TechnicalWord();

    /// <summary>The questions in a stored AI answer; none when there is no answer or it can't be read.</summary>
    public static List<DefineClarifyingQuestionOutput> Read(string? rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
        {
            return [];
        }

        try
        {
            // Only the questions are read, so an old answer with other values elsewhere still works.
            var stored = JsonSerializer.Deserialize<StoredQuestions>(rawResponse, AiJson.Options);
            var output = new DefineAnalysisOutput { ClarifyingQuestions = stored?.ClarifyingQuestions ?? [] };
            Clean(output, []);
            return output.ClarifyingQuestions;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record StoredQuestions(List<DefineClarifyingQuestionOutput>? ClarifyingQuestions);

    private static string NextFreeId(HashSet<string> ids)
    {
        var number = 1;
        while (ids.Contains($"q{number}"))
        {
            number++;
        }

        return $"q{number}";
    }
}
