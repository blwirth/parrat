using Parrat.Core.Helpers;
using Parrat.Tests.Helpers;
using System.Text;
using Parrat.Core.Models;
using Parrat.Core.Services;
using Xunit;

namespace Parrat.Tests.Services;

public class Hl7FileServiceTests : IDisposable
{
    private readonly string _tempDir;

    public Hl7FileServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"parrat_hl7file_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void LoadHl7File_ParsesMessagesFromFile()
    {
        var content = "MSH|^~\\&|App|Fac|||20240101||ORU^R01|M1|P|2.5\rPID|1||123||Smith^John||19800101|M\rOBR|1|ORD1||PROC1\rOBX|1|TX|CODE^Desc||Some text\r\rMSH|^~\\&|App|Fac|||20240102||ORU^R01|M2|P|2.5\rPID|1||456||Jones^Jane||19900215|F\rOBR|1|ORD2||PROC2\r";
        var filePath = Path.Combine(_tempDir, "test.hl7");
        File.WriteAllText(filePath, content, Encoding.ASCII);

        var parser = new Hl7Parser();
        var service = new Hl7FileService(parser);
        var messages = service.LoadHl7File(filePath);

        Assert.Equal(2, messages.Count);
        Assert.Equal("Smith", messages[0].PatientLastName);
        Assert.Equal("Jones", messages[1].PatientLastName);
    }

    [Fact]
    public void LoadHl7File_ReturnsEmptyForEmptyFile()
    {
        var filePath = Path.Combine(_tempDir, "empty.hl7");
        File.WriteAllText(filePath, "", Encoding.ASCII);

        var parser = new Hl7Parser();
        var service = new Hl7FileService(parser);
        var messages = service.LoadHl7File(filePath);

        Assert.Empty(messages);
    }

    [Fact]
    public void SaveHl7File_WritesMessagesToFile()
    {
        var messages = new List<Hl7Message>
        {
            new() { RawContent = "MSH|^~\\&|A\rPID|1||001" },
            new() { RawContent = "MSH|^~\\&|B\rPID|1||002" },
        };

        var filePath = Path.Combine(_tempDir, "output.hl7");
        var parser = new Hl7Parser();
        var service = new Hl7FileService(parser);
        service.SaveHl7File(filePath, messages);

        var content = File.ReadAllText(filePath, Encoding.ASCII);
        Assert.Contains("MSH|^~\\&|A", content);
        Assert.Contains("MSH|^~\\&|B", content);
    }

    [Fact]
    public void LoadAndSave_Roundtrip_PreservesContent()
    {
        var original = "MSH|^~\\&|App|Fac|||20240101||ORU^R01|M1|P|2.5\rPID|1||123||Smith^John||19800101|M\rOBR|1|ORD1||PROC1\r";
        var filePath = Path.Combine(_tempDir, "roundtrip.hl7");
        File.WriteAllText(filePath, original, Encoding.ASCII);

        var parser = new Hl7Parser();
        var service = new Hl7FileService(parser);

        var messages = service.LoadHl7File(filePath);
        var savePath = Path.Combine(_tempDir, "roundtrip_out.hl7");
        service.SaveHl7File(savePath, messages);

        var reloaded = service.LoadHl7File(savePath);
        Assert.Single(reloaded);
        Assert.Equal("Smith", reloaded[0].PatientLastName);
    }

    // Two messages shaped like a facility file that would not load: each has a
    // second OBR group (OBR|3) after its first four OBX lines.
    private static string TwoMessagesWithSecondObrGroup()
    {
        var lines = new List<string>();
        foreach (var (id, last) in new[] { ("M1", "Smith"), ("M2", "Jones") })
        {
            lines.Add($"MSH|^~\\&|LAB|FAC|REG|STATE|20251201120000||ORU^R01|{id}|P|2.5.1");
            lines.Add($"PID|1||{id}MRN^^^FAC^MR||{last}^Pat||19600101|F");
            lines.Add("OBR|1||ACC1||88305^Surgical Pathology");
            for (int i = 1; i <= 4; i++) lines.Add($"OBX|{i}|TX|22637-3^Final Diagnosis^LN|1|Diagnosis line {i}||||||F");
            lines.Add("OBR|3||ACC1B||88305^Surgical Pathology");
            for (int i = 1; i <= 4; i++) lines.Add($"OBX|{i}|TX|22636-5^Clinical History^LN|1|History line {i}||||||F");
        }
        return string.Join("\r\n", lines) + "\r\n";
    }

    public static TheoryData<string> EncodingsWithByteOrderMark => new()
    {
        "utf-16LE",
        "utf-16BE",
        "utf-8",
        "utf-32LE"
    };

    [Theory]
    [MemberData(nameof(EncodingsWithByteOrderMark))]
    public void LoadHl7File_FileWithByteOrderMark_LoadsEveryMessage(string encodingName)
    {
        var encoding = encodingName == "utf-8" ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) : Encoding.GetEncoding(encodingName);
        var filePath = Path.Combine(_tempDir, $"bom-{encodingName}.hl7");
        File.WriteAllBytes(filePath, encoding.GetPreamble().Concat(encoding.GetBytes(TwoMessagesWithSecondObrGroup())).ToArray());

        var messages = new Hl7FileService(new Hl7Parser()).LoadHl7File(filePath);

        Assert.Equal(2, messages.Count);
        Assert.Equal("Smith", messages[0].PatientLastName);
        Assert.Equal("Jones", messages[1].PatientLastName);
        Assert.All(messages, m => Assert.Equal(2, m.Segments["OBR"].Count));
        Assert.All(messages, m => Assert.Equal(8, m.Segments["OBX"].Count));
    }

    [Fact]
    public void LoadHl7File_WithoutByteOrderMark_StillReadsAsAscii()
    {
        var filePath = Path.Combine(_tempDir, "plain.hl7");
        File.WriteAllBytes(filePath, Encoding.ASCII.GetBytes(TwoMessagesWithSecondObrGroup()));

        var messages = new Hl7FileService(new Hl7Parser()).LoadHl7File(filePath);

        Assert.Equal(2, messages.Count);
    }

    [Fact]
    public void LoadHl7File_MessagesRunningOnFromThePreviousSegment_LoadsEach()
    {
        var filePath = Path.Combine(_tempDir, "run-on.hl7");
        File.WriteAllText(filePath, Hl7RunOnSample.Build(4), Encoding.ASCII);

        var messages = new Hl7FileService(new Hl7Parser()).LoadHl7File(filePath);

        Assert.Equal(4, messages.Count);
        Assert.Equal("Last4", messages[3].PatientLastName);
    }

    [Fact]
    public void SaveHl7File_EveryMessageStartsALineAndTheFileEndsWithALineBreak()
    {
        var service = new Hl7FileService(new Hl7Parser());
        var source = Path.Combine(_tempDir, "source.hl7");
        File.WriteAllText(source, Hl7RunOnSample.Build(3), Encoding.ASCII);
        var savePath = Path.Combine(_tempDir, "saved.hl7");

        service.SaveHl7File(savePath, service.LoadHl7File(source));

        AssertEveryMessageStartsALine(File.ReadAllText(savePath), 3);
    }

    [Fact]
    public void SaveHl7File_TwoSavedFilesJoinedByteForByte_DoNotRunOn()
    {
        var service = new Hl7FileService(new Hl7Parser());
        var source = Path.Combine(_tempDir, "source2.hl7");
        File.WriteAllText(source, Hl7RunOnSample.Build(2), Encoding.ASCII);
        var messages = service.LoadHl7File(source);
        var first = Path.Combine(_tempDir, "first.hl7");
        var second = Path.Combine(_tempDir, "second.hl7");
        service.SaveHl7File(first, messages);
        service.SaveHl7File(second, messages);

        // What a script doing "copy /b first.hl7+second.hl7" produces.
        var joined = File.ReadAllText(first) + File.ReadAllText(second);

        AssertEveryMessageStartsALine(joined, 4);
    }

    private static void AssertEveryMessageStartsALine(string content, int expectedMessages)
    {
        var lines = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
        Assert.Equal(expectedMessages, lines.Count(l => l.StartsWith("MSH|", StringComparison.Ordinal)));
        Assert.Equal(0, lines.Sum(Hl7HeaderSplitter.CountRunOnHeaders));
        Assert.True(content.EndsWith("\n"), "the file should end with a line break");
    }
}
