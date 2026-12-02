using DougongDesktop.Ipc;
using TKCode.Arc;

namespace DougongDesktop.App.Shell;

/// <summary>
/// 把 IPC 的提供商配置与模型目录转成 Arc 的 <see cref="AiModel"/> / <see cref="AiModelProvider"/>。
/// </summary>
/// <remarks>
/// 对齐 dsh 桌面端：对话输入框（Composer）里的模型选择器**只列出已配置/可用的提供商及其模型目录**
/// （含本地保存的第三方提供商、已检测到环境变量的内置提供商、以及用户添加的自定义模型 API），
/// 不把未配置 API 密钥的 20+ 家内置目录全部倾倒进输入框下拉框。
/// </remarks>
public static class ModelProjection
{
    /// <summary>把模型清单转成 Arc 的 <see cref="AiModel"/> 列表。</summary>
    public static IReadOnlyList<AiModel> ToAiModels(IReadOnlyList<ModelInfo> models) =>
        [.. models.Select(ToAiModel)];

    /// <summary>把 provider 标识列表转成分组头。</summary>
    public static IReadOnlyList<AiModelProvider> ToProviders(IReadOnlyList<string> providers) =>
    [
        .. providers.Select(id => new AiModelProvider { Id = id, Name = FormatProviderDisplayName(id, null) }),
    ];

    /// <summary>
    /// 按 DSH 桌面端规则构建输入框模型选择器数据：仅来源于用户已配置/环境变量就绪的提供商及其自定义或默认模型目录。
    /// </summary>
    public static (IReadOnlyList<AiModel> Models, IReadOnlyList<AiModelProvider> Providers) BuildConfiguredComposerModels(
        ProviderConfigSnapshot? config,
        IReadOnlyList<ModelInfo>? fullCatalog = null)
    {
        if (config is null)
            return ([], []);

        var builtInById = (config.BuiltInProviders ?? [])
            .ToDictionary(p => p.ProviderId, StringComparer.OrdinalIgnoreCase);

        // 收集所有可用提供商（已保存且带密钥的第三方、已保存的自定义 API、或检测到环境变量的内置提供商）
        var orderedProviderIds = new List<string>();
        var providerNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var profileById = new Dictionary<string, SavedProviderProfile>(StringComparer.OrdinalIgnoreCase);

        void TryAddProvider(string pid, string? displayName)
        {
            if (string.IsNullOrWhiteSpace(pid)) return;
            var key = pid.Trim().ToLowerInvariant();
            if (!providerNames.ContainsKey(key))
            {
                orderedProviderIds.Add(key);
                providerNames[key] = FormatProviderDisplayName(key, displayName);
            }
            else if (!string.IsNullOrWhiteSpace(displayName))
            {
                providerNames[key] = displayName.Trim();
            }
        }

        // 1) 已保存档案
        foreach (var profile in config.Profiles ?? [])
        {
            if (string.IsNullOrWhiteSpace(profile.ProviderId)) continue;
            var key = profile.ProviderId.Trim().ToLowerInvariant();
            profileById[key] = profile;

            builtInById.TryGetValue(key, out var bi);
            var builtInEnvReady = bi?.EnvKeyDetected ?? false;
            if (profile.HasApiKey || profile.IsCustom || builtInEnvReady)
                TryAddProvider(key, profile.DisplayName ?? bi?.DisplayName);
        }

        // 2) 仅通过环境变量就绪的内置提供商（未写本地档案也可直接在输入框选用）
        foreach (var builtIn in config.BuiltInProviders ?? [])
        {
            if (builtIn.EnvKeyDetected)
                TryAddProvider(builtIn.ProviderId, builtIn.DisplayName);
        }

        // 3) 若当前引擎本身已配置可用但未出现在上面，补入当前活动提供商
        if (config.IsConfigured && !string.IsNullOrWhiteSpace(config.ActiveProviderId))
        {
            profileById.TryGetValue(config.ActiveProviderId, out var activeProf);
            builtInById.TryGetValue(config.ActiveProviderId, out var activeBi);
            TryAddProvider(config.ActiveProviderId, activeProf?.DisplayName ?? activeBi?.DisplayName);
        }

        if (orderedProviderIds.Count == 0)
            return ([], []);

        var activePid = config.ActiveProviderId?.Trim();
        var fullCatalogById = (fullCatalog ?? [])
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var resultModels = new List<AiModel>();
        var resultProviders = new List<AiModelProvider>();

        foreach (var pid in orderedProviderIds)
        {
            profileById.TryGetValue(pid, out var profile);
            builtInById.TryGetValue(pid, out var builtIn);

            var providerModels = new List<AiModel>();
            var seenModelIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddEntry(
                string id,
                string? displayName,
                int contextWindow,
                int maxOutput,
                bool? supportsReasoning,
                IReadOnlyDictionary<string, string>? reasoningEfforts = null)
            {
                if (string.IsNullOrWhiteSpace(id)) return;
                var trimmedId = id.Trim();
                if (!seenModelIds.Add(trimmedId)) return;

                fullCatalogById.TryGetValue(trimmedId, out var catModel);
                var effectiveEfforts = reasoningEfforts ?? catModel?.ReasoningEfforts;
                var hasReasoning = supportsReasoning == true
                    || (catModel is { SupportsReasoning: true })
                    || (effectiveEfforts is { Count: > 0 })
                    || InferSupportsReasoning(trimmedId);

                var effortLevels = BuildEffortLevels(effectiveEfforts, hasReasoning);
                var defaultEffort = effortLevels is { Count: > 0 }
                    ? (effortLevels.Contains(ModelEffort.High) ? ModelEffort.High : effortLevels[^1])
                    : (ModelEffort?)null;

                var resolvedName = !string.IsNullOrWhiteSpace(displayName)
                    ? displayName.Trim()
                    : (!string.IsNullOrWhiteSpace(catModel?.DisplayName) ? catModel.DisplayName.Trim() : trimmedId);

                providerModels.Add(new AiModel
                {
                    Id = trimmedId,
                    Name = resolvedName,
                    ProviderId = pid,
                    ContextTokens = contextWindow > 0 ? contextWindow : (catModel is { ContextWindow: > 0 } ? catModel.ContextWindow : null),
                    MaxOutputTokens = maxOutput > 0 ? maxOutput : (catModel is { MaxOutputTokens: > 0 } ? catModel.MaxOutputTokens : null),
                    EffortLevels = effortLevels,
                    DefaultEffort = defaultEffort,
                });
            }

            // 优先级 1：该提供商在「设置 → 模型 → 自定义设置 → 模型目录」里保存的自定义模型目录
            if (profile?.CustomModels is { Count: > 0 } customModels)
            {
                foreach (var cm in customModels)
                    AddEntry(cm.Id, cm.DisplayName, cm.ContextWindow, cm.MaxOutputTokens, cm.SupportsReasoning, cm.ReasoningEfforts);
            }
            // 优先级 2：内置提供商默认模型目录
            else if (builtIn?.DefaultModels is { Count: > 0 } defaultModels)
            {
                foreach (var dm in defaultModels)
                    AddEntry(dm.Id, dm.DisplayName, dm.ContextWindow, dm.MaxOutputTokens, dm.SupportsReasoning, dm.ReasoningEfforts);
            }
            // 优先级 3：全量能力表里属于该提供商的模型
            else if (fullCatalog is { Count: > 0 })
            {
                foreach (var m in fullCatalog.Where(x => string.Equals(x.ProviderId, pid, StringComparison.OrdinalIgnoreCase)))
                    AddEntry(m.Id, m.DisplayName ?? m.Id, m.ContextWindow, m.MaxOutputTokens, m.SupportsReasoning, m.ReasoningEfforts);
            }

            // 兜底：profile.DefaultModel（支持逗号分隔）
            if (providerModels.Count == 0 && !string.IsNullOrWhiteSpace(profile?.DefaultModel))
            {
                foreach (var mid in profile.DefaultModel.Split([',', '，', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    AddEntry(mid, mid, 0, 0, null);
            }

            // 若当前活动模型属于此提供商但未列在上面，确保它出现在列表以便选择器高亮
            if (string.Equals(pid, activePid, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(config.Model)
                && !string.Equals(config.Model, "(未配置)", StringComparison.Ordinal))
            {
                AddEntry(config.Model, config.Model, config.ContextWindowTokens, config.MaxOutputTokens, null);
            }

            if (providerModels.Count == 0) continue;

            resultProviders.Add(new AiModelProvider
            {
                Id = pid,
                Name = providerNames[pid],
            });
            resultModels.AddRange(providerModels);
        }

        return (resultModels, resultProviders);
    }

    private static IReadOnlyList<ModelEffort>? BuildEffortLevels(
        IReadOnlyDictionary<string, string>? sdkEfforts,
        bool hasReasoning)
    {
        if (sdkEfforts is { Count: > 0 })
        {
            var mapped = new List<ModelEffort>();
            if (sdkEfforts.ContainsKey("low") || sdkEfforts.ContainsKey("minimal"))
                mapped.Add(ModelEffort.Low);
            if (sdkEfforts.ContainsKey("medium"))
                mapped.Add(ModelEffort.Medium);
            if (sdkEfforts.ContainsKey("high"))
                mapped.Add(ModelEffort.High);
            if (sdkEfforts.ContainsKey("xhigh"))
                mapped.Add(ModelEffort.ExtraHigh);
            if (sdkEfforts.ContainsKey("max"))
                mapped.Add(ModelEffort.Max);
            if (mapped.Count > 0)
                return mapped;
        }

        return hasReasoning
            ? [ModelEffort.Low, ModelEffort.Medium, ModelEffort.High]
            : null;
    }

    /// <summary>按模型 ID 推断是否支持推理档位（覆盖 GLM-5 / DeepSeek / Qwen3 / Claude 4 / Gemini 2.5 / o1-o4 / GPT-5 等）。</summary>
    public static bool InferSupportsReasoning(string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return false;
        var lower = modelId.Trim().ToLowerInvariant();
        return lower.Contains("reasoner", StringComparison.Ordinal)
            || lower.Contains("thinking", StringComparison.Ordinal)
            || lower.Contains("-r1", StringComparison.Ordinal)
            || lower.Contains("deepseek-r", StringComparison.Ordinal)
            || lower.Contains("deepseek-v3", StringComparison.Ordinal)
            || lower.Contains("deepseek-v4", StringComparison.Ordinal)
            || lower.Contains("glm-5", StringComparison.Ordinal)
            || lower.Contains("glm-4.5", StringComparison.Ordinal)
            || lower.Contains("glm-4.6", StringComparison.Ordinal)
            || lower.Contains("glm-4.7", StringComparison.Ordinal)
            || lower.Contains("qwen3", StringComparison.Ordinal)
            || lower.Contains("qwq", StringComparison.Ordinal)
            || lower.Contains("kimi-k2", StringComparison.Ordinal)
            || lower.Contains("claude-sonnet-4", StringComparison.Ordinal)
            || lower.Contains("claude-opus-4", StringComparison.Ordinal)
            || lower.Contains("claude-3-7", StringComparison.Ordinal)
            || lower.Contains("gemini-2.5", StringComparison.Ordinal)
            || lower.StartsWith("o1", StringComparison.Ordinal)
            || lower.StartsWith("o3", StringComparison.Ordinal)
            || lower.StartsWith("o4", StringComparison.Ordinal)
            || lower.StartsWith("gpt-5", StringComparison.Ordinal);
    }

    private static string FormatProviderDisplayName(string providerId, string? explicitName)
    {
        if (!string.IsNullOrWhiteSpace(explicitName))
            return explicitName.Trim();

        return providerId.Trim().ToLowerInvariant() switch
        {
            "deepseek" => "DeepSeek",
            "openai" => "OpenAI",
            "anthropic" => "Anthropic",
            "openrouter" => "OpenRouter",
            "google" => "Google",
            "minimax" => "MiniMax",
            "xai" => "xAI",
            _ => providerId,
        };
    }

    private static AiModel ToAiModel(ModelInfo m) => new()
    {
        Id = m.Id,
        Name = m.Id,
        ProviderId = m.ProviderId,
        ContextTokens = m.ContextWindow > 0 ? m.ContextWindow : null,
        MaxOutputTokens = m.MaxOutputTokens > 0 ? m.MaxOutputTokens : null,
    };
}
