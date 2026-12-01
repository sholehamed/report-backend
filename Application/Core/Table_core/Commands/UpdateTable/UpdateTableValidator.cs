
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.Table_core.Commands.UpdateTable;

public class UpdateTableValidator : AbstractValidator<UpdateTableCommand>
{
    public UpdateTableValidator()
    {
        RuleFor(v => v.SqlDatabaseGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("دیتا بیس"));
        RuleFor(v => v.CategoryGUID).NotEmpty().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage(" دسته بندی"));
        RuleFor(v => v.Name).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان فارسی", 256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان فارسی"));
        RuleFor(v => v.EnName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان اصلی", 256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان اصلی"));
        RuleFor(v => v.KeyName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان کلید", 256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان کلید"));
        RuleFor(v => v.Schema).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("اسکیما", 256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("اسکیما"));
        RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

