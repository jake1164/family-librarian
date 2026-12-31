using System.Text;
using FamilyLibrarian.Application.Conversation;
using FamilyLibrarian.Application.ModelTesting;
using FamilyLibrarian.Domain.ModelGateway;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Catalog;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Playwright;

namespace FamilyLibrarian.Web.Tests;

/// <summary>
/// Real-browser acceptance for searching by cover photo. Only a browser can show that a full-size phone photo is shrunk under the
/// host's limits, that its embedded details are left behind, and that a picture it cannot open ends in a message. Opt in with
/// <c>FAMILY_LIBRARIAN_COVER_PHOTO_BROWSER_TESTS=1</c>; the class is also in the Release category.
/// </summary>
[TestClass]
[TestCategory("Release")]
public sealed class CoverPhotoBrowserTests
{
    private const string OptInVariable = "FAMILY_LIBRARIAN_COVER_PHOTO_BROWSER_TESTS";
    private const string PrivateDetail = "GPS-PRIVATE-DETAIL";

    /// <summary>A noisy 12-megapixel JPEG, the size a phone camera takes, made by the browser.</summary>
    private const string PhonePhotoScript = """
        async () => {
            const canvas = document.createElement('canvas');
            canvas.width = 4032; canvas.height = 3024;
            const context = canvas.getContext('2d');
            const pixels = context.createImageData(4032, 3024);
            for (let i = 0; i < pixels.data.length; i++) pixels.data[i] = i % 4 === 3 ? 255 : Math.random() * 90 + 80;
            context.putImageData(pixels, 0, 0);
            return canvas.toDataURL('image/jpeg', 0.9).split(',')[1];
        }
        """;

    private sealed class VisionModel : IModelClient
    {
        public List<ModelImage> Images { get; } = [];

        public Task<ModelResponse> CompleteAsync(ModelConnection connection, ModelRequest request, CancellationToken cancellationToken)
        {
            Images.AddRange(request.Messages.SelectMany(message => message.Images ?? []));
            return Task.FromResult(new ModelResponse(true, ModelFailureKind.None, null,
                "{\"schema\":\"cover-identification/1\",\"legible\":true,\"title\":\"The Hobbit\",\"author\":null}", [], "stop", "test/vision", new(10, 10, 20), 1));
        }
    }

    /// <summary>Puts an Exif block straight after the start marker, where a camera writes the place a photo was taken.</summary>
    private static byte[] WithExif(byte[] jpeg)
    {
        var detail = Encoding.ASCII.GetBytes("Exif\0\0" + PrivateDetail);
        return [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(detail.Length + 2), .. detail, .. jpeg.AsSpan(2)];
    }

    [TestMethod]
    [DataRow(1280)]
    [DataRow(390)]
    public async Task APhonePhotoIsShrunkStrippedAndSearchedAndAnUnreadableOneSaysSo(int width)
    {
        if (Environment.GetEnvironmentVariable(OptInVariable) != "1")
            Assert.Inconclusive($"Set {OptInVariable}=1 for the isolated cover photo browser acceptance test.");

        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        var model = new VisionModel();
        await using var original = new FamilyLibrarianAppFactory(fixture.ConnectionString, services =>
        {
            services.RemoveAll<IModelClient>();
            services.AddSingleton<IModelClient>(model);
            services.AddHostedService<CatalogSearchRunHostedService>();
        });
        await using var factory = original.WithWebHostBuilder(builder => builder.UseStaticWebAssets());
        factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        using var client = factory.CreateClient();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var settings = new ModelGatewaySettings(DateTimeOffset.UtcNow);
            settings.Configure("http://example.test", false, null, DateTimeOffset.UtcNow);
            settings.ConfigureRole(ModelRole.VisionCoverIdentification, true, ModelPlacement.Local, "test/vision", null, null, DateTimeOffset.UtcNow);
            settings.SetEnabled(true, null, DateTimeOffset.UtcNow);
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            database.Add(settings);
            await database.SaveChangesAsync();
        }

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            ExecutablePath = Environment.GetEnvironmentVariable("FAMILY_LIBRARIAN_E2E_CHROMIUM_EXECUTABLE")
        });
        var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = width, Height = 1000 } });
        await page.GotoAsync(new Uri(client.BaseAddress!, "/search").ToString());
        await page.GetByLabel("Email", new() { Exact = true }).FillAsync(WebTestFixture.UserEmail);
        await page.GetByLabel("Password", new() { Exact = true }).FillAsync(WebTestFixture.UserPassword);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        var button = page.GetByRole(AriaRole.Button, new() { Name = "Use a cover photo" });
        await Assertions.Expect(button).ToBeVisibleAsync();

        async Task ChooseAsync(string name, string type, byte[] bytes)
        {
            var chooser = await page.RunAndWaitForFileChooserAsync(() => button.ClickAsync());
            await chooser.SetFilesAsync(new FilePayload { Name = name, MimeType = type, Buffer = bytes });
        }

        await ChooseAsync("cover.heic", "image/heic", new byte[2_000]);
        await Assertions.Expect(page.Locator(".cover-photo-message")).ToContainTextAsync("couldn't open", new() { Timeout = 12_000 });
        Assert.IsEmpty(model.Images);

        var photo = WithExif(Convert.FromBase64String(await page.EvaluateAsync<string>(PhonePhotoScript)));
        Assert.IsFalse(CoverImageInspector.Inspect(photo, "image/jpeg").IsValid, "The original is over the host's limits, so the test proves the shrinking.");
        await ChooseAsync("cover.jpg", "image/jpeg", photo);

        await Assertions.Expect(page.GetByLabel("Title, author, or ISBN")).ToHaveValueAsync("The Hobbit", new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator(".search-result-title").First).ToContainTextAsync("The Hobbit");
        await Assertions.Expect(button).ToBeEnabledAsync();
        var sent = model.Images.Single();
        var check = CoverImageInspector.Inspect(sent.Bytes, sent.MimeType);
        Assert.IsTrue(check.IsValid, check.Reason);
        Assert.AreEqual((2048, 1536), (check.Width, check.Height));
        Assert.IsFalse(Encoding.Latin1.GetString(sent.Bytes).Contains(PrivateDetail, StringComparison.Ordinal), "Embedded details never reach the model.");
        Assert.IsFalse(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth > window.innerWidth"), "The page scrolls sideways.");
    }
}
