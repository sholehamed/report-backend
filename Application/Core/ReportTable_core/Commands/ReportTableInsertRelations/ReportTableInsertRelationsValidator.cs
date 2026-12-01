
using Application.Common.Utility.Validator;
namespace Application.Core.ReportTable_core.Commands.ReportTableInsertRelations;

public class ReportTableInsertRelationsValidator : AbstractValidator<ReportTableInsertRelationsCommand>
{
    public ReportTableInsertRelationsValidator()
    {
       RuleFor(v => v.ReportGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("گزارش"));
       

    }
}

