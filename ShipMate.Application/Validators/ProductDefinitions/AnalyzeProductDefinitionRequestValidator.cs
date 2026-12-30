using FluentValidation;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Domain.Constants;

namespace ShipMate.Application.Validators.ProductDefinitions;

public class AnalyzeProductDefinitionRequestValidator : AbstractValidator<AnalyzeProductDefinitionRequest>
{
    public AnalyzeProductDefinitionRequestValidator()
    {
        RuleFor(x => x.Instruction)
            .MaximumLength(AiAnalysisRunConstraints.InstructionMaxLength)
            .When(x => x.Instruction is not null);

        RuleFor(x => x.AnsweredQuestions!.Count)
            .LessThanOrEqualTo(AiAnalysisRunConstraints.AnsweredQuestionsMaxCount)
            .OverridePropertyName(nameof(AnalyzeProductDefinitionRequest.AnsweredQuestions))
            .When(x => x.AnsweredQuestions is not null);

        RuleFor(x => x.SkippedQuestions!.Count)
            .LessThanOrEqualTo(AiAnalysisRunConstraints.AnsweredQuestionsMaxCount)
            .OverridePropertyName(nameof(AnalyzeProductDefinitionRequest.SkippedQuestions))
            .When(x => x.SkippedQuestions is not null);

        RuleForEach(x => x.SkippedQuestions)
            .NotEmpty()
            .MaximumLength(AiAnalysisRunConstraints.AnsweredQuestionTextMaxLength);

        RuleForEach(x => x.AnsweredQuestions).NotNull().ChildRules(answered =>
        {
            answered.RuleFor(a => a.Question).NotEmpty().MaximumLength(AiAnalysisRunConstraints.AnsweredQuestionTextMaxLength);
            answered.RuleFor(a => a.Answer).NotEmpty().MaximumLength(AiAnalysisRunConstraints.AnsweredQuestionTextMaxLength);
            answered.RuleFor(a => a.FeatureName).MaximumLength(FeatureConstraints.NameMaxLength);
        });
    }
}
