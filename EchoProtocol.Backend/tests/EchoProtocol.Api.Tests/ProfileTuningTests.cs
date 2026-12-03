using System.Text.Json;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class ScenarioServiceTests
{
    [Theory]
    [InlineData(null, "FAILED", "AI_PROFILE_POLICY_NOT_CONFIGURED", true)]
    [InlineData("pinned-profile", "FAILED", "AI_PROFILE_POLICY_NOT_CONFIGURED", false)]
    [InlineData(null, "FAILED", "MATCH_OR_TELEMETRY_PENDING", false)]
    [InlineData(null, "COMPLETED", "", false)]
    public async Task ProfileTuning_AdminRequeueOnlyPinsUnconfiguredFailedJob(string? originalVersion, string status, string lastError, bool repin)
    {
        await using var f = await Fixture.CreateAsync();
        var service = new ProfileTuningService(f.Db, Options.Create(new PlayerAIProfileSettings()),
            Options.Create(new TeamProfileSettings()), new FixedClock(Now));
        var settings = new ProfileTuning(.5m, .5m, .3m, .3m, 0, 100, 5, ["SPRINT"], 120, 900, 4, 10, 24, 7);
        var preview = await service.PreviewAsync(new(settings, true, true, 3, new() { ["SPRINT"] = 20 }, 300, 60), default);
        Assert.True(preview.IsSuccess, preview.Message);
        var fingerprint = JsonSerializer.SerializeToElement(preview.Data).GetProperty("PreviewFingerprint").GetString()!;
        var published = await service.PublishAsync(f.HostId, new(null, settings, fingerprint), default);
        Assert.True(published.IsSuccess, published.Message);
        var publishedVersion = (await ProfileTuningService.LatestAsync(f.Db, default))!.Version;
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Ended;
        f.Db.MatchResults.Add(new MatchResult
        {
            MatchId = f.MatchId, SubmittedByUserId = f.HostId, Outcome = MatchOutcome.WIN,
            StartedAtUtc = Now.AddMinutes(-2), EndedAtUtc = Now, SubmittedAtUtc = Now,
            DurationSeconds = 120, PlayerCount = 2
        });
        f.Db.MatchProfileProcessingJobs.Add(new MatchProfileProcessingJob
        {
            MatchId = f.MatchId, Status = status, Attempts = 20, LastError = lastError, ProfileTuningVersion = originalVersion
        });
        await f.Db.SaveChangesAsync();

        var result = await service.RequeueAsync(f.MatchId, default);

        Assert.True(result.IsSuccess, result.Message);
        var job = await f.Db.MatchProfileProcessingJobs.AsNoTracking().SingleAsync();
        Assert.Equal("PENDING", job.Status);
        Assert.Equal(0, job.Attempts);
        Assert.Equal(repin ? publishedVersion : originalVersion, job.ProfileTuningVersion);
    }

    [Fact]
    public async Task ProfileTuning_PreviewDoesNotPublishAndVersionsAreImmutable()
    {
        await using var fixture = await Fixture.CreateAsync();
        var service = new ProfileTuningService(fixture.Db, Options.Create(new PlayerAIProfileSettings()),
            Options.Create(new TeamProfileSettings()), new FixedClock(Now));
        var settings = new ProfileTuning(.5m, .5m, .3m, .3m, 0, 100, 5, ["SPRINT"],
            120, 900, 4, 10, 24, 7);
        var preview = await service.PreviewAsync(new(settings, true, true, 3,
            new() { ["SPRINT"] = 20, ["WALK"] = 5 }, 300, 60), default);
        Assert.True(preview.IsSuccess, preview.Message);
        Assert.Empty(fixture.Db.ProfileTuningVersions);
        var data = JsonSerializer.SerializeToElement(preview.Data);
        var after = data.GetProperty("After");
        Assert.Equal(2, after.GetProperty("Scores").GetArrayLength());
        Assert.Equal(20, after.GetProperty("CountedNoise").GetInt32());
        Assert.Equal(70m, after.GetProperty("Scores")[1].GetProperty("UpdatedScore").GetDecimal());
        Assert.Equal(0, after.GetProperty("ThirtyDayHistoryWeight").GetDouble());
        var fingerprint = data.GetProperty("PreviewFingerprint").GetString()!;

        var changed = await service.PublishAsync(fixture.HostId, new(null, settings with { NoiseMax = 120 }, fingerprint), default);
        Assert.Equal(ErrorCodes.ValidationError, changed.ErrorCode);
        var published = await service.PublishAsync(fixture.HostId, new(null, settings, fingerprint), default);
        Assert.True(published.IsSuccess, published.Message);
        var version = (await ProfileTuningService.LatestAsync(fixture.Db, default))!;
        Assert.Equal(100m, service.PlayerPolicy(version).ProfileNoiseCountMax);
        Assert.Equal(version.Version, service.TeamPolicy(version).NormalizationConfigVersion);
        Assert.Equal(ErrorCodes.Conflict,
            (await service.PublishAsync(fixture.HostId, new(null, settings, fingerprint), default)).ErrorCode);
    }
}
