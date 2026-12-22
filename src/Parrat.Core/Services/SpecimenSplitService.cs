using System.Text;
using System.Text.RegularExpressions;
using Parrat.Core.Interfaces;
using Parrat.Core.Models;

namespace Parrat.Core.Services;

/// <summary>
/// Splits each multi-specimen path report into one message per specimen (one
/// per OBR), so NOAH classifies every specimen on its own.
///
/// A specimen's message is the source's segments before the first OBR (MSH,
/// PID and so on), then that specimen's OBR and the segments under it, up to
/// the next OBR. When every OBR has an ORC just before it, the ORC goes with
/// its OBR. MSH-10 gets -1, -2... added; OBR-1 and OBX-1 are numbered from 1.
/// A message with one specimen is copied unchanged, and so is one where a
/// specimen has no site or no diagnosis. The site is the specimen's SITE:
/// line (NEDA), else the text of its 22633-2 OBX (APDerm: "A. Excision:
/// left anterior shoulder, Skin").
///
/// Ported from PARRAT_Specimen_Split.ps1. CAPS puts a report back together
/// from the MSH-10 suffix, so the -1, -2 form must not change.
/// </summary>
public class SpecimenSplitService : ISpecimenSplitService
{
    private const string SiteSection = "22633-2";
    private static readonly string[] DiagnosisSections = { "22637-3", "33746-9" };
    private const int MshControlId = 9;
    private const int SetId = 1;
    private const string NewLine = "\r\n";

    private static readonly Regex SiteLine = new(@"(?<![A-Za-z])(?i:SITE)\s*:\s*(?<v>[^\\|]*)", RegexOptions.Compiled);
    private static readonly Regex Escape = new(@"\\[^\\|]*\\", RegexOptions.Compiled);
    private static readonly Regex SpecimenLetter = new(@"^[A-Z]\s*[.)]\s+", RegexOptions.Compiled);

    public SpecimenSplitPlan Plan(IReadOnlyList<Hl7Message> messages)
    {
        var plan = new List<SpecimenSplitMessage>(messages.Count);
        int written = 0;

        for (int i = 0; i < messages.Count; i++)
        {
            var segments = messages[i].AllSegments;
            var message = PlanMessage(messages[i], i + 1, segments, written);
            written += message.Outputs.Count;
            plan.Add(message);
        }

        return new SpecimenSplitPlan(plan);
    }

    private static SpecimenSplitMessage PlanMessage(Hl7Message source, int number, IReadOnlyList<string> segments, int writtenBefore)
    {
        var controlId = Field(segments.Count > 0 ? segments[0] : "", MshControlId);
        var patient = Patient(source);

        var obrAt = new List<int>();
        for (int s = 0; s < segments.Count; s++)
            if (segments[s].StartsWith("OBR|", StringComparison.Ordinal)) obrAt.Add(s);

        // Each specimen's segments: from its OBR (or the ORC before it, when
        // every OBR has one) to the next specimen's.
        bool orcEach = obrAt.Count > 0 && obrAt.All(at => at > 0 && segments[at - 1].StartsWith("ORC|", StringComparison.Ordinal));
        var starts = obrAt.Select(at => orcEach ? at - 1 : at).ToList();
        var specimenOf = new int[segments.Count];
        for (int k = 0; k < starts.Count; k++)
        {
            int end = k + 1 < starts.Count ? starts[k + 1] : segments.Count;
            for (int s = starts[k]; s < end; s++) specimenOf[s] = k + 1;
        }
        var sourceLines = segments.Select((text, s) => new SpecimenSplitSourceLine(text, specimenOf[s])).ToList();
        var specimenSites = Enumerable.Range(1, starts.Count)
            .Select(k => SpecimenSite(segments.Where((_, s) => specimenOf[s] == k)))
            .ToList();
        var sites = specimenSites.Select(site => site.Text).ToList();

        if (obrAt.Count < 2)
        {
            return new SpecimenSplitMessage(number, controlId, patient, obrAt.Count, SpecimenSplitOutcome.Single, sourceLines,
                new[] { Unchanged(segments, writtenBefore + 1, controlId) }) { Sites = sites };
        }

        // Left whole unless every specimen has its own site and diagnosis.
        for (int k = 1; k <= starts.Count; k++)
        {
            var obx = segments.Where((_, s) => specimenOf[s] == k && segments[s].StartsWith("OBX|", StringComparison.Ordinal)).ToList();
            string problem = !specimenSites[k - 1].Found ? "no site"
                : !obx.Any(o => DiagnosisSections.Any(d => InSection(o, d))) ? "no diagnosis"
                : "";
            if (problem.Length == 0) continue;

            return new SpecimenSplitMessage(number, controlId, patient, obrAt.Count, SpecimenSplitOutcome.KeptWhole, sourceLines,
                new[] { Unchanged(segments, writtenBefore + 1, controlId) })
            {
                Sites = sites,
                ProblemSpecimen = k,
                Problem = problem
            };
        }

        var outputs = new List<SpecimenSplitOutput>(starts.Count);
        var shared = segments.Where((_, s) => specimenOf[s] == SpecimenSplitSourceLine.Shared).ToList();
        for (int k = 1; k <= starts.Count; k++)
        {
            var id = controlId.Length > 0 ? $"{controlId}-{k}" : $"MSG{number}-{k}";
            var lines = new List<SpecimenSplitOutputLine>();
            foreach (var segment in shared)
            {
                lines.Add(segment.StartsWith("MSH|", StringComparison.Ordinal)
                    ? Rewrite(segment, MshControlId, id, shared: true)
                    : new SpecimenSplitOutputLine(segment, Shared: true));
            }

            int obxNumber = 0;
            for (int s = 0; s < segments.Count; s++)
            {
                if (specimenOf[s] != k) continue;
                var segment = segments[s];
                if (segment.StartsWith("OBR|", StringComparison.Ordinal))
                {
                    lines.Add(Rewrite(segment, SetId, "1", shared: false));
                }
                else if (segment.StartsWith("OBX|", StringComparison.Ordinal))
                {
                    lines.Add(Rewrite(segment, SetId, (++obxNumber).ToString(), shared: false));
                }
                else
                {
                    lines.Add(new SpecimenSplitOutputLine(segment, Shared: false));
                }
            }

            outputs.Add(new SpecimenSplitOutput(writtenBefore + k, k, id, sites[k - 1], lines));
        }

        return new SpecimenSplitMessage(number, controlId, patient, obrAt.Count, SpecimenSplitOutcome.Split, sourceLines, outputs) { Sites = sites };
    }

    private static SpecimenSplitOutput Unchanged(IReadOnlyList<string> segments, int number, string controlId) =>
        new(number, 0, controlId, SpecimenSite(segments).Text,
            segments.Select(s => new SpecimenSplitOutputLine(s, Shared: false)).ToList());

    /// <summary>
    /// The segment with one field replaced, marked changed only when the value
    /// differs. A segment too short to have the field is left as it is.
    /// </summary>
    private static SpecimenSplitOutputLine Rewrite(string segment, int index, string value, bool shared)
    {
        var fields = segment.Split('|');
        if (fields.Length <= index || fields[index] == value)
            return new SpecimenSplitOutputLine(segment, shared);

        fields[index] = value;
        return new SpecimenSplitOutputLine(string.Join("|", fields), shared, index);
    }

    private static string Field(string segment, int index)
    {
        var fields = segment.Split('|');
        return fields.Length > index ? fields[index] : "";
    }

    private static bool InSection(string obx, string code) =>
        Field(obx, 3).Split('^')[0] == code;

    /// <summary>
    /// The specimen's site: its SITE: line, else the first text in its 22633-2
    /// OBX, up to an escape such as \.br\ and without the specimen letter.
    /// Found is false when the specimen has neither.
    /// </summary>
    private static (bool Found, string Text) SpecimenSite(IEnumerable<string> segments)
    {
        var siteObx = segments.Where(s => s.StartsWith("OBX|", StringComparison.Ordinal) && InSection(s, SiteSection)).ToList();
        foreach (var obx in siteObx)
        {
            var match = SiteLine.Match(obx);
            if (match.Success) return (true, match.Groups["v"].Value.Trim());
        }
        foreach (var obx in siteObx)
        {
            var text = Escape.Split(Field(obx, 5)).Select(t => t.Trim()).FirstOrDefault(t => t.Length > 0) ?? "";
            text = SpecimenLetter.Replace(text, "").TrimEnd('.', ',', ';', ' ');
            if (text.Length > 0) return (true, text);
        }
        return (false, "");
    }

    private static string Patient(Hl7Message message) =>
        message.PatientLastName.Length > 0 && message.PatientFirstName.Length > 0
            ? $"{message.PatientLastName}, {message.PatientFirstName}"
            : message.PatientLastName.Length > 0 ? message.PatientLastName : message.PatientName;

    public string BuildText(SpecimenSplitPlan plan)
    {
        var text = new StringBuilder();
        foreach (var output in plan.Messages.SelectMany(m => m.Outputs))
            foreach (var line in output.Lines)
                text.Append(line.Text).Append(NewLine);
        return text.ToString();
    }

    public void Write(SpecimenSplitPlan plan, string outputPath) =>
        File.WriteAllText(outputPath, BuildText(plan), Encoding.ASCII);

    public string DefaultOutputPath(string sourcePath)
    {
        var directory = Path.GetDirectoryName(sourcePath) ?? ".";
        var extension = Path.GetExtension(sourcePath);
        return Path.Combine(directory, Path.GetFileNameWithoutExtension(sourcePath) + "_by_specimen" + (extension.Length > 0 ? extension : ".hl7"));
    }
}
