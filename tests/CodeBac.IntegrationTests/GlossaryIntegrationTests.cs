using System.Net;
using System.Net.Http.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodeBac.IntegrationTests;

public class GlossaryIntegrationTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public GlossaryIntegrationTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateAuthenticatedClient();
    }

    private async Task<CodeBacDbContext> GetDbContextAsync()
    {
        var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(1, 0)]
    [InlineData(1, -5)]
    public async Task GetGlossary_WithInvalidPagination_Returns400BadRequest(int page, int pageSize)
    {
        // Act
        var response = await _client.GetAsync($"/api/v1/glossary?page={page}&pageSize={pageSize}");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var content = await response.Content.ReadAsStringAsync();
        content.Should().Contain(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task GetGlossary_WithPageSizeAt100_Succeeds_AndAboveCapReturns400()
    {
        var okResponse = await _client.GetAsync("/api/v1/glossary?page=1&pageSize=100");
        okResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await okResponse.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>();
        result.Should().NotBeNull();
        result!.PageSize.Should().Be(100);

        var overCapResponse = await _client.GetAsync("/api/v1/glossary?page=1&pageSize=101");
        overCapResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await overCapResponse.Content.ReadAsStringAsync()).Should().Contain(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task GetGlossary_WithArabicAndEnglishSearch_ReturnsAccurateMatches()
    {
        await using var db = await GetDbContextAsync();

        var uniquePrefix = Guid.NewGuid().ToString("N")[..6];
        var termAr = $"مُعَلِّمُ البَرْمَجَةِ {uniquePrefix}";
        var termEn = $"Coding Instructor {uniquePrefix}";

        var term = new GlossaryTerm
        {
            Id = Guid.NewGuid(),
            TermAr = termAr,
            TermEn = termEn,
            DefinitionAr = "شخص يقوم بتعليم كتابة الأكواد.",
            DefinitionEn = "A person who teaches software coding.",
            TermArNormalized = ArabicTextNormalizer.Normalize(termAr),
            DefinitionArNormalized = ArabicTextNormalizer.Normalize("شخص يقوم بتعليم كتابة الأكواد."),
            IsDeleted = false,
            CreatedAt = DateTime.UtcNow
        };
        db.GlossaryTerms.Add(term);
        await db.SaveChangesAsync();

        // 1. Search with unnormalized Arabic search token (Taa Marbuta, diacritics variation)
        var searchArabic = $"معلم البرمجه {uniquePrefix}";
        var arabicResponse = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString(searchArabic)}");
        arabicResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var arabicResult = await arabicResponse.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>();
        arabicResult.Should().NotBeNull();
        arabicResult!.Items.Should().Contain(t => t.Id == term.Id);

        // 2. Search with English token
        var searchEnglish = $"Coding Instructor {uniquePrefix}";
        var englishResponse = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString(searchEnglish)}");
        englishResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var englishResult = await englishResponse.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>();
        englishResult.Should().NotBeNull();
        englishResult!.Items.Should().Contain(t => t.Id == term.Id);
    }
}
