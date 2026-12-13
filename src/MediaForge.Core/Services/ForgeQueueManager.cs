using MediaForge.Models;

namespace MediaForge.Services;

/// <summary>
/// UI-independent FIFO processing queue state manager shared across MediaForge frontends.
/// Tracks pending job order, active job identity, pause state, and deferred active-job removal.
/// </summary>
public sealed class ForgeQueueManager
{
    private readonly List<long> _pending = new();
    private readonly HashSet<long> _queuedIds = new();
    private readonly HashSet<long> _removeAfterStop = new();

    public MediaJob? ActiveJob { get; private set; }
    public bool IsPaused { get; set; }
    public int PendingCount => _pending.Count;

    public bool IsQueued(long jobId) => _queuedIds.Contains(jobId);
    public bool IsActive(long jobId) => ActiveJob?.Id == jobId;

    public void SetActive(MediaJob? job) => ActiveJob = job;

    public bool TogglePause()
    {
        IsPaused = !IsPaused;
        return IsPaused;
    }

    public bool TryEnqueue(MediaJob job)
    {
        if (job.Status == JobStatus.Completed || _queuedIds.Contains(job.Id) || IsActive(job.Id))
            return false;

        _pending.Add(job.Id);
        _queuedIds.Add(job.Id);
        return true;
    }

    public bool TryEnqueueId(long jobId)
    {
        if (_queuedIds.Contains(jobId) || IsActive(jobId))
            return false;

        _pending.Add(jobId);
        _queuedIds.Add(jobId);
        return true;
    }

    public bool TryDequeueNext(out long jobId)
    {
        if (_pending.Count == 0)
        {
            jobId = default;
            return false;
        }

        jobId = _pending[0];
        _pending.RemoveAt(0);
        _queuedIds.Remove(jobId);
        return true;
    }

    public void MoveUp(IEnumerable<long> selectedIds)
    {
        var ids = selectedIds.Where(_queuedIds.Contains).ToList();
        foreach (var id in ids)
        {
            var i = _pending.IndexOf(id);
            if (i > 0)
                (_pending[i - 1], _pending[i]) = (_pending[i], _pending[i - 1]);
        }
    }

    public void MoveDown(IEnumerable<long> selectedIds)
    {
        var ids = selectedIds.Where(_queuedIds.Contains).ToList();
        for (var k = ids.Count - 1; k >= 0; k--)
        {
            var i = _pending.IndexOf(ids[k]);
            if (i >= 0 && i < _pending.Count - 1)
                (_pending[i + 1], _pending[i]) = (_pending[i], _pending[i + 1]);
        }
    }

    public bool RemovePending(long jobId)
    {
        if (!_queuedIds.Remove(jobId))
            return false;
        _pending.Remove(jobId);
        return true;
    }

    public void MarkRemoveAfterStop(long jobId) => _removeAfterStop.Add(jobId);
    public bool ConsumeRemoveAfterStop(long jobId) => _removeAfterStop.Remove(jobId);

    public IReadOnlyDictionary<long, int> GetQueuePositions()
    {
        var map = new Dictionary<long, int>(_pending.Count);
        for (var i = 0; i < _pending.Count; i++)
            map[_pending[i]] = i + 1;
        return map;
    }
}
