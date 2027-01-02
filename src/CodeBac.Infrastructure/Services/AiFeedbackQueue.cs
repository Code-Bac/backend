using System.Threading.Channels;
using CodeBac.Application.Interfaces;

namespace CodeBac.Infrastructure.Services;

public class AiFeedbackQueue : IAiFeedbackQueue
{
    // Bounded channel prevents unbounded memory growth if DB/worker stalls;
    // the DB table is the durable queue and PeriodicSweepAsync drains any dropped signals.
    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(1024)
    {
        SingleReader = false,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropWrite
    });

    public void Enqueue(Guid submissionId)
    {
        _channel.Writer.TryWrite(submissionId);
    }

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct)
    {
        return _channel.Reader.ReadAllAsync(ct);
    }
}
