using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Composing;
using Umbraco.Cms.Core.DependencyInjection;
using Umbraco.Cms.Core.Logging;
using Umbraco.Cms.Core.Models.Membership;

namespace DirectoryAccounts.Tests;

/// <summary>The <c>Directory</c> settings, the choice of source, and the default seams, without a site.</summary>
public sealed class SettingsTests
{
    private const string Authority = "https://login.example.invalid/IdentityServer";

    /// <summary>The defaults link under the IdentityServer schemes and create Members.</summary>
    [Fact]
    public void The_defaults_link_under_the_IdentityServer_schemes_and_create_Members()
    {
        var settings = new AccountDirectorySettings();
        Assert.Equal(AccountDirectorySource.Auto, settings.Source);
        Assert.Null(settings.UseLocalAccounts);
        Assert.Null(settings.IdentityServerAuthority);
        Assert.Null(settings.IdentityServerApiKey);
        Assert.False(settings.IdentityServerAcceptAnyServerCertificate);
        Assert.Equal("Umbraco.IdentityServer", settings.LoginProvider(DirectoryAccountKind.User));
        Assert.Equal("UmbracoMembers.IdentityServer", settings.LoginProvider(DirectoryAccountKind.Member));
        Assert.Equal("Member", settings.EffectiveMemberTypeAlias);

        // Empty values mean the defaults; others are trimmed.
        var blank = new AccountDirectorySettings { BackOfficeLoginProvider = " ", MemberLoginProvider = "", MemberTypeAlias = " " };
        Assert.Equal(AccountDirectorySettings.DefaultBackOfficeLoginProvider, blank.LoginProvider(DirectoryAccountKind.User));
        Assert.Equal(AccountDirectorySettings.DefaultMemberLoginProvider, blank.LoginProvider(DirectoryAccountKind.Member));
        Assert.Equal(AccountDirectorySettings.DefaultMemberTypeAlias, blank.EffectiveMemberTypeAlias);
        Assert.Equal("Umbraco.Domain", new AccountDirectorySettings { BackOfficeLoginProvider = " Umbraco.Domain " }.LoginProvider(DirectoryAccountKind.User));
    }

    /// <summary>Auto follows the local accounts setting then the identity server then the domain.</summary>
    [Fact]
    public void Auto_follows_the_local_accounts_setting_then_the_identity_server_then_the_domain()
    {
        var external = new AccountDirectorySettings { IdentityServerAuthority = Authority };
        Assert.Equal(AccountDirectorySource.LocalAccounts, Choose(new() { UseLocalAccounts = true, IdentityServerAuthority = Authority }));
        Assert.Equal(AccountDirectorySource.IdentityServer, Choose(external));
        Assert.Equal(AccountDirectorySource.IdentityServer, Choose(new() { UseLocalAccounts = false, IdentityServerAuthority = Authority }));
        Assert.Equal(AccountDirectorySource.ActiveDirectory, Choose(new() { UseLocalAccounts = false }));
        Assert.Equal(AccountDirectorySource.ActiveDirectory, Choose(new() { UseLocalAccounts = false, IdentityServerAuthority = " " }));
        Assert.Equal(AccountDirectorySettings.IsOutsideDomain ? AccountDirectorySource.LocalAccounts : AccountDirectorySource.ActiveDirectory,
            Choose(new()));
    }

    /// <summary>An explicit source wins.</summary>
    [Theory]
    [InlineData(AccountDirectorySource.ActiveDirectory)]
    [InlineData(AccountDirectorySource.IdentityServer)]
    [InlineData(AccountDirectorySource.LocalAccounts)]
    public void An_explicit_source_wins(AccountDirectorySource source)
    {
        Assert.Equal(source, Choose(new() { Source = source }));
        Assert.Equal(source, Choose(new() { Source = source, UseLocalAccounts = true, IdentityServerAuthority = Authority }));
        Assert.Equal(source, Choose(new() { Source = source, UseLocalAccounts = false }));
    }

    /// <summary>Both settings classes bind from the Directory section.</summary>
    [Fact]
    public void Both_settings_classes_bind_from_the_Directory_section()
    {
        // Through the package's own registration, as a site gets them.
        using var provider = Compose(new()
        {
            ["Directory:Source"] = "identityserver",
            ["Directory:UseLocalAccounts"] = "false",
            ["Directory:IdentityServerAuthority"] = Authority,
            ["Directory:IdentityServerApiKey"] = "a-test-key",
            ["Directory:IdentityServerAcceptAnyServerCertificate"] = "true",
            ["Directory:BackOfficeLoginProvider"] = "Umbraco.Domain",
            ["Directory:MemberLoginProvider"] = "UmbracoMembers.Domain",
            ["Directory:MemberTypeAlias"] = "employee",
            ["Directory:UserRootGlobal"] = "LDAP://OU=People,DC=example,DC=invalid",
            ["Directory:MaxTake"] = "40",
        });

        var settings = provider.GetRequiredService<IOptions<AccountDirectorySettings>>().Value;
        Assert.Equal(AccountDirectorySource.IdentityServer, settings.Source);
        Assert.False(settings.UseLocalAccounts);
        Assert.Equal((Authority, "a-test-key", true), (settings.IdentityServerAuthority, settings.IdentityServerApiKey, settings.IdentityServerAcceptAnyServerCertificate));
        Assert.Equal(("Umbraco.Domain", "UmbracoMembers.Domain", "employee"), (settings.BackOfficeLoginProvider, settings.MemberLoginProvider, settings.MemberTypeAlias));
        var lookup = provider.GetRequiredService<IOptions<DirectoryOptions>>().Value;
        Assert.Equal(("LDAP://OU=People,DC=example,DC=invalid", 40), (lookup.UserRootGlobal, lookup.MaxTake));
    }

    /// <summary>The IdentityServer section supplies defaults that Directory settings override.</summary>
    [Fact]
    public void The_IdentityServer_section_supplies_defaults_that_Directory_settings_override()
    {
        // A site that signs in through an identity server has already said where it is and what its schemes are called.
        using var fromIdentityServer = Compose(new()
        {
            ["IdentityServer:Name"] = "Test Server!",
            ["IdentityServer:Authority"] = Authority,
            ["IdentityServer:DirectoryApiKey"] = "identity-server-key",
            ["IdentityServer:AcceptAnyServerCertificate"] = "true",
        });
        var settings = fromIdentityServer.GetRequiredService<IOptions<AccountDirectorySettings>>().Value;
        Assert.Equal(("Umbraco.TestServer", "UmbracoMembers.TestServer"),
            (settings.LoginProvider(DirectoryAccountKind.User), settings.LoginProvider(DirectoryAccountKind.Member)));
        Assert.Equal((Authority, "identity-server-key", true),
            (settings.IdentityServerAuthority, settings.IdentityServerApiKey, settings.IdentityServerAcceptAnyServerCertificate));
        // The authority alone makes the server's directory API the source.
        Assert.IsType<IdentityServerAccountDirectory>(fromIdentityServer.GetRequiredService<IAccountDirectory>());

        // What the Directory section says itself wins, setting by setting.
        using var overridden = Compose(new()
        {
            ["IdentityServer:Name"] = "Test Server!",
            ["IdentityServer:Authority"] = Authority,
            ["IdentityServer:DirectoryApiKey"] = "identity-server-key",
            ["IdentityServer:AcceptAnyServerCertificate"] = "true",
            ["Directory:BackOfficeLoginProvider"] = "Umbraco.Domain",
            ["Directory:IdentityServerAuthority"] = "https://directory.example.invalid",
            ["Directory:IdentityServerApiKey"] = "directory-key",
            ["Directory:IdentityServerAcceptAnyServerCertificate"] = "false",
        });
        settings = overridden.GetRequiredService<IOptions<AccountDirectorySettings>>().Value;
        Assert.Equal(("Umbraco.Domain", "UmbracoMembers.TestServer"),
            (settings.LoginProvider(DirectoryAccountKind.User), settings.LoginProvider(DirectoryAccountKind.Member)));
        Assert.Equal(("https://directory.example.invalid", "directory-key", false),
            (settings.IdentityServerAuthority, settings.IdentityServerApiKey, settings.IdentityServerAcceptAnyServerCertificate));

        // A name without a letter or digit names no scheme, so the package's own defaults stand.
        using var unnamed = Compose(new() { ["IdentityServer:Name"] = " - " });
        settings = unnamed.GetRequiredService<IOptions<AccountDirectorySettings>>().Value;
        Assert.Equal((AccountDirectorySettings.DefaultBackOfficeLoginProvider, AccountDirectorySettings.DefaultMemberLoginProvider),
            (settings.LoginProvider(DirectoryAccountKind.User), settings.LoginProvider(DirectoryAccountKind.Member)));
        Assert.Equal(((string?)null, (string?)null, false),
            (settings.IdentityServerAuthority, settings.IdentityServerApiKey, settings.IdentityServerAcceptAnyServerCertificate));
    }

    /// <summary>A sites own registrations replace the defaults and a second call adds nothing.</summary>
    [Fact]
    public void A_sites_own_registrations_replace_the_defaults_and_a_second_call_adds_nothing()
    {
        var builder = new BareBuilder(new ConfigurationBuilder().Build());
        var lookup = new FakeDirectoryLookup();
        // One replacement registered before the package and one after it.
        builder.Services.AddSingleton<IDirectoryLookup>(lookup);
        builder.AddAccountDirectory();
        var registrations = builder.Services.Count;
        builder.AddAccountDirectory();
        Assert.Equal(registrations, builder.Services.Count);
        builder.Services.AddSingleton<IRetiredAccountPolicy, NoRetiredAccounts>();

        using var provider = builder.Services.BuildServiceProvider();
        Assert.Same(lookup, provider.GetRequiredService<IDirectoryLookup>());
        Assert.IsType<NoRetiredAccounts>(provider.GetRequiredService<IRetiredAccountPolicy>());
        // What the site left alone is the package's.
        Assert.IsType<DefaultSignInLinkPolicy>(provider.GetRequiredService<ISignInLinkPolicy>());
    }

    /// <summary>The startup description names the source without the key.</summary>
    [Fact]
    public void The_startup_description_names_the_source_without_the_key()
    {
        var external = new AccountDirectorySettings { IdentityServerAuthority = Authority, IdentityServerApiKey = "secret-test-key" };
        var described = AccountDirectoryExtensions.Describe(AccountDirectorySource.IdentityServer, external, new DirectoryOptions());
        Assert.Contains(Authority, described);
        Assert.Contains("Directory:IdentityServerApiKey", described);
        Assert.DoesNotContain("secret-test-key", described);
        Assert.Contains("under LDAP://DC=example,DC=invalid", AccountDirectoryExtensions.Describe(
            AccountDirectorySource.ActiveDirectory, new AccountDirectorySettings(), new DirectoryOptions { UserRoot = "LDAP://DC=example,DC=invalid", UserRootGlobal = "LDAP://DC=global,DC=invalid" }));
        Assert.Contains("Directory:UseLocalAccounts", AccountDirectoryExtensions.Describe(
            AccountDirectorySource.LocalAccounts, new AccountDirectorySettings { UseLocalAccounts = true }, new DirectoryOptions()));
    }

    /// <summary>The default policy recognizes retired directory names.</summary>
    [Fact]
    public void The_default_policy_recognizes_retired_directory_names()
    {
        var retirement = new RetiredDirectoryAccounts();
        Assert.True(retirement.IsRetired(Account("S-1-5-21-1-2-3-1001")));
        Assert.True(retirement.IsRetired(Account("Retired-test.user")));
        Assert.False(retirement.IsRetired(Account("test.user")));
        Assert.False(retirement.IsRetired(Account("retired")));
        Assert.Contains("Users", retirement.RestoreAdvice(DirectoryAccountKind.User));
        Assert.Contains("Members", retirement.RestoreAdvice(DirectoryAccountKind.Member));

        // A site that deletes accounts as Umbraco does has none retired, whatever they are called.
        var none = new NoRetiredAccounts();
        Assert.False(none.IsRetired(Account("S-1-5-21-1-2-3-1001")));
        Assert.False(none.IsRetired(Account("retired-test.user")));
        Assert.Contains("Enable that user in Users", none.RestoreAdvice(DirectoryAccountKind.User));
        Assert.Contains("Enable that member in Members", none.RestoreAdvice(DirectoryAccountKind.Member));

        var signIn = new DefaultSignInLinkPolicy();
        Assert.Empty(signIn.PreviousLoginProviders(DirectoryAccountKind.User));
        Assert.Empty(signIn.PreviousLoginProviders(DirectoryAccountKind.Member));
        Assert.False(signIn.FirstSignInLinksByName);
    }

    /// <summary>Only a SID identifies a person.</summary>
    [Theory]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001", true)]
    [InlineData("s-1-5-21-10-20-30-1001", true)]
    [InlineData("S-1-5-1-2-3-4-5-6-7-8-9-10-11-12-13-14-15", true)]
    [InlineData("S-1-5-21-x", false)]
    [InlineData("DOMAIN\\Test.User", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("S-1-5", false)]
    [InlineData("S-1-5-1-2-3-4-5-6-7-8-9-10-11-12-13-14-15-16", false)]
    [InlineData("S-1-5-21-12345678901", false)]
    [InlineData(" S-1-5-21-10-20-30-1001", false)]
    [InlineData("S-1-5-21-10-20-30-1001 ", false)]
    [InlineData("S-1-5-21-10-20-30-1001\n", false)]
    [InlineData("S-1-5-21-10-20-30-\u0661\u0660\u0660\u0661", false)]
    [InlineData("\u017F-1-5-21-10-20-30-1001", false)]
    // A sub-authority has 32 bits and the authority 48: one more is not a SID, however few digits it has.
    [InlineData("S-1-5-21-4294967295", true)]
    [InlineData("S-1-5-21-4294967296", false)]
    [InlineData("S-1-5-21-10-20-30-9999999999", false)]
    [InlineData("S-1-5-4294967296-20-30-1001", false)]
    [InlineData("S-1-281474976710655-1", true)]
    [InlineData("S-1-281474976710656-1", false)]
    [InlineData("S-1-999999999999999-1", false)]
    public void Only_a_SID_identifies_a_person(string? value, bool isSid)
    {
        Assert.Equal(isSid, AccountDirectoryRules.IsSid(value));
        if (isSid) AccountDirectoryRules.EnsureSid(value);
        else Assert.Throws<DirectoryQueryException>(() => AccountDirectoryRules.EnsureSid(value));
    }

    /// <summary>A search needs terms of two characters.</summary>
    [Fact]
    public void A_search_needs_terms_of_two_characters()
    {
        Assert.Equal(["test", "user"], AccountDirectoryRules.SearchTerms("test, user"));
        Assert.Contains("at least 2 characters", Assert.Throws<DirectoryQueryException>(() => AccountDirectoryRules.SearchTerms("test u")).Message);
        Assert.Throws<DirectoryQueryException>(() => AccountDirectoryRules.SearchTerms(""));
        Assert.Throws<DirectoryQueryException>(() => AccountDirectoryRules.SearchTerms(null));
    }

    private static AccountDirectorySource Choose(AccountDirectorySettings settings) => AccountDirectorySettings.Choose(settings);

    private static User Account(string username)
        => new(new Umbraco.Cms.Core.Configuration.Models.GlobalSettings(), "Someone", "someone@example.invalid", username, "unused");

    /// <summary>The services of a site that has these settings and the package, and nothing else.</summary>
    private static ServiceProvider Compose(Dictionary<string, string?> settings)
    {
        var builder = new BareBuilder(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        builder.AddAccountDirectory();
        return builder.Services.BuildServiceProvider();
    }

    /// <summary>What the package's registration uses of an Umbraco builder: its services and configuration.</summary>
    private sealed class BareBuilder(IConfiguration configuration) : IUmbracoBuilder
    {
        public IServiceCollection Services { get; } = new ServiceCollection().AddSingleton(configuration);

        public IConfiguration Config { get; } = configuration;

        public TypeLoader TypeLoader => throw new NotSupportedException();

        public ILoggerFactory BuilderLoggerFactory => throw new NotSupportedException();

        public IProfiler Profiler => throw new NotSupportedException();

        public AppCaches AppCaches => throw new NotSupportedException();

        public TBuilder WithCollectionBuilder<TBuilder>()
            where TBuilder : ICollectionBuilder
            => throw new NotSupportedException();

        public void Build() => throw new NotSupportedException();
    }
}
