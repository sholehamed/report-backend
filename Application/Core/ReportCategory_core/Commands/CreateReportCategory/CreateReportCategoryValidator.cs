
using Application.Common.Utility.Validator;
namespace Application.Core.ReportCategory_core.Commands.CreateReportCategory;

public class CreateReportCategoryValidator : AbstractValidator<CreateReportCategoryCommand>
{
    public CreateReportCategoryValidator()
    {
       RuleFor(v => v.ParentGuid);
       RuleFor(v => v.Title).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان"));
       RuleFor(v => v.SortOrder);

    }
}

