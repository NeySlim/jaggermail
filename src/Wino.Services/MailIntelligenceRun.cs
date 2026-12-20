#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using Wino.Core.Domain.Models.SemanticIndexing;

namespace Wino.Services;

/// <summary>
/// The in-memory state of one account's classification run: counts for the progress card, how it ended, and the
/// messages whose artifacts changed since the last announcement.
/// </summary>
internal sealed class MailIntelligenceRun(Guid accountId, int selected)
{
    private readonly Lock _gate = new();
    private HashSet<string> _changed = new(StringComparer.Ordinal);
    private long _lastPublishedTicks;
    private bool _dirty = true;

    public Guid AccountId { get; } = accountId;
    public int Selected { get; private set; } = selected;
    public int Processed { get; private set; }
    public int Failed { get; private set; }
    public MailIntelligenceJobStatus Status { get; private set; } = MailIntelligenceJobStatus.Running;
    public string? ErrorMessage { get; private set; }

    public void SetSelected(int count) => Mutate(() => Selected = count);

    public void Skip(int count)
    {
        if (count > 0)
        {
            Mutate(() => Selected = Math.Max(0, Selected - count));
        }
    }

    public void BatchDone(IReadOnlyList<string> classified, int failed) => Mutate(() =>
    {
        Processed += classified.Count;
        Failed += failed;
        _changed.UnionWith(classified);
    });

    public void Finish(MailIntelligenceJobStatus status, string? errorMessage) => Mutate(() =>
    {
        Status = status;
        ErrorMessage = errorMessage;
    });

    public HashSet<string> TakeChangedMessages()
    {
        lock (_gate)
        {
            var changed = _changed;
            _changed = new HashSet<string>(StringComparer.Ordinal);
            return changed;
        }
    }

    public MailIntelligenceJobSnapshot? TryTakeSnapshot(bool force, TimeSpan interval)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow.Ticks;
            if (!force && (!_dirty || now - _lastPublishedTicks < interval.Ticks))
            {
                return null;
            }

            _dirty = false;
            _lastPublishedTicks = now;
            return new MailIntelligenceJobSnapshot(AccountId, Status, Selected, Processed, Failed, ErrorMessage);
        }
    }

    private void Mutate(Action change)
    {
        lock (_gate)
        {
            change();
            _dirty = true;
        }
    }
}
