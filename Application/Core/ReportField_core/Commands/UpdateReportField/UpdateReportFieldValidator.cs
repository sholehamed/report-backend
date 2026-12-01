
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportField_core.Commands.UpdateReportField;

public class UpdateReportFieldValidator : AbstractValidator<UpdateReportFieldCommand>
{
    public UpdateReportFieldValidator()
    {
       RuleFor(v => v.ReportGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("گزارش"));
       RuleFor(v => v.ReportTableGUID);
       RuleFor(v => v.FieldGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("فیلد"));
       RuleFor(v => v.Gorder).GreaterThan(0).WithMessage(ValidatorMassege.GetLessThanErrorMessage("ترتیب نمایش", 0)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("ترتیب نمایش"));
       RuleFor(v => v.IsActive).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نمایش در گزارش"));
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

