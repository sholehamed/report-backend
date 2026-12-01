
using Application.Common.Utility.Validator;
namespace Application.Core.SqlDatabase_core.Commands.CreateSqlDatabase;

public class CreateSqlDatabaseValidator : AbstractValidator<CreateSqlDatabaseCommand>
{
    public CreateSqlDatabaseValidator()
    {
       RuleFor(v => v.FaName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان فارسی",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان فارسی"));
       RuleFor(v => v.EnName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان اصلی",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان اصلی"));

    }
}

