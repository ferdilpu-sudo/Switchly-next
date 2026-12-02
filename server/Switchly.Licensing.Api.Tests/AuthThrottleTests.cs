using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Auth;

namespace Switchly.Licensing.Api.Tests;

public sealed class AuthThrottleTests
{
    private static AuthService CreateAuth(TestDatabase testDb) =>
        new(
            testDb.Context,
            Options.Create(new AuthOptions
            {
                CodePepper = "test-pepper"
            }));

    [Fact]
    public async Task RequestCode_RejectsImmediateResendForSameEmail()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = CreateAuth(testDb);

        _ = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        await Assert.ThrowsAsync<AuthCodeRateLimitException>(() =>
            auth.RequestCodeAsync(
                "CREATOR@example.com",
                allowDevelopmentCode: true,
                CancellationToken.None));

        Assert.Single(testDb.Context.AuthChallenges);
    }

    [Fact]
    public async Task RequestCode_NewChallengeKeepsPreviousActiveUntilDeliveryConfirmed()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = CreateAuth(testDb);
        var first = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        var firstRow = testDb.Context.AuthChallenges.Single();
        firstRow.CreatedAt =
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 61;
        await testDb.Context.SaveChangesAsync();

        var second = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        Assert.NotEqual(first.ChallengeId, second.ChallengeId);
        var rows = testDb.Context.AuthChallenges.ToDictionary(x => x.Id);
        Assert.Null(rows[first.ChallengeId].UsedAt);
        Assert.Null(rows[second.ChallengeId].UsedAt);

        await auth.ConfirmChallengeDeliveryAsync(
            second.ChallengeId,
            CancellationToken.None);

        Assert.NotNull(rows[first.ChallengeId].UsedAt);
        Assert.Null(rows[second.ChallengeId].UsedAt);
    }

    [Fact]
    public async Task RequestCode_RejectsFourthCodeWithinFifteenMinutes()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = CreateAuth(testDb);

        for (var index = 0; index < 3; index++)
        {
            _ = await auth.RequestCodeAsync(
                "creator@example.com",
                allowDevelopmentCode: true,
                CancellationToken.None);

            var newest = testDb.Context.AuthChallenges
                .OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.Id)
                .First();
            newest.CreatedAt =
                DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 61;
            await testDb.Context.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<AuthCodeRateLimitException>(() =>
            auth.RequestCodeAsync(
                "creator@example.com",
                allowDevelopmentCode: true,
                CancellationToken.None));

        Assert.Equal(3, testDb.Context.AuthChallenges.Count());
    }
    [Fact]
    public async Task DiscardChallenge_DoesNotConsumeEmailThrottle()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = CreateAuth(testDb);
        var first = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        await auth.DiscardChallengeAsync(
            first.ChallengeId,
            CancellationToken.None);

        var retry = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        Assert.NotEqual(first.ChallengeId, retry.ChallengeId);
        Assert.Single(testDb.Context.AuthChallenges);
    }

    [Fact]
    public async Task VerifyCode_ConcurrentReplayCreatesOnlyOneSession()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = CreateAuth(testDb);
        var challenge = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        var attempts = await Task.WhenAll(
            auth.VerifyCodeAsync(
                challenge.ChallengeId,
                challenge.DevelopmentCode!,
                CancellationToken.None),
            auth.VerifyCodeAsync(
                challenge.ChallengeId,
                challenge.DevelopmentCode!,
                CancellationToken.None));

        Assert.Single(attempts, x => x is not null);
        Assert.Single(testDb.Context.AuthSessions);
    }

}
