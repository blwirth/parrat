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
