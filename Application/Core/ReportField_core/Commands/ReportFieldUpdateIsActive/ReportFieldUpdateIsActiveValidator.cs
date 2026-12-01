
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportField_core.Commands.ReportFieldUpdateIsActive;

public class ReportFieldUpdateIsActiveValidator : AbstractValidator<ReportFieldUpdateIsActiveCommand>
{
    public ReportFieldUpdateIsActiveValidator()
    {
       RuleFor(v => v.IsActive).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نمایش در گزارش"));
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

