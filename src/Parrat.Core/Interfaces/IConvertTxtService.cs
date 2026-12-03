using Parrat.Core.Models;

namespace Parrat.Core.Interfaces;

public interface IConvertTxtService
{
    /// <summary>Facilities that have a pathology text parser, in display order.</summary>
    IReadOnlyList<string> FacilityNames { get; }

    string ConvertPathologyTextToHl7(string inputPath, string? outputPath, string facilityName, bool previewOnly = false);
    List<Dictionary<string, object>> GetPreviewCases(string inputPath, string facilityName);

    /// <summary>
    /// The facility a report's file name points to, by facility name or
    /// facility number, or null when the name fits none or more than one.
    /// </summary>
    string? DetectFacility(string inputPath);

    /// <summary>
    /// The name to offer for a report's HL7 output: year, facility name,
    /// facility number and month, as in "2025_Parkland_7120090_04.hl7". The
    /// year and month come from the report's file name, or failing that from
    /// the month most of its specimens were collected in.
    /// </summary>
    string SuggestOutputFileName(PathologyTextPreview preview);

    /// <summary>
    /// The one facility a folder of reports points to: by its text files'
    /// names, or failing that by the folder's own name or its parent's.
    /// Null when nothing, or more than one facility, is named.
    /// </summary>
    string? DetectFolderFacility(string folderPath);

    /// <summary>
    /// Parses every .txt file directly inside a folder with one facility's
    /// parser and works out the HL7 file each would be written to. A report
    /// whose HL7 file is already in the folder is listed as converted.
    /// </summary>
    PathologyTextFolderPlan PlanFolder(string folderPath, string facilityName);

    /// <summary>
    /// The name to offer when a folder's reports are written to one HL7 file.
    /// The month part lists the months covered as ranges, so gaps show:
    /// "2025_Frisbie_7120380_01-06,08-11.hl7".
    /// </summary>
    string SuggestCombinedFileName(PathologyTextFolderPlan plan);

    /// <summary>Writes the cases of several parsed reports, in order, to one HL7 file.</summary>
    void WriteCombinedHl7(IEnumerable<PathologyTextPreview> previews, string outputPath);

    /// <summary>Parses a pathology text report with the named facility's parser.</summary>
    PathologyTextPreview ParseCases(string inputPath, string facilityName);

    /// <summary>
    /// Checks a hand-entered value for a field. Returns what is wrong with
    /// it, or null when it can be applied.
    /// </summary>
    string? ValidateEdit(PathologyTextField field, string value);

    /// <summary>
    /// Replaces one field of a parsed case with a hand-entered value, so the
    /// preview and the HL7 output both carry the correction.
    /// </summary>
    void ApplyEdit(PathologyTextCase caseData, PathologyTextField field, string value);

    /// <summary>The HL7 segments one parsed case is written as.</summary>
    IReadOnlyList<string> BuildHl7Segments(PathologyTextPreview preview, PathologyTextCase caseData);

    /// <summary>Writes every case of an already-parsed report to an HL7 file.</summary>
    void WriteHl7(PathologyTextPreview preview, string outputPath);
}
