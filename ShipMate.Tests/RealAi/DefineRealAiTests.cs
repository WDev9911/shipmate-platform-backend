using System.Text;
using AutoMapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using ShipMate.Application.Ai.Define;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Infrastructure.Services.Ai;
using Xunit.Abstractions;

namespace ShipMate.Tests.RealAi;

/// <summary>
/// Measures the DEFINE analysis against the real Gemini API, through the real code: prompt, schema, output validator
/// and the cleaning of acceptance criteria and questions (BE-2b, BE-2c). Calls made straight to the REST API skip
/// all of that, so their numbers say little about what users get.
///
/// It reads <c>Gemini:*</c> from ShipMate.API/appsettings.json and appsettings.Development.json (or the environment,
/// e.g. Gemini__ApiKey), never writes the key anywhere, and writes a report for a person to read to
/// SHIPMATE_REAL_AI_OUT (a folder; the temp folder by default). SHIPMATE_REAL_AI_RUNS sets the runs per product (3).
/// It only fails when no run of a scenario succeeds: the AI varies, and judging what it wrote is the reader's job.
/// </summary>
[Trait("Category", "RealAi")]
public class DefineRealAiTests
{
    private static readonly (string Name, string VisionPrompt)[] Products =
    [
        ("Phòng khám nha khoa Smile",
            "Khách hàng của tôi là phòng khám nha khoa Smile. Họ muốn một trang web để bệnh nhân xem danh sách nha sĩ, xem giờ khám còn trống và tự đặt lịch khám online thay vì gọi điện. Khách cũng nhắc tới nhắc lịch qua SMS, thanh toán online, chat với nha sĩ và dashboard doanh thu cho chủ phòng khám. Đội 2 người, làm MVP trong 2 tuần."),
        ("University library",
            "Students should be able to search the university library catalogue, borrow a book and see when it is due back. Librarians keep the catalogue up to date and approve loans. The library also asked about fines for late returns and a mobile app. Two developers, two weeks."),
        ("Quán cà phê gọi món tại bàn",
            "Một quán cà phê nhỏ muốn khách quét mã QR ở bàn để xem menu và gọi món, nhân viên pha chế thấy đơn mới và bấm báo đã xong. Chủ quán cũng muốn khách thanh toán online và tích điểm thành viên. Đội 2 người, 2 tuần."),
        ("Phòng gym đặt lớp tập",
            "Phòng gym muốn hội viên đặt chỗ các lớp tập nhóm như yoga, spinning theo lịch tuần; mỗi lớp có số chỗ giới hạn. Huấn luyện viên tạo lịch lớp. Phòng gym cũng nhắc tới nhắc lịch qua email và bán gói tập online. Đội 3 người, 3 tuần.")
    ];

    private readonly ITestOutputHelper _output;

    public DefineRealAiTests(ITestOutputHelper output) => _output = output;

    [RealAiFact]
    public async Task Measure_TheAcceptanceCriteria_OfSeveralProducts()
    {
        var report = new StringBuilder("# DEFINE with the real AI: acceptance criteria\n\n");
        var totals = new Totals();

        foreach (var (name, visionPrompt) in Products)
        {
            for (var run = 1; run <= RunsPerProduct; run++)
            {
                report.Append($"## {name}, run {run}\n\n");
                var result = await AnalyzeAsync(visionPrompt, new ProductDefinition(), null);
                totals.Add(result);
                Describe(report, result);
            }
        }

        report.Insert(report.ToString().IndexOf("## ", StringComparison.Ordinal), totals.Describe());
        Save("define-acceptance-criteria", report);
        Assert.True(totals.Succeeded > 0, "No analysis succeeded: see the report.");
    }

    // Decision (a): the developer answers the AI's questions and runs the analysis again. The answers should reach the
    // acceptance criteria of the features they are about; none should be asked again; the other criteria should stay.
    [RealAiFact]
    public async Task Measure_AnsweringTheQuestions_OnTheSmileClinic()
    {
        var report = new StringBuilder("# DEFINE with the real AI: answering the clarifying questions\n\n");
        var (_, visionPrompt) = Products[0];
        var succeeded = 0;

        for (var run = 1; run <= RunsPerProduct; run++)
        {
            report.Append($"## Run {run}\n\n");
            var definition = new ProductDefinition();
            var first = await AnalyzeAsync(visionPrompt, definition, null);
            report.Append("### First analysis\n\n");
            Describe(report, first);
            if (first.Error is not null)
            {
                continue;
            }

            var answered = first.Questions
                .Where(q => q.SuggestedAnswers.Count > 0)
                .Take(3)
                .Select(q => new AnsweredQuestionDto { Question = q.Question, Answer = q.SuggestedAnswers[0], FeatureName = q.FeatureName })
                .ToList();
            var criteriaBefore = definition.Features.ToDictionary(f => f.Id, f => f.AcceptanceCriteria);

            var second = await AnalyzeAsync(visionPrompt, definition, new AnalyzeProductDefinitionRequest { AnsweredQuestions = answered });
            report.Append("### Answers sent\n\n");
            foreach (var answer in answered)
            {
                report.Append($"- {answer.Question} → **{answer.Answer}** ({answer.FeatureName ?? "whole product"})\n");
            }

            report.Append("\n### Second analysis\n\n");
            Describe(report, second);
            if (second.Error is not null)
            {
                continue;
            }

            succeeded++;
            report.Append($"\nAnswers reported as not applied: {second.Unapplied}.\n");
            var askedAgain = second.Questions.Count(q => answered.Any(a =>
                string.Equals(a.Question.Trim(), q.Question.Trim(), StringComparison.OrdinalIgnoreCase)));
            var concerned = answered.Select(a => a.FeatureName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unrelatedChanged = definition.Features.Count(f =>
                !concerned.Contains(f.Name) && criteriaBefore.TryGetValue(f.Id, out var before) && before != f.AcceptanceCriteria);
            var askedAbout = definition.Features.Where(f => concerned.Contains(f.Name)).ToList();
            var askedChanged = askedAbout.Count(f =>
                criteriaBefore.TryGetValue(f.Id, out var before) && before != f.AcceptanceCriteria);
            report.Append($"\nAsked again word for word: {askedAgain}. Criteria changed on features no answer named: {unrelatedChanged}. ")
                .Append($"Criteria changed on features an answer was about: {askedChanged} of {askedAbout.Count}. ")
                .Append("Whether each answer reached the right criteria, and whether a question came back in other words, is for the reader to judge.\n\n");
        }

        Save("define-clarify", report);
        Assert.True(succeeded > 0, "No run got through both analyses: see the report.");
    }

    // ---------- running one analysis ----------

    private sealed record Result(
        IReadOnlyList<Feature> Features,
        IReadOnlyList<ClarifyingQuestionDto> Questions,
        DefineAcceptanceCriteriaReport? Cleaning,
        string? Error,
        int Unapplied = 0);

    private async Task<Result> AnalyzeAsync(string visionPrompt, ProductDefinition definition, AnalyzeProductDefinitionRequest? request)
    {
        var userId = Guid.NewGuid();
        var workspaceId = Guid.NewGuid();
        var guard = TestGuard.Create();
        guard.GetWorkspaceAsManagerAsync(userId, workspaceId).Returns(new Workspace { VisionPrompt = visionPrompt });
        var logger = new CleaningReportLogger();
        var service = new ProductDefinitionAnalysisService(
            Repository(definition), guard, Gateway(), Substitute.For<IMapper>(), logger);

        try
        {
            var response = await service.AnalyzeAsync(userId, workspaceId, request);
            return new Result(definition.Features.OrderBy(f => f.Position).ToList(), response.ClarifyingQuestions, logger.Report, null,
                response.UnappliedAnswers.Count);
        }
        catch (AppException ex)
        {
            return new Result([], [], logger.Report, ex.ErrorCode);
        }
    }

    // One repository per definition, so a second analysis of the same definition is a re-analysis.
    private readonly Dictionary<ProductDefinition, InMemoryDefinitions> _repositories = new();

    private InMemoryDefinitions Repository(ProductDefinition definition)
    {
        if (!_repositories.TryGetValue(definition, out var repository))
        {
            repository = new InMemoryDefinitions(definition, analyzedBefore: false);
            _repositories[definition] = repository;
        }

        return repository;
    }

    private static GeminiAiGateway Gateway()
    {
        var options = Configuration().GetSection(GeminiOptions.SectionName).Get<GeminiOptions>()
            ?? throw new InvalidOperationException("No Gemini section in the configuration.");
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new InvalidOperationException("Gemini:ApiKey is empty: set it in appsettings.Development.json or Gemini__ApiKey.");
        }

        var client = new HttpClient { BaseAddress = new Uri(options.BaseUrl), Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds) };
        return new GeminiAiGateway(client, Options.Create(options), Substitute.For<IAiCallLogWriter>(),
            NullLogger<GeminiAiGateway>.Instance, TimeProvider.System);
    }

    private static IConfiguration Configuration()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ShipMate.slnx")))
        {
            directory = directory.Parent;
        }

        var api = Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), "ShipMate.API");
        return new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(api, "appsettings.json"), optional: false)
            .AddJsonFile(Path.Combine(api, "appsettings.Development.json"), optional: true)
            .AddEnvironmentVariables()
            .Build();
    }

    private static int RunsPerProduct =>
        int.TryParse(Environment.GetEnvironmentVariable("SHIPMATE_REAL_AI_RUNS"), out var runs) && runs > 0 ? runs : 3;

    // ---------- the report ----------

    private sealed class Totals
    {
        public int Runs { get; private set; }
        public int Succeeded { get; private set; }
        private readonly Dictionary<string, int> _errors = new();
        private int _required, _requiredWithCriteria, _lines, _linesWithoutOpening, _questions;
        private int _leaked, _onNotRequired, _extra, _rewritten, _wrongLanguage, _technical, _tooLong;

        public void Add(Result result)
        {
            Runs++;
            if (result.Error is not null)
            {
                _errors[result.Error] = _errors.GetValueOrDefault(result.Error) + 1;
                return;
            }

            Succeeded++;
            foreach (var feature in result.Features.Where(f => f.AiVerdict != AiVerdict.NotRequired))
            {
                _required++;
                _requiredWithCriteria += feature.AcceptanceCriteria is null ? 0 : 1;
            }

            foreach (var line in result.Features.SelectMany(f => (f.AcceptanceCriteria ?? string.Empty).Split('\n')).Where(l => l.Length > 0))
            {
                _lines++;
                _linesWithoutOpening += line.StartsWith("- When ", StringComparison.Ordinal) || line.StartsWith("- Khi ", StringComparison.Ordinal) ? 0 : 1;
            }

            _questions += result.Questions.Count;
            if (result.Cleaning is { } cleaning)
            {
                _leaked += cleaning.LeakedEdgeCases;
                _onNotRequired += cleaning.EdgeCasesOnNotRequired;
                _extra += cleaning.ExtraEdgeCases;
                _rewritten += cleaning.OpeningsRewritten;
                _wrongLanguage += cleaning.WrongLanguageLines;
                _technical += cleaning.FeaturesWithTechnicalWords;
                _tooLong += cleaning.TooLong;
            }
        }

        public string Describe() =>
            $"""
            ## Totals

            - Runs: {Runs}, succeeded: {Succeeded}, failed: {string.Join(", ", _errors.Select(e => $"{e.Key} ×{e.Value}"))}
            - Features not marked not_required: {_required}, with acceptance criteria: {_requiredWithCriteria}
            - Criteria lines: {_lines}, not opening with "- Khi " or "- When ": {_linesWithoutOpening}
            - Clarifying questions: {_questions}
            - Cleaned: openings rewritten {_rewritten}, edge cases dropped as leaks {_leaked}, on not_required {_onNotRequired}, beyond the first {_extra}, criteria over 600 characters {_tooLong}
            - Only counted: lines in the wrong language {_wrongLanguage}, features with technical words {_technical}

            """;
    }

    private static void Describe(StringBuilder report, Result result)
    {
        if (result.Error is not null)
        {
            report.Append($"Failed: `{result.Error}`\n\n");
            return;
        }

        report.Append("| Feature | Verdict | Status | Acceptance criteria |\n|---|---|---|---|\n");
        foreach (var feature in result.Features)
        {
            var criteria = (feature.AcceptanceCriteria ?? "(none)").Replace("|", "\\|").Replace("\n", "<br>");
            report.Append($"| {feature.Name} | {feature.AiVerdict} | {feature.Status} | {criteria} |\n");
        }

        report.Append("\nQuestions:\n\n");
        foreach (var question in result.Questions)
        {
            report.Append($"- {question.Question} ({question.FeatureName ?? "whole product"}): {string.Join(" / ", question.SuggestedAnswers)}\n");
        }

        report.Append($"\nCleaning: {result.Cleaning?.ToString() ?? "nothing to clean"}\n\n");
    }

    private void Save(string name, StringBuilder report)
    {
        var folder = Environment.GetEnvironmentVariable("SHIPMATE_REAL_AI_OUT") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Path.GetTempPath(), "shipmate-real-ai");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss}.md");
        File.WriteAllText(path, report.ToString());
        _output.WriteLine($"Report: {path}");
    }

    // Keeps the cleaning report the service logs, so the counts come from the same place users' runs log them.
    private sealed class CleaningReportLogger : ILogger<ProductDefinitionAnalysisService>
    {
        public DefineAcceptanceCriteriaReport? Report { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> values
                && values.FirstOrDefault(v => v.Key == "Report").Value is DefineAcceptanceCriteriaReport report)
            {
                Report = report;
            }
        }
    }
}
