using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ebilling-r1 task 196 step 6 (EB-D-272): a Procedure and its versions change only through <c>ProcedureService</c>, from the Procedures
/// page, so every field on the <c>sprk_procedure</c> and <c>sprk_procedureversion</c> main forms is disabled.
/// </summary>
/// <remarks>
/// Why a guard: a solution export taken from an environment whose forms are not locked yet, or a field added in the form designer, brings an
/// editable field back without anyone writing it. If this fails, disable the control in the form source (both the plain and the
/// <c>_managed</c> file); do not add an exemption. Live forms: <c>scripts/ebilling/Deploy-EbillingFormsViews.ps1</c>, <c>Form = 'Lock'</c>.
/// </remarks>
public class ProcedureFormsReadOnlyGuardTests
{
    private const string Entities = "src/dataverse/solutions/SpaarkeMaster/Entities";

    /// <summary>The columns whose control on the form is not disabled.</summary>
    internal static IReadOnlyList<string> EditableFields(XDocument form) => form.Descendants("control")
        .Where(c => c.Attribute("datafieldname") is not null && (string?)c.Attribute("disabled") != "true")
        .Select(c => c.Attribute("datafieldname")!.Value)
        .ToList();

    [Theory(DisplayName = "ebilling-r1 196: every field on the Procedure and Procedure Version main forms is read-only")]
    [InlineData("sprk_procedure")]
    [InlineData("sprk_procedureversion")]
    public void EveryFieldOnTheMainForms_IsReadOnly(string table)
    {
        var files = Directory.GetFiles(Path.Combine(SourceScan.RepoRoot, Entities, table, "FormXml", "main"), "*.xml");
        Assert.True(files.Length >= 2, $"{table}: expected the main form and its _managed copy, found {files.Length} file(s).");

        foreach (var file in files)
        {
            var form = XDocument.Load(file);
            Assert.NotEmpty(form.Descendants("control"));
            var editable = EditableFields(form);
            Assert.True(editable.Count == 0,
                $"{SourceScan.Relative(file)}: editable field(s) {string.Join(", ", editable)}. A Procedure changes only through the Procedures page: set disabled=\"true\".");
        }
    }

    [Theory(DisplayName = "ebilling-r1 196: the detector fires on an editable field and stays quiet on a locked field or a control with no column")]
    [InlineData("<control datafieldname=\"sprk_name\" />", 1)]
    [InlineData("<control datafieldname=\"sprk_name\" disabled=\"false\" />", 1)]
    [InlineData("<control datafieldname=\"sprk_name\" disabled=\"true\" />", 0)]
    [InlineData("<control id=\"subgrid\" />", 0)]
    public void TheDetector_FiresOnlyOnAnEditableField(string control, int expected) =>
        Assert.Equal(expected, EditableFields(XDocument.Parse($"<form>{control}</form>")).Count);
}
