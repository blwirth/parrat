using Parrat.Core.Models;

namespace Parrat.Core.Interfaces;

public interface ISpecimenSplitService
{
    /// <summary>What the split makes of each message, without writing anything.</summary>
    SpecimenSplitPlan Plan(IReadOnlyList<Hl7Message> messages);

    /// <summary>The split file's text: every output message, in order.</summary>
    string BuildText(SpecimenSplitPlan plan);

    /// <summary>Writes the split file.</summary>
    void Write(SpecimenSplitPlan plan, string outputPath);

    /// <summary>Beside the source, named ..._by_specimen with the source's extension.</summary>
    string DefaultOutputPath(string sourcePath);
}
