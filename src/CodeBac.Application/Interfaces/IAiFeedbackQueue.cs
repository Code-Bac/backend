namespace CodeBac.Application.Interfaces;

public interface IAiFeedbackQueue
{
    void Enqueue(Guid submissionId);
    IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct);
}

