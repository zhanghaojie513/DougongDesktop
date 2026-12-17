namespace DougongDesktop.Presentation;

public static class ComposerCatalog
{
    public static IReadOnlyList<ModelInfo> Configured(ProviderConfigSnapshot? config, IReadOnlyList<ModelInfo> catalog)
    {
        if (config == null) return [];
        var providers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (config.IsConfigured && config.ActiveProviderId is { Length: > 0 } active) providers.Add(active);
        foreach (var profile in config.Profiles ?? [])
            if (profile.IsCustom || profile.HasApiKey) providers.Add(profile.ProviderId);
        foreach (var provider in config.BuiltInProviders ?? [])
            if (provider.EnvKeyDetected) providers.Add(provider.ProviderId);

        var result = new List<ModelInfo>();
        foreach (var provider in providers)
        {
            bool Match(string? id) => string.Equals(provider, id, StringComparison.OrdinalIgnoreCase);
            var profile = config.Profiles?.FirstOrDefault(p => Match(p.ProviderId));
            var builtin = config.BuiltInProviders?.FirstOrDefault(p => Match(p.ProviderId));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var models = catalog.Where(m => Match(m.ProviderId)).ToArray();
            void Add(ProviderModelEntry entry)
            {
                var id = entry.Id.Trim();
                if (id.Length == 0 || !seen.Add(id)) return;
                var known = models.FirstOrDefault(m => m.Id == id);
                result.Add(new(provider, id, entry.ContextWindow, entry.MaxOutputTokens,
                    entry.SupportsReasoning || known?.SupportsReasoning == true,
                    entry.DisplayName ?? known?.DisplayName, entry.SupportsImageInput,
                    entry.ReasoningEfforts ?? known?.ReasoningEfforts));
            }
            if (profile?.CustomModels is { Count: > 0 } custom)
                foreach (var entry in custom) Add(entry);
            else if (builtin?.DefaultModels is { Count: > 0 } defaults)
                foreach (var entry in defaults) Add(entry);
            else
                foreach (var model in models)
                    if (seen.Add(model.Id)) result.Add(model);
            if (seen.Count == 0)
                foreach (var id in (profile?.DefaultModel ?? builtin?.DefaultModel ?? "").Split([',', '，', ';']))
                    Add(new(id));
            if (Match(config.ActiveProviderId) && config.Model != "(未配置)") Add(new(config.Model));
        }
        return result;
    }

    public static IReadOnlyList<string> Efforts(ModelInfo? model)
    {
        if (model?.ReasoningEfforts is { Count: > 0 } levels)
            return new[] { "low", "medium", "high", "xhigh", "max" }
                .Where(k => levels.ContainsKey(k) || k == "low" && levels.ContainsKey("minimal")).ToArray();
        return model?.SupportsReasoning == true ? ["low", "medium", "high"] : [];
    }
}
