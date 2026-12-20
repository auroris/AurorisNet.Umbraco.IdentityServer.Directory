using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Umbraco.Cms.Core;
using Umbraco.Cms.Core.Security;
using Umbraco.Cms.Core.Services;

namespace DirectoryAccounts.Tests;

/// <summary>
/// A second site, as a host that signs in through an identity server sets one up: usernames are
/// email addresses, as Umbraco has them unless told otherwise, the login providers follow from
/// <c>IdentityServer:Name</c>, the package's own policies are in place, and the host provisions a
/// website member for every new backoffice user.
/// </summary>
public sealed class ProvisioningSiteFixture : IAsyncLifetime
{
    internal const string UserProvider = "Umbraco.TestServer";
    internal const string MemberProvider = "UmbracoMembers.TestServer";

    private readonly string root = TestSite.CreateRoot();
    private TestSite? site;

    internal TestSite Site => site ?? throw new InvalidOperationException("The site has not started.");

    /// <summary>Starts the site with the fake lookup and the member provisioner.</summary>
    public async ValueTask InitializeAsync()
    {
        var lookup = new FakeDirectoryLookup();
        lookup.People.AddRange(
        [
            FakeDirectoryLookup.Person(ProvisioningSiteTests.StaffSid, "Staff.Person", "Staff Person", ProvisioningSiteTests.StaffEmail),
            FakeDirectoryLookup.Person(ProvisioningSiteTests.UnmailedSid, "Unmailed.Person", "Unmailed Person"),
            FakeDirectoryLookup.Person(ProvisioningSiteTests.NamesakeSid, "Namesake.Person", "Namesake Person", ProvisioningSiteTests.NamesakeEmail),
            FakeDirectoryLookup.Person(ProvisioningSiteTests.HeldSid, "Held.Person", "Held Person", ProvisioningSiteTests.HeldEmail),
            FakeDirectoryLookup.Person(ProvisioningSiteTests.UnlinkedSid, "Unlinked.Person", "Unlinked Person", ProvisioningSiteTests.UnlinkedEmail),
        ]);
        site = await TestSite.StartAsync(root, new Dictionary<string, string?>
        {
            ["IdentityServer:Name"] = "Test Server",
            ["Directory:Source"] = "ActiveDirectory",
        }, services =>
        {
            services.AddSingleton<IDirectoryLookup>(lookup);
            services.AddSingleton<TestMemberProvisioner>();
            services.AddSingleton<IBackOfficeMemberProvisioner>(provider => provider.GetRequiredService<TestMemberProvisioner>());
        }, TestContext.Current.CancellationToken);
    }

    /// <summary>Stops the site and deletes its folder.</summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (site is not null) await site.DisposeAsync();
        }
        finally { TestSite.DeleteRoot(root); }
    }
}

/// <summary>Creating backoffice users on a site that names them by email and provisions their website members.</summary>
[Collection(nameof(SiteCollection))]
public sealed class ProvisioningSiteTests(ProvisioningSiteFixture fixture) : IClassFixture<ProvisioningSiteFixture>
{
    internal const string StaffSid = "S-1-5-21-10-20-40-2001";
    internal const string UnmailedSid = "S-1-5-21-10-20-40-2002";
    internal const string NamesakeSid = "S-1-5-21-10-20-40-2003";
    internal const string HeldSid = "S-1-5-21-10-20-40-2004";
    internal const string UnlinkedSid = "S-1-5-21-10-20-40-2005";
    internal const string StaffEmail = "staff.person@example.invalid";
    internal const string NamesakeEmail = "namesake.person@example.invalid";
    internal const string HeldEmail = "held.person@example.invalid";
    internal const string UnlinkedEmail = "unlinked.person@example.invalid";
    private const string Api = "/umbraco/management/api/v1/directory/users";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private TestSite Site => fixture.Site;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>A user is named by email and linked under the providers of the identity server.</summary>
    [Fact]
    public async Task A_user_is_named_by_email_and_linked_under_the_providers_of_the_identity_server()
    {
        using var administrator = await Site.SignInAsAdministratorAsync();

        var created = await CreatedAsync(await PostAsync(administrator, StaffSid));
        Assert.Equal((StaffEmail, StaffEmail, "Staff Person"), (created.Username, created.Email, created.Name));
        Assert.Equal([(ProvisioningSiteFixture.UserProvider, StaffSid)], Site.Logins(created.Key));

        // The host's member for the user is made in the same request and carries the SID as well.
        var provisioned = Assert.Single(Site.Services.GetRequiredService<TestMemberProvisioner>().Provisioned, entry => entry.Username == StaffEmail);
        Assert.Equal((StaffEmail, "Staff Person"), (provisioned.Email, provisioned.Name));
        var member = Site.Services.GetRequiredService<IMemberService>().GetById(provisioned.MemberKey);
        Assert.NotNull(member);
        Assert.Equal(StaffEmail, member.Username);
        Assert.Equal([(ProvisioningSiteFixture.MemberProvider, StaffSid)], Site.Logins(provisioned.MemberKey));

        // Someone the directory has no email address for is named by the address a sign-in would give them.
        var unmailed = await CreatedAsync(await PostAsync(administrator, UnmailedSid));
        Assert.Equal(("unmailed.person@localhost", "unmailed.person@localhost"), (unmailed.Username, unmailed.Email));
    }

    /// <summary>A provisioned member that signs in as someone else is a conflict that creates nothing.</summary>
    [Fact]
    public async Task A_provisioned_member_that_signs_in_as_someone_else_is_a_conflict_that_creates_nothing()
    {
        using var administrator = await Site.SignInAsAdministratorAsync();
        var members = Site.Services.GetRequiredService<IMemberService>();
        // The member the host matches to the new user already signs in with another Windows identity.
        var namesake = members.CreateMemberWithIdentity(NamesakeEmail, NamesakeEmail, "Earlier Namesake", AccountDirectorySettings.DefaultMemberTypeAlias, isApproved: true);
        Site.Services.GetRequiredService<IExternalLoginWithKeyService>().Save(namesake.Key, [new ExternalLogin(ProvisioningSiteFixture.MemberProvider, "S-1-5-21-10-20-40-9999")]);

        var problem = await ProblemAsync(await PostAsync(administrator, NamesakeSid));
        Assert.Equal("Conflicting member login", problem.Title);

        // The member keeps its sign-in, and the user made on the way there is gone with its link.
        Assert.Equal([(ProvisioningSiteFixture.MemberProvider, "S-1-5-21-10-20-40-9999")], Site.Logins(namesake.Key));
        AssertNoUser(NamesakeEmail, NamesakeSid);
    }

    /// <summary>An identity another member holds is a conflict that creates nothing.</summary>
    [Fact]
    public async Task An_identity_another_member_holds_is_a_conflict_that_creates_nothing()
    {
        using var administrator = await Site.SignInAsAdministratorAsync();
        var members = Site.Services.GetRequiredService<IMemberService>();
        // The person already signs in to the website as a member the host does not match to the new user.
        var holder = members.CreateMemberWithIdentity("held.elsewhere", "held.elsewhere@example.invalid", "Held Elsewhere", AccountDirectorySettings.DefaultMemberTypeAlias, isApproved: true);
        Site.Services.GetRequiredService<IExternalLoginWithKeyService>().Save(holder.Key, [new ExternalLogin(ProvisioningSiteFixture.MemberProvider, HeldSid)]);

        var problem = await ProblemAsync(await PostAsync(administrator, HeldSid));
        Assert.Equal("Conflicting member login", problem.Title);

        // Neither the user nor the member the host made for it outlives the refusal.
        AssertNoUser(HeldEmail, HeldSid);
        Assert.Null(members.GetByEmail(HeldEmail));
        Assert.Equal(holder.Key, Guid.Parse(Assert.Single(Site.Services.GetRequiredService<IExternalLoginWithKeyService>().Find(ProvisioningSiteFixture.MemberProvider, HeldSid)).UserId));
    }

    /// <summary>The packages own policies answer where a site registers none.</summary>
    [Fact]
    public async Task The_packages_own_policies_answer_where_a_site_registers_none()
    {
        using var administrator = await Site.SignInAsAdministratorAsync();
        var users = Site.Services.GetRequiredService<IUserService>();
        var handMade = await Site.CreateEditorAsync(UnlinkedEmail, UnlinkedEmail, "Hand Made", "Local-test-only-Unlinked76!");

        // The default sign-in opens an account by its SID link only, so an unlinked account with the name is in the way.
        var taken = await ProblemAsync(await PostAsync(administrator, UnlinkedSid));
        Assert.Equal("Username taken", taken.Title);
        Assert.Contains("signing in does not link an account by its name", taken.Detail);
        Assert.Empty(Site.Logins(handMade.Key));

        // The default retirement rule knows an account renamed to the SID, and says how to bring it back.
        handMade.Username = UnlinkedSid;
        handMade.IsApproved = false;
        users.Save(handMade);
        var retired = await ProblemAsync(await PostAsync(administrator, UnlinkedSid));
        Assert.Equal("Retired account", retired.Title);
        Assert.EndsWith(new RetiredDirectoryAccounts().RestoreAdvice(DirectoryAccountKind.User), retired.Detail);
    }

    private void AssertNoUser(string email, string sid)
    {
        var users = Site.Services.GetRequiredService<IUserService>();
        Assert.Null(users.GetByEmail(email));
        Assert.Null(users.GetByUsername(email));
        Assert.Empty(Site.Services.GetRequiredService<IExternalLoginWithKeyService>().Find(ProvisioningSiteFixture.UserProvider, sid));
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string sid)
        => client.PostAsJsonAsync(Api, new { sid, userGroupKeys = new[] { Constants.Security.EditorGroupKey } }, Cancellation);

    private static async Task<CreatedAccount> CreatedAsync(HttpResponseMessage response)
        => JsonSerializer.Deserialize<CreatedAccount>(await BodyAsync(response, HttpStatusCode.Created), Json)!;

    private static async Task<(string Title, string Detail)> ProblemAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await BodyAsync(response, HttpStatusCode.Conflict));
        return (problem.RootElement.GetProperty("title").GetString()!, problem.RootElement.GetProperty("detail").GetString()!);
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(Cancellation);
            Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
            return body;
        }
    }
}
