using System.Threading.Channels;
using CodeBac.Application.Interfaces;

namespace CodeBac.Infrastructure.Services;

public class AiFeedbackQueue : IAiFeedbackQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions
    {
        SingleReader = false,
        SingleWriter = false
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

