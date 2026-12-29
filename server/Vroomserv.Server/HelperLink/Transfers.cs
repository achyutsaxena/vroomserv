using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Vroomserv.Server.HelperLink;

public class TransferFailedException(string message) : Exception(message);

/// <summary>Something the server asked Vroom Helper to upload, and what to do with the bytes.</summary>
public class Transfer(int userId, Func<Stream, CancellationToken, Task> consume)
{
    /// <summary>Whose helper it was sent to. No other can answer it.</summary>
    public int UserId { get; } = userId;

    private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _cancel = new();
    private int _claimed;

    /// <summary>What Vroom Helper said went wrong, once it has said so.</summary>
    public string? Reported { get; private set; }

    public void Report(string message)
    {
        Reported = message;
        Cancel(message);
    }

    public string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    /// <summary>The upload has begun.</summary>
    public Task Arrived => _arrived.Task;
    /// <summary>The upload was used completely, or failed.</summary>
    public Task Done => _done.Task;
    public bool HasArrived => _claimed != 0;

    public void Fail(string message)
    {
        var error = new TransferFailedException(message);
        _arrived.TrySetException(error);
        _done.TrySetException(error);
        _ = Done.Exception;   // observed here, so an ignored failure is not reported later
        _ = Arrived.Exception;
    }

    public void Cancel(string message)
    {
        Fail(message);
        _cancel.Cancel();
    }

    /// <summary>
    /// Refuses a late upload and waits until a current one has stopped using what the consumer writes to.
    /// Call once, after <see cref="Cancel"/>.
    /// </summary>
    public Task StopAsync() =>
        Interlocked.CompareExchange(ref _claimed, 1, 0) == 0 ? Task.CompletedTask : _finished.Task;

    /// <summary>Runs on the upload request. Returns false if the upload was already taken or refused.</summary>
    public async Task<bool> ReceiveAsync(Stream body, CancellationToken aborted)
    {
        if (Interlocked.Exchange(ref _claimed, 1) != 0) return false;
        try
        {
            if (_done.Task.IsCompleted) return false;
            _arrived.TrySetResult();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, _cancel.Token);
            await consume(body, linked.Token);
            _done.TrySetResult();
            return true;
        }
        catch (InvalidDataException e)
        {
            Fail(e.Message);
            throw;
        }
        catch
        {
            Fail("The transfer from Vroom Helper was interrupted.");
            throw;
        }
        finally { _finished.TrySetResult(); }
    }
}

public class Transfers
{
    private readonly ConcurrentDictionary<string, Transfer> _open = new();

    public Transfer Create(int userId, Func<Stream, CancellationToken, Task> consume)
    {
        var transfer = new Transfer(userId, consume);
        _open[transfer.Id] = transfer;
        return transfer;
    }

    public Transfer? Find(string id) => _open.GetValueOrDefault(id);

    public void Remove(Transfer transfer) => _open.TryRemove(transfer.Id, out _);

    /// <summary>The helper went away, so uploads that have not started never will.</summary>
    public void FailWaiting(int userId)
    {
        foreach (var transfer in _open.Values.Where(t => t.UserId == userId && !t.HasArrived))
            transfer.Fail("Vroom Helper disconnected.");
    }
}
