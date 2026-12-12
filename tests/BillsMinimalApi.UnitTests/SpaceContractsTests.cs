using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class SpaceContractsTests
{
    [Theory]
    [InlineData("sam@example.com", "sam")]
    [InlineData("  alex.chen@domain.ca  ", "alex.chen")]
    [InlineData("@nope.com", "User")]
    [InlineData("   @nope.com", "User")]
    [InlineData("   ", "User")]
    [InlineData("", "User")]
    [InlineData(null, "User")]
    public void FromEmail_extracts_local_part_or_falls_back_to_User(string? email, string expected)
    {
        Assert.Equal(expected, DisplayNames.FromEmail(email));
    }

    [Fact]
    public void FromEmail_truncates_local_part_to_MaxDisplayNameLength()
    {
        var longLocal = new string('a', 80);
        var result = DisplayNames.FromEmail($"{longLocal}@example.com");
        Assert.Equal(SpaceLimits.MaxDisplayNameLength, result.Length);
    }

    [Fact]
    public void Normalize_prefers_trimmed_display_name_and_falls_back_to_email()
    {
        Assert.Equal("Sam", DisplayNames.Normalize("  Sam  ", "other@example.com"));
        Assert.Equal("other", DisplayNames.Normalize("   ", "other@example.com"));
        Assert.Equal("other", DisplayNames.Normalize(null, "other@example.com"));
        Assert.Equal("User", DisplayNames.Normalize(null, null));
    }

    [Fact]
    public void Header_and_limits_match_spec()
    {
        Assert.Equal("X-Space-Id", SpaceHeaders.HeaderName);
        Assert.Equal(60, SpaceLimits.MaxNameLength);
        Assert.Equal(60, SpaceLimits.MaxDisplayNameLength);
        Assert.Equal(20, SpaceLimits.MaxActiveInvites);
        Assert.Equal(7, SpaceLimits.InviteLifetimeDays);
        Assert.Equal(140, SpaceLimits.MaxSettlementNoteLength);
    }

    [Fact]
    public void SpaceMessages_match_verbatim_spec_text()
    {
        Assert.Equal("Give the space a name of 1 to 60 characters.", SpaceMessages.BadName);
        Assert.Equal("Give your display name 1 to 60 characters.", SpaceMessages.BadDisplayName);
        Assert.Equal("Personal space can't be renamed, shared or left.", SpaceMessages.PersonalReadOnly);
        Assert.Equal("This invite link is no longer valid.", SpaceMessages.InvalidInvite);
        Assert.Equal("Too many open invite links. Cancel an old one first.", SpaceMessages.TooManyInvites);
        Assert.Equal("Something changed while you were editing. Reload and try again.", SpaceMessages.Changed);
        Assert.Equal("Credit card payment bills can only live in Personal.", SpaceMessages.NoCardPaymentInShared);
        Assert.Equal("Repeating bills can't move between spaces.", SpaceMessages.CannotMoveRepeating);
        Assert.Equal("Only the person who paid can move this out of the space.", SpaceMessages.OnlyPayerCanMoveOut);
        Assert.Equal("Pick at least one person to split with.", SpaceMessages.EmptySplit);
        Assert.Equal("Settle your balance before leaving this space.", SpaceMessages.SettleBeforeLeaving);
        Assert.Equal("Choose two different members and an amount greater than zero.", SpaceMessages.BadSettlement);
        Assert.Equal("This item involves someone who has left the space, so its amount and split are locked.", SpaceMessages.LockedByFormerMember);
    }

    [Fact]
    public void ImportRowDto_defaults_SpaceName_to_null()
    {
        var row = new ImportRowDto();
        Assert.Null(row.SpaceName);
        row.SpaceName = "Household";
        Assert.Equal("Household", row.SpaceName);
    }

    [Fact]
    public void Space_dtos_construct_with_expected_properties()
    {
        var joinedAt = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
        var expiresAt = joinedAt.AddDays(SpaceLimits.InviteLifetimeDays);

        var me = new MeDto("u1", "sam@example.com", "Sam");
        Assert.Equal("u1", me.Id);
        Assert.Equal("sam@example.com", me.Email);
        Assert.Equal("Sam", me.DisplayName);

        var updateMe = new UpdateMeRequest("Sammy");
        Assert.Equal("Sammy", updateMe.DisplayName);

        var member = new SpaceMemberDto("u1", "Sam", "sam@example.com", joinedAt);
        var space = new SpaceDto(42, "Household", false, 1, new List<SpaceMemberDto> { member });
        Assert.Equal(42, space.Id);
        Assert.Equal("Household", space.Name);
        Assert.False(space.IsPersonal);
        Assert.Equal(1, space.Version);
        Assert.Single(space.Members);

        var create = new CreateSpaceRequest("Household");
        Assert.Equal("Household", create.Name);

        var rename = new RenameSpaceRequest("Home", 2);
        Assert.Equal("Home", rename.Name);
        Assert.Equal(2, rename.Version);

        var leave = new LeaveSpaceRequest(true);
        Assert.True(leave.ConfirmDelete);

        var conflict = new LeaveSpaceConflict(3, 5, "Confirm");
        Assert.Equal(3, conflict.BillCount);
        Assert.Equal(5, conflict.ExpenseCount);
        Assert.Equal("Confirm", conflict.Message);

        var invite = new SpaceInviteDto(7, "Sam", joinedAt, expiresAt);
        Assert.Equal(7, invite.Id);
        Assert.Equal("Sam", invite.CreatedByName);
        Assert.Equal(joinedAt, invite.CreateTime);
        Assert.Equal(expiresAt, invite.ExpiresAt);

        var createdInvite = new CreatedInviteDto(7, "tok", "Sam", expiresAt);
        Assert.Equal("tok", createdInvite.Token);

        var preview = new InvitePreviewDto(42, "Household", 2, false);
        Assert.Equal(42, preview.SpaceId);
        Assert.Equal("Household", preview.SpaceName);
        Assert.Equal(2, preview.MemberCount);
        Assert.False(preview.AlreadyMember);

        var joined = new JoinSpaceResult(42, "Household", true);
        Assert.Equal(42, joined.SpaceId);
        Assert.Equal("Household", joined.SpaceName);
        Assert.True(joined.AlreadyMember);
    }
}
