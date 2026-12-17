using CodeBac.Application.Common;
using CodeBac.Infrastructure.ContentManagement;
using CodeBac.Infrastructure.ContentManagement.Descriptors;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class ContentRegistryTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public ContentRegistryTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void ResolvesLesson()
    {
        using var scope = _factory.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        registry.RegisteredCanonicalTypes.Should().Contain("lesson");

        registry.Resolve("lesson").Should().BeOfType<LessonDescriptor>();
        registry.Resolve("lessons").Should().BeOfType<LessonDescriptor>();
        registry.Resolve(" LESSON ").Should().BeOfType<LessonDescriptor>();

        registry.TryResolve("lesson", out var found).Should().BeTrue();
        found.Should().NotBeNull();
        found!.CanonicalType.Should().Be("lesson");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("unknown-type")]
    public void UnsupportedType_Returns400(string? rawType)
    {
        using var scope = _factory.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();

        Action act = () => registry.Resolve(rawType);
        var ex = act.Should().Throw<ValidationAppException>().Which;
        ex.StatusCode.Should().Be(400);
        ex.ErrorCode.Should().Be(ErrorCodes.ValidationError);
        ex.Errors.Should().ContainKey("type");

        registry.TryResolve(rawType, out var descriptor).Should().BeFalse();
        descriptor.Should().BeNull();
    }
}

