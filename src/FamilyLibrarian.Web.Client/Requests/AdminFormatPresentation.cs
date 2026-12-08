using FamilyLibrarian.Contracts.Requests;

namespace FamilyLibrarian.Web.Client.Requests;

/// <summary>
/// The one place an administrator page words a format chip. The lifecycle code and its short label arrive from the server
/// (<c>RequestFormatLifecycle</c>); the only thing added here is the host's live transfer, which no stored fact describes.
/// </summary>
public static class AdminFormatPresentation
{
    public static string? Description(BookRequestFormatResponse format, AdminActiveAcquisitionResponse? liveTransfer)
    {
        ArgumentNullException.ThrowIfNull(format);
        return liveTransfer is not null ? AdminAcquisitionProgressText.Describe(liveTransfer) : format.ProgressDescription;
    }
}
