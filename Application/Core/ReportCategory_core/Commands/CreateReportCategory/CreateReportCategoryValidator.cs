
using Application.Common.Utility.Validator;
namespace Application.Core.ReportCategory_core.Commands.CreateReportCategory;

public class CreateReportCategoryValidator : AbstractValidator<CreateReportCategoryCommand>
{
    public CreateReportCategoryValidator()
    {
       RuleFor(v => v.ParentGuid);
       RuleFor(v => v.Title).NotEmpty().MaximumLength(100).WithMessage("عنوان دسته بندی الزامی و حداکثر ۱۰۰ کاراکتر است.");
       RuleFor(v => v.SortOrder).GreaterThanOrEqualTo(0).When(v=>v.SortOrder.HasValue);

    }
}

