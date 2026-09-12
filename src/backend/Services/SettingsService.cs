using System.Text.Json;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class SettingsService
{
    private static string SettingsDir = AppPaths.DataDir;
    private static string SettingsPath = AppPaths.SettingsPath;

    public virtual string? LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return null;
            return File.ReadAllText(SettingsPath);
        }
        catch
        {
            return null;
        }
    }

    public virtual void SaveSettings(string json)
    {
        Directory.CreateDirectory(SettingsDir);
        File.WriteAllText(SettingsPath, json);
    }

    public virtual GraphSettings LoadGraphSettings()
    {
        try
        {
            string? raw = LoadSettings();
            if (string.IsNullOrWhiteSpace(raw)) return new GraphSettings();
            using JsonDocument doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("graphify", out JsonElement g) || g.ValueKind != JsonValueKind.Object)
                return new GraphSettings();

            var defaults = new GraphSettings();
            return new GraphSettings
            {
                Enabled = g.TryGetProperty("enabled", out JsonElement e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : defaults.Enabled,
                BinPath = g.TryGetProperty("binPath", out JsonElement b) && b.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(b.GetString()) ? b.GetString()! : defaults.BinPath,
                ModelPath = g.TryGetProperty("modelPath", out JsonElement m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()) ? m.GetString()! : defaults.ModelPath,
                ModelDownloadUrl = g.TryGetProperty("modelDownloadUrl", out JsonElement u) && u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()) ? u.GetString()! : defaults.ModelDownloadUrl,
                TokenizerDownloadUrl = g.TryGetProperty("tokenizerDownloadUrl", out JsonElement t) && t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()) ? t.GetString()! : defaults.TokenizerDownloadUrl,
                BudgetTokens = g.TryGetProperty("budgetTokens", out JsonElement bt) && bt.ValueKind == JsonValueKind.Number && bt.TryGetInt32(out int btv) ? btv : defaults.BudgetTokens,
                TopKSeeds = g.TryGetProperty("topKSeeds", out JsonElement tk) && tk.ValueKind == JsonValueKind.Number && tk.TryGetInt32(out int tkv) ? tkv : defaults.TopKSeeds,
                BfsHops = g.TryGetProperty("bfsHops", out JsonElement bh) && bh.ValueKind == JsonValueKind.Number && bh.TryGetInt32(out int bhv) ? bhv : defaults.BfsHops,
                GraphDebounceMs = g.TryGetProperty("graphDebounceMs", out JsonElement gd) && gd.ValueKind == JsonValueKind.Number && gd.TryGetInt32(out int gdv) ? gdv : defaults.GraphDebounceMs,
                QueryBudget = g.TryGetProperty("queryBudget", out JsonElement qb) && qb.ValueKind == JsonValueKind.Number && qb.TryGetInt32(out int qbv) ? qbv : defaults.QueryBudget,
                KeywordCount = g.TryGetProperty("keywordCount", out JsonElement kc) && kc.ValueKind == JsonValueKind.Number && kc.TryGetInt32(out int kcv) ? kcv : defaults.KeywordCount,
                AutoSelectTopN = g.TryGetProperty("autoSelectTopN", out JsonElement at) && at.ValueKind == JsonValueKind.Number && at.TryGetInt32(out int atv) ? atv : defaults.AutoSelectTopN,
                EmbWeight = g.TryGetProperty("embWeight", out JsonElement ew) && ew.ValueKind == JsonValueKind.Number && ew.TryGetDouble(out double ewv) ? ewv : defaults.EmbWeight,
                MmrLambda = g.TryGetProperty("mmrLambda", out JsonElement ml) && ml.ValueKind == JsonValueKind.Number && ml.TryGetDouble(out double mlv) ? mlv : defaults.MmrLambda,
                MinScore = g.TryGetProperty("minScore", out JsonElement ms) && ms.ValueKind == JsonValueKind.Number && ms.TryGetDouble(out double msv) ? msv : defaults.MinScore,
                TestFilePenalty = g.TryGetProperty("testFilePenalty", out JsonElement tp) && tp.ValueKind == JsonValueKind.Number && tp.TryGetDouble(out double tpv) ? tpv : defaults.TestFilePenalty
            };
        }
        catch
        {
            return new GraphSettings();
        }
    }
}