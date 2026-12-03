namespace Parrat.Core.Models;

/// <summary>The fields of a parsed case that can be corrected in the preview.</summary>
public enum PathologyTextField
{
    PatientName,
    MedicalRecordNumber,
    BirthDate,
    Sex,
    PathReportID,
    SpecimenDate
}

/// <summary>
/// One case parsed out of a pathology text report, as shown in the
/// Convert .txt to .hl7 preview and written to the HL7 output.
/// </summary>
public sealed class PathologyTextCase
{
    public int CaseNumber { get; init; }
    public string NameLast { get; set; } = "";
    public string NameFirst { get; set; } = "";
    public string NameMiddle { get; set; } = "";
    public string BirthDate { get; set; } = "";
    public string Sex { get; set; } = "";
    public string MedicalRecordNumber { get; set; } = "";
    public string SpecimenDate { get; set; } = "";
    public string PathReportID { get; set; } = "";

    /// <summary>Birth date as it is written to PID-7.</summary>
    public string BirthDateHl7 { get; set; } = "";

    /// <summary>Specimen date as it is written to OBR-7.</summary>
    public string SpecimenDateHl7 { get; set; } = "";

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

    private readonly Dictionary<PathologyTextField, string> _parsedValues = new();

    /// <summary>The current value of a field, as the preview shows it.</summary>
    public string GetField(PathologyTextField field) => field switch
    {
        PathologyTextField.PatientName => PatientName,
        PathologyTextField.MedicalRecordNumber => MedicalRecordNumber,
        PathologyTextField.BirthDate => BirthDate,
        PathologyTextField.Sex => Sex,
        PathologyTextField.PathReportID => PathReportID,
        PathologyTextField.SpecimenDate => SpecimenDate,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    /// <summary>
    /// Records what the parser found for a field, the first time the field is
    /// about to be changed by hand.
    /// </summary>
    public void RememberParsedValue(PathologyTextField field) =>
        _parsedValues.TryAdd(field, GetField(field));

    /// <summary>What the parser found for a field, whether or not it has been edited since.</summary>
    public string GetParsedValue(PathologyTextField field) =>
        _parsedValues.TryGetValue(field, out var parsed) ? parsed : GetField(field);

    /// <summary>True when the field now holds something other than what the parser found.</summary>
    public bool IsEdited(PathologyTextField field) =>
        _parsedValues.TryGetValue(field, out var parsed) && parsed != GetField(field);

    /// <summary>The fields that have been corrected by hand.</summary>
    public IReadOnlyList<PathologyTextField> EditedFields =>
        _parsedValues.Keys.Where(IsEdited).OrderBy(f => f).ToList();

    /// <summary>
    /// Labels of the fields that are still empty: not found by the facility
    /// parser and not filled in by hand. A non-empty list usually means the
    /// layout of the source report has changed.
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

/// <summary>One report in a folder, with the HL7 file it is, or was, written to.</summary>
public sealed class PathologyTextFolderFile
{
    public PathologyTextPreview Preview { get; init; } = new();
    public string OutputPath { get; init; } = "";
}

/// <summary>
/// What converting a folder of pathology text reports would do: one HL7 file
/// per report, leaving out reports that already have one.
/// </summary>
public sealed class PathologyTextFolderPlan
{
    public string FolderPath { get; init; } = "";
    public string FacilityName { get; init; } = "";

    /// <summary>Reports with cases and no HL7 file yet, in file-name order.</summary>
    public IReadOnlyList<PathologyTextFolderFile> ToConvert { get; init; } = Array.Empty<PathologyTextFolderFile>();

    /// <summary>Reports whose HL7 file is already in the folder.</summary>
    public IReadOnlyList<PathologyTextFolderFile> AlreadyConverted { get; init; } = Array.Empty<PathologyTextFolderFile>();

    /// <summary>Text files the facility's parser found no cases in.</summary>
    public IReadOnlyList<string> NoCases { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Months (1 to 12) of the folder's year that no report covers. Empty
    /// when the reports are not all for one year.
    /// </summary>
    public IReadOnlyList<int> MissingMonths { get; init; } = Array.Empty<int>();
}
