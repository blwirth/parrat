namespace Parrat.Core.Models;

/// <summary>What Split Specimens does with one message.</summary>
public enum SpecimenSplitOutcome
{
    /// <summary>Several specimens, each written as its own message.</summary>
    Split,

    /// <summary>One specimen (or none): copied unchanged.</summary>
    Single,

    /// <summary>Several specimens, but one has no site or no diagnosis: copied unchanged.</summary>
    KeptWhole
}

/// <summary>
/// A segment of the source message and where it goes: <see cref="Shared"/> for
/// every specimen's message, otherwise specimen <see cref="Specimen"/>'s
/// (counted from 1). A single-specimen message's segments are all specimen 1's,
/// or 0 when the message has no OBR.
/// </summary>
public sealed record SpecimenSplitSourceLine(string Text, int Specimen)
{
    public const int Shared = 0;
}

/// <summary>
/// A segment of an output message. <see cref="ChangedField"/> is the index
/// (by '|') of the field that was rewritten, or -1 when the segment is the
/// source's own.
/// </summary>
public sealed record SpecimenSplitOutputLine(string Text, bool Shared, int ChangedField = -1);

/// <summary>A message the split writes: one specimen's, or a source message copied unchanged.</summary>
public sealed record SpecimenSplitOutput(
    int Number,
    int Specimen,
    string ControlId,
    string Site,
    IReadOnlyList<SpecimenSplitOutputLine> Lines);

/// <summary>A message of the loaded file and what the split makes of it.</summary>
public sealed record SpecimenSplitMessage(
    int Number,
    string ControlId,
    string Patient,
    int Specimens,
    SpecimenSplitOutcome Outcome,
    IReadOnlyList<SpecimenSplitSourceLine> Source,
    IReadOnlyList<SpecimenSplitOutput> Outputs)
{
    /// <summary>Each specimen's site (its SITE: line, else its 22633-2 text), in order; blank where it has none.</summary>
    public IReadOnlyList<string> Sites { get; init; } = Array.Empty<string>();

    /// <summary>For a message kept whole: the specimen that stopped the split.</summary>
    public int ProblemSpecimen { get; init; }

    /// <summary>For a message kept whole: why, such as "no site".</summary>
    public string Problem { get; init; } = "";
}

/// <summary>Every message of a file and what the split makes of it.</summary>
public sealed record SpecimenSplitPlan(IReadOnlyList<SpecimenSplitMessage> Messages)
{
    public int SplitCount => Messages.Count(m => m.Outcome == SpecimenSplitOutcome.Split);
    public int SingleCount => Messages.Count(m => m.Outcome == SpecimenSplitOutcome.Single);
    public int KeptWholeCount => Messages.Count(m => m.Outcome == SpecimenSplitOutcome.KeptWhole);
    public int OutputCount => Messages.Sum(m => m.Outputs.Count);

    /// <summary>The specimen messages the split reports become.</summary>
    public int SpecimenMessageCount => Messages.Where(m => m.Outcome == SpecimenSplitOutcome.Split).Sum(m => m.Outputs.Count);
}
