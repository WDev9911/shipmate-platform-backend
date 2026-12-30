using FluentValidation;
using ShipMate.Application.Ai.Lock;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Validators.ProductDefinitions;

public class SubmitChallengeRequestValidator : AbstractValidator<SubmitChallengeRequest>
{
    public SubmitChallengeRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(FeatureConstraints.NameMaxLength);
        RuleFor(x => x.Description).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty();
        RuleFor(x => x.AcceptanceCriteria).MaximumLength(FeatureConstraints.AcceptanceCriteriaMaxLength);
        // Optional, as in DEFINE: a feature is one thing a person does, not a frontend or backend side.
        RuleFor(x => x.Layer).IsInEnum().When(x => x.Layer is not null);
    }
}

public class DraftChallengeRequestValidator : AbstractValidator<DraftChallengeRequest>
{
    public DraftChallengeRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(FeatureConstraints.NameMaxLength);
        RuleFor(x => x.Description).NotEmpty().MaximumLength(AiAnalysisRunConstraints.InstructionMaxLength);
        RuleFor(x => x.AnsweredQuestions!.Count)
            .LessThanOrEqualTo(ChallengeDraftClient.MaxQuestions)
            .OverridePropertyName(nameof(DraftChallengeRequest.AnsweredQuestions))
            .When(x => x.AnsweredQuestions is not null);
        RuleForEach(x => x.AnsweredQuestions).NotNull().ChildRules(answered =>
        {
            answered.RuleFor(a => a.Question).NotEmpty().MaximumLength(AiAnalysisRunConstraints.AnsweredQuestionTextMaxLength);
            answered.RuleFor(a => a.Answer).NotEmpty().MaximumLength(AiAnalysisRunConstraints.AnsweredQuestionTextMaxLength);
        });
    }
}

public class ConfirmChallengeComplexityRequestValidator : AbstractValidator<ConfirmChallengeComplexityRequest>
{
    public ConfirmChallengeComplexityRequestValidator()
    {
        RuleFor(x => x.Complexity).InclusiveBetween(ComplexityScale.Min, ComplexityScale.Max);
    }
}

public class ApproveChallengeRequestValidator : AbstractValidator<ApproveChallengeRequest>
{
    public ApproveChallengeRequestValidator()
    {
        RuleFor(x => x.Action).IsInEnum();
        RuleFor(x => x.DependentsResolution).IsInEnum().When(x => x.DependentsResolution is not null);

        When(x => x.Action == ChallengeAction.RemoveAndReplace, () =>
        {
            RuleFor(x => x.RemoveFeatureId).NotNull().WithMessage("Choose the feature to remove.");
        });
    }
}

public class RejectChallengeRequestValidator : AbstractValidator<RejectChallengeRequest>
{
    public RejectChallengeRequestValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(2000);
    }
}
