using System.Collections.Concurrent;
using System.Text.Json;
using Hell.Backend.Models;
using Microsoft.ML.Tokenizers;
using OrtSession = Microsoft.ML.OnnxRuntime.InferenceSession;
using OrtSessionOptions = Microsoft.ML.OnnxRuntime.SessionOptions;
using OrtLoggingLevel = Microsoft.ML.OnnxRuntime.OrtLoggingLevel;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Hell.Backend.Services;

public class GraphEmbedder(SettingsService settingsService, ILogger<GraphEmbedder> logger, IHttpClientFactory httpFactory) : IDisposable
{
    private const int MaxSeq = 512;

    private readonly ConcurrentDictionary<string, float[]> _wordCache = new(StringComparer.Ordinal);
    private readonly object _loadLock = new();
    private readonly object _inferLock = new();
    private bool _attemptedDownload;
    private bool _disposed;
    private OrtSession? _session;
    private Tokenizer? _tokenizer;
    private string _inputIdsName = "input_ids";
    private string? _maskName = "attention_mask";
    private string? _tokenTypeName;
    private int? _embeddingDim;

    public bool IsAvailable => _session != null;

    public sealed record ModelProbe(bool Ready, string ModelPath, bool ModelFileExists, bool TokenizerFileExists, int? EmbeddingDim);

    /// <summary>
    ///     Cheap status probe: never downloads or runs inference. Loads the
    ///     session only if model + tokenizer files are already on disk.
    /// </summary>
    public ModelProbe Probe()
    {
        string path = ModelPath;
        bool modelFile = File.Exists(path);
        bool tokenizerFile = File.Exists(TokenizerJsonPath);
        if (!modelFile || !tokenizerFile)
            return new ModelProbe(false, path, modelFile, tokenizerFile, _embeddingDim);

        if (_session == null)
        {
            lock (_loadLock)
            {
                if (_session == null)
                {
                    try
                    {
                        PrepareTokenizerFiles();
                        if (!File.Exists(VocabPath) || !File.Exists(MergesPath))
                            return new ModelProbe(false, path, modelFile, tokenizerFile, _embeddingDim);

                        _tokenizer ??= BpeTokenizer.Create(VocabPath, MergesPath,
                            RobertaPreTokenizer.Instance, normalizer: null,
                            new Dictionary<string, int>
                            {
                                ["<s>"] = 0, ["<pad>"] = 1, ["</s>"] = 2, ["<unk>"] = 3, ["<mask>"] = 4
                            },
                            unknownToken: "<unk>", continuingSubwordPrefix: null, endOfWordSuffix: null,
                            fuseUnknownTokens: false);
                        _session ??= new OrtSession(path,
                            new OrtSessionOptions { IntraOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_WARNING });
                        ResolveInputNames();
                        logger.LogInformation("Loaded code embedding model from {Path}", path);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Failed to load code embedding model");
                        _session?.Dispose();
                        _session = null;
                        (_tokenizer as IDisposable)?.Dispose();
                        _tokenizer = null;
                        return new ModelProbe(false, path, modelFile, tokenizerFile, _embeddingDim);
                    }
                }
            }
        }

        return new ModelProbe(true, path, modelFile, tokenizerFile, _embeddingDim);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session?.Dispose();
        (_tokenizer as IDisposable)?.Dispose();
    }

    public static string BundledModelPath =>
        Path.Combine(AppContext.BaseDirectory, "models", "jina-base-code", "model.onnx");

    public static string DefaultDataModelPath =>
        Path.Combine(AppPaths.DataDir, "models", "jina-base-code", "model.onnx");

    private string ModelPath => ResolveModelPath(settingsService.LoadGraphSettings().ModelPath);

    public static string ResolveModelPath(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return ExpandPath(configured);
        if (File.Exists(BundledModelPath)) return BundledModelPath;
        return DefaultDataModelPath;
    }

    private static string ExpandPath(string path)
    {
        if (path == "~" || path.StartsWith("~/"))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                path.Length > 1 ? path[2..] : "");
        return Environment.ExpandEnvironmentVariables(path);
    }

    private string ModelDir => Path.GetDirectoryName(ModelPath) ?? AppPaths.DataDir;

    private static string DataModelDir =>
        Path.GetDirectoryName(DefaultDataModelPath) ?? AppPaths.DataDir;

    private bool IsBundledModel =>
        ModelPath.StartsWith(
            Path.GetDirectoryName(BundledModelPath) ?? "",
            StringComparison.OrdinalIgnoreCase);

    private string WritableDir => IsBundledModel ? DataModelDir : ModelDir;

    private string TokenizerJsonPath
    {
        get
        {
            string nextToModel = Path.Combine(ModelDir, "tokenizer.json");
            if (File.Exists(nextToModel)) return nextToModel;
            return Path.Combine(WritableDir, "tokenizer.json");
        }
    }

    private string VocabPath => Path.Combine(WritableDir, "vocab.json");
    private string MergesPath => Path.Combine(WritableDir, "merges.txt");

    private bool EnsureLoaded()
    {
        if (_session != null) return true;
        lock (_loadLock)
        {
            if (_session != null) return true;
            try
            {
                if (!File.Exists(ModelPath) || !File.Exists(TokenizerJsonPath))
                {
                    if (_attemptedDownload) return false;
                    _attemptedDownload = true;
                    EnsureDownloaded();
                }

                if (!File.Exists(ModelPath)) return false;
                PrepareTokenizerFiles();
                if (!File.Exists(VocabPath) || !File.Exists(MergesPath)) return false;

                _tokenizer = BpeTokenizer.Create(VocabPath, MergesPath,
                    RobertaPreTokenizer.Instance, normalizer: null,
                    new Dictionary<string, int>
                    {
                        ["<s>"] = 0, ["<pad>"] = 1, ["</s>"] = 2, ["<unk>"] = 3, ["<mask>"] = 4
                    },
                    unknownToken: "<unk>", continuingSubwordPrefix: null, endOfWordSuffix: null,
                    fuseUnknownTokens: false);
                _session = new OrtSession(ModelPath,
                    new OrtSessionOptions { IntraOpNumThreads = 1, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_WARNING });
                ResolveInputNames();
                logger.LogInformation("Loaded code embedding model from {Path}", ModelPath);
                return true;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to load code embedding model");
                _session?.Dispose();
                _session = null;
                (_tokenizer as IDisposable)?.Dispose();
                _tokenizer = null;
                return false;
            }
        }
    }

    private void ResolveInputNames()
    {
        if (_session == null) return;
        foreach (string name in _session.InputMetadata.Keys)
        {
            string n = name.ToLowerInvariant();
            if (n.Contains("token_type") || n.Contains("token-type")) _tokenTypeName = name;
            else if (n.Contains("mask")) _maskName = name;
            else if (n.Contains("input") || n.Contains("ids")) _inputIdsName = name;
        }
    }

    private void EnsureDownloaded()
    {
        GraphSettings settings = settingsService.LoadGraphSettings();
        if (IsBundledModel)
        {
            Directory.CreateDirectory(WritableDir);
            if (!File.Exists(TokenizerJsonPath))
                DownloadFile(settings.TokenizerDownloadUrl, Path.Combine(WritableDir, "tokenizer.json"));
            return;
        }

        Directory.CreateDirectory(ModelDir);
        DownloadFile(settings.ModelDownloadUrl, ModelPath);
        if (!File.Exists(TokenizerJsonPath))
            DownloadFile(settings.TokenizerDownloadUrl, TokenizerJsonPath);
    }

    private void DownloadFile(string url, string dest)
    {
        if (string.IsNullOrWhiteSpace(url) || File.Exists(dest)) return;
        string tmp = dest + ".tmp";
        try
        {
            using var client = httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromMinutes(20);
            using var resp = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            resp.EnsureSuccessStatusCode();
            using var fs = File.Create(tmp);
            resp.Content.CopyToAsync(fs).GetAwaiter().GetResult();
            File.Move(tmp, dest, true);
            logger.LogInformation("Downloaded {Dest} ({Bytes} bytes)", dest, new FileInfo(dest).Length);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to download {Dest} from {Url}", dest, url);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private void PrepareTokenizerFiles()
    {
        try
        {
            if (File.Exists(VocabPath) && File.Exists(MergesPath)) return;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(TokenizerJsonPath));
            JsonElement model = doc.RootElement.GetProperty("model");
            if (!File.Exists(VocabPath))
            {
                var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (JsonProperty p in model.GetProperty("vocab").EnumerateObject())
                    vocab[p.Name] = p.Value.GetInt32();
                File.WriteAllText(VocabPath, JsonSerializer.Serialize(vocab));
            }

            if (!File.Exists(MergesPath))
            {
                var merges = new List<string>();
                foreach (JsonElement m in model.GetProperty("merges").EnumerateArray())
                {
                    string? s = m.GetString();
                    if (!string.IsNullOrEmpty(s)) merges.Add(s);
                }

                File.WriteAllText(MergesPath, string.Join("\n", merges) + "\n");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to prepare tokenizer files");
        }
    }

    public float[]? EmbedText(string text)
    {
        if (!EnsureLoaded() || _session == null || _tokenizer == null) return null;
        lock (_inferLock)
        {
            try
            {
                List<int> ids = [.. _tokenizer.EncodeToIds(text, considerPreTokenization: true, considerNormalization: true)];
                int bos = SafeTokenId("<s>", 0);
                int eos = SafeTokenId("</s>", 2);
                while (ids.Count > 0 && ids[0] == bos) ids.RemoveAt(0);
                while (ids.Count > 0 && ids[^1] == eos) ids.RemoveAt(ids.Count - 1);
                if (ids.Count > MaxSeq - 2) ids = ids.Take(MaxSeq - 2).ToList();
                ids.Insert(0, bos);
                ids.Add(eos);

                int n = ids.Count;
                var inputIds = new DenseTensor<long>(new[] { 1, n });
                for (int i = 0; i < n; i++) inputIds[0, i] = ids[i];
                var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor(_inputIdsName, inputIds) };
                if (_maskName != null)
                {
                    var mask = new DenseTensor<long>(new[] { 1, n });
                    for (int i = 0; i < n; i++) mask[0, i] = 1;
                    inputs.Add(NamedOnnxValue.CreateFromTensor(_maskName, mask));
                }

                if (_tokenTypeName != null)
                    inputs.Add(NamedOnnxValue.CreateFromTensor(_tokenTypeName, new DenseTensor<long>(new[] { 1, n })));

                using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(inputs);
                Tensor<float> output = results[0].AsTensor<float>();
                if (output.Dimensions.Length != 3) return null;
                int seq = output.Dimensions[1];
                int dim = output.Dimensions[2];
                if (seq <= 0 || dim <= 0) return null;
                _embeddingDim ??= dim;

                var vec = new float[dim];
                for (int s = 0; s < seq; s++)
                    for (int h = 0; h < dim; h++)
                        vec[h] += output[new[] { 0, s, h }];

                float inv = 1f / seq;
                double norm = 0;
                for (int h = 0; h < dim; h++)
                {
                    vec[h] *= inv;
                    norm += vec[h] * vec[h];
                }

                if (norm <= 0) return null;
                float f = (float)Math.Sqrt(norm);
                for (int h = 0; h < dim; h++) vec[h] /= f;
                return vec;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Code embedding inference failed");
                return null;
            }
        }
    }

    public float[]? EmbedNode(GraphNode node, string? signatureLine = null)
    {
        string kind = node.NodeKind ?? node.Kind ?? (node.IsCallable ? "callable" : "");
        var sb = new System.Text.StringBuilder();
        sb.Append(node.Label).Append(' ').Append(kind).Append(' ');
        if (!string.IsNullOrWhiteSpace(node.Namespace)) sb.Append(node.Namespace).Append(' ');
        sb.Append(node.SourceFile);
        if (!string.IsNullOrWhiteSpace(signatureLine))
        {
            sb.Append(' ');
            sb.Append(signatureLine.Length > 200 ? signatureLine[..200] : signatureLine);
        }
        string text = sb.ToString();
        float[] vec = _wordCache.GetOrAdd("node:" + text, _ => EmbedText(text) ?? []);
        return vec.Length == 0 ? null : vec;
    }

    public float[]? EmbedFileText(string fileText)
    {
        float[] vec = _wordCache.GetOrAdd("file:" + fileText, _ => EmbedText(fileText) ?? []);
        return vec.Length == 0 ? null : vec;
    }

    public static string BuildFileEmbedText(
        string file,
        IEnumerable<GraphNode> nodes,
        string? headText,
        int maxSymbols = 20,
        int maxHeadChars = 2000)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(file).Append(' ');
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        int symbols = 0;
        foreach (GraphNode n in nodes)
        {
            if (!string.IsNullOrWhiteSpace(n.Namespace)) namespaces.Add(n.Namespace);
            if (symbols >= maxSymbols || string.IsNullOrWhiteSpace(n.Label)) continue;
            sb.Append(n.Label).Append(' ');
            symbols++;
        }
        foreach (string ns in namespaces) sb.Append(ns).Append(' ');
        if (!string.IsNullOrWhiteSpace(headText))
            sb.Append(headText.Length > maxHeadChars ? headText[..maxHeadChars] : headText);
        return sb.ToString();
    }

    private int SafeTokenId(string token, int fallback)
    {
        try
        {
            IReadOnlyList<int> ids = _tokenizer!.EncodeToIds(token, considerPreTokenization: false, considerNormalization: false);
            if (ids.Count > 0) return ids[0];
            return fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
