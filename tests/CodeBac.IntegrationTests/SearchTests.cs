using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Search;
using CodeBac.Domain.Entities;
using CodeBac.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CodeBac.IntegrationTests;

public class SearchTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;

    public SearchTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EmptyQuery()
    {
        var client = _factory.CreateAuthenticatedClient();

        foreach (var uri in new[]
        {
            "/api/v1/search",
            "/api/v1/search?q=",
            "/api/v1/search?q=%20%20%20",
            "/api/v1/search?q=python&limit=0",
            "/api/v1/search?q=python&limit=51"
        })
        {
            var resp = await client.GetAsync(uri);
            resp.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"'{uri}' should fail validation");

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("code").GetString().Should().Be(ErrorCodes.ValidationError);
        }

        // Seed unrelated active content and confirm wildcard-only / tatweel-only queries do not match everything
        var unique = $"NoMatch_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var lesson = await SeedLessonAsync(db, $"درس {unique}", $"Lesson {unique}", "Content without wildcard");
            db.GlossaryTerms.Add(CreateTerm($"مصطلح {unique}", $"Term {unique}", "تعريف", "Definition without wildcard"));
            db.Exercises.Add(new Exercise
            {
                LessonId = lesson.Id,
                Title = $"Exercise {unique}",
                Description = "Solve without wildcard",
                SolutionCode = "print(1)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var pctResp = await client.GetAsync("/api/v1/search?q=%25");
        pctResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var pctResult = await pctResp.Content.ReadFromJsonAsync<SearchResultDto>(TestJson.Options);
        pctResult!.Lessons.Should().NotContain(l => l.TitleEn.Contains(unique));
        pctResult.GlossaryTerms.Should().NotContain(g => g.TermEn.Contains(unique));
        pctResult.Exercises.Should().NotContain(e => e.Title.Contains(unique));

        var tatweelResp = await client.GetAsync("/api/v1/search?q=" + Uri.EscapeDataString("\u0640\u0640"));
        tatweelResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var tatweelResult = await tatweelResp.Content.ReadFromJsonAsync<SearchResultDto>(TestJson.Options);
        tatweelResult!.GlossaryTerms.Should().NotContain(g => g.TermEn.Contains(unique));
    }

    [Fact]
    public async Task Categorisation()
    {
        var token = $"srch_{Guid.NewGuid():N}";
        Guid lessonId;
        Guid lesson2Id;
        Guid termId;
        Guid exerciseId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var lesson1 = await SeedLessonAsync(db, $"حلقة {token}", $"Loops {token}", $"Detailed intro to {token} iteration");
            var lesson2 = await SeedLessonAsync(db, $"دالة {token}", $"Functions {token}", $"Second hit for {token}");
            lessonId = lesson1.Id;
            lesson2Id = lesson2.Id;

            var term = CreateTerm(
                $"خَوارِزْمِيَّة {token}",
                $"Algorithm {token}",
                $"تَعْرِيفُ التَّكْرَارِ {token}",
                $"Definition matching {token}");
            db.GlossaryTerms.Add(term);
            termId = term.Id;

            var ex = new Exercise
            {
                LessonId = lesson1.Id,
                Title = $"Trace {token}",
                Description = $"Print numbers for {token}",
                SolutionCode = "print(1)",
                Difficulty = "Easy",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            };
            db.Exercises.Add(ex);
            exerciseId = ex.Id;

            await db.SaveChangesAsync();
        }

        // Works for any authenticated role (student, parent, etc.)
        var parentClient = _factory.CreateAuthenticatedClient(Guid.NewGuid(), role: "parent");
        var resp = await parentClient.GetAsync($"/api/v1/search?q={token}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var res = await resp.Content.ReadFromJsonAsync<SearchResultDto>(TestJson.Options);
        res.Should().NotBeNull();
        res!.Query.Should().Be(token);
        res.Lessons.Select(l => l.Id).Should().BeEquivalentTo(new[] { lessonId, lesson2Id });
        res.GlossaryTerms.Select(t => t.Id).Should().Equal(termId);
        res.Exercises.Select(e => e.Id).Should().Equal(exerciseId);
        res.TotalCount.Should().Be(res.Lessons.Count + res.GlossaryTerms.Count + res.Exercises.Count);

        // limit caps results per category
        var limitedResp = await parentClient.GetAsync($"/api/v1/search?q={token}&limit=1");
        limitedResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var limited = await limitedResp.Content.ReadFromJsonAsync<SearchResultDto>(TestJson.Options);
        limited!.Limit.Should().Be(1);
        limited.Lessons.Should().HaveCount(1);

        // Arabic diacritic-insensitive query matches normalized glossary term
        var arabicResp = await parentClient.GetAsync("/api/v1/search?q=" + Uri.EscapeDataString($"خوارزمية {token}"));
        arabicResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var arabic = await arabicResp.Content.ReadFromJsonAsync<SearchResultDto>(TestJson.Options);
        arabic!.GlossaryTerms.Select(t => t.Id).Should().Equal(termId);
    }

    [Fact]
    public async Task SoftDeleted_IsExcluded()
    {
        var token = $"delsearch_{Guid.NewGuid():N}";

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();

            // Soft-deleted lesson under active unit
            await SeedLessonAsync(db, $"محذوف {token}", $"DeletedLesson {token}", token, softDeletedLesson: true);

            // Active lesson under soft-deleted unit
            var activeInDeletedUnit = await SeedLessonAsync(db, $"وحدة محذوفة {token}", $"DeletedUnitLesson {token}", token, softDeletedUnit: true);

            // Active lesson under soft-deleted subject
            await SeedLessonAsync(db, $"مادة محذوفة {token}", $"DeletedSubjectLesson {token}", token, softDeletedSubject: true);

            // Soft-deleted glossary term
            db.GlossaryTerms.Add(CreateTerm($"مصطلح {token}", $"DeletedTerm {token}", token, token, isDeleted: true));

            // Soft-deleted exercise under active lesson
            var activeLesson = await SeedLessonAsync(db, "درس نشط", "Active Lesson", "Safe content");
            db.Exercises.Add(new Exercise
            {
                LessonId = activeLesson.Id,
                Title = $"DeletedExercise {token}",
                Description = token,
                SolutionCode = "print(0)",
                OrderIndex = 1,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });

            // Exercise under soft-deleted parent chain
            db.Exercises.Add(new Exercise
            {
                LessonId = activeInDeletedUnit.Id,
                Title = $"OrphanExercise {token}",
                Description = token,
                SolutionCode = "print(0)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });

            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient();
        var resp = await client.GetAsync($"/api/v1/search?q={token}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await resp.Content.ReadFromJsonAsync<SearchResultDto>(TestJson.Options);
        result.Should().NotBeNull();
        result!.Lessons.Should().BeEmpty();
        result.GlossaryTerms.Should().BeEmpty();
        result.Exercises.Should().BeEmpty();
        result.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task LatencyBudget()
    {
        var token = $"perf_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CodeBacDbContext>();
            var lesson = await SeedLessonAsync(db, $"أداء {token}", $"Latency {token}", $"Benchmarking {token}");
            db.GlossaryTerms.Add(CreateTerm($"أداء {token}", $"Perf {token}", "تعريف", "Latency target check"));
            db.Exercises.Add(new Exercise
            {
                LessonId = lesson.Id,
                Title = $"PerfEx {token}",
                Description = "Latency exercise",
                SolutionCode = "print(1)",
                OrderIndex = 1,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var client = _factory.CreateAuthenticatedClient();

        // Warm up EF query compilation / connection pool
        (await client.GetAsync($"/api/v1/search?q={token}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var sw = Stopwatch.StartNew();
        var resp = await client.GetAsync($"/api/v1/search?q={token}");
        sw.Stop();

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        sw.Elapsed.Should().BeLessThan(TimeSpan.FromMilliseconds(1000));
    }

    private static GlossaryTerm CreateTerm(
        string termAr,
        string termEn,
        string defAr,
        string defEn,
        bool isDeleted = false) =>
        new()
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
        string titleAr,
        string titleEn,
        string content,
        bool softDeletedLesson = false,
        bool softDeletedUnit = false,
        bool softDeletedSubject = false)
    {
        var subject = new Subject
        {
            Id = Guid.NewGuid(),
            TitleAr = "مادة",
            TitleEn = $"Subject {Guid.NewGuid():N}",
            IsDeleted = softDeletedSubject,
            DeletedAt = softDeletedSubject ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            SubjectId = subject.Id,
            TitleAr = "وحدة",
            TitleEn = "Unit",
            OrderIndex = 1,
            IsDeleted = softDeletedUnit,
            DeletedAt = softDeletedUnit ? DateTime.UtcNow : null,
            CreatedAt = DateTime.UtcNow
        };
        var lesson = new Lesson
        {
            Id = Guid.NewGuid(),
            UnitId = unit.Id,
            TitleAr = titleAr,
            TitleEn = titleEn,
            Content = content,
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

