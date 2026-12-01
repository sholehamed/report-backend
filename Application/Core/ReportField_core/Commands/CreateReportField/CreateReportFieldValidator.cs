
using Application.Common.Utility.Validator;
namespace Application.Core.ReportField_core.Commands.CreateReportField;

public class CreateReportFieldValidator : AbstractValidator<CreateReportFieldCommand>
{
    public CreateReportFieldValidator()
    {
       RuleFor(v => v.ReportGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("گزارش"));
       RuleFor(v => v.ReportTableGUID);
       RuleFor(v => v.FieldGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("فیلد"));
       RuleFor(v => v.Gorder).GreaterThan(0).WithMessage(ValidatorMassege.GetLessThanErrorMessage("ترتیب نمایش", 0)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("ترتیب نمایش"));
       RuleFor(v => v.IsActive).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نمایش در گزارش"));

    }
}

