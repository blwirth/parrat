using Parrat.Core.Models;
using Parrat.Core.Services;
using Xunit;

namespace Parrat.Tests.Services;

public class SpecimenSplitServiceTests
{
    private readonly SpecimenSplitService _service = new();

    private static string Msh(string controlId) => $"MSH|^~\\&|LAB|NEDA|REG|STATE|20251103||ORU^R01|{controlId}|P|2.5.1";
    private const string Pid = "PID|1||MRN1^^^NEDA^MR||TESTPATIENT^ALPHA||19500102|F";
    private const string Pv1 = "PV1|1|O";

    private static string[] Specimen(int set, int firstObx, string site = "LEFT UPPER BACK", string dx = "MELANOMA IN SITU", bool siteLine = true) => new[]
    {
        $"OBR|{set}||R25-{set}|88305^Surgical path|||20251103",
        $"OBX|{firstObx}|TX|22633-2^Nature of specimen^LN|{set}|{(siteLine ? "SITE: " + site : site)}\\.br\\PROCEDURE: SHAVE||||||F",
        $"OBX|{firstObx + 1}|TX|22634-0^Gross^LN|{set}|Received is a shave.||||||F",
        $"OBX|{firstObx + 2}|TX|22637-3^Final diagnosis^LN|{set}|{dx}||||||F"
    };

    private static List<Hl7Message> Load(params string[][] messages) =>
        new Hl7Parser().Parse(string.Join("\r", messages.SelectMany(m => m)) + "\r");

    private static string[] Message(string controlId, params string[][] specimens) =>
        new[] { Msh(controlId), Pid, Pv1 }.Concat(specimens.SelectMany(s => s)).ToArray();

    [Fact]
    public void Plan_SplitsEachSpecimenIntoItsOwnMessage()
    {
        var plan = _service.Plan(Load(Message("R25-1", Specimen(1, 1), Specimen(2, 4, "RIGHT FOREARM"), Specimen(3, 7, "LEFT CHEEK"))));

        var message = Assert.Single(plan.Messages);
        Assert.Equal(SpecimenSplitOutcome.Split, message.Outcome);
        Assert.Equal(new[] { "R25-1-1", "R25-1-2", "R25-1-3" }, message.Outputs.Select(o => o.ControlId));
        Assert.Equal(new[] { 1, 2, 3 }, message.Outputs.Select(o => o.Number));
        Assert.Equal(new[] { "LEFT UPPER BACK", "RIGHT FOREARM", "LEFT CHEEK" }, message.Outputs.Select(o => o.Site));
        Assert.Equal(message.Outputs.Select(o => o.Site), message.Sites);

        // The header goes to every message; each OBR and its OBX to one
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3 }, message.Source.Select(l => l.Specimen));

        var second = message.Outputs[1];
        Assert.Equal(7, second.Lines.Count);
        Assert.Equal(new[] { true, true, true, false, false, false, false }, second.Lines.Select(l => l.Shared));
        Assert.StartsWith("MSH|^~\\&|LAB|NEDA|REG|STATE|20251103||ORU^R01|R25-1-2|", second.Lines[0].Text);
        Assert.Equal(9, second.Lines[0].ChangedField);
        Assert.StartsWith("OBR|1||R25-2|", second.Lines[3].Text);
        Assert.Equal(1, second.Lines[3].ChangedField);
        Assert.Equal(new[] { "OBX|1|", "OBX|2|", "OBX|3|" }, second.Lines.Skip(4).Select(l => l.Text[..6]));
        Assert.All(second.Lines.Skip(4), l => Assert.Equal(1, l.ChangedField));

        // The first specimen's set IDs are already 1, 1-3: nothing to mark
        Assert.Equal(-1, message.Outputs[0].Lines[3].ChangedField);
        Assert.All(message.Outputs[0].Lines.Skip(4), l => Assert.Equal(-1, l.ChangedField));
    }

    [Fact]
    public void Plan_CopiesAOneSpecimenMessageUnchanged()
    {
        var source = Message("R25-2", Specimen(1, 1));
        var message = Assert.Single(_service.Plan(Load(source)).Messages);

        Assert.Equal(SpecimenSplitOutcome.Single, message.Outcome);
        var output = Assert.Single(message.Outputs);
        Assert.Equal("R25-2", output.ControlId);
        Assert.Equal(source, output.Lines.Select(l => l.Text));
        Assert.All(output.Lines, l => Assert.Equal(-1, l.ChangedField));
    }

    [Fact]
    public void Plan_KeepsWholeAMessageWithASpecimenWithoutASite()
    {
        var noSite = Specimen(2, 4).Where(l => !l.Contains("22633-2")).ToArray();
        var message = Assert.Single(_service.Plan(Load(Message("R25-3", Specimen(1, 1), noSite))).Messages);

        Assert.Equal(SpecimenSplitOutcome.KeptWhole, message.Outcome);
        Assert.Equal((2, "no site"), (message.ProblemSpecimen, message.Problem));
        Assert.Equal("R25-3", Assert.Single(message.Outputs).ControlId);
        Assert.Equal(new[] { "LEFT UPPER BACK", "" }, message.Sites);
    }

    [Fact]
    public void Plan_TakesTheSiteTextWhenThereIsNoSiteLabel()
    {
        var message = Assert.Single(_service.Plan(Load(Message("R25-5", Specimen(1, 1), Specimen(2, 4, "B. RIGHT ARM", siteLine: false)))).Messages);

        Assert.Equal(SpecimenSplitOutcome.Split, message.Outcome);
        Assert.Equal(new[] { "LEFT UPPER BACK", "RIGHT ARM" }, message.Outputs.Select(o => o.Site));
    }

    [Fact]
    public void Plan_SplitsApdermsSiteLinesThatNameTheProcedureFirst()
    {
        static string[] ApdSpecimen(int set, string site) => new[]
        {
            $"OBR|{set}||AP25-100|88305^Surgical path|||20251103",
            $"OBX|1|TX|22633-2^Path Report.Site of origin^LN|1|{site}||",
            "OBX|2|TX|22634-0^Path Report.Gross observation^LN|1|Received is a shave.||",
            "OBX|3|TX|22637-3^Path Report.Final diagnosis^LN|1|BASAL CELL CARCINOMA||"
        };
        var source = new[] { "MSH|^~\\&|NovoPath|APDerm^22D0687234^CLIA|REG|STATE|20251103||ORU^R01|AP25-100|P|2.5.1", Pid }
            .Concat(ApdSpecimen(1, "A. Excision: left anterior shoulder, Skin"))
            .Concat(ApdSpecimen(2, "B. Biopsy by Shave Method: left superior medial upper back, Skin.")).ToArray();

        var message = Assert.Single(_service.Plan(Load(source)).Messages);

        Assert.Equal(SpecimenSplitOutcome.Split, message.Outcome);
        Assert.Equal(new[] { "AP25-100-1", "AP25-100-2" }, message.Outputs.Select(o => o.ControlId));
        Assert.Equal(new[] { "Excision: left anterior shoulder, Skin", "Biopsy by Shave Method: left superior medial upper back, Skin" },
            message.Outputs.Select(o => o.Site));
        Assert.Equal(6, message.Outputs[1].Lines.Count);
    }

    [Fact]
    public void Plan_KeepsWholeAMessageWithASpecimenWithoutADiagnosis()
    {
        var noDx = Specimen(2, 4).Take(3).ToArray();
        var message = Assert.Single(_service.Plan(Load(Message("R25-4", Specimen(1, 1), noDx))).Messages);

        Assert.Equal(SpecimenSplitOutcome.KeptWhole, message.Outcome);
        Assert.Equal((2, "no diagnosis"), (message.ProblemSpecimen, message.Problem));
    }

    [Fact]
    public void Plan_KeepsAnOrcWithItsObr_WhenEveryObrHasOne()
    {
        var first = new[] { "ORC|RE|R25-5A" }.Concat(Specimen(1, 1)).ToArray();
        var second = new[] { "ORC|RE|R25-5B" }.Concat(Specimen(2, 4)).ToArray();
        var message = Assert.Single(_service.Plan(Load(Message("R25-5", first, second))).Messages);

        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2 }, message.Source.Select(l => l.Specimen));
        Assert.Equal("ORC|RE|R25-5B", message.Outputs[1].Lines[3].Text);
    }

    [Fact]
    public void Plan_SendsAnOrcBeforeOnlyTheFirstObrToEveryMessage()
    {
        var first = new[] { "ORC|RE|R25-6" }.Concat(Specimen(1, 1)).ToArray();
        var message = Assert.Single(_service.Plan(Load(Message("R25-6", first, Specimen(2, 4)))).Messages);

        Assert.Equal(0, message.Source[3].Specimen);
        Assert.All(message.Outputs, o => Assert.Contains(o.Lines, l => l.Text == "ORC|RE|R25-6" && l.Shared));
    }

    [Fact]
    public void Plan_NumbersTheWrittenMessagesAcrossTheFile()
    {
        var plan = _service.Plan(Load(
            Message("A", Specimen(1, 1)),
            Message("B", Specimen(1, 1), Specimen(2, 4)),
            Message("C", Specimen(1, 1))));

        Assert.Equal(new[] { 1, 2, 3, 4 }, plan.Messages.SelectMany(m => m.Outputs).Select(o => o.Number));
        Assert.Equal((1, 2, 0, 4, 2), (plan.SplitCount, plan.SingleCount, plan.KeptWholeCount, plan.OutputCount, plan.SpecimenMessageCount));
    }

    [Fact]
    public void Plan_NamesAMessageWithNoControlIdByItsNumber()
    {
        var plan = _service.Plan(Load(Message("A", Specimen(1, 1)), Message("", Specimen(1, 1), Specimen(2, 4))));
        Assert.Equal(new[] { "MSG2-1", "MSG2-2" }, plan.Messages[1].Outputs.Select(o => o.ControlId));
    }

    [Fact]
    public void Write_PutsEverySegmentOnItsOwnLine()
    {
        var plan = _service.Plan(Load(Message("R25-1", Specimen(1, 1), Specimen(2, 4)), Message("R25-2", Specimen(1, 1))));
        var path = Path.Combine(Path.GetTempPath(), $"split_{Guid.NewGuid():N}.hl7");
        try
        {
            _service.Write(plan, path);
            var text = File.ReadAllText(path);
            Assert.EndsWith("\r\n", text);
            var reread = new Hl7Parser().Parse(text);
            Assert.Equal(new[] { "R25-1-1", "R25-1-2", "R25-2" }, reread.Select(m => m.AllSegments[0].Split('|')[9]));
            Assert.Equal(7 + 7 + 7, text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DefaultOutputPath_SitsBesideTheSource() =>
        Assert.Equal(Path.Combine("dir", "neda_2025_11_by_specimen.hl7"), _service.DefaultOutputPath(Path.Combine("dir", "neda_2025_11.hl7")));
}
