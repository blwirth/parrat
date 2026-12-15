using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Parrat.Core.Helpers;
using Parrat.Core.Interfaces;
using Parrat.Core.Models;

namespace Parrat.Core.Services;

public class NoahService : INoahService
{
    private readonly IParratLogger _logger;
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    public NoahService() : this(NullParratLogger.Instance) { }

    public NoahService(IParratLogger logger)
    {
        _logger = logger;
    }

    public string GetNoahConfigPath()
    {
        return PathHelper.GetConfigPath("noah-config.json");
    }

    public string GetNoahModelsPath()
    {
        return PathHelper.GetConfigPath("models.json");
    }

    public CachedNoahModels GetCachedModels()
    {
        string modelsPath = GetNoahModelsPath();

        if (!File.Exists(modelsPath))
            return new CachedNoahModels();

        try
        {
            string raw = File.ReadAllText(modelsPath);
            if (string.IsNullOrWhiteSpace(raw))
                return new CachedNoahModels();

            var cache = JsonSerializer.Deserialize<CachedNoahModels>(raw, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            return cache ?? new CachedNoahModels();
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to read cached NOAH models", "NOAH_CACHE_LOAD", ex);
            return new CachedNoahModels();
        }
    }

    public void SaveCachedModels(List<NoahModel> models)
    {
        string modelsPath = GetNoahModelsPath();
        var cache = new CachedNoahModels
        {
            LastUpdated = DateTime.Now.ToString("o"),
            Models = models
        };

        string json = JsonSerializer.Serialize(cache, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        PathHelper.EnsureDirectoryExists(Path.GetDirectoryName(modelsPath)!);
        File.WriteAllText(modelsPath, json, Encoding.UTF8);
    }

    public NoahConfig GetConfig()
    {
        string configPath = GetNoahConfigPath();
        if (File.Exists(configPath))
        {
            try
            {
                string raw = File.ReadAllText(configPath);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var config = JsonSerializer.Deserialize<NoahConfig>(raw, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    });
                    if (config != null) return config;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to read NOAH config, falling back to defaults", "NOAH_CONFIG_LOAD", ex);
            }
        }

        return new NoahConfig();
    }

    public void SaveConfig(NoahConfig config)
    {
        string configPath = GetNoahConfigPath();
        string json = JsonSerializer.Serialize(config, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        PathHelper.EnsureDirectoryExists(Path.GetDirectoryName(configPath)!);
        File.WriteAllText(configPath, json, Encoding.UTF8);
    }

    public Process StartServer(NoahConfig config)
    {
        string exePath = config.ExePath;
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            throw new InvalidOperationException("NOAH exe path not configured or not found.");

        string exeDir = Path.GetDirectoryName(exePath) ?? ".";

        var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = exeDir,
                WindowStyle = ProcessWindowStyle.Minimized,
                UseShellExecute = true
            }
        };

        proc.Start();
        return proc;
    }

    public void StopServer(Process? process)
    {
        if (process == null) return;

        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex)
        {
            _logger.Log("WARN", "Error while stopping NOAH server process", "NOAH_STOP", ex.Message);
        }
    }

    public bool ProbeServer(string? apiServerUrl)
    {
        apiServerUrl = (apiServerUrl ?? "http://localhost:4000").TrimEnd('/');
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{apiServerUrl}/Models");
            request.Headers.Add("accept", "*/*");
            request.Headers.Add("api-version", "2");
            var response = HttpClient.Send(request);
            return response.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public (Process? process, bool wasAlreadyRunning) EnsureServerRunning(NoahConfig config)
    {
        string apiServerUrl = config.ApiServerUrl?.TrimEnd('/') ?? "http://localhost:4000";

        if (ProbeServer(apiServerUrl))
            return (null, wasAlreadyRunning: true);

        if (string.IsNullOrWhiteSpace(config.ExePath) || !File.Exists(config.ExePath))
            throw new InvalidOperationException(
                "NOAH server is not running and no executable path is configured.\n" +
                "Configure it in Settings \u2192 NOAH Configuration.");

        _logger.Log("INFO", "Starting NOAH server", "NOAH_SERVER_START", config.ExePath);
        var proc = StartServer(config);

        for (int attempt = 0; attempt < 60; attempt++)
        {
            Thread.Sleep(500);
            if (ProbeServer(apiServerUrl))
            {
                _logger.Log("INFO", $"NOAH server ready after {(attempt + 1) * 500}ms", "NOAH_SERVER_READY");
                return (proc, wasAlreadyRunning: false);
            }
        }

        StopServer(proc);
        throw new TimeoutException("NOAH server did not become reachable within 30 seconds.");
    }

    public List<NoahModel> GetModels(NoahConfig config, ref Process? serverProcess)
    {
        string apiServerUrl = config.ApiServerUrl?.TrimEnd('/') ?? "http://localhost:4000";

        // Try to get models from API
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{apiServerUrl}/Models");
            request.Headers.Add("accept", "*/*");
            request.Headers.Add("api-version", "2");

            var response = HttpClient.Send(request);
            response.EnsureSuccessStatusCode();

            using var stream = response.Content.ReadAsStream();
            var models = JsonSerializer.Deserialize<List<NoahModel>>(stream, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            return models ?? new List<NoahModel>();
        }
        catch (Exception ex)
        {
            _logger.Log("WARN", "NOAH API not reachable, attempting to start server", "NOAH_MODELS_FETCH", ex.Message);
            try
            {
                serverProcess = StartServer(config);

                // Wait for server to be ready (polling with timeout)
                for (int attempt = 0; attempt < 60; attempt++)
                {
                    Thread.Sleep(500);
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, $"{apiServerUrl}/Models");
                        request.Headers.Add("accept", "*/*");
                        request.Headers.Add("api-version", "2");

                        var response = HttpClient.Send(request);
                        response.EnsureSuccessStatusCode();

                        using var stream = response.Content.ReadAsStream();
                        var models = JsonSerializer.Deserialize<List<NoahModel>>(stream, new JsonSerializerOptions
                        {
                            PropertyNameCaseInsensitive = true
                        });

                        return models ?? new List<NoahModel>();
                    }
                    catch
                    {
                        // Server not ready yet — polling, will retry
                    }
                }
            }
            catch (Exception startEx)
            {
                _logger.LogError("Failed to start NOAH server", "NOAH_START", startEx);
            }
        }

        return new List<NoahModel>();
    }

    public NoahWorkingFolders CreateWorkingFolders(string outputFormat, string workingRoot)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string runId = Guid.NewGuid().ToString();
        string basePath = Path.Combine(workingRoot, $"noah_reportability_{stamp}_{runId}");

        var folders = new NoahWorkingFolders
        {
            Base = basePath,
            Source = Path.Combine(basePath, "source"),
            Reportable = Path.Combine(basePath, "reportable"),
            NonReportable = Path.Combine(basePath, "nonreportable"),
            Reports = Path.Combine(basePath, "reports"),
            OutputFormat = outputFormat
        };

        Directory.CreateDirectory(folders.Base);
        Directory.CreateDirectory(folders.Source);
        Directory.CreateDirectory(folders.Reportable);
        Directory.CreateDirectory(folders.NonReportable);
        Directory.CreateDirectory(folders.Reports);

        return folders;
    }

    public NoahResult InvokeReportabilityApi(string hl7Message, NoahConfig config, string modelId,
        string? messageId = null, Process? serverProcess = null)
    {
        string apiServerUrl = (config.ApiServerUrl ?? "http://localhost:4000").TrimEnd('/');
        messageId ??= Guid.NewGuid().ToString();

        if (!Guid.TryParse(modelId, out var guid))
        {
            return new NoahResult
            {
                Success = false,
                Classification = $"Invalid ModelId format: {modelId} (must be a GUID)"
            };
        }

        modelId = guid.ToString();

        string normalizedHl7 = Hl7EscapeHelper.NormalizeSegmentSeparators(hl7Message);
        byte[] bytes = Encoding.UTF8.GetBytes(normalizedHl7);
        string hl7MessageEncoded = Convert.ToBase64String(bytes);

        var requestObj = new[]
        {
            new
            {
                messageId,
                hl7Message = hl7MessageEncoded,
                messageEncodingFormat = "Base64",
                modelId
            }
        };

        string requestBody = JsonSerializer.Serialize(requestObj);
        string endpoint = $"{apiServerUrl}/api/NER";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");
            request.Headers.Add("Accept", "application/json");
            request.Headers.Add("api-version", "2");

            var response = HttpClient.Send(request);

            if (!response.IsSuccessStatusCode)
            {
                string body = new StreamReader(response.Content.ReadAsStream()).ReadToEnd();
                int statusCode = (int)response.StatusCode;
                string detail = string.IsNullOrWhiteSpace(body)
                    ? $"HTTP {statusCode} {response.ReasonPhrase}"
                    : $"HTTP {statusCode} {response.ReasonPhrase}: {body}";
                _logger.Log("ERROR", $"NOAH API returned {statusCode}", "NOAH_API_HTTP_ERROR", body);
                return new NoahResult { Success = false, Classification = detail };
            }

            using var stream = response.Content.ReadAsStream();
            using var doc = JsonDocument.Parse(stream);

            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                var result = root[0];
                string apiResponseJson = result.GetRawText();

                bool isReportable = TryGetBool(result, "Reportable") ?? TryGetBool(result, "reportable") ?? false;

                string classification = isReportable ? "reportable" : "nonreportable";

                return new NoahResult
                {
                    Success = true,
                    Classification = classification,
                    Reportable = isReportable,
                    ImpossibleCombination = TryGetBool(result, "ImpossibleCombination") ?? TryGetBool(result, "impossibleCombination") ?? false,
                    MetastaticReport = TryGetBool(result, "MetastaticReport") ?? TryGetBool(result, "metastaticReport") ?? false,
                    MessageId = TryGetString(result, "MessageID") ?? TryGetString(result, "messageId") ?? "",
                    ApiResponseJson = apiResponseJson
                };
            }

            return new NoahResult { Success = false, Classification = "NOAH API returned empty response" };
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to invoke NOAH reportability API", "NOAH_API_INVOKE", ex);
            return new NoahResult { Success = false, Classification = $"Failed to POST to NOAH API: {ex.Message}" };
        }
    }

    // Matches <br>, <br/>, <br />, <BR>, etc. — common HTML artefact when users
    // paste from rendered XML/HTML sources into the custom payload box.
    private static readonly Regex HtmlBreakRegex = new(
        @"<\s*br\s*/?\s*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public string CreateMinimalHl7Message(string customText, string? patientId = null, string? accessionNumber = null)
    {
        patientId ??= "TEST000001";
        accessionNumber ??= "TEST-ACC-001";

        string timestamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        string msgId = Guid.NewGuid().ToString()[..8];

        // NOAH applies mask phrases line-by-line: if a mask phrase appears on a
        // line, the entire line is masked. Packing all text into a single OBX-5
        // makes the whole payload one "line" — a mask hit anywhere redacts
        // everything. Split on real line breaks AND on HTML <br> variants
        // (users paste from rendered XML), then emit one OBX per line.
        var normalized = HtmlBreakRegex.Replace(customText ?? "", "\n");
        var lines = normalized.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

        var segments = new List<string>
        {
            $"MSH|^~\\&|ePATH|TEST_FACILITY|NOAH|NOAH_FACILITY|{timestamp}||ORU^R01|{msgId}|P|2.5.1",
            $"PID|1||{patientId}^^^TEST_FACILITY^MR||TEST^PATIENT||19700101|U",
            $"OBR|1||{accessionNumber}||88305^Surgical Pathology|||{timestamp}"
        };

        int setId = 1;
        foreach (var line in lines)
        {
            string escaped = Hl7EscapeHelper.Escape(line);
            segments.Add($"OBX|{setId}|FT|22637-3^Final Diagnosis^LN|1|{escaped}||||||F");
            setId++;
        }

        // Guarantee at least one OBX even if input was empty.
        if (setId == 1)
            segments.Add("OBX|1|FT|22637-3^Final Diagnosis^LN|1|||||||F");

        return string.Join("\r", segments);
    }

    public string BuildTumorTextPayload(XmlNode tumor, IEnumerable<string> textFieldIds)
    {
        // Only the tumor's own Items count, the same ones the main window's text
        // panel shows. Child elements are walked directly so a field id can never
        // break an XPath query; the first Item with an id wins, as it does there.
        var valuesById = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XmlNode child in tumor.ChildNodes)
        {
            if (child.NodeType != XmlNodeType.Element || child.LocalName != "Item")
                continue;

            string? id = child.Attributes?["naaccrId"]?.Value;
            if (id != null && !valuesById.ContainsKey(id))
                valuesById[id] = child.InnerText;
        }

        // One newline between fields, not a blank line: every line becomes its
        // own OBX, and a blank line would add an OBX with an empty OBX-5.
        var bodies = new List<string>();
        foreach (var id in textFieldIds)
        {
            if (valuesById.TryGetValue(id, out var value) && !string.IsNullOrWhiteSpace(value))
                bodies.Add(value.Trim());
        }

        return string.Join("\n", bodies);
    }

    private static bool? TryGetBool(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop)) return null;
        if (prop.ValueKind is JsonValueKind.True or JsonValueKind.False) return prop.GetBoolean();
        if (prop.ValueKind == JsonValueKind.String) return prop.GetString() == "true";
        return null;
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop)) return null;
        return prop.ValueKind == JsonValueKind.String ? prop.GetString() : prop.ToString();
    }
}
