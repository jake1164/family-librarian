using FamilyLibrarian.Domain.ModelGateway;

namespace FamilyLibrarian.Application.ModelGateway;

/// <summary>
/// Whether the current settings let a cover photo reach a model, so the control can be hidden instead of failing. It mirrors the
/// refusals the execution policy makes from settings alone; the policy still decides every call, including budgets and outages.
/// </summary>
public sealed class CoverPhotoAvailability(IModelRoleResolver resolver)
{
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        var resolution = await resolver.ResolveAsync(ModelRole.VisionCoverIdentification, cancellationToken);
        return resolution.IsAvailable &&
            (!resolution.IsCloud || (resolution.AllowCloudExcerpts && resolution.Limits.CloudDailyRequests > 0 && resolution.Limits.CloudDailyTokens > 0));
    }
}
