namespace ScopePilot.Services;

public sealed record ClaudeModelOption(string Id, string Label)
{
    // Screen readers and UI automation read list items through ToString.
    public override string ToString() => Label;
}

public sealed record ClaudeEffortOption(string Id, string Label)
{
    public override string ToString() => Label;
}

// Model IDs follow the Claude API model table. Keep ids exact; never add date suffixes.
public static class ClaudeModelCatalog
{
    public const string DefaultModel = "claude-opus-5-5";
    // An empty effort sends no --effort, so the CLI applies its own default for the model.
    public const string DefaultEffort = "";

    public static IReadOnlyList<ClaudeModelOption> Models { get; } =
    [
        new("claude-opus-5-5", "Claude Opus 5.5（既定・推奨）"),
        new("claude-sonnet-5-5", "Claude Sonnet 5.5（高速・低コスト）"),
        new("claude-haiku-5-5", "Claude Haiku 5.5（最速・最低コスト）"),
        new("claude-fable-5-2", "Claude Fable 5.2（最高性能・高コスト）"),
        new("claude-fable-5-1", "Claude Fable 5.1（前の版・高コスト）")
    ];

    // Levels accepted by the Claude Code CLI --effort option. Which levels a model honors depends on the model.
    public static IReadOnlyList<ClaudeEffortOption> Efforts { get; } =
    [
        new(DefaultEffort, "モデルの既定（指定しない）"),
        new("low", "low（速い・浅い）"),
        new("medium", "medium"),
        new("high", "high（深い）"),
        new("xhigh", "xhigh（より深い）"),
        new("max", "max（最も深い・高コスト）")
    ];

    public static bool IsKnown(string? model) => Models.Any(x => string.Equals(x.Id, model, StringComparison.Ordinal));

    // Unknown or empty values (older project files, hand edits) fall back to the default.
    public static string Normalize(string? model) => IsKnown(model) ? model! : DefaultModel;

    public static string Label(string? model) => Models.FirstOrDefault(x => x.Id == Normalize(model))?.Label ?? DefaultModel;

    public static bool IsKnownEffort(string? effort) => Efforts.Any(x => string.Equals(x.Id, effort ?? DefaultEffort, StringComparison.Ordinal));

    public static string NormalizeEffort(string? effort) => IsKnownEffort(effort) ? effort ?? DefaultEffort : DefaultEffort;

    public static string EffortLabel(string? effort) => Efforts.First(x => x.Id == NormalizeEffort(effort)).Label;

    // Text for progress messages and run logs, e.g. "claude-fable-5-2 / effort high".
    public static string Describe(string? model, string? effort) =>
        NormalizeEffort(effort) is { Length: > 0 } level ? $"{Normalize(model)} / effort {level}" : $"{Normalize(model)} / effort モデル既定";
}
