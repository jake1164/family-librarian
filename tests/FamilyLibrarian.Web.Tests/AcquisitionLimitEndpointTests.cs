using System.Net;
using System.Net.Http.Json;
using FamilyLibrarian.Contracts.Acquisition;
using FamilyLibrarian.Domain.Audit;
using FamilyLibrarian.Infrastructure.Persistence;
using FamilyLibrarian.Web.Tests.Harness;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static FamilyLibrarian.Web.Tests.AcquisitionLimitTestSupport;

namespace FamilyLibrarian.Web.Tests;

/// <summary>Settings, pause controls, per-account allowances and who may see or change them.</summary>
[TestClass]
public sealed class AcquisitionLimitEndpointTests
{
    [TestMethod]
    public async Task ANewInstallationUsesTheFactoryDefaultsWithBothControlsOn()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);

        var settings = await admin.GetFromJsonAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits");

        var expected = new AcquisitionLimitValuesDto(Quota(200), Capacity(100), 5, Quota(50), Capacity(50));
        Assert.AreEqual(expected, settings!.Values);
        Assert.AreEqual(expected, settings.FactoryDefaults);
        Assert.IsFalse(settings.IsCustomized);
        Assert.IsTrue(settings.AcceptNewRequests);
        Assert.IsTrue(settings.ProcessQueue);
        Assert.AreEqual("UTC", settings.TimeZoneId);
    }

    [TestMethod]
    public async Task LimitsPausesAndAllowancesSurviveARestartAndResettingLimitsLeavesTheRestAlone()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        var tight = new AcquisitionLimitValuesDto(Quota(5), Capacity(3), 1, Quota(2, "Weekly"), Capacity(null));
        await SetLimitsAsync(admin, tight, "America/New_York");
        await SetControlAsync(admin, "process-queue", false);
        await SetControlAsync(admin, "accept-new-requests", false);
        var me = (await admin.GetFromJsonAsync<AccountAllowanceListResponse>($"{AdminPath}/allowances"))!.Accounts[0];
        (await admin.PutAsJsonAsync($"{AdminPath}/allowances/{me.UserId}",
            new AccountAllowanceDto("Unlimited", 0, "Daily", "Custom", 7))).EnsureSuccessStatusCode();

        await using var restarted = fixture.RestartHost();
        using var again = await SignInAsync(restarted, admin: true);
        var saved = await again.GetFromJsonAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits");
        Assert.AreEqual(tight, saved!.Values);
        Assert.AreEqual("America/New_York", saved.TimeZoneId);
        Assert.IsTrue(saved.IsCustomized);
        Assert.IsFalse(saved.AcceptNewRequests);
        Assert.IsFalse(saved.ProcessQueue);

        // "Reset all" fills the form with the factory defaults; saving that is what applies it.
        await SetLimitsAsync(again, saved.FactoryDefaults, saved.TimeZoneId);

        var reset = await again.GetFromJsonAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits");
        Assert.IsFalse(reset!.IsCustomized);
        Assert.AreEqual(reset.FactoryDefaults, reset.Values);
        Assert.IsFalse(reset.AcceptNewRequests, "Resetting limits never changes a pause switch.");
        Assert.IsFalse(reset.ProcessQueue);
        var allowance = (await again.GetFromJsonAsync<AccountAllowanceListResponse>($"{AdminPath}/allowances"))!
            .Accounts.Single(account => account.UserId == me.UserId);
        Assert.IsFalse(allowance.QuotaInherited, "Resetting limits never removes an account's own allowance.");
        Assert.AreEqual(7, allowance.EffectiveOutstanding.Limit);
    }

    [TestMethod]
    public async Task InvalidValuesAreRefusedWithEveryProblemAndNothingChanges()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);

        var response = await admin.PutAsJsonAsync($"{AdminPath}/limits", new UpdateAcquisitionLimitsRequest(
            new AcquisitionLimitValuesDto(Quota(-1), Capacity(-5), 0, Quota(1), Capacity(1)), "Nowhere/Place"));
        var badPeriod = await admin.PutAsJsonAsync($"{AdminPath}/limits", new UpdateAcquisitionLimitsRequest(
            Limits() with { GlobalQuota = new AcquisitionQuotaDto(false, 1, "Hourly") }, "UTC"));
        var someone = (await admin.GetFromJsonAsync<AccountAllowanceListResponse>($"{AdminPath}/allowances"))!.Accounts[0];
        var badAllowance = await admin.PutAsJsonAsync($"{AdminPath}/allowances/{someone.UserId}",
            new AccountAllowanceDto("Custom", -1, "Daily", "Sometimes", 0));
        var unknownAccount = await admin.PutAsJsonAsync($"{AdminPath}/allowances/{Guid.NewGuid()}",
            new AccountAllowanceDto("Unlimited", 0, "Daily", "Inherit", 0));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        foreach (var named in new[] { "Global request quota", "Global outstanding limit", "Concurrent acquisition workflows", "time zone" })
        {
            Assert.Contains(named, text);
        }

        Assert.AreEqual(HttpStatusCode.BadRequest, badPeriod.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, badAllowance.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, unknownAccount.StatusCode);
        Assert.IsFalse((await admin.GetFromJsonAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits"))!.IsCustomized);
    }

    [TestMethod]
    public async Task MembersCannotSeeOrChangeHouseholdSettingsCapacityOrAnyAllowanceIncludingTheirOwn()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var member = await SignInAsync(fixture, admin: false);
        using var admin = await SignInAsync(fixture, admin: true);
        var accounts = (await admin.GetFromJsonAsync<AccountAllowanceListResponse>($"{AdminPath}/allowances"))!.Accounts;

        foreach (var path in new[] { "limits", "capacity", "allowances" })
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, (await member.GetAsync($"{AdminPath}/{path}")).StatusCode, path);
        }

        Assert.AreEqual(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"{AdminPath}/limits",
            new UpdateAcquisitionLimitsRequest(Limits(), "UTC"))).StatusCode);
        foreach (var control in new[] { "accept-new-requests", "process-queue" })
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync(
                $"{AdminPath}/controls/{control}", new SetAcquisitionControlRequest(false))).StatusCode, control);
        }

        foreach (var account in accounts)
        {
            Assert.AreEqual(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"{AdminPath}/allowances/{account.UserId}",
                new AccountAllowanceDto("Unlimited", 0, "Daily", "Unlimited", 0))).StatusCode);
        }

        using var anonymous = fixture.CreateAnonymousClient();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/me/acquisition-allowance")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{AdminPath}/capacity")).StatusCode);

        // A signed-in administrator without the anti-forgery header changes nothing either.
        using var noToken = await fixture.CreateAdminClientAsync();
        Assert.AreEqual(HttpStatusCode.BadRequest, (await noToken.PutAsJsonAsync(
            $"{AdminPath}/controls/process-queue", new SetAcquisitionControlRequest(false))).StatusCode);
        Assert.IsTrue((await admin.GetFromJsonAsync<AcquisitionLimitSettingsResponse>($"{AdminPath}/limits"))!.ProcessQueue);
    }

    [TestMethod]
    public async Task AMemberSeesOnlyTheirOwnUsage()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        using var member = await SignInAsync(fixture, admin: false);
        await SetLimitsAsync(admin, Limits(globalQuota: 40, globalOutstanding: 30, userQuota: 10, userOutstanding: 8));
        var works = await WorksAsync(fixture, admin, 3);
        await RequestAsync(admin, works[0], "Ebook", "Audiobook");
        await RequestAsync(admin, works[1]);
        await RequestAsync(member, works[2]);

        var mine = await MyAllowanceAsync(member);

        Assert.AreEqual(1, mine.QuotaUsed);
        Assert.AreEqual(9, mine.QuotaRemaining);
        Assert.AreEqual(1, mine.OutstandingUsed);
        Assert.AreEqual(7, mine.OutstandingRemaining);
        Assert.IsNull(mine.Restriction);
        Assert.AreEqual(3, (await MyAllowanceAsync(admin)).QuotaUsed);
    }

    [TestMethod]
    public async Task EveryChangeIsAuditedWithoutSecrets()
    {
        await using var fixture = WebTestFixture.Require(await WebTestFixture.CreateAsync());
        using var admin = await SignInAsync(fixture, admin: true);
        await SetLimitsAsync(admin, Limits(globalOutstanding: 3));
        await SetControlAsync(admin, "process-queue", false);
        var account = (await admin.GetFromJsonAsync<AccountAllowanceListResponse>($"{AdminPath}/allowances"))!.Accounts[0];
        (await admin.PutAsJsonAsync($"{AdminPath}/allowances/{account.UserId}",
            new AccountAllowanceDto("Custom", 4, "Monthly", "Inherit", 0))).EnsureSuccessStatusCode();

        await using var scope = fixture.Services.CreateAsyncScope();
        var events = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().ToArrayAsync();

        foreach (var action in new[]
                 {
                     AuditActions.AcquisitionLimitsChanged, AuditActions.AcquisitionControlsChanged,
                     AuditActions.AccountAcquisitionAllowanceChanged
                 })
        {
            Assert.IsNotNull(events.Single(item => item.Action == action).ActorUserId, action);
        }
    }
}
