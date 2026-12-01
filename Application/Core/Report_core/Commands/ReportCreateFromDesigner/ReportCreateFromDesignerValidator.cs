
using Application.Common.Utility.Validator;
namespace Application.Core.Report_core.Commands.ReportCreateFromDesigner;

public class ReportCreateFromDesignerValidator : AbstractValidator<ReportCreateFromDesignerCommand>
{
    public ReportCreateFromDesignerValidator()
    {
       RuleFor(v => v.Name).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان"));

    }
}

