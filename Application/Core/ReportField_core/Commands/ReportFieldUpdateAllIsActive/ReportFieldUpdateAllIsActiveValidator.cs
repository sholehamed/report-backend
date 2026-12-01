
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportField_core.Commands.ReportFieldUpdateAllIsActive;

public class ReportFieldUpdateAllIsActiveValidator : AbstractValidator<ReportFieldUpdateAllIsActiveCommand>
{
    public ReportFieldUpdateAllIsActiveValidator()
    {
       RuleFor(v => v.ReportGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("گزارش"));
       RuleFor(v => v.ReportTableGUID);
       RuleFor(v => v.IsActive).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نمایش در گزارش"));

    }
}

