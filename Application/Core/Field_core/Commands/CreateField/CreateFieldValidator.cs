
using Application.Common.Utility.Validator;
namespace Application.Core.Field_core.Commands.CreateField;

public class CreateFieldValidator : AbstractValidator<CreateFieldCommand>
{
    public CreateFieldValidator()
    {
       RuleFor(v => v.TableGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("جدول"));
       RuleFor(v => v.Name).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان فارسی",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان فارسی"));
       RuleFor(v => v.EnName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان اصلی",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان اصلی"));
       RuleFor(v => v.FieldType).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("نوع فیلد",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نوع فیلد"));

    }
}

