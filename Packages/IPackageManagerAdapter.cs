namespace FileExplorer;

internal interface IPackageManagerAdapter
{
    PackageManagerId Id { get; }
    string DisplayName { get; }
    PackageCapabilities Capabilities { get; }
    string[] DefaultSources { get; }

    Task<PackageManagerStatus> DetectAsync(IPackageProcessRunner runner, CancellationToken cancel);
    Task<PackageListResult> SearchAsync(IPackageProcessRunner runner, PackageManagerStatus status, string query, CancellationToken cancel);
    Task<PackageListResult> ListInstalledAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel);
    Task<PackageListResult> ListUpdatesAsync(IPackageProcessRunner runner, PackageManagerStatus status, CancellationToken cancel);
    Task<PackageDetails> GetDetailsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel);
    Task<string[]> GetVersionsAsync(IPackageProcessRunner runner, PackageManagerStatus status, PackageEntry entry, CancellationToken cancel);

    PackageProcessRequest BuildOperationRequest(PackageManagerStatus status, string packageId, PackageOperationKind operation, PackageOperationOptions options, string installedVersion = "");
    PackageOperationResult ClassifyOperationResult(PackageOperationKind operation, PackageProcessResponse response);
    bool NeedsElevation(PackageOperationKind operation, PackageOperationOptions options, PackageEntry entry = null);
    bool ValidatePackageId(string packageId);
}
