
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.TableRelation_core.Commands.UpdateTableRelation;

public class UpdateTableRelationValidator : AbstractValidator<UpdateTableRelationCommand>
{
    public UpdateTableRelationValidator()
    {
       RuleFor(v => v.SrcTableGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("جدول مبدا"));
       RuleFor(v => v.DestTableGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("جدول پدر"));
       RuleFor(v => v.SrcKey).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان ستون مبدا",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان ستون مبدا"));
       RuleFor(v => v.DestKey).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("عنوان ستون مقصد",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("عنوان ستون مقصد"));
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

