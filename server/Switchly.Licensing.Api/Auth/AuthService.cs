using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Switchly.Licensing.Api.Data;
using Switchly.Licensing.Api.Security;

namespace Switchly.Licensing.Api.Auth;

public sealed class AuthService(
    LicensingDbContext db,
    IOptions<AuthOptions> options,
    KeyedOperationGate<string>? emailGate = null,
    KeyedOperationGate<Guid>? challengeGate = null)
{
    private const int CodeLifetimeSeconds = 10 * 60;
    private const int RequestCooldownSeconds = 60;
    private const int RequestWindowSeconds = 15 * 60;
    private const int MaxRequestsPerWindow = 3;

    private readonly AuthOptions _options = options.Value;
    private readonly KeyedOperationGate<string> _emailGate =
        emailGate ?? new KeyedOperationGate<string>();
    private readonly KeyedOperationGate<Guid> _challengeGate =
        challengeGate ?? new KeyedOperationGate<Guid>();

    public Task<RequestCodeResult> RequestCodeAsync(
        string email,
        bool allowDevelopmentCode,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeEmail(email, out var canonicalEmail);
        return _emailGate.RunAsync(
            normalized,
            () => RequestCodeCoreAsync(
                normalized,
                canonicalEmail,
                allowDevelopmentCode,
                cancellationToken),
            cancellationToken);
    }

    private async Task<RequestCodeResult> RequestCodeCoreAsync(
        string normalized,
        string canonicalEmail,
        bool allowDevelopmentCode,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var user = await db.Users.SingleOrDefaultAsync(
            x => x.NormalizedEmail == normalized,
            cancellationToken);

        if (user is null)
        {
            user = new UserAccountEntity
            {
                Id = Guid.NewGuid(),
                Email = canonicalEmail,
                NormalizedEmail = normalized,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Users.Add(user);
        }
        else
        {
            var recentChallenges = await db.AuthChallenges
                .Where(x => x.UserId == user.Id
                            && x.CreatedAt >= now - RequestWindowSeconds)
                .OrderByDescending(x => x.CreatedAt)
                .ToListAsync(cancellationToken);

            if (recentChallenges.Count > 0
                && recentChallenges[0].CreatedAt >= now - RequestCooldownSeconds)
            {
                throw new AuthCodeRateLimitException();
            }

            if (recentChallenges.Count >= MaxRequestsPerWindow)
                throw new AuthCodeRateLimitException();

            user.Email = canonicalEmail;
            user.UpdatedAt = now;
        }

        var challengeId = Guid.NewGuid();
        var code = RandomNumberGenerator
            .GetInt32(0, 1_000_000)
            .ToString("D6");
        var expiresAt = now + CodeLifetimeSeconds;

        db.AuthChallenges.Add(new AuthChallengeEntity
        {
            Id = challengeId,
            UserId = user.Id,
            CodeHash = CodeHash(challengeId, code),
            ExpiresAt = expiresAt,
            CreatedAt = now
        });
        await db.SaveChangesAsync(cancellationToken);

        return new RequestCodeResult(
            challengeId,
            user.Email,
            expiresAt,
            code,
            allowDevelopmentCode ? code : null);
    }

    public async Task ConfirmChallengeDeliveryAsync(
        Guid challengeId,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var challenge = await db.AuthChallenges.SingleOrDefaultAsync(
            x => x.Id == challengeId && x.UsedAt == null,
            cancellationToken);
        if (challenge is null)
            return;

        var previousChallenges = await db.AuthChallenges
            .Where(x => x.UserId == challenge.UserId
                        && x.Id != challengeId
                        && x.UsedAt == null
                        && x.ExpiresAt > now)
            .ToListAsync(cancellationToken);

        foreach (var previous in previousChallenges)
            previous.UsedAt = now;

        if (previousChallenges.Count > 0)
            await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DiscardChallengeAsync(
        Guid challengeId,
        CancellationToken cancellationToken = default)
    {
        var challenge = await db.AuthChallenges.SingleOrDefaultAsync(
            x => x.Id == challengeId && x.UsedAt == null,
            cancellationToken);
        if (challenge is null)
            return;

        db.AuthChallenges.Remove(challenge);
        await db.SaveChangesAsync(cancellationToken);
    }

    public Task<AuthSessionResult?> VerifyCodeAsync(
        Guid challengeId,
        string code,
        CancellationToken cancellationToken) =>
        _challengeGate.RunAsync(
            challengeId,
            () => VerifyCodeCoreAsync(
                challengeId,
                code,
                cancellationToken),
            cancellationToken);

    private async Task<AuthSessionResult?> VerifyCodeCoreAsync(
        Guid challengeId,
        string code,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var challenge = await db.AuthChallenges.SingleOrDefaultAsync(
            x => x.Id == challengeId,
            cancellationToken);
        if (challenge is null
            || challenge.UsedAt is not null
            || challenge.ExpiresAt <= now
            || challenge.Attempts >= 5)
        {
            return null;
        }

        challenge.Attempts++;
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(challenge.CodeHash),
                Convert.FromHexString(CodeHash(challengeId, code))))
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }

        challenge.UsedAt = now;
        var user = await db.Users.SingleAsync(
            x => x.Id == challenge.UserId,
            cancellationToken);
        var token = Hashing.RandomToken();
        var expiresAt = now + (30L * 24 * 60 * 60);

        db.AuthSessions.Add(new AuthSessionEntity
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = Hashing.Sha256Hex(token),
            ExpiresAt = expiresAt,
            CreatedAt = now
        });
        await db.SaveChangesAsync(cancellationToken);

        return new AuthSessionResult(
            user.Id,
            user.Email,
            token,
            expiresAt);
    }

    public async Task<AuthenticatedUser?> AuthenticateAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var token = BearerTokenReader.Read(context);
        if (token is null)
            return null;

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var tokenHash = Hashing.Sha256Hex(token);
        return await (
                from session in db.AuthSessions.AsNoTracking()
                join user in db.Users.AsNoTracking()
                    on session.UserId equals user.Id
                where session.TokenHash == tokenHash
                      && session.RevokedAt == null
                      && session.ExpiresAt > now
                select new AuthenticatedUser(
                    user.Id,
                    user.Email))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> RevokeCurrentSessionAsync(
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var token = BearerTokenReader.Read(context);
        if (token is null)
            return false;

        var tokenHash = Hashing.Sha256Hex(token);
        var session = await db.AuthSessions.SingleOrDefaultAsync(
            x => x.TokenHash == tokenHash
                 && x.RevokedAt == null,
            cancellationToken);
        if (session is null)
            return false;

        session.RevokedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private string CodeHash(Guid challengeId, string code)
    {
        if (string.IsNullOrWhiteSpace(_options.CodePepper))
            throw new InvalidOperationException("Auth:CodePepper is required.");

        return Hashing.HmacSha256Hex(
            _options.CodePepper,
            $"{challengeId:N}:{code.Trim()}");
    }

    private static string NormalizeEmail(
        string email,
        out string canonicalEmail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        var trimmed = email.Trim();
        var parsed = new MailAddress(trimmed);
        if (!string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase)
            || parsed.Address.Length > 254)
        {
            throw new FormatException("A plain email address is required.");
        }

        canonicalEmail = parsed.Address;
        return parsed.Address.ToUpperInvariant();
    }
}
