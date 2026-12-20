using System.Text;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// A bounded, matrix-shaped CSV of the server-owned saved pivot result.
public static class IndependentPivotCsv
{
    private const int MaxBytes=24_000_000;
    private static readonly UTF8Encoding Utf8=new(false,true);
    public static byte[] Render(IndependentSavedPivotPreview saved,CancellationToken ct=default)
        =>Render(saved,IndependentPivotMatrix.Visit,ct);

    internal static byte[] RenderLegacy(IndependentSavedPivotPreview saved,CancellationToken ct=default,IReadOnlyList<string>? rowHeaders=null)
        =>Render(saved,(value,emit,token)=>IndependentPivotMatrix.VisitLegacy(value,emit,rowHeaders??IndependentPivotMatrix.LegacyHeaders(value),token),ct);

    private static byte[] Render(IndependentSavedPivotPreview saved,
        Action<IndependentSavedPivotPreview,Action<string?[]>,CancellationToken> visit,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var buffer=new MemoryStream();
        buffer.Write(new byte[]{0xef,0xbb,0xbf});
        visit(saved,row=>{
            var line=string.Join(",",row.Select(IndependentReportCsvArchive.Quote))+"\r\n";
            var bytes=Utf8.GetByteCount(line);
            if(buffer.Length+bytes>MaxBytes)throw new ServiceExeption("ساخت فایل CSV جدول متقاطع از محدودیت مجاز عبور کرده است.");
            buffer.Write(Utf8.GetBytes(line));
        },ct);
        return buffer.ToArray();
    }
}
