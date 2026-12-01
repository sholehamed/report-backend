
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportCategory_core.Commands.UpdateReportCategory;

public class UpdateReportCategoryValidator : AbstractValidator<UpdateReportCategoryCommand>
{
    public UpdateReportCategoryValidator()
    {
       RuleFor(v => v.ParentGuid);
       RuleFor(v => v.Title).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان"));
       RuleFor(v => v.SortOrder);
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

