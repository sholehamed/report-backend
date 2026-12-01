
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportTable_core.Commands.ReportTableUpdateParentTableAlias;

public class ReportTableUpdateParentTableAliasValidator : AbstractValidator<ReportTableUpdateParentTableAliasCommand>
{
    public ReportTableUpdateParentTableAliasValidator()
    {
       RuleFor(v => v.ParentTableAlias).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("نام جدول پدر در کوری",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نام جدول پدر در کوری"));
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

