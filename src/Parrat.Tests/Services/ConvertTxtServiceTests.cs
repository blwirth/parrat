using Parrat.Core.Models;
using Parrat.Core.Services;
using Xunit;

namespace Parrat.Tests.Services;

public class ConvertTxtServiceTests : IDisposable
{
    private readonly ConvertTxtService _service = new();
    private readonly string _tempDir;

    public ConvertTxtServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parrat_convert_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    #region ConvertPathologyTextToHl7 — Standard facility

    [Fact]
    public void ConvertPathologyTextToHl7_ParsesStandardCase()
    {
        var text = @"Parkland
PATIENT: SMITH JOHN M   ACCT: 12345   DOB: 01/15/1980   AGE/SEX: 44/M   U: A12345
SPEC# SP24-001 COLL: 01/10/2024
DIAGNOSIS: Adenocarcinoma of the colon
Case Signed At
some footer
";
        var inputPath = WriteFile("parkland.txt", text);
        var outputPath = Path.Combine(_tempDir, "parkland.hl7");

        var result = _service.ConvertPathologyTextToHl7(inputPath, outputPath, "Parkland");

        Assert.Contains("MSH|", result);
        Assert.Contains("PID|", result);
        Assert.Contains("OBR|", result);
        Assert.Contains("OBX|", result);
        Assert.Contains("SMITH", result);
        Assert.Contains("JOHN", result);
        Assert.True(File.Exists(outputPath));
    }

    [Fact]
    public void ConvertPathologyTextToHl7_PreviewOnly_DoesNotWriteFile()
    {
        var text = @"Parkland
PATIENT: DOE JANE   ACCT: 99999   DOB: 03/20/1990   AGE/SEX: 34/F   U: B99999
SPEC# SP24-002 COLL: 02/15/2024
DIAGNOSIS: Normal tissue
";
        var inputPath = WriteFile("preview.txt", text);
        var outputPath = Path.Combine(_tempDir, "should_not_exist.hl7");

        var result = _service.ConvertPathologyTextToHl7(inputPath, outputPath, "Parkland", previewOnly: true);

        Assert.Contains("Preview:", result);
        Assert.Contains("1 cases", result);
        Assert.False(File.Exists(outputPath));
    }

    [Fact]
    public void ConvertPathologyTextToHl7_ThrowsForMissingFile()
    {
        Assert.Throws<FileNotFoundException>(() =>
            _service.ConvertPathologyTextToHl7("/nonexistent/file.txt", null, "Parkland"));
    }

    [Fact]
    public void ConvertPathologyTextToHl7_ThrowsForUnknownFacility()
    {
        var inputPath = WriteFile("test.txt", "some content");
        Assert.Throws<ArgumentException>(() =>
            _service.ConvertPathologyTextToHl7(inputPath, null, "UnknownFacility"));
    }

    #endregion

    #region ConvertPathologyTextToHl7 — Multiple cases

    [Fact]
    public void ConvertPathologyTextToHl7_ParsesMultipleCases()
    {
        var text = @"Parkland
PATIENT: SMITH JOHN   ACCT: 11111   DOB: 01/15/1980   AGE/SEX: 44/M   U: A11111
SPEC# SP24-001 COLL: 01/10/2024
First case diagnosis
Parkland
PATIENT: JONES JANE   ACCT: 22222   DOB: 06/20/1990   AGE/SEX: 34/F   U: B22222
SPEC# SP24-002 COLL: 02/15/2024
Second case diagnosis
";
        var inputPath = WriteFile("multi.txt", text);
        var outputPath = Path.Combine(_tempDir, "multi.hl7");

        var result = _service.ConvertPathologyTextToHl7(inputPath, outputPath, "Parkland");

        // Should have 2 MSH segments (one per case)
        var mshCount = result.Split(new[] { "MSH|" }, StringSplitOptions.None).Length - 1;
        Assert.Equal(2, mshCount);
        Assert.Contains("SMITH", result);
        Assert.Contains("JONES", result);
    }

    #endregion

    #region ConvertPathologyTextToHl7 — Date conversion

    [Fact]
    public void ConvertPathologyTextToHl7_ConvertsDateFormats()
    {
        var text = @"Parkland
PATIENT: SMITH JOHN   ACCT: 11111   DOB: 01/15/1980   AGE/SEX: 44/M   U: A11111
SPEC# SP24-001 COLL: 03/25/2024
Diagnosis text
";
        var inputPath = WriteFile("dates.txt", text);

        var result = _service.ConvertPathologyTextToHl7(inputPath, null, "Parkland");

        // DOB 01/15/1980 → 19800115
        Assert.Contains("19800115", result);
        // Specimen date 03/25/2024 → 20240325
        Assert.Contains("20240325", result);
    }

    #endregion

    #region GetPreviewCases

    [Fact]
    public void GetPreviewCases_ReturnsCaseSummaries()
    {
        var text = @"Parkland
PATIENT: SMITH JOHN   ACCT: 11111   DOB: 01/15/1980   AGE/SEX: 44/M   U: A11111
SPEC# SP24-001 COLL: 01/10/2024
Diagnosis text
";
        var inputPath = WriteFile("preview_cases.txt", text);

        var cases = _service.GetPreviewCases(inputPath, "Parkland");

        Assert.Single(cases);
        Assert.Equal("SMITH", cases[0]["NameLast"]);
        Assert.Equal("JOHN", cases[0]["NameFirst"]);
        Assert.False(string.IsNullOrEmpty((string)cases[0]["PathReportID"]),
            "PathReportID should be parsed from the SPEC line");
    }

    [Fact]
    public void GetPreviewCases_ThrowsForMissingFile()
    {
        Assert.Throws<FileNotFoundException>(() =>
            _service.GetPreviewCases("/nonexistent/file.txt", "Parkland"));
    }

    #endregion

    #region ParseCases and the preview

    private const string TwoParklandCases = @"Parkland Medical Center
PATIENT: SMITH,JOHN M   ACCT: 11111   DOB: 01/15/1980   AGE/SEX: 44/M   U: A11111
SPEC# SP24-001 COLL: 01/10/2024
Diagnosis text
Parkland Medical Center
PATIENT: DOE,JANE   ACCT: 22222   AGE/SEX: 34/F
Report layout changed: no specimen line
";

    [Fact]
    public void FacilityNames_ListsEveryParser()
    {
        Assert.Equal(new[] { "Parkland", "Portsmouth", "Frisbie", "SJH" }, _service.FacilityNames);
    }

    [Fact]
    public void ParseCases_ReturnsEveryParsedField()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);

        var preview = _service.ParseCases(inputPath, "Parkland");

        Assert.Equal("Parkland", preview.FacilityName);
        Assert.Equal("7120090", preview.FacilityNumber);
        Assert.Contains("PARKLAND MEDICAL CENTER", preview.Clia);
        Assert.Equal(2, preview.Cases.Count);

        var first = preview.Cases[0];
        Assert.Equal(1, first.CaseNumber);
        Assert.Equal("SMITH, JOHN M", first.PatientName);
        Assert.Equal("A11111", first.MedicalRecordNumber);
        Assert.Equal("01/15/1980", first.BirthDate);
        Assert.Equal("19800115", first.BirthDateHl7);
        Assert.Equal("M", first.Sex);
        Assert.Equal("SP24-001", first.PathReportID);
        Assert.Equal("01/10/2024", first.SpecimenDate);
        Assert.Equal("20240110", first.SpecimenDateHl7);
        Assert.Equal(4, first.TextLines.Count);
        Assert.Empty(first.MissingFields);
    }

    [Fact]
    public void ParseCases_ReportsFieldsTheParserDidNotFind()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);

        var second = _service.ParseCases(inputPath, "Parkland").Cases[1];

        Assert.Equal(
            new[] { "MRN", "DOB", "Path report ID", "Specimen date" },
            second.MissingFields);
        Assert.Equal("99999999", second.BirthDateHl7);
        Assert.Equal("99999999", second.SpecimenDateHl7);
    }

    [Fact]
    public void ParseCases_WrongFacility_FindsNoCases()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);

        Assert.Empty(_service.ParseCases(inputPath, "Portsmouth").Cases);
        Assert.Empty(_service.ParseCases(inputPath, "SJH").Cases);
    }

    [Fact]
    public void ParseCases_ThrowsForMissingFileAndUnknownFacility()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);

        Assert.Throws<FileNotFoundException>(() => _service.ParseCases("/nonexistent/file.txt", "Parkland"));
        Assert.Throws<ArgumentException>(() => _service.ParseCases(inputPath, "UnknownFacility"));
    }

    [Fact]
    public void WriteHl7_WritesTheSameSegmentsThePreviewShows()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);
        var outputPath = Path.Combine(_tempDir, "nested", "two_cases.hl7");
        var preview = _service.ParseCases(inputPath, "Parkland");

        _service.WriteHl7(preview, outputPath);

        var previewed = preview.Cases.SelectMany(c => _service.BuildHl7Segments(preview, c)).ToArray();
        Assert.Equal(previewed, File.ReadAllLines(outputPath));
        Assert.Equal(2, previewed.Count(l => l.StartsWith("MSH|^~\\&|E-Path Case=")));
        Assert.Contains("OBX|1|TX|||Parkland Medical Center", previewed);

        // The one-call conversion produces the identical file.
        var direct = _service.ConvertPathologyTextToHl7(inputPath, null, "Parkland");
        Assert.Equal(string.Join(Environment.NewLine, previewed), direct);
    }

    [Fact]
    public void ParseCases_SJH_DerivesBirthYearFromAge()
    {
        var text = @"NH24-00001 Patient: 12345 Smith, John Age: 65 Sex: M
DIAGNOSIS: Adenocarcinoma
Specimen received: 1/15/2024
";
        var inputPath = WriteFile("sjh_preview.txt", text);

        var c = Assert.Single(_service.ParseCases(inputPath, "SJH").Cases);

        var preview = _service.ParseCases(inputPath, "SJH");
        Assert.Equal("7120300", preview.FacilityNumber);
        Assert.Equal("NH24-00001", c.PathReportID);
        Assert.Equal("Smith, John", c.PatientName);
        Assert.Equal("19599999", c.BirthDateHl7);
        Assert.Equal("20240115", c.SpecimenDateHl7);
        Assert.Empty(c.MissingFields);
    }

    #endregion

    #region Editing parsed cases

    [Fact]
    public void ApplyEdit_FillsAMissingFieldAndCarriesItIntoTheHl7()
    {
        var inputPath = WriteFile("young.txt", @"Frisbie Memorial Hospital
PATIENT: DOE,JANE   ACCT: 22222   DOB: 08/02/2023   AGE/SEX:3Y 01M/F   U: B22222
SPEC# SP26-100 COLL: 09/01/2026
Diagnosis text
");
        var preview = _service.ParseCases(inputPath, "Frisbie");
        var c = Assert.Single(preview.Cases);
        Assert.Equal(new[] { "Sex" }, c.MissingFields);

        _service.ApplyEdit(c, PathologyTextField.Sex, " f ");

        Assert.Equal("F", c.Sex);
        Assert.Empty(c.MissingFields);
        Assert.Equal(new[] { PathologyTextField.Sex }, c.EditedFields);
        Assert.Equal("", c.GetParsedValue(PathologyTextField.Sex));
        Assert.Contains("||20230802|F|||", _service.BuildHl7Segments(preview, c)[1]);

        var outputPath = Path.Combine(_tempDir, "young.hl7");
        _service.WriteHl7(preview, outputPath);
        Assert.Contains("||20230802|F|||", File.ReadAllLines(outputPath)[1]);
    }

    [Fact]
    public void ApplyEdit_DatesAreConvertedForTheHl7()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);
        var c = _service.ParseCases(inputPath, "Parkland").Cases[1];

        _service.ApplyEdit(c, PathologyTextField.BirthDate, "03/20/1990");
        _service.ApplyEdit(c, PathologyTextField.SpecimenDate, "20260115");

        Assert.Equal("19900320", c.BirthDateHl7);
        Assert.Equal("20260115", c.SpecimenDateHl7);

        _service.ApplyEdit(c, PathologyTextField.BirthDate, "");
        Assert.Equal("99999999", c.BirthDateHl7);
        Assert.False(c.IsEdited(PathologyTextField.BirthDate));
    }

    [Theory]
    [InlineData("ROE, MARY ANN LEE", "ROE", "MARY", "ANN LEE")]
    [InlineData("ROE,MARY", "ROE", "MARY", "")]
    [InlineData("ROE MARY ANN", "ROE", "MARY", "ANN")]
    [InlineData("ROE", "ROE", "", "")]
    [InlineData("", "", "", "")]
    public void ApplyEdit_SplitsAPatientName(string entered, string last, string first, string middle)
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);
        var c = _service.ParseCases(inputPath, "Parkland").Cases[0];

        _service.ApplyEdit(c, PathologyTextField.PatientName, entered);

        Assert.Equal((last, first, middle), (c.NameLast, c.NameFirst, c.NameMiddle));
        Assert.Equal("SMITH, JOHN M", c.GetParsedValue(PathologyTextField.PatientName));
    }

    [Fact]
    public void ApplyEdit_BackToTheParsedValueIsNotAnEdit()
    {
        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);
        var c = _service.ParseCases(inputPath, "Parkland").Cases[0];

        _service.ApplyEdit(c, PathologyTextField.MedicalRecordNumber, "Z99999");
        Assert.True(c.IsEdited(PathologyTextField.MedicalRecordNumber));

        _service.ApplyEdit(c, PathologyTextField.MedicalRecordNumber, "A11111");
        Assert.Empty(c.EditedFields);
    }

    [Theory]
    [InlineData(PathologyTextField.Sex, "FM")]
    [InlineData(PathologyTextField.Sex, "1")]
    [InlineData(PathologyTextField.BirthDate, "1990-03-20")]
    [InlineData(PathologyTextField.BirthDate, "13/45/1990")]
    [InlineData(PathologyTextField.SpecimenDate, "3/2/2026")]
    [InlineData(PathologyTextField.MedicalRecordNumber, "A1|B2")]
    [InlineData(PathologyTextField.PatientName, "ROE^MARY")]
    public void ValidateEdit_RejectsValuesThatWouldBreakTheOutput(PathologyTextField field, string value)
    {
        Assert.NotNull(_service.ValidateEdit(field, value));

        var inputPath = WriteFile("two_cases.txt", TwoParklandCases);
        var c = _service.ParseCases(inputPath, "Parkland").Cases[0];
        Assert.Throws<ArgumentException>(() => _service.ApplyEdit(c, field, value));
        Assert.Empty(c.EditedFields);
    }

    [Theory]
    [InlineData(PathologyTextField.Sex, "f")]
    [InlineData(PathologyTextField.BirthDate, "03/20/90")]
    [InlineData(PathologyTextField.BirthDate, "19599999")]
    [InlineData(PathologyTextField.PathReportID, "SP26-04011")]
    [InlineData(PathologyTextField.MedicalRecordNumber, "")]
    public void ValidateEdit_AcceptsUsableValues(PathologyTextField field, string value)
    {
        Assert.Null(_service.ValidateEdit(field, value));
    }

    #endregion

    #region DetectFacility

    [Theory]
    [InlineData(@"C:\reports\Parkland_2026-11.txt", "Parkland")]
    [InlineData("portsmouth nov 2026.txt", "Portsmouth")]
    [InlineData("2026-11-FRISBIE.txt", "Frisbie")]
    [InlineData("sjh_tissue_committee.txt", "SJH")]
    [InlineData("St. Joseph 2026-11.txt", "SJH")]
    [InlineData("7120090_2026-11.txt", "Parkland")]
    [InlineData("6120090_2026-11.txt", "Parkland")]
    [InlineData("epath-120360-nov.txt", "Portsmouth")]
    [InlineData("6120380.txt", "Frisbie")]
    [InlineData("level_1_6120300.txt", "SJH")]
    [InlineData("7120300_2026-11.txt", "SJH")]
    public void DetectFacility_ReadsNameOrNumberFromFileName(string path, string expected)
    {
        Assert.Equal(expected, _service.DetectFacility(path));
    }

    [Theory]
    [InlineData("level_1_2026-11.txt")]            // nothing to go on
    [InlineData("parkland_vs_frisbie.txt")]        // two facilities
    [InlineData("parkland_6120360.txt")]           // name and number disagree
    [InlineData("20261203609.txt")]                // a longer number that only contains one
    [InlineData("")]
    public void DetectFacility_ReturnsNullWhenUnclear(string path)
    {
        Assert.Null(_service.DetectFacility(path));
    }

    [Fact]
    public void DetectFacility_IgnoresFolderNames()
    {
        Assert.Null(_service.DetectFacility(Path.Combine("Parkland", "level_1.txt")));
    }

    #endregion

    #region SuggestOutputFileName

    [Theory]
    [InlineData("2025_6120090_Parkland_11.txt", "Parkland", "2025_Parkland_7120090_11.hl7")]
    [InlineData("Parkland_2025_01.txt", "Parkland", "2025_Parkland_7120090_01.hl7")]
    [InlineData("Parkland_2026-11.txt", "Parkland", "2026_Parkland_7120090_11.hl7")]
    [InlineData("7120360_202504.txt", "Portsmouth", "2025_Portsmouth_7120360_04.hl7")]
    [InlineData("portsmouth nov 2026.txt", "Portsmouth", "2026_Portsmouth_7120360_11.hl7")]
    [InlineData("level_1_2026-03_frisbie.txt", "Frisbie", "2026_Frisbie_7120380_03.hl7")]
    [InlineData("120300_2025_4.txt", "SJH", "2025_SJH_7120300_04.hl7")]
    public void SuggestOutputFileName_UsesYearAndMonthFromTheFileName(string fileName, string facility, string expected)
    {
        var preview = new PathologyTextPreview
        {
            InputPath = Path.Combine(_tempDir, fileName),
            FacilityName = facility,
            FacilityNumber = _service.ParseCases(WriteFile("empty.txt", ""), facility).FacilityNumber
        };

        Assert.Equal(expected, _service.SuggestOutputFileName(preview));
    }

    [Theory]
    [InlineData("parkland.txt")]                 // no year or month
    [InlineData("parkland_2025.txt")]            // no month
    [InlineData("parkland_2025_01_05.txt")]      // two possible months
    [InlineData("parkland_2024_2025_03.txt")]    // two years
    public void SuggestOutputFileName_FallsBackToTheCommonestSpecimenMonth(string fileName)
    {
        var preview = new PathologyTextPreview
        {
            InputPath = Path.Combine(_tempDir, fileName),
            FacilityName = "Parkland",
            FacilityNumber = "7120090",
            Cases = new[]
            {
                new PathologyTextCase { SpecimenDateHl7 = "20250630" },
                new PathologyTextCase { SpecimenDateHl7 = "20250702" },
                new PathologyTextCase { SpecimenDateHl7 = "20250715" },
                new PathologyTextCase { SpecimenDateHl7 = "99999999" },
                new PathologyTextCase { SpecimenDateHl7 = "" }
            }
        };

        Assert.Equal("2025_Parkland_7120090_07.hl7", _service.SuggestOutputFileName(preview));
    }

    [Fact]
    public void SuggestOutputFileName_KeepsTheInputNameWhenNoMonthIsKnown()
    {
        var preview = new PathologyTextPreview
        {
            InputPath = Path.Combine(_tempDir, "level_one.txt"),
            FacilityName = "Parkland",
            FacilityNumber = "7120090"
        };

        Assert.Equal("level_one_7120090.hl7", _service.SuggestOutputFileName(preview));
    }

    #endregion

    #region Folders

    private string MakeFolder(params string[] names)
    {
        var folder = Path.Combine(_tempDir, "Parkland", "2025");
        Directory.CreateDirectory(folder);
        foreach (var name in names)
            File.WriteAllText(Path.Combine(folder, name), TwoParklandCases);
        return folder;
    }

    [Fact]
    public void DetectFolderFacility_ReadsTheFileNames()
    {
        var folder = Path.Combine(_tempDir, "inbox");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "2025_6120380_01.txt"), "");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "");

        Assert.Equal("Frisbie", _service.DetectFolderFacility(folder));
    }

    [Fact]
    public void DetectFolderFacility_FallsBackToTheFolderNames()
    {
        Assert.Equal("Parkland", _service.DetectFolderFacility(MakeFolder("01.txt", "02.txt")));
    }

    [Fact]
    public void DetectFolderFacility_ReturnsNullWhenFilesNameTwoFacilities()
    {
        Assert.Null(_service.DetectFolderFacility(MakeFolder("parkland_01.txt", "frisbie_01.txt")));
    }

    [Fact]
    public void PlanFolder_GivesEachReportItsOwnOutput()
    {
        var folder = MakeFolder("Parkland_2025_02.txt", "Parkland_2025_01.txt");
        File.WriteAllText(Path.Combine(folder, "readme.md"), "not a report");

        var plan = _service.PlanFolder(folder, "Parkland");

        Assert.Equal(
            new[] { "2025_Parkland_7120090_01.hl7", "2025_Parkland_7120090_02.hl7" },
            plan.ToConvert.Select(f => Path.GetFileName(f.OutputPath)));
        Assert.All(plan.ToConvert, f => Assert.Equal(folder, Path.GetDirectoryName(f.OutputPath)));
        Assert.All(plan.ToConvert, f => Assert.Equal(2, f.Preview.Cases.Count));
        Assert.Empty(plan.AlreadyConverted);
        Assert.Empty(plan.NoCases);
    }

    [Theory]
    [InlineData("2025_Parkland_7120090_01.hl7")]   // current naming
    [InlineData("Parkland_2025_01_7120090.hl7")]   // earlier naming
    [InlineData("Parkland_2025_01.hl7")]           // same name as the report
    public void PlanFolder_LeavesOutReportsThatAlreadyHaveAnHl7(string existing)
    {
        var folder = MakeFolder("Parkland_2025_01.txt", "Parkland_2025_02.txt");
        File.WriteAllText(Path.Combine(folder, existing), "");

        var plan = _service.PlanFolder(folder, "Parkland");

        var converted = Assert.Single(plan.AlreadyConverted);
        Assert.Equal("Parkland_2025_01.txt", Path.GetFileName(converted.Preview.InputPath));
        Assert.Equal(existing, Path.GetFileName(converted.OutputPath));
        var pending = Assert.Single(plan.ToConvert);
        Assert.Equal("2025_Parkland_7120090_02.hl7", Path.GetFileName(pending.OutputPath));
    }

    [Fact]
    public void PlanFolder_ListsFilesWithNoCases()
    {
        var folder = MakeFolder("Parkland_2025_01.txt");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "nothing to parse here");

        var plan = _service.PlanFolder(folder, "Parkland");

        Assert.Single(plan.ToConvert);
        Assert.Equal("notes.txt", Path.GetFileName(Assert.Single(plan.NoCases)));
    }

    [Fact]
    public void PlanFolder_ListsMonthsWithNoReport()
    {
        var months = new[] { 1, 2, 4, 5, 6, 8, 9, 10, 11, 12 };
        var folder = MakeFolder(months.Select(m => $"Parkland_2025_{m:D2}.txt").ToArray());
        // Counts as covered whether or not it has been converted yet.
        File.WriteAllText(Path.Combine(folder, "2025_Parkland_7120090_01.hl7"), "");

        var plan = _service.PlanFolder(folder, "Parkland");

        Assert.Equal(new[] { 3, 7 }, plan.MissingMonths);
    }

    [Fact]
    public void PlanFolder_ListsNoMissingMonthsWhenReportsSpanTwoYears()
    {
        var folder = MakeFolder("Parkland_2024_12.txt", "Parkland_2025_01.txt");

        Assert.Empty(_service.PlanFolder(folder, "Parkland").MissingMonths);
    }

    [Fact]
    public void PlanFolder_ExpectsNoMonthsOfAFutureYear()
    {
        var folder = MakeFolder($"Parkland_{DateTime.Today.Year + 1}_01.txt");

        Assert.Empty(_service.PlanFolder(folder, "Parkland").MissingMonths);
    }

    [Fact]
    public void SuggestCombinedFileName_ShowsTheMonthsCoveredAsRanges()
    {
        var months = new[] { 1, 2, 3, 4, 5, 6, 8, 9, 10, 11 };
        var folder = MakeFolder(months.Select(m => $"Parkland_2025_{m:D2}.txt").ToArray());

        var plan = _service.PlanFolder(folder, "Parkland");

        Assert.Equal("2025_Parkland_7120090_01-06,08-11.hl7", _service.SuggestCombinedFileName(plan));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, "01-12")]
    [InlineData(new[] { 3 }, "03")]
    [InlineData(new[] { 1, 3, 5, 6 }, "01,03,05-06")]
    public void SuggestCombinedFileName_FormatsRanges(int[] months, string expected)
    {
        var folder = MakeFolder(months.Select(m => $"Parkland_2025_{m:D2}.txt").ToArray());

        var name = _service.SuggestCombinedFileName(_service.PlanFolder(folder, "Parkland"));

        Assert.Equal($"2025_Parkland_7120090_{expected}.hl7", name);
    }

    [Fact]
    public void SuggestCombinedFileName_HasNoMonthsWhenReportsSpanTwoYears()
    {
        var folder = MakeFolder("Parkland_2024_12.txt", "Parkland_2025_01.txt");

        var name = _service.SuggestCombinedFileName(_service.PlanFolder(folder, "Parkland"));

        Assert.Equal("Parkland_7120090_combined.hl7", name);
    }

    [Fact]
    public void WriteCombinedHl7_IsTheSeparateFilesOneAfterAnother()
    {
        var folder = MakeFolder("Parkland_2025_01.txt", "Parkland_2025_02.txt");
        var plan = _service.PlanFolder(folder, "Parkland");
        var combined = Path.Combine(_tempDir, "combined.hl7");

        _service.WriteCombinedHl7(plan.ToConvert.Select(f => f.Preview), combined);

        var separate = new List<string>();
        foreach (var file in plan.ToConvert)
        {
            _service.WriteHl7(file.Preview, file.OutputPath);
            separate.AddRange(File.ReadAllLines(file.OutputPath));
        }
        Assert.Equal(separate, File.ReadAllLines(combined));
        Assert.Equal(4, separate.Count(l => l.StartsWith("MSH|")));
    }

    [Fact]
    public void PlanFolder_LeavesOutMonthsInsideACombinedFile()
    {
        var folder = MakeFolder("Parkland_2025_01.txt", "Parkland_2025_05.txt", "Parkland_2025_07.txt", "Parkland_2025_09.txt");
        File.WriteAllText(Path.Combine(folder, "2025_Parkland_7120090_01-06,09.hl7"), "");
        // Another facility's and another year's files do not count.
        File.WriteAllText(Path.Combine(folder, "2025_Frisbie_7120380_01-12.hl7"), "");
        File.WriteAllText(Path.Combine(folder, "2024_Parkland_7120090_01-12.hl7"), "");

        var plan = _service.PlanFolder(folder, "Parkland");

        Assert.Equal(
            new[] { "Parkland_2025_01.txt", "Parkland_2025_05.txt", "Parkland_2025_09.txt" },
            plan.AlreadyConverted.Select(f => Path.GetFileName(f.Preview.InputPath)));
        Assert.Equal("Parkland_2025_07.txt", Path.GetFileName(Assert.Single(plan.ToConvert).Preview.InputPath));
    }

    [Fact]
    public void PlanFolder_KeepsInputNamesWhenTwoReportsShareAMonth()
    {
        var folder = MakeFolder("Parkland_2025_01.txt", "Parkland_2025_01_part2.txt");

        var plan = _service.PlanFolder(folder, "Parkland");

        Assert.Equal(
            new[] { "Parkland_2025_01_7120090.hl7", "Parkland_2025_01_part2_7120090.hl7" },
            plan.ToConvert.Select(f => Path.GetFileName(f.OutputPath)));
    }

    #endregion

    #region ConvertPathologyTextToHl7 — SJH facility

    [Fact]
    public void ConvertPathologyTextToHl7_ParsesSJHFormat()
    {
        var text = @"NH24-00001 Patient: 12345 Smith, John Age: 65 Sex: M
DIAGNOSIS: Adenocarcinoma
Specimen received: 1/15/2024
Additional findings noted
";
        var inputPath = WriteFile("sjh.txt", text);
        var outputPath = Path.Combine(_tempDir, "sjh.hl7");

        var result = _service.ConvertPathologyTextToHl7(inputPath, outputPath, "SJH");

        Assert.Contains("MSH|", result);
        Assert.Contains("PID|", result);
        Assert.Contains("Smith", result);
        Assert.Contains("John", result);
    }

    #endregion

    #region ConvertPathologyTextToHl7 — Facility-specific CLIA

    [Fact]
    public void ConvertPathologyTextToHl7_UsesCorrectFacilityCLIA()
    {
        var text = @"Portsmouth
PATIENT: DOE JANE   ACCT: 99999   DOB: 03/20/1990   AGE/SEX: 34/F   U: B99999
SPEC# SP24-100 COLL: 05/01/2024
Some diagnosis
";
        var inputPath = WriteFile("portsmouth.txt", text);

        var result = _service.ConvertPathologyTextToHl7(inputPath, null, "Portsmouth");
        Assert.Contains("PORTSMOUTH REGIONAL HOSPITAL", result);
        Assert.Contains("30D1064878", result);
    }

    #endregion

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }
}
