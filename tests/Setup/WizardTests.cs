using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Wizard;
using Xunit;

namespace ToolsInventory.Tests.Setup;

[Trait("Req", "FR-070")]
public class WizardTests
{
    private static readonly SetupAnswers Sample = new()
    {
        SiteHost = "strumenti.example.invalid",
        CertificateThumbprint = "",
        WebAccount = @"EXAMPLE\web$",
        JobsAccount = @"EXAMPLE\jobs$",
        AdministratorsGroup = @"EXAMPLE\Amministratori TI",
        SqlServer = "sql01.example.invalid,1433",
        Database = "Strumenti",
        InstallDirectory = @"D:\Programmi\ToolsInventory",
        DataDirectory = @"D:\Dati\ToolsInventory",
        AllowUntrustedSqlCertificate = true,
        AllowUnencryptedMail = true,
        SecretsGroup = @"EXAMPLE\Account TI",
    };

    [Fact]
    public void The_window_gives_back_exactly_the_answers_it_receives() => OnWindowsThread(() =>
    {
        using var form = new WizardForm(null);
        form.Fill(Sample);
        Assert.Equal(Sample, form.Answers() with { AllowedSqlPorts = Sample.AllowedSqlPorts, AllowedMailPorts = Sample.AllowedMailPorts });
        // The window never offers the test environment: it can only be asked for in the answers file.
        Assert.False(form.Answers().TestEnvironment);
    });

    [Fact]
    public void Every_field_has_an_accessible_name_and_is_visible() => OnWindowsThread(() =>
    {
        using var form = new WizardForm(null) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-5000, -5000) };
        form.Show();
        form.Fill(Sample);
        var fields = Descendants(form).Where(c => c is TextBox or ComboBox).ToList();
        Assert.Equal(10, fields.Count);
        Assert.All(fields, f => Assert.False(string.IsNullOrEmpty(f.AccessibleName)));
        foreach (var control in Descendants(form).Where(c => c is TextBox or ComboBox or ButtonBase))
        {
            var area = form.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
            Assert.True(form.ClientRectangle.Contains(area), $"{control.Text} {control.AccessibleName} is outside the window: {area}.");
        }

        if (Environment.GetEnvironmentVariable("TI_SCREENSHOTS") is { Length: > 0 } folder)
        {
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
            image.Save(Path.Combine(folder, "wizard.png"), ImageFormat.Png);
        }
    });

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    private static void OnWindowsThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
#pragma warning disable CA1031 // Carried to the test thread below.
            catch (Exception error)
#pragma warning restore CA1031
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }
}
