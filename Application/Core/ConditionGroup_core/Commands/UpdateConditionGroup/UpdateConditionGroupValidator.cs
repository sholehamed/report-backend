
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ConditionGroup_core.Commands.UpdateConditionGroup;

public class UpdateConditionGroupValidator : AbstractValidator<UpdateConditionGroupCommand>
{
    public UpdateConditionGroupValidator()
    {
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

