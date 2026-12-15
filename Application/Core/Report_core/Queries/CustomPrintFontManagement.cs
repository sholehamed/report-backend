namespace Application.Core.Report_core.Queries;

// Transport-neutral management contracts. No HTTP routes are registered here.
// Identity and organization are never fields of an upload request.
public sealed record CustomPrintFontUploadMetadata(string DisplayName,string LicenseDeclaration,
    bool ConfirmsEmbeddingRights);

public sealed record CustomPrintFontManagementItem(PrintFontReference Reference,string DisplayName,
    string LicenseDeclaration,string RegularFormat,string RegularSha256,
    bool HasBold,string? BoldFormat,string? BoldSha256);

public sealed record CustomPrintFontManagementCatalog(IReadOnlyList<CustomPrintFontManagementItem> Fonts);

public static class CustomPrintFontManagementContract
{
    public static CustomPrintFontUploadMetadata Validate(CustomPrintFontUploadMetadata metadata)
    {
        if(metadata==null||!metadata.ConfirmsEmbeddingRights||
            string.IsNullOrWhiteSpace(metadata.DisplayName)||metadata.DisplayName.Length>256||
            metadata.DisplayName.Any(char.IsControl)||
            string.IsNullOrWhiteSpace(metadata.LicenseDeclaration)||metadata.LicenseDeclaration.Length>2048||
            metadata.LicenseDeclaration.Any(char.IsControl))
            throw CustomPrintFontContract.Denied();
        return metadata with{DisplayName=metadata.DisplayName.Trim(),LicenseDeclaration=metadata.LicenseDeclaration.Trim()};
    }

    // Explicit projection; never serialize private storage descriptors directly.
    public static CustomPrintFontManagementItem Project(CustomPrintFontDescriptor descriptor)
    {
        if(descriptor==null)throw CustomPrintFontContract.Denied();
        CustomPrintFontContract.CheckDescriptor(descriptor.OrganizationGuid,descriptor.Reference,descriptor);
        return new(descriptor.Reference,descriptor.DisplayName,descriptor.LicenseDeclaration,
            descriptor.RegularFormat,descriptor.RegularSha256,descriptor.BoldSha256!=null,
            descriptor.BoldFormat,descriptor.BoldSha256);
    }
}

// Internal facade; all storage/identity decisions remain in CustomPrintFontService.
// The caller owns streams and must dispose them. Nothing accepts paths or URLs.
public sealed class CustomPrintFontManagement(CustomPrintFontService service)
{
    public async Task<CustomPrintFontManagementCatalog> List(CancellationToken ct=default)
    {
        var items=await service.List(ct);
        ct.ThrowIfCancellationRequested();
        return new(items.Select(CustomPrintFontManagementContract.Project).ToArray());
    }

    public async Task<CustomPrintFontManagementItem> Create(CustomPrintFontUploadMetadata metadata,
        Stream regular,Stream? bold,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var input=CustomPrintFontManagementContract.Validate(metadata);
        if(regular==null||!regular.CanRead||(bold!=null&&!bold.CanRead))
            throw CustomPrintFontContract.Denied();
        return CustomPrintFontManagementContract.Project(await service.Create(input.DisplayName,
            input.LicenseDeclaration,input.ConfirmsEmbeddingRights,regular,bold,ct));
    }

    public async Task<CustomPrintFontManagementItem> AddVersion(PrintFontReference previous,
        CustomPrintFontUploadMetadata metadata,Stream regular,Stream? bold,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        CustomPrintFontContract.CheckReference(previous);
        var input=CustomPrintFontManagementContract.Validate(metadata);
        if(regular==null||!regular.CanRead||(bold!=null&&!bold.CanRead))
            throw CustomPrintFontContract.Denied();
        return CustomPrintFontManagementContract.Project(await service.AddVersion(previous,input.DisplayName,
            input.LicenseDeclaration,input.ConfirmsEmbeddingRights,regular,bold,ct));
    }
}
