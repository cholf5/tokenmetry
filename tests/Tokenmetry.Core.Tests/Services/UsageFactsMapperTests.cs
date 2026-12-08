namespace Tokenmetry.Core.Tests.Services;

using Tokenmetry.Core.Models;
using Tokenmetry.Core.Services;

public class UsageFactsMapperTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    [Fact]
    public void ToUsageFacts_AggregatesSameDayAgentModelProject()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, inputTokens: 100, outputTokens: 50, costUsd: 0.5m, cacheCreation5m: 10),
            CreateRecord(day: 19, hour: 20, inputTokens: 200, outputTokens: 70, costUsd: 0.25m, cacheCreation5m: 15)
        }, Utc);

        facts.Should().ContainSingle();
        var fact = facts[0];
        fact.Day.Should().Be("2026-06-19");
        fact.Grain.Should().Be(UsageFactGrain.Full);
        fact.Agent.Should().Be("Claude Code");
        fact.Model.Should().Be("claude-sonnet-4");
        fact.Project.Should().Be("C:/fixtures/dev/project-a");
        fact.InputTokens.Should().Be(300);
        fact.OutputTokens.Should().Be(120);
        fact.CacheCreationTokens.Should().Be(25);
        fact.CacheCreationEphemeral5mTokens.Should().Be(25);
        fact.CacheCreationEphemeral1hTokens.Should().Be(0);
        fact.CacheReadTokens.Should().Be(0);
        fact.TotalTokens.Should().Be(445);
        fact.CostUsd.Should().Be(0.75m);
    }

    [Fact]
    public void ToUsageFacts_SeparatesByEveryDimension()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, model: "claude-sonnet-4"),
            CreateRecord(day: 19, hour: 9, model: "claude-opus-4"),
            CreateRecord(day: 20, hour: 8, model: "claude-sonnet-4"),
            CreateRecord(day: 19, hour: 8, model: "claude-sonnet-4", project: "C:/fixtures/dev/project-b")
        }, Utc);

        facts.Should().HaveCount(4);
        facts.Select(fact => (fact.Day, fact.Model, fact.Project)).Should().OnlyHaveUniqueItems();
        facts.Should().OnlyContain(fact => fact.Grain == UsageFactGrain.Full);
    }

    /// <summary>
    /// I-036 三元组：provider 进入 full 粒度分组键——同一模型经不同 provider 使用分成两行；
    /// 适配器读到的 provider 优先，缺省由模型名的 provider 前缀推导，都没有则空串（未检测）。
    /// </summary>
    [Fact]
    public void ToUsageFacts_SplitsRowsByProviderAndInfersFromModelPrefix()
    {
        var observed = CreateRecord(day: 19, hour: 8, inputTokens: 100, outputTokens: 0);
        observed.Provider = "zai";
        var inferred = CreateRecord(day: 19, hour: 9, inputTokens: 200, outputTokens: 0, model: "openrouter/glm-4.6");
        var undetected = CreateRecord(day: 19, hour: 10, inputTokens: 300, outputTokens: 0);

        var facts = UsageFactsMapper.ToUsageFacts(new[] { observed, inferred, undetected }, Utc);

        facts.Should().HaveCount(3, "同一天同一模型但 provider 不同 → 三行");
        facts.Single(fact => fact.Provider == "zai").InputTokens.Should().Be(100);
        facts.Single(fact => fact.Provider == "openrouter").InputTokens.Should().Be(200,
            "适配器没给 provider 时由模型名的前缀推导（观测值优先）");
        facts.Single(fact => fact.Provider == string.Empty).InputTokens.Should().Be(300,
            "都检测不到就是空串，绝不按模型名猜厂商");
    }

    /// <summary>
    /// 宿主维度与引擎正交：同一引擎同一天经不同宿主（Cindy / 直接用 CLI）产生的用量必须分行，
    /// 否则一个宿主的行会被 upsert 覆盖另一个。
    /// </summary>
    [Fact]
    public void ToUsageFacts_SplitsRowsByHost()
    {
        var viaCindy = CreateRecord(day: 19, hour: 8, inputTokens: 100);
        viaCindy.Host = "Cindy";
        viaCindy.SessionId = "s-cindy";
        var viaCli = CreateRecord(day: 19, hour: 9, inputTokens: 200);
        viaCli.SessionId = "s-cli";

        var facts = UsageFactsMapper.ToUsageFacts(new[] { viaCindy, viaCli }, Utc);

        facts.Should().HaveCount(2, "同一引擎同一天的用量按宿主分行");
        facts.Single(fact => fact.Host == "Cindy").InputTokens.Should().Be(100);
        facts.Single(fact => fact.Host == string.Empty).InputTokens.Should().Be(200);
    }

    [Fact]
    public void ToUsageFacts_NullModelFallsBackToEmptyAndNullCostStaysNull()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, model: null, costUsd: null)
        }, Utc);

        var fact = facts.Single();
        fact.Model.Should().BeEmpty();
        fact.CostUsd.Should().BeNull();
    }

    [Fact]
    public void ToUsageFacts_MixedKnownCostsSumsKnownOnesOnly()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, costUsd: 0.5m),
            CreateRecord(day: 19, hour: 9, costUsd: null)
        }, Utc);

        facts.Single().CostUsd.Should().Be(0.5m);
    }

    [Fact]
    public void ToUsageFacts_BucketsDayInConfiguredTimeZone()
    {
        var record = CreateRecord(day: 19, hour: 23, minute: 30);
        var plusEight = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");

        UsageFactsMapper.ToUsageFacts(new[] { record }, Utc).Single().Day.Should().Be("2026-06-19");
        UsageFactsMapper.ToUsageFacts(new[] { record }, plusEight).Single().Day.Should().Be("2026-06-20");
    }

    [Fact]
    public void ToSessionFacts_GroupsBySessionWithRangeDominantModelAndCost()
    {
        var facts = UsageFactsMapper.ToSessionFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, sessionId: "session-1", model: "claude-sonnet-4", costUsd: 0.5m, inputTokens: 100),
            CreateRecord(day: 19, hour: 9, sessionId: "session-1", model: "claude-opus-4", costUsd: null, inputTokens: 300),
            CreateRecord(day: 19, hour: 8, sessionId: "session-2", model: "claude-sonnet-4", costUsd: 0.25m)
        });

        facts.Should().HaveCount(2);

        var session1 = facts.Single(fact => fact.SessionId == "session-1");
        session1.Agent.Should().Be("Claude Code");
        session1.Project.Should().Be("C:/fixtures/dev/project-a");
        session1.DominantModel.Should().Be("claude-opus-4");
        session1.FirstSeenAt.Should().Be(new DateTimeOffset(2026, 6, 19, 8, 0, 0, TimeSpan.Zero));
        session1.LastSeenAt.Should().Be(new DateTimeOffset(2026, 6, 19, 9, 0, 0, TimeSpan.Zero));
        session1.InputTokens.Should().Be(400);
        session1.CostUsd.Should().Be(0.5m);

        var session2 = facts.Single(fact => fact.SessionId == "session-2");
        session2.DominantModel.Should().Be("claude-sonnet-4");
        session2.CostUsd.Should().Be(0.25m);
    }

    [Fact]
    public void ToSessionFacts_AllCostsUnknownStaysNull()
    {
        var facts = UsageFactsMapper.ToSessionFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, sessionId: "session-1", costUsd: null)
        });

        facts.Single().CostUsd.Should().BeNull();
    }

    [Fact]
    public void ToSessionFacts_CarriesHost()
    {
        var record = CreateRecord(day: 19, hour: 8, sessionId: "session-1");
        record.Host = "Cindy";

        UsageFactsMapper.ToSessionFacts(new[] { record }).Single().Host.Should().Be("Cindy");
    }

    [Fact]
    public void ToUsageFacts_FillsProjectDisplayNameFromPathLastSegment()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, project: "C:/fixtures/dev/project-a"),
            CreateRecord(day: 19, hour: 9, project: "project-b\\sub"),
            CreateRecord(day: 19, hour: 10, project: "encoded-project")
        }, Utc);

        facts.Single(fact => fact.Project == "C:/fixtures/dev/project-a").ProjectDisplayName.Should().Be("project-a");
        facts.Single(fact => fact.Project == "project-b\\sub").ProjectDisplayName.Should().Be("sub");
        facts.Single(fact => fact.Project == "encoded-project").ProjectDisplayName.Should().Be("encoded-project");
    }

    [Fact]
    public void ToUsageFacts_BlankProjectKeepsEmptyDisplayName()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, project: "  ")
        }, Utc);

        facts.Single().ProjectDisplayName.Should().BeEmpty();
    }

    [Fact]
    public void ToSessionFacts_FillsProjectDisplayNameFromPathLastSegment()
    {
        var facts = UsageFactsMapper.ToSessionFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, sessionId: "session-1", project: "C:/fixtures/dev/project-a")
        });

        facts.Single().ProjectDisplayName.Should().Be("project-a");
    }

    [Fact]
    public void FromDailySummaries_DecomposesToGrainFacts()
    {
        var facts = UsageFactsMapper.FromDailySummaries(new[]
        {
            new DailyUsageSummary
            {
                Date = "2026-06-19",
                TotalCostUsd = 3m,
                TotalTokens = 3000,
                InputTokens = 1500,
                OutputTokens = 700,
                CacheCreationTokens = 400,
                CacheReadTokens = 400,
                Agents = new List<AgentBreakdown> { new() { Agent = "Claude Code" } },
                Models = new List<ModelBreakdown>
                {
                    new() { Model = "claude-sonnet-4", CostUsd = 1m, TotalTokens = 1000 },
                    new() { Model = "claude-opus-4", CostUsd = 2m, TotalTokens = 2000 }
                },
                Projects = new List<ProjectBreakdown>
                {
                    new() { Project = "C:/fixtures/dev/project-a", DisplayName = "project-a", CostUsd = 3m, TotalTokens = 3000 }
                }
            }
        });

        facts.Should().HaveCount(5); // 1 day + 1 agent + 2 models + 1 project

        var dayFact = facts.Single(fact => fact.Grain == UsageFactGrain.Day);
        dayFact.Day.Should().Be("2026-06-19");
        dayFact.InputTokens.Should().Be(1500);
        dayFact.OutputTokens.Should().Be(700);
        dayFact.CacheCreationTokens.Should().Be(400);
        dayFact.CacheReadTokens.Should().Be(400);
        dayFact.TotalTokens.Should().Be(3000);
        dayFact.CostUsd.Should().Be(3m);

        var agentFact = facts.Single(fact => fact.Grain == UsageFactGrain.Agent);
        agentFact.Agent.Should().Be("Claude Code");
        agentFact.TotalTokens.Should().Be(0);

        var modelFacts = facts.Where(fact => fact.Grain == UsageFactGrain.Model).ToList();
        modelFacts.Select(fact => fact.Model).Should().Equal("claude-sonnet-4", "claude-opus-4");
        modelFacts.Single(fact => fact.Model == "claude-opus-4").CostUsd.Should().Be(2m);
        modelFacts.Single(fact => fact.Model == "claude-opus-4").TotalTokens.Should().Be(2000);

        var projectFact = facts.Single(fact => fact.Grain == UsageFactGrain.Project);
        projectFact.Project.Should().Be("C:/fixtures/dev/project-a");
        projectFact.ProjectDisplayName.Should().Be("project-a");
        projectFact.CostUsd.Should().Be(3m);
    }

    [Fact]
    public void FromDailySummaries_SkipsBlankKeys()
    {
        var facts = UsageFactsMapper.FromDailySummaries(new[]
        {
            new DailyUsageSummary
            {
                Date = "2026-06-19",
                TotalCostUsd = 1m,
                TotalTokens = 100,
                Agents = new List<AgentBreakdown> { new() { Agent = " " } },
                Models = new List<ModelBreakdown> { new() { Model = "" } },
                Projects = new List<ProjectBreakdown> { new() { Project = "" } }
            }
        });

        facts.Select(fact => fact.Grain).Should().Equal(UsageFactGrain.Day);
    }

    [Fact]
    public void DailySummaryFacts_RebuildIsLossless()
    {
        var original = new List<DailyUsageSummary>
        {
            new()
            {
                Date = "2026-06-19",
                TotalCostUsd = 3m,
                TotalTokens = 3000,
                InputTokens = 1500,
                OutputTokens = 700,
                CacheCreationTokens = 400,
                CacheReadTokens = 400,
                Agents = new List<AgentBreakdown> { new() { Agent = "Claude Code" }, new() { Agent = "zcode" } },
                Models = new List<ModelBreakdown>
                {
                    new() { Model = "claude-sonnet-4", CostUsd = 1m, TotalTokens = 1000 },
                    new() { Model = "claude-opus-4", CostUsd = 2m, TotalTokens = 2000 }
                },
                Projects = new List<ProjectBreakdown>
                {
                    new() { Project = "C:/fixtures/dev/project-a", DisplayName = "project-a", CostUsd = 3m, TotalTokens = 3000 }
                }
            }
        };

        var rebuilt = UsageFactsMapper.ToDailySummaries(UsageFactsMapper.FromDailySummaries(original));

        rebuilt.Should().HaveCount(1);
        var summary = rebuilt[0];
        summary.Date.Should().Be("2026-06-19");
        summary.TotalCostUsd.Should().Be(3m);
        summary.TotalTokens.Should().Be(3000);
        summary.InputTokens.Should().Be(1500);
        summary.OutputTokens.Should().Be(700);
        summary.CacheCreationTokens.Should().Be(400);
        summary.CacheReadTokens.Should().Be(400);
        summary.Agents.Select(agent => agent.Agent).Should().Equal("Claude Code", "zcode");
        summary.Models.Should().BeEquivalentTo(original[0].Models);
        summary.Projects.Should().BeEquivalentTo(original[0].Projects);
    }

    [Fact]
    public void ToDailySummaries_AggregatesFullGrainFactsIntoBreakdowns()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 19, hour: 8, model: "claude-sonnet-4", costUsd: 0.5m, inputTokens: 100),
            CreateRecord(day: 19, hour: 9, model: "claude-sonnet-4", costUsd: 0.25m, inputTokens: 100),
            CreateRecord(day: 19, hour: 9, model: "claude-opus-4", costUsd: 1m, inputTokens: 400, project: "C:/fixtures/dev/project-b")
        }, Utc);

        var summaries = UsageFactsMapper.ToDailySummaries(facts);

        summaries.Should().ContainSingle();
        var summary = summaries[0];
        summary.Date.Should().Be("2026-06-19");
        summary.TotalCostUsd.Should().Be(1.75m);
        summary.TotalTokens.Should().Be(675); // 2×(100+15+10) + (400+15+10)
        summary.InputTokens.Should().Be(600);
        summary.OutputTokens.Should().Be(45);
        summary.CacheCreationTokens.Should().Be(30);
        summary.Agents.Should().ContainSingle().Which.Agent.Should().Be("Claude Code");
        summary.Models.Select(model => (model.Model, model.CostUsd)).Should().Equal(
            ("claude-opus-4", 1m),
            ("claude-sonnet-4", 0.75m));
        summary.Projects.Select(project => project.Project).Should().Equal("C:/fixtures/dev/project-a", "C:/fixtures/dev/project-b");
    }

    [Fact]
    public void ToDailySummaries_OrdersByDateDescending()
    {
        var facts = UsageFactsMapper.ToUsageFacts(new[]
        {
            CreateRecord(day: 18, hour: 8),
            CreateRecord(day: 20, hour: 8),
            CreateRecord(day: 19, hour: 8)
        }, Utc);

        var summaries = UsageFactsMapper.ToDailySummaries(facts);

        summaries.Select(summary => summary.Date).Should().Equal("2026-06-20", "2026-06-19", "2026-06-18");
    }

    [Fact]
    public void ToDailySummaries_SkipsBlankDays()
    {
        var facts = new List<UsageFact> { new() { Day = "", TotalTokens = 100 } };

        var summaries = UsageFactsMapper.ToDailySummaries(facts);

        summaries.Should().BeEmpty();
    }

    [Fact]
    public void ToDailySummaries_MixedGrainSameDayPrefersFullGrainRows()
    {
        // 同日混源（full 粒度来自统一记录聚合，分解行来自 CLI 源）：full 优先，避免重复计数
        var facts = new List<UsageFact>
        {
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Day, TotalTokens = 1000, CostUsd = 1m },
            new() { Day = "2026-06-19", Grain = UsageFactGrain.Model, Model = "claude-opus-4", TotalTokens = 1000, CostUsd = 1m },
            new()
            {
                Day = "2026-06-19",
                Grain = UsageFactGrain.Full,
                Agent = "Claude Code",
                Model = "claude-opus-4",
                Project = "C:/fixtures/dev/project-a",
                TotalTokens = 700,
                CostUsd = 0.7m,
            },
        };

        var summaries = UsageFactsMapper.ToDailySummaries(facts);

        summaries.Should().ContainSingle();
        var summary = summaries[0];
        summary.TotalTokens.Should().Be(700);
        summary.TotalCostUsd.Should().Be(0.7m);
        summary.Models.Should().ContainSingle().Which.TotalTokens.Should().Be(700);
        summary.Agents.Should().ContainSingle().Which.Agent.Should().Be("Claude Code");
    }

    [Fact]
    public void ToUsageFacts_prefers_record_project_display_name()
    {
        var record = new UsageRecord
        {
            Timestamp = DateTimeOffset.UtcNow,
            Agent = "Foo",
            Model = "m",
            ProjectPath = "/work/foo",
            ProjectDisplayName = "Foo Workspace",
        };
        var fact = Assert.Single(UsageFactsMapper.ToUsageFacts([record]));
        Assert.Equal("Foo Workspace", fact.ProjectDisplayName);
    }

    [Fact]
    public void ToUsageFacts_falls_back_to_path_when_project_display_name_is_blank()
    {
        var blank = CreateRecord(day: 19, hour: 8, project: "work/foo");
        blank.ProjectDisplayName = "  ";
        var missing = CreateRecord(day: 19, hour: 9, project: "work/bar");

        var facts = UsageFactsMapper.ToUsageFacts(new[] { blank, missing }, Utc);

        facts.Single(fact => fact.Project == "work/foo").ProjectDisplayName.Should().Be("foo");
        facts.Single(fact => fact.Project == "work/bar").ProjectDisplayName.Should().Be("bar");
    }

    [Fact]
    public void ToUsageFacts_uses_display_name_from_any_record_in_group()
    {
        var withoutName = CreateRecord(day: 19, hour: 8, project: "work/foo");
        var withName = CreateRecord(day: 19, hour: 9, project: "work/foo");
        withName.ProjectDisplayName = "Foo Workspace";

        var fact = UsageFactsMapper.ToUsageFacts(new[] { withoutName, withName }, Utc).Single();

        fact.ProjectDisplayName.Should().Be("Foo Workspace");
    }

    [Fact]
    public void ToUsageFacts_attaches_hourly_slots_for_precise_records_only()
    {
        // 08:10 与 08:50 是分钟级时间戳 → 进 08 点槽；UTC 午夜锚定的记录没有可信事件时间，
        // 不进任何槽（差值由查询侧作为残差展示，不伪造）。
        var early = CreateRecord(day: 19, hour: 8, minute: 10, inputTokens: 100, outputTokens: 15, costUsd: 0.1m);
        var late = CreateRecord(day: 19, hour: 8, minute: 50, inputTokens: 200, outputTokens: 30, costUsd: 0.2m);
        var midnight = CreateRecord(day: 19, hour: 0, minute: 0, inputTokens: 500, outputTokens: 0, costUsd: 0.5m);

        var fact = UsageFactsMapper.ToUsageFacts(new[] { early, late, midnight }, Utc).Single();

        fact.TotalTokens.Should().Be(early.TotalTokens + late.TotalTokens + midnight.TotalTokens);
        fact.Hourly.Should().NotBeNull();
        fact.Hourly.Should().ContainSingle("只有 08 点有精确记录");
        var slot = fact.Hourly![0];
        slot.Hour.Should().Be(8);
        slot.TotalTokens.Should().Be(early.TotalTokens + late.TotalTokens);
        slot.InputTokens.Should().Be(300);
        slot.KnownCostUsd.Should().Be(0.3m);
        slot.HasUnknownCost.Should().BeFalse();
    }

    [Fact]
    public void ToUsageFacts_hourly_slot_marks_unknown_cost()
    {
        var priced = CreateRecord(day: 19, hour: 9, minute: 5, inputTokens: 100, costUsd: 0.4m);
        var unpriced = CreateRecord(day: 19, hour: 9, minute: 6, inputTokens: 100, costUsd: null);

        var fact = UsageFactsMapper.ToUsageFacts(new[] { priced, unpriced }, Utc).Single();

        var slot = fact.Hourly.Should().ContainSingle().Subject;
        slot.KnownCostUsd.Should().Be(0.4m, "已知部分之和");
        slot.HasUnknownCost.Should().BeTrue("缺价记录让该小时的成本成为已知下限，绝不折 0");
    }

    [Fact]
    public void ToUsageFacts_leaves_hourly_null_when_no_precise_records()
    {
        var fact = UsageFactsMapper.ToUsageFacts(
            new[] { CreateRecord(day: 19, hour: 0, minute: 0) }, Utc).Single();

        fact.Hourly.Should().BeNull();
    }

    [Fact]
    public void ToSessionFacts_prefers_record_project_display_name()
    {
        var record = CreateRecord(day: 19, hour: 8, sessionId: "s1", project: "/work/foo");
        record.ProjectDisplayName = "Foo Workspace";

        var fact = UsageFactsMapper.ToSessionFacts(new[] { record }).Single();

        fact.ProjectDisplayName.Should().Be("Foo Workspace");
    }

    [Fact]
    public void ToSessionFacts_falls_back_to_path_when_display_name_missing()
    {
        var record = CreateRecord(day: 19, hour: 8, sessionId: "s1", project: "/work/foo");

        var fact = UsageFactsMapper.ToSessionFacts(new[] { record }).Single();

        fact.ProjectDisplayName.Should().Be("foo");
    }

    private static UsageRecord CreateRecord(
        int day,
        int hour,
        int minute = 0,
        string? model = "claude-sonnet-4",
        decimal? costUsd = 0.1m,
        long inputTokens = 100,
        long outputTokens = 15,
        long cacheCreation5m = 10,
        string project = "C:/fixtures/dev/project-a",
        string sessionId = "session-1")
    {
        return new UsageRecord
        {
            Timestamp = new DateTimeOffset(2026, 6, day, hour, minute, 0, TimeSpan.Zero),
            Agent = "Claude Code",
            ProjectPath = project,
            SessionId = sessionId,
            Model = model,
            CostUsd = costUsd,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CacheCreationTokens = cacheCreation5m,
            CacheCreationEphemeral5mTokens = cacheCreation5m,
            CacheReadTokens = 0,
        };
    }
}
