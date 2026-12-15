using System.Text;

namespace Parrat.Tests.Helpers;

/// <summary>
/// HL7 shaped like a file joined from files with no final line break: LF line
/// endings, and every message after the first runs on from the last segment of
/// the message before it ("...|20251201^ABCMSH|^~\&amp;|...").
/// </summary>
public static class Hl7RunOnSample
{
    public static string Build(int messageCount)
    {
        var sb = new StringBuilder();
        for (int i = 1; i <= messageCount; i++)
        {
            sb.Append($"MSH|^~\\&|LAB|FAC|REG|STATE|20251201120000||ORU^R01|M{i}|P|2.5.1\n");
            sb.Append($"PID|1||MRN{i}^^^FAC^MR||Last{i}^Pat||19600101|F\n");
            sb.Append("PV1|1|O\n");
            sb.Append($"OBR|1||ACC{i}||88305^Surgical Pathology\n");
            sb.Append($"OBX|1|TX|22637-3^Final Diagnosis^LN|1|Report {i}||||||F|||20251201^ABC");
        }
        return sb.ToString();
    }
}
