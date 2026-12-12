using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.RateLimiting;
using BillsMinimalApi.Spaces;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace BillsMinimalApi.Tests;

public sealed class InviteEndpointsTests : ApiTestBase
{
    private const string SpacesRoute = "/restapi/spaces";
    private const string InvitesRoute = "/restapi/invites";

    public InviteEndpointsTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<(HttpClient Client, MeDto Me)> RegisterFreshAsync(
        string email,
        string? displayName = null)
    {
        var response = await Fixture.AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
            DisplayName = displayName,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;

        var client = Fixture.CreateClientWithToken(auth.Token);
        var me = await client.GetFromJsonAsync<MeDto>("/auth/me");
        Assert.NotNull(me);

        return (client, me!);
    }

    private async Task<SpaceDto> CreateSpaceAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest(name));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SpaceDto>())!;
    }

    private async Task<CreatedInviteDto> CreateInviteAsync(HttpClient client, long spaceId)
    {
        var response = await client.PostAsync($"{SpacesRoute}/{spaceId}/invites", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedInviteDto>())!;
    }

    [Fact]
    public async Task Create_list_and_cancel_invites_never_expose_raw_token_after_creation_and_cap_at_20()
    {
        var startDay = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        Fixture.Clock.Set(startDay);

        var space = await CreateSpaceAsync(Client, "Household");
        var otherSpace = await CreateSpaceAsync(Client, "Cottage");

        var createdInvites = new List<CreatedInviteDto>();
        for (var i = 0; i < SpaceLimits.MaxActiveInvites; i++)
        {
            var createResponse = await Client.PostAsync($"{SpacesRoute}/{space.Id}/invites", content: null);
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var created = (await createResponse.Content.ReadFromJsonAsync<CreatedInviteDto>())!;

            Assert.True(created.Id > 0);
            Assert.False(string.IsNullOrWhiteSpace(created.Token));
            Assert.Equal(DisplayNames.FromEmail(PostgresApiFixture.UserEmail), created.CreatedByName);
            Assert.Equal(startDay.AddDays(SpaceLimits.InviteLifetimeDays), created.ExpiresAt);
            Assert.Equal(DateTimeKind.Utc, created.ExpiresAt.Kind);

            // Location header must never expose the raw token.
            Assert.NotNull(createResponse.Headers.Location);
            Assert.DoesNotContain(created.Token, createResponse.Headers.Location!.ToString(), StringComparison.Ordinal);

            createdInvites.Add(created);
        }

        // Database stores only the SHA-256 hash, never the raw token.
        var firstCreated = createdInvites[0];
        var storedHash = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites
                .AsNoTracking()
                .Where(i => i.Id == firstCreated.Id)
                .Select(i => i.TokenHash)
                .SingleAsync();
        });
        Assert.Equal(InviteTokens.Hash(firstCreated.Token), storedHash);
        Assert.NotEqual(firstCreated.Token, storedHash);

        // 21st active invite is refused with 400 TooManyInvites.
        var cappedResponse = await Client.PostAsync($"{SpacesRoute}/{space.Id}/invites", content: null);
        Assert.Equal(HttpStatusCode.BadRequest, cappedResponse.StatusCode);
        Assert.Contains(SpaceMessages.TooManyInvites, await cappedResponse.Content.ReadAsStringAsync());

        // Listing returns active invites newest-first and never includes any raw token.
        var listResponse = await Client.GetAsync($"{SpacesRoute}/{space.Id}/invites");
        Assert.Equal(HttpStatusCode.OK, listResponse.StatusCode);
        var listBody = await listResponse.Content.ReadAsStringAsync();
        foreach (var created in createdInvites)
        {
            Assert.DoesNotContain(created.Token, listBody, StringComparison.Ordinal);
        }

        var listed = (await listResponse.Content.ReadFromJsonAsync<List<SpaceInviteDto>>())!;
        Assert.Equal(SpaceLimits.MaxActiveInvites, listed.Count);
        Assert.Equal(
            createdInvites.Select(c => c.Id).Reverse().ToArray(),
            listed.Select(l => l.Id).ToArray());
        Assert.All(listed, item =>
        {
            Assert.Equal(DisplayNames.FromEmail(PostgresApiFixture.UserEmail), item.CreatedByName);
            Assert.Equal(startDay, item.CreateTime);
            Assert.Equal(startDay.AddDays(SpaceLimits.InviteLifetimeDays), item.ExpiresAt);
        });

        // Cancelling an invite under the wrong space returns 404.
        var wrongSpaceCancel = await Client.DeleteAsync($"{SpacesRoute}/{otherSpace.Id}/invites/{firstCreated.Id}");
        Assert.Equal(HttpStatusCode.NotFound, wrongSpaceCancel.StatusCode);

        // Cancelling succeeds with 204 and is idempotent.
        var cancelFirst = await Client.DeleteAsync($"{SpacesRoute}/{space.Id}/invites/{firstCreated.Id}");
        Assert.Equal(HttpStatusCode.NoContent, cancelFirst.StatusCode);

        var cancelAgain = await Client.DeleteAsync($"{SpacesRoute}/{space.Id}/invites/{firstCreated.Id}");
        Assert.Equal(HttpStatusCode.NoContent, cancelAgain.StatusCode);

        // Cancelled invite drops out of list and frees a slot under the 20-active cap.
        var listedAfterCancel = (await Client.GetFromJsonAsync<List<SpaceInviteDto>>($"{SpacesRoute}/{space.Id}/invites"))!;
        Assert.Equal(SpaceLimits.MaxActiveInvites - 1, listedAfterCancel.Count);
        Assert.DoesNotContain(listedAfterCancel, i => i.Id == firstCreated.Id);

        var replacement = await Client.PostAsync($"{SpacesRoute}/{space.Id}/invites", content: null);
        Assert.Equal(HttpStatusCode.Created, replacement.StatusCode);
    }

    [Fact]
    public async Task Create_invite_refuses_Personal_with_400_and_non_member_with_404()
    {
        var shared = await CreateSpaceAsync(Client, "Shared Home");
        var existingInvite = await CreateInviteAsync(Client, shared.Id);

        // Anonymous calls -> 401.
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Fixture.AnonymousClient.PostAsync($"{SpacesRoute}/{shared.Id}/invites", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Fixture.AnonymousClient.GetAsync($"{SpacesRoute}/{shared.Id}/invites")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Fixture.AnonymousClient.DeleteAsync($"{SpacesRoute}/{shared.Id}/invites/{existingInvite.Id}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Fixture.AnonymousClient.GetAsync($"{InvitesRoute}/{existingInvite.Token}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await Fixture.AnonymousClient.PostAsync($"{InvitesRoute}/{existingInvite.Token}/join", null)).StatusCode);

        // Personal space -> 400 PersonalReadOnly on create, list, cancel.
        var personalCreate = await Client.PostAsync($"{SpacesRoute}/{Fixture.PersonalSpaceId}/invites", null);
        Assert.Equal(HttpStatusCode.BadRequest, personalCreate.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await personalCreate.Content.ReadAsStringAsync());

        var personalList = await Client.GetAsync($"{SpacesRoute}/{Fixture.PersonalSpaceId}/invites");
        Assert.Equal(HttpStatusCode.BadRequest, personalList.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await personalList.Content.ReadAsStringAsync());

        var personalCancel = await Client.DeleteAsync($"{SpacesRoute}/{Fixture.PersonalSpaceId}/invites/{existingInvite.Id}");
        Assert.Equal(HttpStatusCode.BadRequest, personalCancel.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await personalCancel.Content.ReadAsStringAsync());

        // Non-member -> 404 on create, list, cancel (never leaks whether space exists).
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Fixture.OtherClient.PostAsync($"{SpacesRoute}/{shared.Id}/invites", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Fixture.OtherClient.GetAsync($"{SpacesRoute}/{shared.Id}/invites")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Fixture.OtherClient.DeleteAsync($"{SpacesRoute}/{shared.Id}/invites/{existingInvite.Id}")).StatusCode);

        // Nonexistent space -> 404.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await Client.PostAsync($"{SpacesRoute}/999999999/invites", null)).StatusCode);
    }

    [Fact]
    public async Task Preview_and_join_succeed_and_mark_invite_used_then_second_use_returns_404()
    {
        var day = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        Fixture.Clock.Set(day);

        var space = await CreateSpaceAsync(Client, "Banff Trip");
        var invite = await CreateInviteAsync(Client, space.Id);

        // Preview by non-member returns space details and alreadyMember = false.
        var previewResponse = await Fixture.OtherClient.GetAsync($"{InvitesRoute}/{invite.Token}");
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        var preview = (await previewResponse.Content.ReadFromJsonAsync<InvitePreviewDto>())!;
        Assert.Equal(space.Id, preview.SpaceId);
        Assert.Equal("Banff Trip", preview.SpaceName);
        Assert.Equal(1, preview.MemberCount);
        Assert.False(preview.AlreadyMember);

        // Join consumes invite and adds caller as SpaceMember.
        var joinResponse = await Fixture.OtherClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        Assert.Equal(HttpStatusCode.OK, joinResponse.StatusCode);
        var joined = (await joinResponse.Content.ReadFromJsonAsync<JoinSpaceResult>())!;
        Assert.Equal(space.Id, joined.SpaceId);
        Assert.Equal("Banff Trip", joined.SpaceName);
        Assert.False(joined.AlreadyMember);

        // Invite is marked used in DB and gone from active invites list.
        var dbInvite = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites.AsNoTracking().SingleAsync(i => i.Id == invite.Id);
        });
        Assert.Equal(day, dbInvite.UsedAt);
        Assert.Equal(Fixture.OtherOwnerId, dbInvite.UsedByUserId);
        Assert.Null(dbInvite.CancelledAt);

        // Cancelling an already-used invite returns 204 without stamping CancelledAt.
        var cancelUsed = await Client.DeleteAsync($"{SpacesRoute}/{space.Id}/invites/{invite.Id}");
        Assert.Equal(HttpStatusCode.NoContent, cancelUsed.StatusCode);

        var dbInviteAfterCancel = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites.AsNoTracking().SingleAsync(i => i.Id == invite.Id);
        });
        Assert.Equal(day, dbInviteAfterCancel.UsedAt);
        Assert.Null(dbInviteAfterCancel.CancelledAt);

        var activeInvites = (await Client.GetFromJsonAsync<List<SpaceInviteDto>>($"{SpacesRoute}/{space.Id}/invites"))!;
        Assert.Empty(activeInvites);

        // Joined user now sees the space in /restapi/spaces.
        var otherSpaces = (await Fixture.OtherClient.GetFromJsonAsync<List<SpaceDto>>(SpacesRoute))!;
        var joinedSpace = Assert.Single(otherSpaces, s => s.Id == space.Id);
        Assert.Equal(2, joinedSpace.Members.Count);

        // Second use (preview or join, even by another fresh user) returns 404 InvalidInvite.
        var (thirdClient, _) = await RegisterFreshAsync($"third-{Guid.NewGuid():N}@tests.local", "Sam");
        var secondPreview = await thirdClient.GetAsync($"{InvitesRoute}/{invite.Token}");
        Assert.Equal(HttpStatusCode.NotFound, secondPreview.StatusCode);
        Assert.Contains(SpaceMessages.InvalidInvite, await secondPreview.Content.ReadAsStringAsync());

        var secondJoin = await thirdClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        Assert.Equal(HttpStatusCode.NotFound, secondJoin.StatusCode);
        Assert.Contains(SpaceMessages.InvalidInvite, await secondJoin.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Expired_cancelled_and_unknown_tokens_all_return_identical_404_InvalidInvite()
    {
        var day = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        Fixture.Clock.Set(day);

        var space = await CreateSpaceAsync(Client, "Secret Cabin");
        var expiredInvite = await CreateInviteAsync(Client, space.Id);
        var cancelledInvite = await CreateInviteAsync(Client, space.Id);
        var usedInvite = await CreateInviteAsync(Client, space.Id);

        var cancelResp = await Client.DeleteAsync($"{SpacesRoute}/{space.Id}/invites/{cancelledInvite.Id}");
        Assert.Equal(HttpStatusCode.NoContent, cancelResp.StatusCode);

        var (consumerClient, _) = await RegisterFreshAsync($"consumer-{Guid.NewGuid():N}@tests.local", "Casey");
        var consumeResp = await consumerClient.PostAsync($"{InvitesRoute}/{usedInvite.Token}/join", null);
        Assert.Equal(HttpStatusCode.OK, consumeResp.StatusCode);

        // Advance clock by exactly 7 days -> expiredInvite is now expired (ExpiresAt <= now).
        Fixture.Clock.Set(day.AddDays(SpaceLimits.InviteLifetimeDays));

        // Expired invite also disappears from active list.
        var active = (await Client.GetFromJsonAsync<List<SpaceInviteDto>>($"{SpacesRoute}/{space.Id}/invites"))!;
        Assert.Empty(active);

        var unknownToken = InviteTokens.Generate().RawToken;
        var tokens = new[] { expiredInvite.Token, cancelledInvite.Token, usedInvite.Token, unknownToken };

        string? baselinePreviewBody = null;
        string? baselineJoinBody = null;

        foreach (var token in tokens)
        {
            var previewResp = await Fixture.OtherClient.GetAsync($"{InvitesRoute}/{token}");
            Assert.Equal(HttpStatusCode.NotFound, previewResp.StatusCode);
            Assert.Equal("application/problem+json", previewResp.Content.Headers.ContentType?.MediaType);
            var previewBody = await previewResp.Content.ReadAsStringAsync();
            Assert.Contains(SpaceMessages.InvalidInvite, previewBody);
            Assert.DoesNotContain("Secret Cabin", previewBody, StringComparison.OrdinalIgnoreCase);

            baselinePreviewBody ??= previewBody;
            Assert.Equal(baselinePreviewBody, previewBody);

            var joinResp = await Fixture.OtherClient.PostAsync($"{InvitesRoute}/{token}/join", null);
            Assert.Equal(HttpStatusCode.NotFound, joinResp.StatusCode);
            Assert.Equal("application/problem+json", joinResp.Content.Headers.ContentType?.MediaType);
            var joinBody = await joinResp.Content.ReadAsStringAsync();
            Assert.Contains(SpaceMessages.InvalidInvite, joinBody);
            Assert.DoesNotContain("Secret Cabin", joinBody, StringComparison.OrdinalIgnoreCase);

            baselineJoinBody ??= joinBody;
            Assert.Equal(baselineJoinBody, joinBody);
        }
    }

    [Fact]
    public async Task Already_member_preview_and_join_return_alreadyMember_true_without_consuming_invite()
    {
        var space = await CreateSpaceAsync(Client, "Family");
        var invite = await CreateInviteAsync(Client, space.Id);

        // Creator (already a member) previews the invite.
        var previewResp = await Client.GetAsync($"{InvitesRoute}/{invite.Token}");
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        var preview = (await previewResp.Content.ReadFromJsonAsync<InvitePreviewDto>())!;
        Assert.Equal(space.Id, preview.SpaceId);
        Assert.Equal("Family", preview.SpaceName);
        Assert.Equal(1, preview.MemberCount);
        Assert.True(preview.AlreadyMember);

        // Creator taps join -> 200 with AlreadyMember = true, invite stays unused!
        var joinResp = await Client.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);
        var joinResult = (await joinResp.Content.ReadFromJsonAsync<JoinSpaceResult>())!;
        Assert.Equal(space.Id, joinResult.SpaceId);
        Assert.Equal("Family", joinResult.SpaceName);
        Assert.True(joinResult.AlreadyMember);

        // Invite is still active and usable by another user.
        var activeInvites = (await Client.GetFromJsonAsync<List<SpaceInviteDto>>($"{SpacesRoute}/{space.Id}/invites"))!;
        Assert.Single(activeInvites, i => i.Id == invite.Id);

        var otherJoin = await Fixture.OtherClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        Assert.Equal(HttpStatusCode.OK, otherJoin.StatusCode);
        var otherResult = (await otherJoin.Content.ReadFromJsonAsync<JoinSpaceResult>())!;
        Assert.Equal(space.Id, otherResult.SpaceId);
        Assert.False(otherResult.AlreadyMember);
    }

    [Fact]
    public async Task Concurrent_join_only_lets_one_user_consume_the_invite()
    {
        var space = await CreateSpaceAsync(Client, "Race Test Space");
        var invite = await CreateInviteAsync(Client, space.Id);

        var (user1Client, user1) = await RegisterFreshAsync($"racer1-{Guid.NewGuid():N}@tests.local", "Racer 1");
        var (user2Client, user2) = await RegisterFreshAsync($"racer2-{Guid.NewGuid():N}@tests.local", "Racer 2");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<HttpResponseMessage> JoinAsync(HttpClient client)
        {
            await gate.Task;
            return await client.PostAsync($"{InvitesRoute}/{invite.Token}/join", content: null);
        }

        var t1 = JoinAsync(user1Client);
        var t2 = JoinAsync(user2Client);
        gate.SetResult();

        var responses = await Task.WhenAll(t1, t2);
        var statuses = responses.Select(r => r.StatusCode).OrderBy(s => s).ToArray();

        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.NotFound }, statuses);

        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.NotFound);
        Assert.Contains(SpaceMessages.InvalidInvite, await loser.Content.ReadAsStringAsync());

        var winner = responses.Single(r => r.StatusCode == HttpStatusCode.OK);
        var winResult = (await winner.Content.ReadFromJsonAsync<JoinSpaceResult>())!;
        Assert.Equal(space.Id, winResult.SpaceId);
        Assert.False(winResult.AlreadyMember);

        // Exactly two members total: creator + the one winner.
        var memberIds = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceMembers
                .AsNoTracking()
                .Where(m => m.SpaceId == space.Id)
                .Select(m => m.UserId)
                .ToListAsync();
        });

        Assert.Equal(2, memberIds.Count);
        Assert.Contains(Fixture.OwnerId, memberIds);
        var addedMemberId = memberIds.Single(id => id != Fixture.OwnerId);
        Assert.True(addedMemberId == user1.Id || addedMemberId == user2.Id);

        var dbInvite = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites.AsNoTracking().SingleAsync(i => i.Id == invite.Id);
        });
        Assert.NotNull(dbInvite.UsedAt);
        Assert.Equal(addedMemberId, dbInvite.UsedByUserId);
    }

    [Fact]
    public async Task Invite_logs_never_contain_raw_token_or_space_name()
    {
        var space = await CreateSpaceAsync(Client, "Top Secret Cottage");
        var invite1 = await CreateInviteAsync(Client, space.Id);
        var invite2 = await CreateInviteAsync(Client, space.Id);

        var previewResp = await Fixture.OtherClient.GetAsync($"{InvitesRoute}/{invite1.Token}");
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);

        var joinResp = await Fixture.OtherClient.PostAsync($"{InvitesRoute}/{invite1.Token}/join", null);
        Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);

        var cancelResp = await Client.DeleteAsync($"{SpacesRoute}/{space.Id}/invites/{invite2.Id}");
        Assert.Equal(HttpStatusCode.NoContent, cancelResp.StatusCode);

        var spaceLogs = Fixture.Logs.Entries("BillsMinimalApi.Spaces");
        Assert.Contains(spaceLogs, e => e.Message.Contains(invite1.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains(spaceLogs, e => e.Message.Contains(space.Id.ToString(), StringComparison.Ordinal));

        foreach (var secret in new[]
                 {
                     invite1.Token,
                     invite2.Token,
                     "Top Secret Cottage",
                     PostgresApiFixture.UserEmail,
                     PostgresApiFixture.OtherUserEmail,
                 })
        {
            Assert.DoesNotContain(
                Fixture.Logs.All(),
                e => e.Message.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Invite_preview_and_join_endpoints_require_auth_rate_limiting_policy()
    {
        var policies = await Fixture.ExecuteInScopeAsync(sp =>
        {
            var dataSource = sp.GetRequiredService<EndpointDataSource>();
            var routes = dataSource.Endpoints
                .OfType<RouteEndpoint>()
                .Where(e => e.RoutePattern.RawText is "/restapi/invites/{token}" or "/restapi/invites/{token}/join")
                .Select(e => (
                    Pattern: e.RoutePattern.RawText!,
                    Policy: e.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName))
                .ToList();
            return Task.FromResult(routes);
        });

        Assert.Equal(2, policies.Count);
        Assert.All(policies, p => Assert.Equal(RateLimitSetup.AuthPolicy, p.Policy));
    }

    [Fact]
    public async Task Serilog_request_logs_and_json_properties_redact_raw_invite_tokens()
    {
        var sink = new CapturingSerilogSink();
        var previousLogger = Log.Logger;

        var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILogEventSink>(sink);
            }));

        try
        {
            using var anon = factory.CreateClient();

            async Task<HttpClient> LoginOnFactoryAsync(string email)
            {
                var loginResp = await anon.PostAsJsonAsync("/auth/login", new LoginRequest
                {
                    Email = email,
                    Password = PostgresApiFixture.Password,
                });
                loginResp.EnsureSuccessStatusCode();
                var auth = (await loginResp.Content.ReadFromJsonAsync<AuthResponse>())!;
                var client = factory.CreateClient();
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
                return client;
            }

            using var creatorClient = await LoginOnFactoryAsync(PostgresApiFixture.UserEmail);
            using var joinerClient = await LoginOnFactoryAsync(PostgresApiFixture.OtherUserEmail);

            var space = await CreateSpaceAsync(creatorClient, "Redacted Request Space");
            var invite = await CreateInviteAsync(creatorClient, space.Id);

            var previewResp = await joinerClient.GetAsync($"{InvitesRoute}/{invite.Token}");
            Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);

            var joinResp = await joinerClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", content: null);
            Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);

            var formatter = new CompactJsonFormatter();
            var renderedLines = new List<string>();
            var jsonLines = new List<string>();

            foreach (var logEvent in sink.Events)
            {
                renderedLines.Add(logEvent.RenderMessage());

                using var writer = new StringWriter();
                formatter.Format(logEvent, writer);
                jsonLines.Add(writer.ToString());
            }

            // Confirm request logging actually emitted sanitized paths for preview and join,
            // and left non-invite routes untouched.
            Assert.Contains(renderedLines, m => m.Contains("HTTP \"GET\" \"/restapi/invites/{token}\" responded 200", StringComparison.Ordinal));
            Assert.Contains(renderedLines, m => m.Contains("HTTP \"POST\" \"/restapi/invites/{token}/join\" responded 200", StringComparison.Ordinal));
            Assert.Contains(renderedLines, m => m.Contains($"HTTP \"POST\" \"{SpacesRoute}/{space.Id}/invites\" responded 201", StringComparison.Ordinal));
            Assert.Contains(jsonLines, j => j.Contains("\"RequestPath\":\"/restapi/invites/{token}\"", StringComparison.Ordinal));
            Assert.Contains(jsonLines, j => j.Contains("\"RequestPath\":\"/restapi/invites/{token}/join\"", StringComparison.Ordinal));

            // Neither rendered console messages nor compact JSON properties may contain the raw token
            // (covering both UseSerilogRequestLogging and HostingLogScope on "Invite accepted").
            Assert.DoesNotContain(renderedLines, m => m.Contains(invite.Token, StringComparison.Ordinal));
            Assert.DoesNotContain(jsonLines, j => j.Contains(invite.Token, StringComparison.Ordinal));
        }
        finally
        {
            await factory.DisposeAsync();
            Log.Logger = previousLogger;
        }
    }

    private sealed class CapturingSerilogSink : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IReadOnlyList<LogEvent> Events => _events.ToList();

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }
}
