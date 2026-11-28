using UniversalSoftwareInstaller.Core.Models;

namespace UniversalSoftwareInstaller.Core.Installation;

public interface IPackageProvider
{
    Task<IReadOnlyList<PackageMatch>> SearchAsync(string query, CancellationToken cancellationToken);
    Task<SoftwarePackage> GetDetailsAsync(PackageMatch match, CancellationToken cancellationToken);
    Task DownloadAsync(SoftwarePackage package, string directory, IProgress<InstallationProgress> progress,
        CancellationToken cancellationToken);
    Task<InstallationOutcome> InstallAsync(
        SoftwarePackage package, InstallationMode mode, IProgress<InstallationProgress> progress);
}
