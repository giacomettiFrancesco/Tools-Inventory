using ToolsInventory.Application;
using ToolsInventory.Application.Security;
using Xunit;

namespace ToolsInventory.Tests.Directory;

/// <summary>A domain as it is after its installation, with the people and groups of content.py.</summary>
public class DomainTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SEC-12")]
    public Task The_ticket_of_the_process_is_enough_to_sign_in() => InventedDomain.Open().PingAsync(Token);

    [Fact]
    [Trait("Req", "FR-010")]
    public async Task A_person_is_found_with_the_values_of_the_directory()
    {
        var directory = InventedDomain.Open();
        var known = InventedDomain.Get("persona0007");
        var expected = new DirectoryPerson(known.ObjectGuid, known.Sid, "Persona 0007", "persona0007@example.invalid", "Prove", true);

        Assert.Equal(expected, Assert.Single(await directory.SearchAsync("Persona 0007", Token)));
        Assert.Equal(expected, Assert.Single(await directory.SearchAsync("persona0007", Token)));
        Assert.Equal(expected, await directory.FindBySidAsync(known.Sid, Token));
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public async Task Of_a_thousand_people_only_the_first_twenty_are_read()
    {
        var directory = InventedDomain.Open();
        Assert.Equal(DirectorySearch.MaximumResults, (await directory.SearchAsync("Persona", Token)).Count);
        Assert.Equal(DirectorySearch.MaximumResults, (await directory.SearchGroupsAsync("TI-Molti", Token)).Count);
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task The_alignment_finds_everybody_also_in_more_than_one_request()
    {
        var directory = InventedDomain.Open();
        var many = InventedDomain.ManyPeople;
        Assert.True(many.Count > 1000);

        var found = await directory.FindAsync([.. many, Guid.NewGuid()], Token);
        Assert.Equal(many.Order(), found.Select(p => p.ObjectGuid).Order());
    }

    /// <summary>If one of these were read as a filter, it would find a thousand people.</summary>
    [Theory]
    [Trait("Req", "SEC-05")]
    [InlineData("*)(objectClass=*")]
    [InlineData("***")]
    [InlineData("x)(|(cn=*")]
    [InlineData("Persona*")]
    [InlineData(@"\2a\2a")]
    [InlineData("a\0b")]
    [InlineData("a\u0085b")]
    public async Task What_is_typed_is_never_read_as_a_filter(string text)
    {
        var directory = InventedDomain.Open();
        Assert.All(await directory.SearchAsync(text, Token), p => Assert.Contains(text, p.DisplayName, StringComparison.OrdinalIgnoreCase));
        Assert.All(await directory.SearchGroupsAsync(text, Token), g => Assert.Contains(text, g.Name, StringComparison.OrdinalIgnoreCase));
        Assert.Null(await directory.FindByLoginAsync(text, Token));
    }

    [Theory]
    [Trait("Req", "SEC-05")]
    [InlineData("ostile1", "*)(objectClass=*")]
    [InlineData("ostile2", @"Rossi (Ufficio) \ Prova*, O=Altra")]
    [InlineData("ostile3", "<script>alert(1)</script>")]
    [InlineData("unicode", "Nicolò Ünal 李 \U0001F527")]
    public async Task A_person_with_a_difficult_name_is_found_by_it(string account, string name)
    {
        var directory = InventedDomain.Open();
        var person = Assert.Single(await directory.SearchAsync(name, Token));
        Assert.Equal((InventedDomain.Get(account).Sid, name), (person.Sid, person.DisplayName));
    }

    [Fact]
    [Trait("Req", "FR-010")]
    public async Task Disabled_people_are_known_but_not_offered_and_computers_and_contacts_are_not_people()
    {
        var directory = InventedDomain.Open();
        Assert.Empty(await directory.SearchAsync("Disabilitata", Token));
        Assert.False((await directory.FindBySidAsync(InventedDomain.Get("disabilitata").Sid, Token))!.Enabled);
        Assert.Empty(await directory.SearchAsync("Macchina", Token));
        Assert.Null(await directory.FindBySidAsync(InventedDomain.Get("macchina$").Sid, Token));
        Assert.Empty(await directory.SearchAsync("Contatto", Token));
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task A_long_name_is_shortened_and_a_missing_one_is_the_name_of_the_account()
    {
        var directory = InventedDomain.Open();
        Assert.Equal(new string('L', DirectorySearch.NameMaximumLength), (await directory.FindBySidAsync(InventedDomain.Get("lungo").Sid, Token))!.DisplayName);
        Assert.Equal("senzanome", (await directory.FindBySidAsync(InventedDomain.Get("senzanome").Sid, Token))!.DisplayName);
    }

    /// <summary>A name used again belongs to somebody else: only the identifiers count.</summary>
    [Fact]
    [Trait("Req", "SEC-02")]
    public async Task Who_has_been_renamed_is_the_same_and_who_has_been_created_again_is_not()
    {
        var directory = InventedDomain.Open();
        Assert.Equal("Dopo", (await directory.FindBySidAsync(InventedDomain.Get("dopo").Sid, Token))!.DisplayName);
        Assert.Equal("TI-Nuovo", (await directory.FindGroupAsync(InventedDomain.Get("TI-Nuovo").Sid, Token))!.Name);

        foreach (var name in (string[])["ricreato", "TI-Rifatto"])
        {
            var (before, now) = (InventedDomain.Get($"{name} (prima)"), InventedDomain.Get(name));
            Assert.NotEqual(before.Sid, now.Sid);
            Assert.Null(await directory.FindBySidAsync(before.Sid, Token));
            Assert.Null(await directory.FindGroupAsync(before.Sid, Token));
            Assert.Empty(await directory.FindAsync([before.ObjectGuid], Token));
        }
    }

    [Theory]
    [Trait("Req", "FR-066")]
    [InlineData("TI-Lettori")]
    [InlineData("TI-Locale")]
    [InlineData("TI-Universale")]
    [InlineData("TI-Strano (uno) & due")]
    public async Task A_security_group_is_found_whatever_its_scope_and_its_name(string name)
    {
        var group = Assert.Single(await InventedDomain.Open().SearchGroupsAsync(name, Token));
        Assert.Equal((InventedDomain.Get(name).Sid, name), (group.Sid, group.Name));
    }

    [Fact]
    [Trait("Req", "FR-066")]
    public async Task A_distribution_list_is_not_offered() => Assert.Empty(await InventedDomain.Open().SearchGroupsAsync("TI-Posta", Token));

    /// <summary>These must never have a role: the identifiers they really have must be among the refused ones.</summary>
    [Theory]
    [Trait("Req", "SEC-02")]
    [InlineData("Domain Users")]
    [InlineData("Domain Guests")]
    [InlineData("Domain Computers")]
    [InlineData("Pre-Windows 2000 Compatible Access")]
    [InlineData("Administrators")]
    public async Task The_groups_of_everybody_and_of_every_computer_are_recognised(string name)
    {
        var group = Assert.Single(await InventedDomain.Open().SearchGroupsAsync(name, Token), g => g.Name == name);
        Assert.True(WellKnownGroups.IsTooBroad(group.Sid) || WellKnownGroups.IsBuiltIn(group.Sid), group.Sid);
    }

    [Theory]
    [Trait("Req", "FR-050")]
    [InlineData("persona0007", true)]
    [InlineData(@"TIPROVA\persona0007", true)]
    [InlineData(@"ti.example.invalid\persona0007", true)]
    [InlineData("persona0007@ti.example.invalid", true)]
    [InlineData(@"ALTRA\persona0007", false)]
    [InlineData("persona0007@altra.example.invalid", false)]
    [InlineData("persona000*", false)]
    public async Task A_login_of_the_previous_application_leads_to_one_person_or_to_nobody(string login, bool isFound)
    {
        var person = await InventedDomain.Open().FindByLoginAsync(login, Token);
        Assert.Equal(isFound ? InventedDomain.Get("persona0007").Sid : null, person?.Sid);
    }
}

/// <summary>Run by itself, in a process without a ticket.</summary>
public class WithoutTicketTests
{
    [Fact]
    [Trait("Req", "SEC-12")]
    public async Task Without_a_ticket_there_is_no_other_way_in()
    {
        var directory = InventedDomain.Open();
        await Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.PingAsync(TestContext.Current.CancellationToken));
    }
}

/// <summary>
/// Run by itself, last: the domain has taken from ordinary accounts the right to read everything, as careful administrators do.
/// </summary>
public class HardenedDomainTests
{
    [Fact]
    [Trait("Req", "FR-010")]
    public async Task Nobody_is_taken_for_enabled_when_the_state_of_the_accounts_is_hidden()
    {
        var directory = InventedDomain.Open();
        var token = TestContext.Current.CancellationToken;
        // Active Directory does not find who has a hidden state, Samba finds them without it: in neither case are they offered.
        IReadOnlyList<DirectoryPerson> offered = [];
        var error = await Record.ExceptionAsync(async () => offered = await directory.SearchAsync("Persona 0007", token));
        Assert.Empty(offered);
        Assert.True(error is null or DirectoryUnavailableException, $"{error}");
        await Assert.ThrowsAsync<DirectoryUnavailableException>(() => directory.FindBySidAsync(InventedDomain.Get("disabilitata").Sid, token));
        // Groups do not depend on it.
        Assert.NotNull(await directory.FindGroupAsync(InventedDomain.Get("TI-Lettori").Sid, token));
    }
}
