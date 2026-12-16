using System.Text;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A bounded, matrix-shaped CSV of the server-owned saved pivot result.
public static class IndependentPivotCsv
{
    private const int MaxBytes=24_000_000;
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static byte[] Render(IndependentSavedPivotPreview saved,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        using var buffer=new MemoryStream();
        buffer.Write(new byte[]{0xef,0xbb,0xbf});
        IndependentPivotMatrix.Visit(saved,row=>{
            var line=string.Join(",",row.Select(IndependentReportCsvArchive.Quote))+"\r\n";
            var bytes=Utf8.GetByteCount(line);
            if(buffer.Length+bytes>MaxBytes)throw new ServiceExeption("ساخت فایل CSV جدول متقاطع از محدودیت مجاز عبور کرده است.");
            buffer.Write(Utf8.GetBytes(line));
        },ct);
        return buffer.ToArray();
    }
}
