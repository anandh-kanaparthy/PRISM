using PRISM.Web.Options;

namespace PRISM.Web.Services.AI;

public enum ProviderVerificationState
{
    NotConfigured = 0,
    ConfiguredUntested = 1,
    VerifiedConnected = 2,
    VerificationFailed = 3
}

public record ProviderHealthSnapshot(
    AiProviderKind Provider,
    ProviderVerificationState State,
    string? Model,
    DateTimeOffset? CheckedAtUtc,
    long? LatencyMs,
    string? DiagnosticSummary);

public interface IProviderHealthTracker
{
    void RecordResult(AiProviderKind provider, string model, bool succeeded, long? latencyMs, string? summary);
    void Clear(AiProviderKind provider);
    ProviderHealthSnapshot? GetSnapshot(AiProviderKind provider);
    ProviderVerificationState GetEffectiveState(EffectiveProviderConfig config);
}

public class ProviderHealthTracker : IProviderHealthTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<AiProviderKind, ProviderHealthSnapshot> _snapshots = new();

    public void RecordResult(
        AiProviderKind provider,
        string model,
        bool succeeded,
        long? latencyMs,
        string? summary)
    {
        lock (_sync)
        {
            _snapshots[provider] = new ProviderHealthSnapshot(
                provider,
                succeeded
                    ? ProviderVerificationState.VerifiedConnected
                    : ProviderVerificationState.VerificationFailed,
                model,
                DateTimeOffset.UtcNow,
                latencyMs,
                summary);
        }
    }

    public void Clear(AiProviderKind provider)
    {
        lock (_sync)
        {
            _snapshots.Remove(provider);
        }
    }

    public ProviderHealthSnapshot? GetSnapshot(AiProviderKind provider)
    {
        lock (_sync)
        {
            return _snapshots.TryGetValue(provider, out var snapshot) ? snapshot : null;
        }
    }

    public ProviderVerificationState GetEffectiveState(EffectiveProviderConfig config)
    {
        if (!config.IsConfigured)
        {
            return ProviderVerificationState.NotConfigured;
        }

        lock (_sync)
        {
            if (_snapshots.TryGetValue(config.Kind, out var snapshot) &&
                string.Equals(snapshot.Model, config.Model, StringComparison.OrdinalIgnoreCase))
            {
                return snapshot.State;
            }
        }

        return ProviderVerificationState.ConfiguredUntested;
    }
}
