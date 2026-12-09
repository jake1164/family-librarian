using FamilyLibrarian.Application.Publishing;
using FamilyLibrarian.Domain.Communications;

namespace FamilyLibrarian.Application.Communications;

/// <summary>Sends the administrator-requested SMTP probe for a saved provider configuration.</summary>
public interface ISmtpTestSender
{
    Task<ConnectionTestOutcome> SendTestAsync(
        SmtpSettings settings, string recipientAddress, CancellationToken cancellationToken);

    /// <summary>Connects and signs in with a saved configuration, then disconnects. Sends nothing.</summary>
    Task<ConnectionTestOutcome> CheckSignInAsync(SmtpSettings settings, CancellationToken cancellationToken);
}
