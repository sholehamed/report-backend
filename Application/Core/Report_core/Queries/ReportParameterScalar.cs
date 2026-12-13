using System.Data;
using System.Globalization;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Shared exact scalar parser for the restricted SQL compiler and new parameter definitions.
public static class ReportParameterScalar
{
    private static ServiceExeption Denied()=>new("ساختار یا دسترسی کوئری برای اجرای محدود معتبر نیست.");
    public static bool IsSupported(string? type)=>type is "text" or "integer" or "decimal" or "boolean" or "date" or "datetime" or "identifier";

    public static (object? Value,DbType Type) Parse(string scalarType,bool required,string? value)
    {
        if(value==null&&required)throw Denied();
        var culture=CultureInfo.InvariantCulture;
        var numeric=NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint;
        object? parsed=null;
        DbType type;
        switch(scalarType)
        {
            case "text":
                type=DbType.String;if(value?.Length>4000)throw Denied();parsed=value;break;
            case "integer":
                type=DbType.Int64;
                if(value!=null){if(!long.TryParse(value,NumberStyles.AllowLeadingSign,culture,out var i))throw Denied();parsed=i;}break;
            case "decimal":
                type=DbType.Decimal;
                if(value!=null)
                {
                    // Validate textual precision before decimal.TryParse, which can silently round long inputs.
                    var digits=value.AsSpan();
                    if(!digits.IsEmpty&&digits[0] is '+' or '-')digits=digits[1..];
                    var point=digits.IndexOf('.');
                    var whole=point<0?digits:digits[..point];
                    var fraction=point<0?ReadOnlySpan<char>.Empty:digits[(point+1)..];
                    if(whole.TrimStart('0').Length>20||fraction.TrimEnd('0').Length>8||
                        !decimal.TryParse(value,numeric,culture,out var n)||Math.Abs(n)>=100000000000000000000m||decimal.Round(n,8)!=n)throw Denied();
                    parsed=n;
                }break;
            case "boolean":
                type=DbType.Boolean;
                if(value!=null){if(value is not ("0" or "1" or "true" or "false"))throw Denied();parsed=value is "1" or "true";}break;
            case "identifier":
                type=DbType.Guid;
                if(value!=null){if(!Guid.TryParseExact(value,"D",out var g))throw Denied();parsed=g;}break;
            case "date":
                type=DbType.Date;
                if(value!=null){if(!DateTime.TryParseExact(value,"yyyy-MM-dd",culture,DateTimeStyles.None,out var date))throw Denied();parsed=date;}break;
            case "datetime":
                type=DbType.DateTime2;
                if(value!=null){if(!DateTime.TryParseExact(value,new[]{"yyyy-MM-dd'T'HH:mm:ss","yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"},culture,DateTimeStyles.None,out var dateTime))throw Denied();parsed=dateTime;}break;
            default:throw Denied();
        }
        return (parsed,type);
    }
}
