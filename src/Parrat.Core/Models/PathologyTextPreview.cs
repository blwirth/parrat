namespace Parrat.Core.Models;

/// <summary>
/// One case parsed out of a pathology text report, as shown in the
/// Convert .txt to .hl7 preview and written to the HL7 output.
/// </summary>
public sealed class PathologyTextCase
{
    public int CaseNumber { get; init; }
    public string NameLast { get; init; } = "";
    public string NameFirst { get; init; } = "";
    public string NameMiddle { get; init; } = "";
    public string BirthDate { get; init; } = "";
    public string Sex { get; init; } = "";
    public string MedicalRecordNumber { get; init; } = "";
    public string SpecimenDate { get; init; } = "";
    public string PathReportID { get; init; } = "";

    /// <summary>Birth date as it is written to PID-7.</summary>
    public string BirthDateHl7 { get; init; } = "";

    /// <summary>Specimen date as it is written to OBR-7.</summary>
    public string SpecimenDateHl7 { get; init; } = "";

    public IReadOnlyList<string> TextLines { get; init; } = Array.Empty<string>();

    /// <summary>"LAST, FIRST MIDDLE", or an empty string when no name was parsed.</summary>
    public string PatientName
    {
        get
        {
            var given = $"{NameFirst} {NameMiddle}".Trim();
            if (NameLast.Length == 0) return given;
            return given.Length == 0 ? NameLast : $"{NameLast}, {given}";
        }
    }

    /// <summary>
    /// Labels of the fields the facility parser could not find. A non-empty
    /// list usually means the layout of the source report has changed.
    /// </summary>
    public IReadOnlyList<string> MissingFields
    {
        get
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(NameLast)) missing.Add("Last name");
            if (string.IsNullOrWhiteSpace(NameFirst)) missing.Add("First name");
            if (string.IsNullOrWhiteSpace(MedicalRecordNumber)) missing.Add("MRN");
            if (string.IsNullOrWhiteSpace(BirthDate)) missing.Add("DOB");
            if (string.IsNullOrWhiteSpace(Sex)) missing.Add("Sex");
            if (string.IsNullOrWhiteSpace(PathReportID)) missing.Add("Path report ID");
            if (string.IsNullOrWhiteSpace(SpecimenDate)) missing.Add("Specimen date");
            return missing;
        }
    }
}

/// <summary>
/// The result of parsing a pathology text report with one facility's parser.
/// </summary>
public sealed class PathologyTextPreview
{
    public string InputPath { get; init; } = "";
    public string FacilityName { get; init; } = "";
    public string FacilityNumber { get; init; } = "";
    public string Clia { get; init; } = "";
    public IReadOnlyList<PathologyTextCase> Cases { get; init; } = Array.Empty<PathologyTextCase>();
}
