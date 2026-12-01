
using Application.Common.Utility.Validator;
namespace Application.Core.ConditionGroup_core.Commands.CreateConditionGroup;

public class CreateConditionGroupValidator : AbstractValidator<CreateConditionGroupCommand>
{
    public CreateConditionGroupValidator()
    {
       RuleFor(v => v.ReportGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("گزارش"));
       RuleFor(v => v.PConditionGroupGUID);

    }
}

