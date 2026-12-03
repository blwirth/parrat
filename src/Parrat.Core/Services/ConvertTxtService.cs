using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Parrat.Core.Interfaces;
using Parrat.Core.Models;

namespace Parrat.Core.Services;

/// <summary>
/// Converts pathology text reports to HL7 format.
/// Supports facility-specific parsing for Parkland, Portsmouth, Frisbie, and SJH.
/// Ported from lib/convert-txt.ps1.
/// </summary>
public class ConvertTxtService : IConvertTxtService
{
    private readonly IParratLogger _logger;

    public ConvertTxtService() : this(NullParratLogger.Instance) { }

    public ConvertTxtService(IParratLogger logger)
    {
        _logger = logger;
    }

    private const string UnknownDate = "99999999";

    private static readonly Dictionary<string, FacilityConfig> FacilityConfigs = new()
    {
        ["Parkland"] = new("7120090", "PARKLAND MEDICAL CENTER^300017^CLIA"),
        ["Portsmouth"] = new("7120360", "PORTSMOUTH REGIONAL HOSPITAL^30D1064878^CLIA"),
        ["Frisbie"] = new("7120380", "FRISBIE MEMORIAL HOSPITAL^300014^CLIA"),
        ["SJH"] = new("7120300", "ST JOSEPH HOSPITAL^30D0896420^CLIA")
    };

    private record FacilityConfig(string FacilityNum, string CLIA);

    /// <summary>
    /// Other spellings of a facility that turn up in file names, lower case
    /// with nothing but letters and digits. The facility's own name is always
    /// recognised and need not be listed.
    /// </summary>
    private static readonly Dictionary<string, string[]> FacilityAliases = new()
    {
        ["SJH"] = new[] { "stjoseph", "saintjoseph" }
    };

    public IReadOnlyList<string> FacilityNames { get; } = FacilityConfigs.Keys.ToList();

    public string ConvertPathologyTextToHl7(string inputPath, string? outputPath, string facilityName, bool previewOnly = false)
    {
        var preview = ParseCases(inputPath, facilityName);

        if (previewOnly)
            return $"Preview: {preview.Cases.Count} cases parsed from {Path.GetFileName(inputPath)}";

        if (!string.IsNullOrEmpty(outputPath))
            WriteHl7(preview, outputPath);

        return string.Join(Environment.NewLine, BuildAllSegments(preview));
    }

    public string? DetectFacility(string inputPath)
    {
        var fileName = Path.GetFileNameWithoutExtension(inputPath);
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var letters = new string(fileName.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var numbers = Regex.Matches(fileName, @"\d+").Select(m => m.Value).ToList();

        var matches = new List<string>();
        foreach (var (name, config) in FacilityConfigs)
        {
            var names = new List<string> { name.ToLowerInvariant() };
            if (FacilityAliases.TryGetValue(name, out var aliases))
                names.AddRange(aliases);

            // Facility numbers are compared on their last six digits, so the
            // same facility is found whichever leading digit the file uses.
            var core = config.FacilityNum.Length > 6 ? config.FacilityNum[^6..] : config.FacilityNum;

            if (names.Any(letters.Contains) || numbers.Any(n => n.Length <= 7 && n.EndsWith(core)))
                matches.Add(name);
        }

        // A name that points at two facilities is no better than none.
        return matches.Count == 1 ? matches[0] : null;
    }

    public string SuggestCombinedFileName(PathologyTextFolderPlan plan)
    {
        var reports = plan.ToConvert.Select(f => f.Preview).ToList();
        var facilityNumber = reports.FirstOrDefault()?.FacilityNumber
            ?? (FacilityConfigs.TryGetValue(plan.FacilityName, out var config) ? config.FacilityNum : "");

        var periods = reports.Select(PeriodOf).ToList();
        var years = periods.Where(p => p != null).Select(p => p!.Value.Year).Distinct().ToList();
        if (periods.Count == 0 || periods.Any(p => p == null) || years.Count != 1)
            return $"{plan.FacilityName}_{facilityNumber}_combined.hl7";

        var months = FormatMonthRanges(periods.Select(p => p!.Value.Month));
        return $"{years[0]:D4}_{plan.FacilityName}_{facilityNumber}_{months}.hl7";
    }

    /// <summary>Months as ranges: 1 to 6 and 8 to 11 become "01-06,08-11".</summary>
    private static string FormatMonthRanges(IEnumerable<int> months)
    {
        var sorted = months.Distinct().OrderBy(m => m).ToList();
        var ranges = new List<string>();
        for (int i = 0; i < sorted.Count; i++)
        {
            int start = sorted[i];
            while (i + 1 < sorted.Count && sorted[i + 1] == sorted[i] + 1) i++;
            ranges.Add(sorted[i] == start ? $"{start:D2}" : $"{start:D2}-{sorted[i]:D2}");
        }
        return string.Join(",", ranges);
    }

    /// <summary>
    /// The HL7 files in a folder that are named for a facility and year, each
    /// with the months its name says it covers: one month, or the ranges of
    /// a combined file.
    /// </summary>
    private static List<(string Path, int Year, HashSet<int> Months)> FindPeriodOutputs(
        string folderPath, string facilityName, string facilityNumber)
    {
        var pattern = new Regex(
            $@"^(\d{{4}})_{Regex.Escape(facilityName)}_{Regex.Escape(facilityNumber)}_(\d{{2}}(?:-\d{{2}})?(?:,\d{{2}}(?:-\d{{2}})?)*)\.hl7$",
            RegexOptions.IgnoreCase);

        var outputs = new List<(string, int, HashSet<int>)>();
        foreach (var file in Directory.EnumerateFiles(folderPath))
        {
            var match = pattern.Match(Path.GetFileName(file));
            if (!match.Success) continue;

            var months = new HashSet<int>();
            foreach (var range in match.Groups[2].Value.Split(','))
            {
                var ends = range.Split('-').Select(int.Parse).ToArray();
                for (int month = ends[0]; month <= ends[^1]; month++)
                    months.Add(month);
            }
            outputs.Add((file, int.Parse(match.Groups[1].Value), months));
        }
        return outputs;
    }

    private static IEnumerable<string> TextFilesIn(string folderPath) =>
        Directory.EnumerateFiles(folderPath)
            .Where(f => Path.GetExtension(f).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

    public string? DetectFolderFacility(string folderPath)
    {
        if (!Directory.Exists(folderPath))
            return null;

        var fromFiles = TextFilesIn(folderPath)
            .Select(DetectFacility)
            .Where(f => f != null)
            .Distinct()
            .ToList();
        if (fromFiles.Count > 0)
            return fromFiles.Count == 1 ? fromFiles[0] : null;

        // Typically <facility>\<year>, so the name is one or two levels up.
        var folder = new DirectoryInfo(Path.GetFullPath(folderPath));
        for (int level = 0; level < 2 && folder != null; level++, folder = folder.Parent)
        {
            var detected = DetectFacility(folder.Name + ".txt");
            if (detected != null) return detected;
        }

        return null;
    }

    public PathologyTextFolderPlan PlanFolder(string folderPath, string facilityName)
    {
        if (!Directory.Exists(folderPath))
            throw new DirectoryNotFoundException($"Input folder not found: {folderPath}");

        var parsed = new List<PathologyTextPreview>();
        var noCases = new List<string>();
        foreach (var file in TextFilesIn(folderPath))
        {
            var preview = ParseCases(file, facilityName);
            if (preview.Cases.Count == 0) noCases.Add(file);
            else parsed.Add(preview);
        }

        // Two reports for the same month cannot share an output name; each
        // then keeps its own input name instead.
        var clashing = parsed
            .GroupBy(SuggestOutputFileName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToHashSet();

        var periodOutputs = parsed.Count == 0
            ? new List<(string Path, int Year, HashSet<int> Months)>()
            : FindPeriodOutputs(folderPath, facilityName, parsed[0].FacilityNumber);

        var toConvert = new List<PathologyTextFolderFile>();
        var alreadyConverted = new List<PathologyTextFolderFile>();
        foreach (var preview in parsed)
        {
            var inputName = Path.GetFileNameWithoutExtension(preview.InputPath);
            var ownName = $"{inputName}_{preview.FacilityNumber}.hl7";
            var outputName = clashing.Contains(preview) ? ownName : SuggestOutputFileName(preview);

            // Also counts files written under the earlier naming, so a folder
            // converted before the names changed is not converted twice.
            var existing = new[] { outputName, ownName, $"{inputName}.hl7" }
                .Select(name => Path.Combine(folderPath, name))
                .FirstOrDefault(File.Exists);

            // Or its month is inside a combined file written from this folder.
            if (existing == null && PeriodOf(preview) is var (year, month))
            {
                existing = periodOutputs
                    .Where(o => o.Year == year && o.Months.Contains(month))
                    .Select(o => o.Path)
                    .FirstOrDefault();
            }

            if (existing != null)
                alreadyConverted.Add(new PathologyTextFolderFile { Preview = preview, OutputPath = existing });
            else
                toConvert.Add(new PathologyTextFolderFile { Preview = preview, OutputPath = Path.Combine(folderPath, outputName) });
        }

        return new PathologyTextFolderPlan
        {
            FolderPath = folderPath,
            FacilityName = facilityName,
            ToConvert = toConvert,
            AlreadyConverted = alreadyConverted,
            NoCases = noCases,
            MissingMonths = FindMissingMonths(parsed, DateTime.Today)
        };
    }

    private static readonly string[] MonthAbbreviations =
        { "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec" };

    public string SuggestOutputFileName(PathologyTextPreview preview)
    {
        var inputName = Path.GetFileNameWithoutExtension(preview.InputPath);

        return PeriodOf(preview) is var (year, month)
            ? $"{year:D4}_{preview.FacilityName}_{preview.FacilityNumber}_{month:D2}.hl7"
            : $"{inputName}_{preview.FacilityNumber}.hl7";
    }

    /// <summary>
    /// The year and month a report covers: as its file name states, or
    /// failing that the month most of its specimens were collected in.
    /// </summary>
    private static (int Year, int Month)? PeriodOf(PathologyTextPreview preview) =>
        ReadPeriodFromFileName(Path.GetFileNameWithoutExtension(preview.InputPath), preview.FacilityNumber)
            ?? MostCommonSpecimenMonth(preview.Cases);

    /// <summary>
    /// The months of the year a folder's reports cover that have no report.
    /// Empty unless every report is for the same year; for the current year,
    /// only months that have already ended are expected.
    /// </summary>
    private static IReadOnlyList<int> FindMissingMonths(IReadOnlyCollection<PathologyTextPreview> reports, DateTime today)
    {
        var periods = reports.Select(PeriodOf).ToList();
        if (periods.Count == 0 || periods.Any(p => p == null))
            return Array.Empty<int>();

        var years = periods.Select(p => p!.Value.Year).Distinct().ToList();
        if (years.Count != 1)
            return Array.Empty<int>();

        int expected = years[0] < today.Year ? 12 : years[0] == today.Year ? today.Month - 1 : 0;
        var present = periods.Select(p => p!.Value.Month).ToHashSet();
        return Enumerable.Range(1, expected).Where(m => !present.Contains(m)).ToList();
    }

    /// <summary>
    /// The year and month a file name states, or null unless it states
    /// exactly one of each. The facility number is not mistaken for either.
    /// </summary>
    private static (int Year, int Month)? ReadPeriodFromFileName(string fileName, string facilityNumber)
    {
        var core = facilityNumber.Length > 6 ? facilityNumber[^6..] : facilityNumber;
        var numbers = Regex.Matches(fileName, @"\d+")
            .Select(m => m.Value)
            .Where(n => !(n.Length is 6 or 7 && n.EndsWith(core)))
            .ToList();

        var years = new List<int>();
        var months = new List<int>();

        foreach (var n in numbers)
        {
            if (n.Length == 4 && IsYear(n))
            {
                years.Add(int.Parse(n));
            }
            else if (n.Length == 6 && IsYear(n[..4]) && IsMonth(n[4..]))
            {
                years.Add(int.Parse(n[..4]));
                months.Add(int.Parse(n[4..]));
            }
        }

        // Months are normally written with two digits; a lone digit is only
        // taken as the month when there is no two-digit candidate.
        if (months.Count == 0)
            months.AddRange(numbers.Where(n => n.Length == 2 && IsMonth(n)).Select(int.Parse));
        if (months.Count == 0)
            months.AddRange(numbers.Where(n => n.Length == 1 && IsMonth(n)).Select(int.Parse));
        if (months.Count == 0)
        {
            foreach (Match word in Regex.Matches(fileName.ToLowerInvariant(), "[a-z]+"))
            {
                var index = word.Length >= 3 ? Array.IndexOf(MonthAbbreviations, word.Value[..3]) : -1;
                if (index < 0) continue;
                var fullName = CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(index + 1).ToLowerInvariant();
                if (fullName.StartsWith(word.Value))
                    months.Add(index + 1);
            }
        }

        return years.Distinct().Count() == 1 && months.Distinct().Count() == 1
            ? (years[0], months[0])
            : null;

        static bool IsYear(string digits) => digits.StartsWith("19") || digits.StartsWith("20");
        static bool IsMonth(string digits) => int.Parse(digits) is >= 1 and <= 12;
    }

    /// <summary>The year and month most of the cases' specimens were collected in.</summary>
    private static (int Year, int Month)? MostCommonSpecimenMonth(IEnumerable<PathologyTextCase> cases)
    {
        var commonest = cases
            .Select(c => c.SpecimenDateHl7)
            .Where(d => d.Length == 8 && d != UnknownDate && d.All(char.IsDigit))
            .GroupBy(d => d[..6])
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => g.Key)
            .FirstOrDefault();

        return commonest == null
            ? null
            : (int.Parse(commonest.Key[..4]), int.Parse(commonest.Key[4..]));
    }

    public PathologyTextPreview ParseCases(string inputPath, string facilityName)
    {
        if (!File.Exists(inputPath))
            throw new FileNotFoundException($"Input file not found: {inputPath}");

        if (!FacilityConfigs.TryGetValue(facilityName, out var config))
            throw new ArgumentException($"Unknown facility: {facilityName}");

        bool isSjh = facilityName == "SJH";
        var cases = isSjh
            ? GetSJHCases(inputPath)
            : GetStandardCases(inputPath, facilityName);

        return new PathologyTextPreview
        {
            InputPath = inputPath,
            FacilityName = facilityName,
            FacilityNumber = config.FacilityNum,
            Clia = config.CLIA,
            Cases = cases.Select(c => new PathologyTextCase
            {
                CaseNumber = c.CaseNumber,
                NameLast = c.NameLast,
                NameFirst = c.NameFirst,
                NameMiddle = c.NameMiddle,
                BirthDate = c.BirthDate,
                Sex = c.Sex,
                MedicalRecordNumber = c.MedicalRecordNumber,
                SpecimenDate = c.SpecimenDate,
                PathReportID = c.PathReportID,
                // SJH reports carry an age, not a birth date, so BirthDate is
                // already the HL7 value derived from it.
                BirthDateHl7 = isSjh ? c.BirthDate : ConvertDateToHL7(c.BirthDate),
                SpecimenDateHl7 = isSjh
                    ? (c.SpecimenDateObj.HasValue ? c.SpecimenDateObj.Value.ToString("yyyyMMdd") : UnknownDate)
                    : ConvertDateToHL7(c.SpecimenDate),
                TextLines = c.TextLines
            }).ToList()
        };
    }

    private static readonly Regex Hl7DelimiterRegex = new(@"[|^~\\&]", RegexOptions.Compiled);
    private static readonly Regex EditedDateRegex = new(@"^(\d{2}/\d{2}/\d{2}(\d{2})?|\d{8})$", RegexOptions.Compiled);

    public string? ValidateEdit(PathologyTextField field, string value)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0)
            return null;

        if (Hl7DelimiterRegex.IsMatch(value))
            return @"The characters | ^ ~ \ & separate HL7 fields and cannot be used in a value.";

        switch (field)
        {
            case PathologyTextField.Sex:
                return value.Length == 1 && char.IsLetter(value[0]) ? null : "Sex is a single letter, such as F or M.";

            case PathologyTextField.BirthDate:
            case PathologyTextField.SpecimenDate:
                if (!EditedDateRegex.IsMatch(value))
                    return "Enter the date as MM/DD/YYYY, or as eight digits in HL7 form (YYYYMMDD).";
                if (value.Contains('/') && EditedDateToHl7(value) == UnknownDate)
                    return $"{value} is not a real date.";
                return null;

            default:
                return null;
        }
    }

    public void ApplyEdit(PathologyTextCase caseData, PathologyTextField field, string value)
    {
        value = (value ?? "").Trim();
        var problem = ValidateEdit(field, value);
        if (problem != null)
            throw new ArgumentException(problem, nameof(value));

        caseData.RememberParsedValue(field);

        switch (field)
        {
            case PathologyTextField.PatientName:
                // "LAST, FIRST MIDDLE"; without a comma the first word is the last name.
                int comma = value.IndexOf(',');
                var last = comma >= 0 ? value[..comma].Trim() : "";
                var given = (comma >= 0 ? value[(comma + 1)..] : value)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
                if (comma < 0 && given.Count > 0)
                {
                    last = given[0];
                    given.RemoveAt(0);
                }
                caseData.NameLast = last;
                caseData.NameFirst = given.Count > 0 ? given[0] : "";
                caseData.NameMiddle = string.Join(" ", given.Skip(1));
                break;

            case PathologyTextField.MedicalRecordNumber:
                caseData.MedicalRecordNumber = value;
                break;

            case PathologyTextField.BirthDate:
                caseData.BirthDate = value;
                caseData.BirthDateHl7 = EditedDateToHl7(value);
                break;

            case PathologyTextField.Sex:
                caseData.Sex = value.ToUpperInvariant();
                break;

            case PathologyTextField.PathReportID:
                caseData.PathReportID = value;
                break;

            case PathologyTextField.SpecimenDate:
                caseData.SpecimenDate = value;
                caseData.SpecimenDateHl7 = EditedDateToHl7(value);
                break;
        }
    }

    /// <summary>
    /// A hand-entered date in HL7 form. Eight digits are taken as already
    /// being HL7 (SJH birth dates are shown that way, as YYYY9999).
    /// </summary>
    private static string EditedDateToHl7(string value)
    {
        if (value.Length == 0) return UnknownDate;
        if (!value.Contains('/')) return value;

        var format = value.Length == 8 ? "MM/dd/yy" : "MM/dd/yyyy";
        return DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyyMMdd")
            : UnknownDate;
    }

    public IReadOnlyList<string> BuildHl7Segments(PathologyTextPreview preview, PathologyTextCase caseData)
    {
        var segments = new List<string>(caseData.TextLines.Count + 3)
        {
            $"MSH|^~\\&|E-Path Case={caseData.CaseNumber}|{preview.Clia}|E-Path|NHSCR|{UnknownDate}||ORU^R01^ORU_R01||P|2.5.1|||||USA||ENG||VOL_V_40_ORU_R01^NAACCR_CP",
            $"PID|1||{caseData.MedicalRecordNumber}^^^^MR^~^^^^SS||{caseData.NameLast}^{caseData.NameFirst}^{caseData.NameMiddle}||{caseData.BirthDateHl7}|{caseData.Sex}|||Unknown^^Unknown^ZZ^99999|||",
            $"OBR|1||{caseData.PathReportID}||||{caseData.SpecimenDateHl7}||||||||||||||||||F||||||||"
        };

        for (int i = 0; i < caseData.TextLines.Count; i++)
            segments.Add($"OBX|{i + 1}|TX|||{caseData.TextLines[i]}");

        return segments;
    }

    public void WriteHl7(PathologyTextPreview preview, string outputPath) =>
        WriteCombinedHl7(new[] { preview }, outputPath);

    public void WriteCombinedHl7(IEnumerable<PathologyTextPreview> previews, string outputPath)
    {
        var outputDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
            Directory.CreateDirectory(outputDir);

        // Each report's messages are exactly those it would get in a file of
        // its own, one report after another.
        File.WriteAllLines(outputPath, previews.SelectMany(BuildAllSegments), Encoding.UTF8);
    }

    private List<string> BuildAllSegments(PathologyTextPreview preview)
    {
        var lines = new List<string>();
        foreach (var caseData in preview.Cases)
            lines.AddRange(BuildHl7Segments(preview, caseData));
        return lines;
    }

    public List<Dictionary<string, object>> GetPreviewCases(string inputPath, string facilityName)
    {
        if (!File.Exists(inputPath))
            throw new FileNotFoundException($"Input file not found: {inputPath}");

        var cases = facilityName == "SJH"
            ? GetSJHCases(inputPath)
            : GetStandardCases(inputPath, facilityName);

        return cases.Select(c => new Dictionary<string, object>
        {
            ["CaseNumber"] = c.CaseNumber,
            ["NameLast"] = c.NameLast,
            ["NameFirst"] = c.NameFirst,
            ["PathReportID"] = c.PathReportID,
            ["SpecimenDate"] = c.SpecimenDate,
            ["TextLineCount"] = c.TextLines.Count
        }).ToList();
    }

    #region Date Helpers

    private string ConvertDateToHL7(string dateString, string format = "MM/dd/yyyy")
    {
        if (string.IsNullOrWhiteSpace(dateString))
            return UnknownDate;

        try
        {
            DateTime date;
            if (Regex.IsMatch(dateString, @"^\d{2}/\d{2}/\d{2}$"))
                date = DateTime.ParseExact(dateString, "MM/dd/yy", CultureInfo.InvariantCulture);
            else
                date = DateTime.ParseExact(dateString, "MM/dd/yyyy", CultureInfo.InvariantCulture);

            return date.ToString("yyyyMMdd");
        }
        catch (Exception ex)
        {
            _logger.Log("WARN", $"Failed to parse date '{dateString}' with format '{format}'", "CONVERT_TXT_DATE", ex.Message);
            return UnknownDate;
        }
    }

    private static string GetSJHDOB(int? age, DateTime? specimenDate)
    {
        if (age.HasValue && specimenDate.HasValue)
        {
            int dobYear = specimenDate.Value.Year - age.Value;
            if (dobYear >= 1800 && dobYear <= 2200)
                return $"{dobYear:D4}9999";
        }
        return UnknownDate;
    }

    #endregion

    #region Parsing

    private record CaseData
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
        public List<string> TextLines { get; init; } = new();
        public int? Age { get; set; }
        public DateTime? SpecimenDateObj { get; set; }
    }

    private static (string NameLast, string NameFirst, string NameMiddle, string BirthDate, string Sex, string MedicalRecordNumber) ParsePatientLine(string line)
    {
        string nameLast = "", nameFirst = "", nameMiddle = "", birthDate = "", sex = "", mrn = "";
        var cleanLine = line.Replace(',', ' ');

        var nameMatch = Regex.Match(cleanLine, @"PATIENT:\s*(.+?)\s+ACCT");
        if (nameMatch.Success)
        {
            var parts = nameMatch.Groups[1].Value.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) nameLast = parts[0];
            if (parts.Length > 1) nameFirst = parts[1];
            if (parts.Length > 2) nameMiddle = parts[2];
        }

        var dobMatch = Regex.Match(cleanLine, @"DOB:\s*(\d{2}/\d{2}/\d{4})");
        if (dobMatch.Success) birthDate = dobMatch.Groups[1].Value;

        var sexMatch = Regex.Match(cleanLine, @"AGE/SEX:\s*\d+/([A-Z])");
        if (sexMatch.Success) sex = sexMatch.Groups[1].Value;

        var mrnMatch = Regex.Match(cleanLine, @"U:\s*([A-Z]\d+)");
        if (mrnMatch.Success) mrn = mrnMatch.Groups[1].Value;

        return (nameLast, nameFirst, nameMiddle, birthDate, sex, mrn);
    }

    private static string GetSpecimenDate(string line)
    {
        var match = Regex.Match(line, @"COLL:\s*(\d{2}/\d{2}/\d{2,4})");
        return match.Success ? match.Groups[1].Value : "";
    }

    private static string GetPathReportID(string line)
    {
        var match = Regex.Match(line, @"SPEC\s*[:#]\s*(?:.*?:)?(\S+)\s+COLL:");
        return match.Success ? match.Groups[1].Value : "";
    }

    private List<CaseData> GetStandardCases(string inputPath, string facilityName)
    {
        var lines = File.ReadAllLines(inputPath, Encoding.UTF8);
        var cases = new List<CaseData>();
        CaseData? currentCase = null;
        int caseNumber = 0;
        int linesSinceCaseSigned = 999;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line) || line == "** CONTINUED ON NEXT PAGE **")
                continue;

            if (line == "Case Signed At")
                linesSinceCaseSigned = 0;
            else
                linesSinceCaseSigned++;

            bool isFacilityLine = line.StartsWith(facilityName);
            if (isFacilityLine && linesSinceCaseSigned <= 4)
                isFacilityLine = false;

            if (isFacilityLine)
            {
                if (currentCase != null)
                    cases.Add(currentCase);

                caseNumber++;
                currentCase = new CaseData { CaseNumber = caseNumber };
                linesSinceCaseSigned = 999;
            }

            if (currentCase == null)
                continue;

            if (line.StartsWith("PATIENT:"))
            {
                var (nl, nf, nm, bd, s, m) = ParsePatientLine(line);
                currentCase.NameLast = nl;
                currentCase.NameFirst = nf;
                currentCase.NameMiddle = nm;
                currentCase.BirthDate = bd;
                currentCase.Sex = s;
                currentCase.MedicalRecordNumber = m;
            }

            var specimenDate = GetSpecimenDate(line);
            if (!string.IsNullOrEmpty(specimenDate))
                currentCase.SpecimenDate = specimenDate;

            var pathReportId = GetPathReportID(line);
            if (!string.IsNullOrEmpty(pathReportId))
                currentCase.PathReportID = pathReportId;

            currentCase.TextLines.Add(line);
        }

        if (currentCase != null)
            cases.Add(currentCase);

        return cases;
    }

    private static readonly Regex SjhCaseStartRegex = new(@"^\s*(?:NH|NS|NC)2[0-9]-\d+", RegexOptions.Compiled);
    private static readonly Regex SjhPathIdRegex = new(@"\b(NH|NS|NC)\d{2}-\d+", RegexOptions.Compiled);
    private static readonly Regex SjhNameRegex = new(
        @"Patient:\s*(?:\d{4,7}\s*)?([A-Za-z]+(?:[ \-][A-Za-z]+)*),\s*([A-Za-z]+)(?:\s+([A-Za-z]+)(?:\.)?)?(?=\s*(?:Age:|\d{4,7}\b|MD:|MRN:|$))",
        RegexOptions.Compiled);
    private static readonly Regex SjhAgeRegex = new(@"Age:\s*(\d{1,3})\b", RegexOptions.Compiled);
    private static readonly Regex SjhSexRegex = new(@"Sex:\s*([MF])\b", RegexOptions.Compiled);
    private static readonly Regex SjhMrnRegex = new(
        @"(?:MRN:\s*Patient:\s*|(?<![-\/]))(\d{4,7})(?=\s*(?:MD:|MRN:|Patient:|Age:|[A-Za-z]|$))",
        RegexOptions.Compiled);
    private static readonly Regex SjhDateRegex = new(@"\b(\d{1,2}\/\d{1,2}\/\d{2,4})\b", RegexOptions.Compiled);

    private static readonly string[] SkipPrefixes = {
        "Tissue Committee Report",
        "Date/Time Printed:",
        "Selection Criteria:",
        "Part Type:"
    };

    private List<CaseData> GetSJHCases(string inputPath)
    {
        var rawText = File.ReadAllText(inputPath, Encoding.Default);
        var lines = rawText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

        var cases = new List<CaseData>();
        CaseData? currentCase = null;
        int caseNumber = 0;

        foreach (var rawLine in lines)
        {
            var line = FormatSJHWhitespace(rawLine);
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (SkipPrefixes.Any(p => line.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                continue;

            if (SjhCaseStartRegex.IsMatch(line))
            {
                if (currentCase != null)
                    cases.Add(currentCase);

                caseNumber++;
                var caseInfo = ParseSJHCaseLine(line);
                currentCase = new CaseData
                {
                    CaseNumber = caseNumber,
                    NameLast = caseInfo.NameLast,
                    NameFirst = caseInfo.NameFirst,
                    NameMiddle = caseInfo.NameMiddle,
                    Sex = caseInfo.Sex,
                    MedicalRecordNumber = caseInfo.MRN,
                    PathReportID = caseInfo.PathReportID,
                    Age = caseInfo.Age
                };
            }

            if (currentCase == null)
                continue;

            // Update fields from any line
            var nameMatch = SjhNameRegex.Match(line);
            if (nameMatch.Success)
            {
                if (string.IsNullOrEmpty(currentCase.NameLast)) currentCase.NameLast = nameMatch.Groups[1].Value;
                if (string.IsNullOrEmpty(currentCase.NameFirst)) currentCase.NameFirst = nameMatch.Groups[2].Value;
                if (nameMatch.Groups[3].Success && string.IsNullOrEmpty(currentCase.NameMiddle))
                    currentCase.NameMiddle = nameMatch.Groups[3].Value;
            }

            var ageMatch = SjhAgeRegex.Match(line);
            if (ageMatch.Success && !currentCase.Age.HasValue)
                currentCase.Age = int.Parse(ageMatch.Groups[1].Value);

            var sexMatch = SjhSexRegex.Match(line);
            if (sexMatch.Success && string.IsNullOrEmpty(currentCase.Sex))
                currentCase.Sex = sexMatch.Groups[1].Value;

            var mrnMatch = SjhMrnRegex.Match(line);
            if (mrnMatch.Success && string.IsNullOrEmpty(currentCase.MedicalRecordNumber))
                currentCase.MedicalRecordNumber = mrnMatch.Groups[1].Value;

            var pathIdMatch = SjhPathIdRegex.Match(line);
            if (pathIdMatch.Success && string.IsNullOrEmpty(currentCase.PathReportID))
                currentCase.PathReportID = pathIdMatch.Value;

            // Parse dates
            var dateMatches = SjhDateRegex.Matches(line);
            if (dateMatches.Count > 0)
            {
                DateTime? minDate = null;
                foreach (Match m in dateMatches)
                {
                    if (DateTime.TryParse(m.Groups[1].Value, out var dt))
                    {
                        if (!minDate.HasValue || dt < minDate.Value)
                            minDate = dt;
                    }
                }

                if (minDate.HasValue && (!currentCase.SpecimenDateObj.HasValue || minDate.Value < currentCase.SpecimenDateObj.Value))
                {
                    currentCase.SpecimenDateObj = minDate;
                    currentCase.SpecimenDate = minDate.Value.ToString("MM/dd/yyyy");

                    if (currentCase.Age.HasValue)
                        currentCase.BirthDate = GetSJHDOB(currentCase.Age, currentCase.SpecimenDateObj);
                }
            }

            currentCase.TextLines.Add(line);
        }

        if (currentCase != null)
            cases.Add(currentCase);

        return cases;
    }

    private static (string PathReportID, string NameLast, string NameFirst, string NameMiddle, int? Age, string Sex, string MRN) ParseSJHCaseLine(string line)
    {
        string pathReportId = "", nameLast = "", nameFirst = "", nameMiddle = "", sex = "", mrn = "";
        int? age = null;

        var pathMatch = SjhPathIdRegex.Match(line);
        if (pathMatch.Success) pathReportId = pathMatch.Value;

        var nameMatch = SjhNameRegex.Match(line);
        if (nameMatch.Success)
        {
            nameLast = nameMatch.Groups[1].Value;
            nameFirst = nameMatch.Groups[2].Value;
            if (nameMatch.Groups[3].Success) nameMiddle = nameMatch.Groups[3].Value;
        }

        var ageMatch = SjhAgeRegex.Match(line);
        if (ageMatch.Success) age = int.Parse(ageMatch.Groups[1].Value);

        var sexMatch = SjhSexRegex.Match(line);
        if (sexMatch.Success) sex = sexMatch.Groups[1].Value;

        var mrnMatch = SjhMrnRegex.Match(line);
        if (mrnMatch.Success) mrn = mrnMatch.Groups[1].Value;

        return (pathReportId, nameLast, nameFirst, nameMiddle, age, sex, mrn);
    }

    private static string FormatSJHWhitespace(string? s)
    {
        if (s == null) return "";
        return Regex.Replace(s.Trim(), @"\s+", " ");
    }

    #endregion
}
