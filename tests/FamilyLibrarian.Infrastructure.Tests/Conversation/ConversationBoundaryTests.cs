using System.Reflection;
using FamilyLibrarian.Application.Abstractions;
using FamilyLibrarian.Application.Catalog;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.Integrations;
using FamilyLibrarian.Application.ModelGateway;
using FamilyLibrarian.Application.Requests;

namespace FamilyLibrarian.Infrastructure.Tests.Conversation;

/// <summary>
/// Pins the conversation's reach. Chat may search, read, list the caller's requests and create an ordinary request, and
/// nothing else: no approval, security override, publishing, import or acquisition services, and no administrative action.
/// Adding a dependency here is a deliberate, reviewed change.
/// </summary>
[TestClass]
public sealed class ConversationBoundaryTests
{
    private static readonly HashSet<Type> AllowedExternalDependencies =
    [
        typeof(ICurrentUser),
        typeof(IClock),
        typeof(ICatalogSearchService),
        typeof(IActiveMetadataProviderResolver),
        typeof(CatalogWorkResolver),
        typeof(BookRequestService),
        typeof(ICandidateAvailabilityService),
        typeof(SeriesPositionService),

        // The shared, read-only catalog-answer facade and its bounded retained-context store. Both were reviewed as the same answer
        // contract the browse pages read from; neither writes catalog, request, follow, notification or delivery state.
        typeof(FamilyLibrarian.Application.Catalog.Answers.ICatalogAnswerService),
        typeof(FamilyLibrarian.Application.Catalog.Answers.CatalogAnswerContextStore),

        // Re-read at the async boundaries before provider work and before an action, so a disabled account cannot keep chatting.
        typeof(FamilyLibrarian.Application.Accounts.IUserAccountStore),

        // The answer contract's subject-kind enum, carried by one retained reference. A value, not a service: it names a series,
        // an author, a book or a title and reaches nothing.
        typeof(FamilyLibrarian.Application.Catalog.Answers.CatalogSubjectKind),
        typeof(SeriesOrderingKind)
    ];

    /// <summary>
    /// The only conversation types that may reach a model, and only through the governed execution policy (alpha.6 M4-5). The
    /// engine itself never does: it sees the optional <see cref="IBookIntentInterpreter"/> and <see cref="IBookQuestionReader"/> and nothing model-shaped.
    /// </summary>
    private static readonly HashSet<Type> MayUseTheModelExecutionPolicy =
        [typeof(ModelBookIntentInterpreter), typeof(ModelBookQuestionReader), typeof(CoverIdentificationService)];

    /// <summary>
    /// The only conversation types that may report what a model call led to, through the workflow observer. It records effect flags
    /// against a usage record id for diagnostics: no text, no person data, and it cannot start a model call or change a request.
    /// </summary>
    private static readonly HashSet<Type> MayObserveModelWorkflow = [typeof(ConversationService), typeof(CoverIdentificationService)];

    /// <summary>
    /// The only conversation type that may hand a finished decision to the decision-capture sink (A6-TUNER-C1-b). The sink saves the
    /// normalized message only while the administrator's separate chat switch is on, and it cannot start a model call or change how a
    /// message is read: failures are swallowed.
    /// </summary>
    private static readonly HashSet<Type> MayCaptureDecisions = [typeof(ModelBookIntentInterpreter)];

    private static IEnumerable<Type> ConversationTypes() =>
        typeof(IConversationService).Assembly.GetTypes()
            .Where(type => type.Namespace == "FamilyLibrarian.Application.Conversation" && !type.IsNested && !type.IsInterface);

    [TestMethod]
    public void EveryConversationTypeDependsOnlyOnTheAllowListedServices()
    {
        foreach (var type in ConversationTypes())
        {
            foreach (var parameter in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic).SelectMany(constructor => constructor.GetParameters()))
            {
                var parameterType = parameter.ParameterType;
                var allowed = parameterType.Namespace == "FamilyLibrarian.Application.Conversation" ||
                              AllowedExternalDependencies.Contains(parameterType) ||
                              (parameterType == typeof(IModelExecutionPolicy) && MayUseTheModelExecutionPolicy.Contains(type)) ||
                              (parameterType == typeof(IModelWorkflowObserver) && MayObserveModelWorkflow.Contains(type)) ||
                              (parameterType == typeof(FamilyLibrarian.Application.DecisionCapture.IDecisionCaptureSink) && MayCaptureDecisions.Contains(type)) ||
                              parameterType.Namespace?.StartsWith("System", StringComparison.Ordinal) == true;
                Assert.IsTrue(allowed, $"{type.Name} must not depend on {parameterType.FullName}.");
            }
        }
    }

    [TestMethod]
    public void TheToolSurfaceHasNoAdministrativeOrAcquisitionOperation()
    {
        var names = typeof(IConversationTools).GetMethods().Select(method => method.Name).Order().ToArray();

        Assert.AreEqual(
            // CheckLibraryForChoiceAsync (CHAT-ANSWER-1) is the same read-only library check as CheckLibraryAsync, by catalog id.
            "CheckLibraryAsync,CheckLibraryForChoiceAsync,CreateBookRequestAsync,FindSeriesBooksAsync,GetBookDetailsAsync,GetMyRequestsAsync,ResolveWorkAsync,SearchBooksAsync",
            string.Join(",", names),
            "A new conversation action needs an explicit design and security review.");
        Assert.IsFalse(names.Any(name =>
            name.Contains("Approve", StringComparison.OrdinalIgnoreCase) || name.Contains("Override", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Publish", StringComparison.OrdinalIgnoreCase) || name.Contains("Import", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Download", StringComparison.OrdinalIgnoreCase) || name.Contains("Discard", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ConversationCodeNeverMentionsAdministratorAuthority()
    {
        // The engine has no administrator concept: a verified Matrix link grants a member's authority, never an admin's.
        foreach (var type in ConversationTypes())
        {
            var members = type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
            Assert.IsFalse(members.Any(member => member.Name.Contains("Admin", StringComparison.OrdinalIgnoreCase)), type.Name);
        }

        Assert.IsFalse(typeof(ConversationBookTools).GetConstructors().Single().GetParameters()
            .Any(parameter => parameter.ParameterType == typeof(ICurrentAdministrator)));
    }
}
