
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.SqlDatabase_core.Commands.UpdateSqlDatabase;

public class UpdateSqlDatabaseValidator : AbstractValidator<UpdateSqlDatabaseCommand>
{
    public UpdateSqlDatabaseValidator()
    {
       RuleFor(v => v.FaName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان فارسی",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان فارسی"));
       RuleFor(v => v.EnName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان اصلی",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان اصلی"));
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

