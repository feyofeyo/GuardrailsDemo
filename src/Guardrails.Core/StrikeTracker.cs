using System.Collections.Concurrent;

namespace Guardrails.Core;

/// <summary>
/// Cuenta bloqueos por usuario. Quien insiste en probar los límites
/// (ej. 3 bloqueos en 24 h) queda suspendido. En producción: Redis o tabla SQL.
/// </summary>
public sealed class StrikeTracker(int maxStrikes = 3, TimeSpan? window = null, TimeProvider? clock = null)
{
    private readonly TimeSpan _window = window ?? TimeSpan.FromHours(24);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _strikes = new();

    public void AddStrike(string userId)
    {
        var list = _strikes.GetOrAdd(userId, _ => []);
        lock (list) list.Add(_clock.GetUtcNow());
    }

    public bool IsSuspended(string userId)
    {
        if (!_strikes.TryGetValue(userId, out var list)) return false;
        var since = _clock.GetUtcNow() - _window;
        lock (list)
        {
            list.RemoveAll(t => t < since);
            return list.Count >= maxStrikes;
        }
    }
}
