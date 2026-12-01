using Ardalis.GuardClauses;
using Domain.Attributes;
using Microsoft.EntityFrameworkCore;

namespace Domain.Entities;

[ClassName("نوع مقایسه")]
public class Operator : BaseEntity
{
    [PropConfig("عنوان")] public string Name { get; set; }
    [PropConfig("کد")] public int Gkey { get; set; }
}