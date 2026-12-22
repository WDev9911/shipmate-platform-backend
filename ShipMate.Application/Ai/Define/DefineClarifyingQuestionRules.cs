using ShipMate.Domain.Constants;

namespace ShipMate.Application.Ai.Define;

/// <summary>
/// Keeps the clarifying questions of an analysis to what the developer can answer and send back: at most five, each
/// short enough to be sent back whole, never one the developer has just answered, with unique ids and two to four short
/// suggested answers. A question is kept even when no suggestion survives: the developer can always type an answer.
/// </summary>
public static class DefineClarifyingQuestionRules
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
                || answered.Contains(text) || kept.Count == MaxQuestions)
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
