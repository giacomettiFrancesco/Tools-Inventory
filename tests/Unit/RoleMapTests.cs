using ToolsInventory.Application.Security;
using Xunit;

namespace ToolsInventory.Tests.Unit;

[Trait("Req", "SEC-02")]
public class RoleMapTests
{
    private const string Administrators = "S-1-5-21-1-2-3-1001";
    private const string Readers = "S-1-5-21-1-2-3-1002";

    [Fact]
    public void Roles_come_from_groups_and_add_up()
    {
        var map = new RoleMap(new Dictionary<AppRole, string>
        {
            [AppRole.Administrator] = Administrators,
            [AppRole.Reader] = Readers,
        });

        Assert.Equal([AppRole.Reader, AppRole.Administrator], map.RolesFor([Administrators, Readers, "S-1-1-0"]).Order());
        Assert.Equal([AppRole.Administrator], map.RolesFor([Administrators]));
        Assert.Empty(map.RolesFor(["S-1-1-0"]));
    }

    [Fact]
    public void Without_an_administrators_group_the_map_is_refused() =>
        Assert.Throws<ArgumentException>(() => new RoleMap(new Dictionary<AppRole, string> { [AppRole.Reader] = Readers }));

    [Theory]
    [InlineData("Administrators")]
    [InlineData("S-1-5-21-x")]
    [InlineData("S-1-5-32-544 ")]
    public void Anything_but_a_sid_is_refused(string sid) =>
        Assert.Throws<ArgumentException>(() => new RoleMap(new Dictionary<AppRole, string> { [AppRole.Administrator] = sid }));
}
