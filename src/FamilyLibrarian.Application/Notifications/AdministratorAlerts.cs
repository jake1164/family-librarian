using FamilyLibrarian.Application.Accounts;
using FamilyLibrarian.Application.Communications;
using FamilyLibrarian.Domain.Communications;
using FamilyLibrarian.Domain.Notifications;

namespace FamilyLibrarian.Application.Notifications;

/// <summary>
/// Sends an administrator notice outside the app: one queued message per active administrator, which the outbound
/// dispatcher delivers by every channel that is set up and holds during quiet hours. Which notices are sent this way,
/// and to whom, is decided here and in its callers only.
/// </summary>
public sealed class AdministratorAlerts(IUserAccountStore accounts, OutboundCommunicationService outbound)
{
    public async Task SendAsync(Guid requestId, string subject, string detail, CancellationToken cancellationToken)
    {
        var body = $"{subject}\n\n{detail}\n\nOpen the request in Family Librarian.";
        foreach (var administrator in await accounts.ListActiveAdminsAsync(cancellationToken))
        {
            await outbound.EnqueueAsync(
                administrator.Id, OutboundCommunicationTypes.AdministratorAlert, body, subject,
                NotificationSubjectTypes.BookRequest, requestId, cancellationToken);
        }
    }
}
