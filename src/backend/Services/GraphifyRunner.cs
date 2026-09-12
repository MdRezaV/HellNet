using System.Collections.Concurrent;
using System.Diagnostics;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class GraphifyRunner(SettingsService settingsService, NotificationHub hub, ILogger<GraphifyRunner> logger)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public static string GraphsDir => Path.Combine(AppPaths.DataDir, "graphs");

    public string? ResolveBin()
    {
        string configured = settingsService.LoadGraphSettings().BinPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (File.Exists(configured)) return configured;
            string? fromPath = FindOnPath(Path.GetFileName(configured));
            if (fromPath != null) return fromPath;
            if (!configured.Contains(Path.DirectorySeparatorChar) && !configured.Contains('/'))
            {
                string? fallback = FindOnPath(configured);
                if (fallback != null) return fallback;
            }
            return null;
        }

        return FindOnPath("graphify");
    }

    private static string? FindOnPath(string name)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return null;
        foreach (string dir in pathEnv.Split(Path.PathSeparator))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), name);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
            }
        }

        return null;
    }

    public async Task<bool> RunInitialAsync(string workspacePath, long workspaceId, CancellationToken ct = default)
    {
        // Skip when a graph already exists — updates own that path. Full
        // extract is only for first-time builds.
        if (File.Exists(GraphIndex.GraphJsonPath(workspacePath)))
            return await RunUpdateAsync(workspacePath, workspaceId, ct);

        bool ok = await RunLockedAsync(workspacePath, workspaceId, "initial", ["extract", workspacePath, "--code-only"],
            TimeSpan.FromMinutes(30), ct);
        if (ok)
            await RunLockedAsync(workspacePath, workspaceId, "html",
                ["export", "html", "--graph", Path.Combine(workspacePath, "graphify-out", "graph.json")],
                TimeSpan.FromMinutes(5), ct, []);
        return ok;
    }

    public async Task<bool> RunUpdateAsync(string workspacePath, long workspaceId, CancellationToken ct = default)
    {
        return await RunLockedAsync(workspacePath, workspaceId, "update", ["update", workspacePath],
            TimeSpan.FromSeconds(60), ct);
    }

    /// <summary>
    ///     Full re-extract from scratch: deletes graphify-out and rebuilds.
    ///     Needed when ignore rules change, since update only touches
    ///     new/changed files and never drops excluded nodes.
    /// </summary>
    public async Task<bool> RunRebuildAsync(string workspacePath, long workspaceId, CancellationToken ct = default)
    {
        try
        {
            string outDir = Path.Combine(workspacePath, "graphify-out");
            if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete graphify-out for workspace {Id}", workspaceId);
            return false;
        }

        return await RunInitialAsync(workspacePath, workspaceId, ct);
    }

    public async Task<List<GodNodeInfo>> GetGodNodesAsync(string workspacePath, CancellationToken ct = default)
    {
        var result = new List<GodNodeInfo>();
        string? bin = ResolveBin();
        if (bin == null) return result;

        string graphJson = Path.Combine(workspacePath, "graphify-out", "graph.json");
        string[] args = ["god-nodes", "--json", "--graph", graphJson];
        try
        {
            (int exit, string stdout, _) = await RunProcessAsync(bin, args, workspacePath,
                new Dictionary<string, string?> { ["GRAPHIFY_NO_TIPS"] = "1" }, TimeSpan.FromSeconds(60), ct);
            if (exit != 0) return result;

            using var doc = System.Text.Json.JsonDocument.Parse(stdout);
            foreach (System.Text.Json.JsonElement el in doc.RootElement.EnumerateArray())
            {
                var info = new GodNodeInfo
                {
                    Id = el.TryGetProperty("id", out System.Text.Json.JsonElement id) ? id.GetString() ?? "" : "",
                    Label = el.TryGetProperty("label", out System.Text.Json.JsonElement label) ? label.GetString() ?? "" : "",
                    Degree = el.TryGetProperty("degree", out System.Text.Json.JsonElement degree) && degree.TryGetDouble(out double d) ? d : 0
                };
                if (!string.IsNullOrEmpty(info.Label)) result.Add(info);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to fetch god nodes for {Path}", workspacePath);
        }

        return result;
    }

    public async Task<(bool Ok, string Output)> QueryRawAsync(string workspacePath, List<string> keywords, int budget, CancellationToken ct = default)
    {
        string? bin = ResolveBin();
        if (bin == null || keywords.Count == 0)
            return (false, "");

        string graphJson = Path.Combine(workspacePath, "graphify-out", "graph.json");
        if (!File.Exists(graphJson)) return (false, "");

        string[] args = ["query", string.Join(" ", keywords), "--graph", graphJson, "--budget", Math.Max(100, budget).ToString()];
        try
        {
            SemaphoreSlim gate = _locks.GetOrAdd(NormalizeKey(workspacePath), _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                (int exit, string stdout, string stderr) = await RunProcessAsync(bin, args, workspacePath,
                    new Dictionary<string, string?> { ["GRAPHIFY_NO_TIPS"] = "1" }, TimeSpan.FromSeconds(60), ct);
                string output = (stdout + "\n" + stderr).Trim();
                const int maxChars = 12000;
                if (output.Length > maxChars) output = output[..maxChars] + "\n... (truncated)";
                return (exit == 0 && output.Length > 0, output);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "graphify query failed for {Path}", workspacePath);
            return (false, "");
        }
    }

    private async Task<bool> RunLockedAsync(string workspacePath, long workspaceId, string kind, string[] args, TimeSpan timeout, CancellationToken ct, Dictionary<string, string?>? env = null)
    {
        string? bin = ResolveBin();
        if (bin == null)
        {
            logger.LogWarning("graphify binary not found; skipping graph {Kind} for workspace {Id}", kind, workspaceId);
            _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFailed, new { workspaceId, error = "graphify_not_found" });
            return false;
        }

        SemaphoreSlim gate = _locks.GetOrAdd(NormalizeKey(workspacePath), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            _ = hub.BroadcastAsync(NotificationEvents.GraphBuildStarted, new { workspaceId, kind });
            var sw = Stopwatch.StartNew();
            (int exit, string stdout, string stderr) = await RunProcessAsync(bin, args, workspacePath,
                env ?? new Dictionary<string, string?>
                {
                    ["GRAPHIFY_VIZ_NODE_LIMIT"] = "5000",
                    ["GRAPHIFY_NO_TIPS"] = "1"
                }, timeout, ct);
            sw.Stop();

            string combined = (stdout + "\n" + stderr).Trim();
            bool noOp = combined.Contains("Nothing to update", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("Refusing to overwrite", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("refused to shrink", StringComparison.OrdinalIgnoreCase);

            if (exit == 0 || noOp)
            {
                logger.LogInformation("graphify {Kind} succeeded for workspace {Id} in {Ms}ms", kind, workspaceId, sw.ElapsedMilliseconds);
                _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFinished,
                    new { workspaceId, kind, durationMs = sw.ElapsedMilliseconds });
                return true;
            }

            string excerpt = combined.Length > 500 ? combined[^500..] : combined;
            logger.LogWarning("graphify {Kind} failed for workspace {Id} (exit {Exit}): {Err}", kind, workspaceId, exit, excerpt);
            _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFailed, new { workspaceId, error = excerpt });
            return false;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("graphify {Kind} timed out for workspace {Id}", kind, workspaceId);
            _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFailed, new { workspaceId, error = "timeout" });
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "graphify {Kind} errored for workspace {Id}", kind, workspaceId);
            _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFailed, new { workspaceId, error = "error" });
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunProcessAsync(
        string bin, string[] args, string workingDir, Dictionary<string, string?> env, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = bin,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        foreach ((string k, string? v) in env) psi.Environment[k] = v;

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start graphify");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        Task<string> stderrTask = process.StandardError.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { process.Kill(true); } catch { }
            throw new OperationCanceledException("graphify timed out");
        }
        await Task.WhenAll(stdoutTask, stderrTask);
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static string NormalizeKey(string workspacePath)
    {
        return Path.GetFullPath(workspacePath).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
    }
}
