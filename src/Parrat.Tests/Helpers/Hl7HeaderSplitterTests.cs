using Parrat.Core.Helpers;
using Xunit;

namespace Parrat.Tests.Helpers;

public class Hl7HeaderSplitterTests
{
    private const string Header = "MSH|^~\\&|LAB|FAC|||20251201||ORU^R01|M2|P|2.5.1";

    [Fact]
    public void SplitLine_HeaderAfterLastSegment_SplitsBeforeIt()
    {
        var pieces = Hl7HeaderSplitter.SplitLine("OBX|1|TX|X^Y^LN|1|Text||||||F|||20251201^ABC" + Header);

        Assert.Equal(new[] { "OBX|1|TX|X^Y^LN|1|Text||||||F|||20251201^ABC", Header }, pieces);
    }

    [Theory]
    [InlineData(Header)]
    [InlineData("   " + Header)]
    public void SplitLine_LineThatStartsWithHeader_IsNotSplit(string line)
    {
        Assert.Equal(new[] { line }, Hl7HeaderSplitter.SplitLine(line));
    }

    [Fact]
    public void SplitLine_SeveralHeadersOnOneLine_SplitsBeforeEach()
    {
        var pieces = Hl7HeaderSplitter.SplitLine("OBX|1|TX|||A" + Header + "PID|1||2" + Header);

        Assert.Equal(new[] { "OBX|1|TX|||A", Header + "PID|1||2", Header }, pieces);
    }

    [Theory]
    [InlineData("OBX|1|TX|||Seen at MSH|Main campus|")]
    [InlineData("OBX|1|TX|||CODEMSH|ABCD|")]
    [InlineData("OBX|1|TX|||Ends with MSH|")]
    [InlineData("OBX|1|TX|||MSH|^~|")]
    public void SplitLine_TextContainingMshButNoHeader_IsNotSplit(string line)
    {
        Assert.Equal(new[] { line }, Hl7HeaderSplitter.SplitLine(line));
    }

    [Fact]
    public void SplitLine_HeaderWithTruncationCharacter_IsSplit()
    {
        var pieces = Hl7HeaderSplitter.SplitLine("OBX|1|TX|||A" + "MSH|^~\\&#|LAB|FAC");

        Assert.Equal(new[] { "OBX|1|TX|||A", "MSH|^~\\&#|LAB|FAC" }, pieces);
    }

    [Fact]
    public void SplitLine_ByteOrderMarkBeforeHeader_IsDropped()
    {
        Assert.Equal(new[] { Header }, Hl7HeaderSplitter.SplitLine("﻿" + Header));
    }

    [Fact]
    public void SplitLines_LeavesOrdinaryLinesAlone()
    {
        var lines = new[] { Header, "PID|1||1", "OBX|1|TX|||A" + Header, "PID|1||2" };

        Assert.Equal(
            new[] { Header, "PID|1||1", "OBX|1|TX|||A", Header, "PID|1||2" },
            Hl7HeaderSplitter.SplitLines(lines));
    }

    [Fact]
    public void CountMessages_CountsHeadersWhereverTheySit()
    {
        Assert.Equal(5, Hl7HeaderSplitter.CountMessages(Hl7RunOnSample.Build(5)));
    }

    [Fact]
    public void CountRunOnHeaders_CountsOnlyHeadersThatDoNotStartTheLine()
    {
        Assert.Equal(0, Hl7HeaderSplitter.CountRunOnHeaders(Header));
        Assert.Equal(2, Hl7HeaderSplitter.CountRunOnHeaders(Header + "PID|1" + Header + "PID|2" + Header));
    }
}
