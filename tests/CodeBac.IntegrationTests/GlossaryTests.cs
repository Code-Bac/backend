using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Glossary;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using System.Net;
using Xunit;

namespace CodeBac.IntegrationTests;

public class GlossaryTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public GlossaryTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateAuthenticatedClient();
    }

    [Fact]
    public async Task Detail_Returns404WhenMissing()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var lesson = await SeedLessonAsync(db);
        var deletedLesson = await SeedLessonAsync(db, softDeletedLesson: true);
        var activeTerm = CreateTerm("خوارزمية", $"Algorithm_{Guid.NewGuid():N}", "خطوات لحل مشكلة", "Step-by-step procedure");
        var deletedTerm = CreateTerm("محذوف", $"DeletedTerm_{Guid.NewGuid():N}", "تعريف محذوف", "Deleted definition", isDeleted: true);

        db.GlossaryTerms.AddRange(activeTerm, deletedTerm);
        db.LessonGlossaryTerms.AddRange(
            new LessonGlossaryTerm { LessonId = lesson.Id, TermId = activeTerm.Id },
            new LessonGlossaryTerm { LessonId = deletedLesson.Id, TermId = activeTerm.Id });
        await db.SaveChangesAsync();

        // Active term returns 200 with detail and only active linked lesson IDs
        var okResp = await _client.GetAsync($"/api/v1/glossary/{activeTerm.Id}");
        okResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await okResp.Content.ReadFromJsonAsync<GlossaryTermDetailDto>(TestJson.Options);
        detail.Should().NotBeNull();
        detail!.Id.Should().Be(activeTerm.Id);
        detail.TermAr.Should().Be(activeTerm.TermAr);
        detail.TermEn.Should().Be(activeTerm.TermEn);
        detail.DefinitionAr.Should().Be(activeTerm.DefinitionAr);
        detail.DefinitionEn.Should().Be(activeTerm.DefinitionEn);
        detail.LessonIds.Should().Equal(lesson.Id);

        // Missing ID returns 404
        (await _client.GetAsync($"/api/v1/glossary/{Guid.NewGuid()}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Soft-deleted term returns 404
        (await _client.GetAsync($"/api/v1/glossary/{deletedTerm.Id}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task LessonFilter()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var lessonA = await SeedLessonAsync(db);
        var lessonB = await SeedLessonAsync(db);
        var deletedLesson = await SeedLessonAsync(db, softDeletedLesson: true);
        var lessonInDeletedUnit = await SeedLessonAsync(db, softDeletedUnit: true);

        var tag = Guid.NewGuid().ToString("N")[..8];
        var termA = CreateTerm($"متغير {tag}", $"Variable {tag}", "مكان للتخزين", "Named storage");
        var termB = CreateTerm($"دالة {tag}", $"Function {tag}", "كتلة برمجية", "Reusable block");
        var deletedLinked = CreateTerm($"محذوف {tag}", $"DeletedLinked {tag}", "محذوف", "Deleted", isDeleted: true);

        db.GlossaryTerms.AddRange(termA, termB, deletedLinked);
        db.LessonGlossaryTerms.AddRange(
            new LessonGlossaryTerm { LessonId = lessonA.Id, TermId = termA.Id },
            new LessonGlossaryTerm { LessonId = lessonA.Id, TermId = deletedLinked.Id },
            new LessonGlossaryTerm { LessonId = lessonB.Id, TermId = termB.Id },
            new LessonGlossaryTerm { LessonId = deletedLesson.Id, TermId = termA.Id },
            new LessonGlossaryTerm { LessonId = lessonInDeletedUnit.Id, TermId = termA.Id });
        await db.SaveChangesAsync();

        var resp = await _client.GetAsync($"/api/v1/glossary?lessonId={lessonA.Id}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var page = await resp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        page.Should().NotBeNull();
        page!.Items.Should().ContainSingle(t => t.Id == termA.Id);
        page.Items.Should().NotContain(t => t.Id == termB.Id);
        page.Items.Should().NotContain(t => t.Id == deletedLinked.Id);

        // Soft-deleted lesson or lesson inside a soft-deleted unit returns empty results
        var deletedLessonPage = await (await _client.GetAsync($"/api/v1/glossary?lessonId={deletedLesson.Id}"))
            .Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        deletedLessonPage!.Items.Should().BeEmpty();

        var deletedUnitLessonPage = await (await _client.GetAsync($"/api/v1/glossary?lessonId={lessonInDeletedUnit.Id}"))
            .Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        deletedUnitLessonPage!.Items.Should().BeEmpty();

        // Combined lessonId + search filter
        var combined = await _client.GetAsync($"/api/v1/glossary?lessonId={lessonA.Id}&search=variable");
        combined.StatusCode.Should().Be(HttpStatusCode.OK);
        var combinedPage = await combined.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        combinedPage!.Items.Should().ContainSingle(t => t.Id == termA.Id);
    }

    [Fact]
    public async Task Search_IsNormalised()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var tag = Guid.NewGuid().ToString("N")[..8];
        var term = CreateTerm(
            $"إِعْدادُ البَرْمَجَةِ {tag}",
            $"Polymorphism {tag}",
            $"تَعَدُّدُ الأَشْكَالِ {tag}",
            "Many forms in object-oriented design");
        var wildcardTerm = CreateTerm(
            $"معامل باقي القسمة {tag}",
            $"Modulo 100%_op {tag}",
            "باقي القسمة",
            "Remainder operator %");
        db.GlossaryTerms.AddRange(term, wildcardTerm);
        await db.SaveChangesAsync();

        // Arabic search without hamza/diacritics and with ه instead of ة
        var arResp = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString($"اعداد البرمجه {tag}")}");
        arResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var arPage = await arResp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        arPage!.Items.Should().Contain(t => t.Id == term.Id);

        // Arabic definition normalized search
        var defResp = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString($"تعدد الاشكال {tag}")}");
        defResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var defPage = await defResp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        defPage!.Items.Should().Contain(t => t.Id == term.Id);

        // Case-insensitive English search
        var enResp = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString($"pOlYmOrPhIsM {tag}")}");
        enResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var enPage = await enResp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        enPage!.Items.Should().Contain(t => t.Id == term.Id);

        // LIKE wildcards (% and _) are escaped and match literally rather than acting as wildcards
        var wildResp = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString($"100%_op {tag}")}");
        wildResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var wildPage = await wildResp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        wildPage!.Items.Should().ContainSingle(t => t.Id == wildcardTerm.Id);

        var barePercentPage = await (await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString("%")}"))
            .Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        barePercentPage!.Items.Should().NotContain(t => t.Id == term.Id);

        // Diacritics/tatweel-only search must NOT degrade to ILIKE '%%' matching arbitrary rows
        var tatweelPage = await (await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString("\u0640\u064E")}"))
            .Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        tatweelPage!.Items.Should().NotContain(t => t.Id == term.Id);
    }

    [Fact]
    public async Task SoftDeleted_IsExcluded()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

        var tag = Guid.NewGuid().ToString("N")[..8];
        var active = CreateTerm($"نشط {tag}", $"ActiveTerm {tag}", "تعريف نشط", "Active def");
        var deleted = CreateTerm($"محذوف {tag}", $"SoftDeletedTerm {tag}", "تعريف محذوف", "Soft deleted def", isDeleted: true);

        db.GlossaryTerms.AddRange(active, deleted);
        await db.SaveChangesAsync();

        var searchResp = await _client.GetAsync($"/api/v1/glossary?search={Uri.EscapeDataString(tag)}");
        searchResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var page = await searchResp.Content.ReadFromJsonAsync<PagedResult<GlossaryTermDto>>(TestJson.Options);
        page!.Items.Should().Contain(t => t.Id == active.Id);
        page.Items.Should().NotContain(t => t.Id == deleted.Id);

        (await _client.GetAsync($"/api/v1/glossary/{deleted.Id}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static GlossaryTerm CreateTerm(
        string termAr,
        string termEn,
        string defAr,
        string defEn,
        bool isDeleted = false) => new()
    {
        TermAr = termAr,
        TermEn = termEn,
        DefinitionAr = defAr,
        DefinitionEn = defEn,
        TermArNormalized = ArabicTextNormalizer.Normalize(termAr),
        DefinitionArNormalized = ArabicTextNormalizer.Normalize(defAr),
        IsDeleted = isDeleted,
        DeletedAt = isDeleted ? DateTime.UtcNow : null,
        CreatedAt = DateTime.UtcNow
    };

    private static async Task<Lesson> SeedLessonAsync(
        CodeBacDbContext db,
        bool softDeletedLesson = false,
        bool softDeletedUnit = false)
    {
        var subject = new Subject
        {
            TitleAr = "مادة C4",
            TitleEn = $"C4 Subject {Guid.NewGuid():N}",
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            SubjectId = subject.Id,
            TitleAr = "وحدة C4",
            TitleEn = "C4 Unit",
            OrderIndex = 1,
            IsDeleted = softDeletedUnit,
            DeletedAt = softDeletedUnit ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            UnitId = unit.Id,
            TitleAr = "درس C4",
            TitleEn = "C4 Lesson",
            OrderIndex = 1,
            IsDeleted = softDeletedLesson,
            DeletedAt = softDeletedLesson ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        db.Subjects.Add(subject);
        db.Units.Add(unit);
        db.Lessons.Add(lesson);
        await db.SaveChangesAsync();
        return lesson;
    }
}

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
