using System.Security.Cryptography;
using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;
using BillsMinimalApi.RateLimiting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        // Only /auth/register and /auth/login opt into AllowAnonymous below.
        // Everything else — including GET/PUT /auth/me — is locked in Program.cs
        // by the fallback authorization policy, so a new endpoint is private
        // unless somebody says otherwise, and anonymous requests are rejected
        // with 401 before model binding.
        var group = app.MapGroup("/auth")
                       .WithTags("Auth");

        // REGISTER
        //
        // Returns a token rather than just a 201: the client's next move after
        // registering is always to log in, and making it do that round trip
        // twice buys nothing.
        group.MapPost("/register", async (
            RegisterRequest request,
            UserManager<AppUser> users,
            AppDbContext db,
            JwtTokenService tokens,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            var trimmedDisplayName = request.DisplayName?.Trim();
            if (!string.IsNullOrEmpty(trimmedDisplayName)
                && trimmedDisplayName.Length > SpaceLimits.MaxDisplayNameLength)
            {
                return Results.BadRequest(SpaceMessages.BadDisplayName);
            }

            var user = new AppUser
            {
                UserName = request.Email,
                Email = request.Email,
                DisplayName = DisplayNames.Normalize(request.DisplayName, request.Email),
            };

            var result = await users.CreateAsync(user, request.Password);

            if (!result.Succeeded)
            {
                // Identity's errors are the useful ones here — "passwords must
                // have at least one digit", "email is already taken" — and they
                // arrive as a list, so they go back as a validation problem
                // rather than being flattened into one string.
                return Results.ValidationProblem(result.Errors
                    .GroupBy(e => e.Code)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray()));
            }

            var now = time.GetUtcNow().UtcDateTime;

            try
            {
                var strategy = db.Database.CreateExecutionStrategy();
                await strategy.ExecuteAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    var personal = new Space
                    {
                        Name = "Personal",
                        IsPersonal = true,
                        PersonalOwnerId = user.Id,
                        Version = 1,
                        CreateTime = now,
                    };

                    db.Spaces.Add(personal);
                    await db.SaveChangesAsync(ct);

                    db.SpaceMembers.Add(new SpaceMember
                    {
                        SpaceId = personal.Id,
                        UserId = user.Id,
                        JoinedAt = now,
                    });
                    await db.SaveChangesAsync(ct);

                    await transaction.CommitAsync(ct);
                }, cancellationToken);
            }
            catch
            {
                db.ChangeTracker.Clear();
                await users.DeleteAsync(user);
                throw;
            }

            return Results.Ok(Issue(user, tokens));
        })
        .AllowAnonymous()
        .RequireRateLimiting(RateLimitSetup.AuthPolicy);

        // LOGIN
        group.MapPost("/login", async (
            LoginRequest request,
            UserManager<AppUser> users,
            JwtTokenService tokens) =>
        {
            var user = await users.FindByEmailAsync(request.Email);

            // One message for every way this can fail — no such account, wrong
            // password, account locked — on purpose. Answering them separately
            // turns this endpoint into a way to ask whether a given person has an
            // account here.
            //
            // CheckPasswordAsync rather than SignInManager: there are no cookies
            // in this API, and SignInManager drags in an authentication scheme
            // that would exist only to be unused. The lockout bookkeeping it
            // would have done is done explicitly below instead.
            if (user is null || await users.IsLockedOutAsync(user))
            {
                // The lockout check comes first so a locked account cannot be
                // used as free password-hashing work, which is the other thing
                // repeated sign-in attempts are good for.
                PretendToCheckAPassword(users.PasswordHasher, request.Password);

                return Unauthorized();
            }

            if (!await users.CheckPasswordAsync(user, request.Password))
            {
                // What turns the identical message above into an identical
                // *answer*: five failures and the account stops responding to
                // guesses for a while, whoever is making them and from wherever.
                await users.AccessFailedAsync(user);

                return Unauthorized();
            }

            if (await users.GetAccessFailedCountAsync(user) > 0)
            {
                // A successful sign-in is the evidence that the failures before it
                // were the owner fumbling, not somebody guessing. Guarded because
                // the overwhelming majority of logins have nothing to reset and
                // this is a database write.
                await users.ResetAccessFailedCountAsync(user);
            }

            return Results.Ok(Issue(user, tokens));
        })
        .AllowAnonymous()
        .RequireRateLimiting(RateLimitSetup.AuthPolicy);

        // WHOAMI
        //
        // Cheap, and the only way a client holding a token can ask whether it is
        // still good without attempting a write.
        group.MapGet("/me", async (
            ICurrentUser currentUser,
            AppDbContext db,
            EntitlementService entitlements,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
            {
                return Results.Unauthorized();
            }

            var user = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.Id, Email = u.Email ?? string.Empty, u.DisplayName })
                .SingleOrDefaultAsync(cancellationToken);

            if (user is null)
            {
                return Results.Unauthorized();
            }

            var plan = await entitlements.GetEffectivePlanAsync(userId, cancellationToken);
            return Results.Ok(new MeDto(user.Id, user.Email, user.DisplayName, plan));
        });

        // UPDATE DISPLAY NAME
        group.MapPut("/me", async (
            UpdateMeRequest request,
            ICurrentUser currentUser,
            AppDbContext db,
            EntitlementService entitlements,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
            {
                return Results.Unauthorized();
            }

            var trimmed = request.DisplayName?.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.Length > SpaceLimits.MaxDisplayNameLength)
            {
                return Results.BadRequest(SpaceMessages.BadDisplayName);
            }

            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            user.DisplayName = trimmed;
            await db.SaveChangesAsync(cancellationToken);

            var plan = await entitlements.GetEffectivePlanAsync(userId, cancellationToken);
            return Results.Ok(new MeDto(user.Id, user.Email ?? string.Empty, user.DisplayName, plan));
        });
    }

    /// <summary>
    /// The one answer every failed sign-in gets, so that nothing about it — not
    /// the status, not the body — depends on which of the failures happened.
    /// </summary>
    private static IResult Unauthorized() =>
        Results.Problem(
            "Email or password is incorrect.",
            statusCode: StatusCodes.Status401Unauthorized);

    /// <summary>
    /// Burns one password verification when there is no password to verify.
    /// <para>
    /// Without this the endpoint says the same thing either way but takes a
    /// noticeably different time to say it: a real account costs a PBKDF2 hash,
    /// a made-up one costs an index lookup that misses. That gap is the identical
    /// message above undone by a stopwatch.
    /// </para>
    /// <para>
    /// Measured over a local socket, 24 samples each: no such account 34.8ms,
    /// locked account 34.8ms, wrong password on a live account 38.8ms. So the
    /// hash-shaped gap is closed — the remaining 4ms is not the lookup, which
    /// costs nothing measurable, but <c>AccessFailedAsync</c> writing the failure
    /// down. What still leaks is therefore "this address has an account that is
    /// not currently locked", and it leaks through the write that makes guessing
    /// pointless: five probes and the account joins the 34.8ms group for fifteen
    /// minutes. Combined with ten attempts a minute per IP, that is not a budget
    /// an enumeration attack can work with.
    /// </para>
    /// </summary>
    private static void PretendToCheckAPassword(IPasswordHasher<AppUser> hasher, string password)
    {
        // Hashed once and kept. Hashing per call would be the same work in the
        // wrong place: the decoy path would cost two hashes against the real
        // path's one, which is the timing gap again with the sign flipped. Two
        // threads racing to be first both produce a usable hash, so the last
        // writer winning costs nothing.
        //
        // Of random bytes rather than a fixed sentinel, so the verification
        // below always fails and the decoy never becomes a password somebody
        // could type.
        var hash = _decoyHash ??= hasher.HashPassword(
            Decoy,
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

        hasher.VerifyHashedPassword(Decoy, hash, password);
    }

    private static readonly AppUser Decoy = new();

    private static string? _decoyHash;

    private static AuthResponse Issue(AppUser user, JwtTokenService tokens)
    {
        var (token, expiresAt) = tokens.Create(user);

        return new AuthResponse
        {
            Token = token,
            ExpiresAtUtc = expiresAt,
            Email = user.Email ?? string.Empty,
        };
    }
}
