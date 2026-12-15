using System.Diagnostics;
using System.Xml;
using Parrat.Core.Models;

namespace Parrat.Core.Interfaces;

public interface INoahService
{
    string GetNoahConfigPath();
    string GetNoahModelsPath();
    CachedNoahModels GetCachedModels();
    void SaveCachedModels(List<NoahModel> models);
    NoahConfig GetConfig();
    void SaveConfig(NoahConfig config);
    Process StartServer(NoahConfig config);
    void StopServer(Process? process);
    bool ProbeServer(string? apiServerUrl);
    (Process? process, bool wasAlreadyRunning) EnsureServerRunning(NoahConfig config);
    List<NoahModel> GetModels(NoahConfig config, ref Process? serverProcess);
    NoahWorkingFolders CreateWorkingFolders(string outputFormat, string workingRoot);
    NoahResult InvokeReportabilityApi(string hl7Message, NoahConfig config, string modelId,
        string? messageId = null, Process? serverProcess = null);
    string CreateMinimalHl7Message(string customText, string? patientId = null, string? accessionNumber = null);

    /// <summary>
    /// Joins the text of one NAACCR XML tumor's own text fields into a payload for
    /// <see cref="CreateMinimalHl7Message"/>. Fields are taken in the order of
    /// <paramref name="textFieldIds"/>, blank ones are skipped, and each field starts
    /// on a new line. Empty when none of the fields has text.
    /// </summary>
    string BuildTumorTextPayload(XmlNode tumor, IEnumerable<string> textFieldIds);
}
