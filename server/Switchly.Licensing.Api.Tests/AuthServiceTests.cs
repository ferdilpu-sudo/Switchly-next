using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Auth;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Tests;

public sealed class AuthServiceTests
{
    [Fact]
    public async Task VerificationCode_IsSingleUse()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = new AuthService(
            testDb.Context,
            Options.Create(new AuthOptions
            {
                CodePepper = "test-pepper"
            }));
        var challenge = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);

        var first = await auth.VerifyCodeAsync(
            challenge.ChallengeId,
            challenge.DevelopmentCode!,
            CancellationToken.None);
        var second = await auth.VerifyCodeAsync(
            challenge.ChallengeId,
            challenge.DevelopmentCode!,
            CancellationToken.None);

        Assert.NotNull(first);
        Assert.Equal("creator@example.com", first.Email);
        Assert.Null(second);
    }

    [Fact]
    public async Task InvalidCode_ConsumesAttemptWithoutCreatingSession()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = new AuthService(
            testDb.Context,
            Options.Create(new AuthOptions
            {
                CodePepper = "test-pepper"
            }));
        var challenge = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);
        var wrongCode = challenge.DevelopmentCode == "000000"
            ? "000001"
            : "000000";

        var session = await auth.VerifyCodeAsync(
            challenge.ChallengeId,
            wrongCode,
            CancellationToken.None);

        Assert.Null(session);
        Assert.Empty(testDb.Context.AuthSessions);
        Assert.Equal(1, testDb.Context.AuthChallenges.Single().Attempts);
    }
    [Fact]
    public async Task Authenticate_ReturnsNullForSessionWhoseUserWasDeleted()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var token = Hashing.RandomToken();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        testDb.Context.AuthSessions.Add(new AuthSessionEntity
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(),
            TokenHash = Hashing.Sha256Hex(token),
            ExpiresAt = now + 3600,
            CreatedAt = now
        });
        await testDb.Context.SaveChangesAsync();

        var auth = new AuthService(
            testDb.Context,
            Options.Create(new AuthOptions
            {
                CodePepper = "test-pepper"
            }));
        var context = new DefaultHttpContext();
        context.Request.Headers["Authorization"] = $"Bearer {token}";

        var user = await auth.AuthenticateAsync(
            context,
            CancellationToken.None);

        Assert.Null(user);
    }

    [Fact]
    public async Task RevokedSession_IsNoLongerAuthenticated()
    {
        await using var testDb = await TestDatabase.CreateAsync();
        var auth = new AuthService(
            testDb.Context,
            Options.Create(new AuthOptions
            {
                CodePepper = "test-pepper"
            }));
        var challenge = await auth.RequestCodeAsync(
            "creator@example.com",
            allowDevelopmentCode: true,
            CancellationToken.None);
        var session = await auth.VerifyCodeAsync(
            challenge.ChallengeId,
            challenge.DevelopmentCode!,
            CancellationToken.None);

        var context = new DefaultHttpContext();
        context.Request.Headers["Authorization"] =
            $"Bearer {session!.AccessToken}";

        Assert.NotNull(await auth.AuthenticateAsync(
            context,
            CancellationToken.None));
        Assert.True(await auth.RevokeCurrentSessionAsync(
            context,
            CancellationToken.None));
        Assert.Null(await auth.AuthenticateAsync(
            context,
            CancellationToken.None));
    }

}
