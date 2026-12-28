using ToolsInventory.Application.Security;
using Xunit;

namespace ToolsInventory.Tests.Unit;

/// <summary>The matrix of PROGETTAZIONE.md §5.3, written again by hand: a change in the code must be a decision.</summary>
[Trait("Req", "FR-060")]
public class PermissionsTests
{
    public static TheoryData<Operation, string> Matrix => new()
    {
        // R = reader, O = operator, A = administrator. M, the old manager, has no permission of its own: see RoleMapTests.
        { Operation.ViewInstruments, "RO" },
        { Operation.ViewOwnInstruments, "RO" },
        { Operation.ChooseTheme, "ROA" },
        { Operation.Export, "RO" },
        { Operation.ManageOwnTemplates, "RO" },
        { Operation.RecordCalibration, "O" },
        { Operation.ManageInstruments, "O" },
        { Operation.VoidCalibration, "O" },
        { Operation.ManageSharedTemplates, "O" },
        { Operation.Administer, "A" },
        { Operation.AlignPeople, "" },
        { Operation.SendMail, "" },
        { Operation.ImportHistory, "" },
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Each_role_can_do_only_what_the_matrix_says(Operation operation, string allowed)
    {
        var letters = new Dictionary<char, AppRole>
        {
            ['R'] = AppRole.Reader,
            ['O'] = AppRole.Operator,
            ['M'] = AppRole.Manager,
            ['A'] = AppRole.Administrator,
        };
        foreach (var (letter, role) in letters)
        {
            Assert.Equal(allowed.Contains(letter, StringComparison.Ordinal), Permissions.Allows(new HashSet<AppRole> { role }, operation));
        }

        Assert.False(Permissions.Allows(new HashSet<AppRole>(), operation));
    }

    [Fact]
    public void The_matrix_covers_every_operation() =>
        Assert.Equal(Enum.GetValues<Operation>(), Matrix.Select(row => row.Data.Item1).Order());

    [Fact]
    public void Roles_add_up()
    {
        var both = new HashSet<AppRole> { AppRole.Reader, AppRole.Administrator };
        Assert.True(Permissions.Allows(both, Operation.ViewInstruments));
        Assert.True(Permissions.Allows(both, Operation.Administer));
        Assert.False(Permissions.Allows(both, Operation.ManageInstruments));
    }

    [Fact]
    public void An_operation_missing_from_the_matrix_is_denied() =>
        Assert.False(Permissions.Allows(Enum.GetValues<AppRole>().ToHashSet(), (Operation)999));
}
