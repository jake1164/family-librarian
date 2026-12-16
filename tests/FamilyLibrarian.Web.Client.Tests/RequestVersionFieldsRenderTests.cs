using Bunit;
using FamilyLibrarian.Web.Client.Requests;
using MudBlazor.Services;

namespace FamilyLibrarian.Web.Client.Tests;

[TestClass]
public sealed class RequestVersionFieldsRenderTests
{
    [TestMethod]
    public async Task AWrongCopyAsksOnlyWhatIsWrong()
    {
        await using var context = CreateContext();
        var fields = context.Render<RequestVersionFields>(parameters => parameters
            .Add(component => component.RequireSpecificVersion, true)
            .Add(component => component.Kind, VersionKinds.WrongCopy));

        StringAssert.Contains(fields.Markup, "What&#x27;s wrong?", StringComparison.Ordinal);
        Assert.IsEmpty(fields.FindAll(".mud-select"));
    }

    [TestMethod]
    [DataRow("the Swedish one", "Edition")]
    [DataRow("", "")]
    public async Task TypingAVersionIsWhatMakesAnOrdinaryRequestAVersionRequest(string typed, string expected)
    {
        await using var context = CreateContext();
        var kind = typed.Length == 0 ? VersionKinds.SpecificVersion : string.Empty;
        var fields = context.Render<RequestVersionFields>(parameters => parameters
            .Add(component => component.Kind, kind)
            .Add(component => component.KindChanged, value => kind = value));

        fields.Find("textarea").Change(typed);

        Assert.AreEqual(expected, kind);
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        return context;
    }
}
