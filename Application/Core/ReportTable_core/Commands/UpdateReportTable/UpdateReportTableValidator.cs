
using Application.Common.Mappings;
using Domain.Entities;
using Application.Common.Utility.Validator;
namespace Application.Core.ReportTable_core.Commands.UpdateReportTable;

public class UpdateReportTableValidator : AbstractValidator<UpdateReportTableCommand>
{
    public UpdateReportTableValidator()
    {
       RuleFor(v => v.ReportGUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("گزارش"));
       RuleFor(v => v.ChildColumnName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("ستون در جدول فرزند",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("ستون در جدول فرزند"));
       RuleFor(v => v.ParentColumnName).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("ستون در جدول پدر",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("ستون در جدول پدر"));
       RuleFor(v => v.ChildTableAlias).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("نام جدول فرزند در کوری",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نام جدول فرزند در کوری"));
       RuleFor(v => v.ParentTableAlias).MaximumLength(256).WithMessage(ValidatorMassege.GetMaxLengthErrorMessage("نام جدول پدر در کوری",256)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("نام جدول پدر در کوری"));
       RuleFor(v => v.Level).GreaterThan(0).WithMessage(ValidatorMassege.GetLessThanErrorMessage("Level", 0)).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("Level"));
       RuleFor(v => v.TableRelationGUID);
       RuleFor(v => v.ChildTableGUID);
       RuleFor(v => v.ParentTableGUID);
       RuleFor(v => v.GUID).NotNull().WithMessage(ValidatorMassege.GetNotEmptyErrorMessage("کلید"));

    }
}

