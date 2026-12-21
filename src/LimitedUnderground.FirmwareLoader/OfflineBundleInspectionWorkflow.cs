using System.Globalization;
using System.IO;

namespace LimitedUnderground.FirmwareLoader;

// Fixed outcome codes. None of them carries file, path, device or exception data.
public enum OfflineBundleInspectionStatus
{
    Published = 1,
    ProviderUnavailable,
    FileUnavailable,
    NotCandidateArchive,
    SizeLimitExceeded,
    EntrySizeRejected,
    ArchiveDamaged,
    ManifestRejected,
    ImageIntegrityFailed,
    SignatureMissing,
    ProductMismatch,
    TargetNotSupported,
    SessionChanged,
}

public sealed record OfflineBundleInspectionOutcome(
    bool Published,
    string Heading,
    string Summary,
    string ProductKey,
    string TargetKey,
    string ImageBytes,
    string StructureStatus,
    string ImageDigestStatus,
    string SignatureStatus,
    string SignerTrustStatus,
    string AdmissionStatus,
    OfflineBundleInspectionStatus Status,
    string ReleaseGeneration,
    string ImageSha256);

public static class OfflineBundleInspectionWorkflow
{
    private static string NotPublished => Msg.T("NotPublished");
    private static string NotAccepted => Msg.T("NotAccepted");

    public static OfflineBundleInspectionOutcome Inspect(
        LoaderSessionController controller,
        Stream candidate)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(candidate);

        if (!controller.TryCreateOfflineBundleInspectionContext(out var context) ||
            context is null)
        {
            return Unavailable();
        }

        FirmwareBundleCandidateResult? result;
        try
        {
            if (!FirmwareBundleCandidateInspector.TryInspect(
                    candidate,
                    context,
                    out result,
                    out var rejection))
            {
                return Rejected(rejection);
            }
        }
        catch (InvalidDataException)
        {
            return NotCandidateArchive();
        }
        catch (IOException)
        {
            return FileUnavailable();
        }
        catch (UnauthorizedAccessException)
        {
            return FileUnavailable();
        }

        if (!controller.CanPublishOfflineBundleInspection(context, result))
        {
            return Blocked(controller.ClassifyOfflineBundleInspectionBlock(context, result));
        }

        return new OfflineBundleInspectionOutcome(
            Published: true,
            Heading: Msg.T("CandidateInspected"),
            Summary: Msg.T("StructureArchiveCRC32ProductBinding"),
            ProductKey: result.ProductKey,
            TargetKey: result.TargetKey,
            ImageBytes: result.ImageBytes.ToString(CultureInfo.InvariantCulture),
            StructureStatus: Msg.T("Verified"),
            ImageDigestStatus: Msg.T("Verified"),
            SignatureStatus: Msg.T("PresentNotCryptographicallyVerified"),
            SignerTrustStatus: Msg.T("NotConfigured"),
            AdmissionStatus: Msg.T("BlockedInspectionDoesNotAuthorizeInstallation"),
            Status: OfflineBundleInspectionStatus.Published,
            ReleaseGeneration: result.ReleaseGeneration.ToString(CultureInfo.InvariantCulture),
            ImageSha256: result.ImageSha256.ToLowerInvariant());
    }

    // The selected file could not be opened or read; no verdict about its bytes exists.
    public static OfflineBundleInspectionOutcome FileUnavailable() =>
        Empty(
            OfflineBundleInspectionStatus.FileUnavailable,
            Msg.T("FileUnavailable"),
            Msg.T("TheSelectedFileCouldNotBe"),
            NotPublished);

    private static OfflineBundleInspectionOutcome Unavailable() =>
        Empty(
            OfflineBundleInspectionStatus.ProviderUnavailable,
            Msg.T("InspectionUnavailable"),
            Msg.T("TheSelectedProductDoesNotHave"));

    private static OfflineBundleInspectionOutcome NotCandidateArchive() =>
        Empty(
            OfflineBundleInspectionStatus.NotCandidateArchive,
            Msg.T("CandidateNotAccepted"),
            Msg.T("TheSelectedFileIsNotA"));

    private static OfflineBundleInspectionOutcome Rejected(FirmwareBundleCandidateRejection reason) =>
        reason switch
        {
            FirmwareBundleCandidateRejection.ArchiveSize => Empty(
                OfflineBundleInspectionStatus.SizeLimitExceeded,
                Msg.T("CandidateNotAccepted"),
                Msg.T("TheSelectedFileIsEmptyOr")),
            FirmwareBundleCandidateRejection.EntrySize => Empty(
                OfflineBundleInspectionStatus.EntrySizeRejected,
                Msg.T("CandidateNotAccepted"),
                Msg.T("AnArchiveEntryIsEmptyOr")),
            FirmwareBundleCandidateRejection.EntrySizeMismatch or
            FirmwareBundleCandidateRejection.EntryChecksumMismatch => Empty(
                OfflineBundleInspectionStatus.ArchiveDamaged,
                Msg.T("IntegrityCheckFailed"),
                Msg.T("TheArchiveIsDamagedOrInconsistent")),
            FirmwareBundleCandidateRejection.ManifestInvalid => Empty(
                OfflineBundleInspectionStatus.ManifestRejected,
                Msg.T("CandidateNotAccepted"),
                Msg.T("TheCandidateManifestIsNotAccepted")),
            FirmwareBundleCandidateRejection.ImageLengthMismatch => Empty(
                OfflineBundleInspectionStatus.ImageIntegrityFailed,
                Msg.T("IntegrityCheckFailed"),
                Msg.T("TheFirmwareImageLengthDoesNot")),
            FirmwareBundleCandidateRejection.ImageDigestMismatch => Empty(
                OfflineBundleInspectionStatus.ImageIntegrityFailed,
                Msg.T("IntegrityCheckFailed"),
                Msg.T("TheFirmwareImageDoesNotMatch")),
            FirmwareBundleCandidateRejection.SignatureEmpty => Empty(
                OfflineBundleInspectionStatus.SignatureMissing,
                Msg.T("CandidateNotAccepted"),
                Msg.T("TheCandidateSignatureFieldIsEmpty")),
            _ => NotCandidateArchive(),
        };

    private static OfflineBundleInspectionOutcome Blocked(LoaderInspectionBlock block) =>
        block switch
        {
            LoaderInspectionBlock.ProductMismatch => Empty(
                OfflineBundleInspectionStatus.ProductMismatch,
                Msg.T("CandidateBlocked"),
                Msg.T("TheCandidateIsBuiltForA")),
            LoaderInspectionBlock.TargetNotSupported => Empty(
                OfflineBundleInspectionStatus.TargetNotSupported,
                Msg.T("CandidateBlocked"),
                Msg.T("TheCandidateSTargetIsNot")),
            LoaderInspectionBlock.SessionChanged => Empty(
                OfflineBundleInspectionStatus.SessionChanged,
                Msg.T("CandidateBlocked"),
                Msg.T("TheProductSessionChangedWhileThe")),
            _ => Empty(
                OfflineBundleInspectionStatus.SessionChanged,
                Msg.T("CandidateBlocked"),
                Msg.T("TheCandidateDoesNotMatchThe")),
        };

    private static OfflineBundleInspectionOutcome Empty(
        OfflineBundleInspectionStatus status,
        string heading,
        string summary,
        string? verdict = null) =>
        new(
            Published: false,
            Heading: heading,
            Summary: summary,
            ProductKey: NotPublished,
            TargetKey: NotPublished,
            ImageBytes: NotPublished,
            StructureStatus: verdict ?? NotAccepted,
            ImageDigestStatus: verdict ?? NotAccepted,
            SignatureStatus: verdict ?? NotAccepted,
            SignerTrustStatus: Msg.T("NotConfigured"),
            AdmissionStatus: Msg.T("Blocked"),
            Status: status,
            ReleaseGeneration: NotPublished,
            ImageSha256: NotPublished);
}
