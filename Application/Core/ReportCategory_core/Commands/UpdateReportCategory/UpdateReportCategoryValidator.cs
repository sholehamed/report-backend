
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportCategory_core.Commands.UpdateReportCategory;

public class UpdateReportCategoryValidator : AbstractValidator<UpdateReportCategoryCommand>
{
    public UpdateReportCategoryValidator()
    {
       RuleFor(v => v.ParentGuid);
       RuleFor(v => v.Title).NotEmpty().MaximumLength(100).WithMessage("عنوان دسته بندی الزامی و حداکثر ۱۰۰ کاراکتر است.");
       RuleFor(v => v.SortOrder).GreaterThanOrEqualTo(0).When(v=>v.SortOrder.HasValue);
       RuleFor(v => v.GUID).NotEmpty().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

