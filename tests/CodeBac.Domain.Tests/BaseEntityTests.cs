using CodeBac.Domain.Entities;
using CodeBac.Domain.Enums;
using Xunit;

namespace CodeBac.Domain.Tests;

public class BaseEntityTests
{
    [Fact]
    public void BaseEntity_ShouldInitializeWithGuidAndUtcTime()
    {
        var user = new User
        {
            FullName = "Ahmed Student",
            Email = "student@codebac.com",
            Role = UserRole.Student
        };

        Assert.NotEqual(Guid.Empty, user.Id);
        Assert.True(user.CreatedAt <= DateTime.UtcNow);
        Assert.True(user.IsActive);
        Assert.Equal(UserRole.Student, user.Role);
    }
}

