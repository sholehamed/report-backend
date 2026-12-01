
using Application.Common.Utility.Validator;
namespace Application.Core.TableRelation_core.Commands.CreateTableRelation;

public class CreateTableRelationValidator : AbstractValidator<CreateTableRelationCommand>
{
    public CreateTableRelationValidator()
    {
       RuleFor(v => v.SrcTableGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("جدول مبدا"));
       RuleFor(v => v.DestTableGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("جدول پدر"));
       RuleFor(v => v.SrcKey).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان ستون مبدا",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان ستون مبدا"));
       RuleFor(v => v.DestKey).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان ستون مقصد",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان ستون مقصد"));

    }
}

