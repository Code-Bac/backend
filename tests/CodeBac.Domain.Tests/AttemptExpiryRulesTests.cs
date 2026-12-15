using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class AttemptExpiryRulesTests
{
    [Fact]
    public void QuizAttempt_MarkExpired_SealsWithZeroScoreAndIsIdempotent()
    {
        var startedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var attempt = new QuizAttempt
        {
            Status = QuizAttemptStatus.InProgress,
            Score = 15,
            StartedAt = startedAt
        };

        attempt.IsExpiredAt(startedAt.AddMinutes(17), durationMinutes: 15, graceMinutes: 2).Should().BeFalse();
        attempt.IsExpiredAt(startedAt.AddMinutes(18), durationMinutes: 15, graceMinutes: 2).Should().BeTrue();

        var firstExpiry = startedAt.AddMinutes(20);
        attempt.MarkExpired(firstExpiry);
        attempt.Status.Should().Be(QuizAttemptStatus.Expired);
        attempt.Score.Should().Be(0);
        attempt.SubmittedAt.Should().Be(firstExpiry);

        attempt.MarkExpired(startedAt.AddMinutes(30));
        attempt.SubmittedAt.Should().Be(firstExpiry);
    }

    [Fact]
    public void QuizAttempt_MarkExpired_DoesNotOverwriteSubmittedAttempt()
    {
        var submittedAt = new DateTime(2026, 12, 1, 10, 10, 0, DateTimeKind.Utc);
        var attempt = new QuizAttempt
        {
            Status = QuizAttemptStatus.Submitted,
            Score = 20,
            StartedAt = submittedAt.AddMinutes(-10),
            SubmittedAt = submittedAt
        };

        attempt.MarkExpired(submittedAt.AddMinutes(30));

        attempt.Status.Should().Be(QuizAttemptStatus.Submitted);
        attempt.Score.Should().Be(20);
        attempt.SubmittedAt.Should().Be(submittedAt);
    }

    [Fact]
    public void MockExamAttempt_MarkExpired_SealsWithZeroScoreAndIsIdempotent()
    {
        var startedAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var attempt = new MockExamAttempt
        {
            Score = 25,
            StartedAt = startedAt
        };

        attempt.IsExpiredAt(startedAt.AddMinutes(61), durationMinutes: 60).Should().BeFalse();
        attempt.IsExpiredAt(startedAt.AddMinutes(62), durationMinutes: 60).Should().BeTrue();

        var firstExpiry = startedAt.AddMinutes(65);
        attempt.MarkExpired(firstExpiry);
        attempt.Score.Should().Be(0);
        attempt.SubmittedAt.Should().Be(firstExpiry);

        attempt.MarkExpired(startedAt.AddMinutes(75));
        attempt.SubmittedAt.Should().Be(firstExpiry);
    }
}

