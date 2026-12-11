using BillsMinimalApi.Models;
using BillsMinimalApi.Spending;
using Bogus;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Data;

public static class DbSeeder
{
    /// <summary>
    /// The account a reviewer logs into. Published in the README on purpose:
    /// a deployed demo nobody can get into is a link, not a demo. It holds
    /// nothing but generated data, and it is an ordinary account with no
    /// elevated rights — the worst anyone can do with it is edit fake bills.
    /// </summary>
    public const string DemoEmail = "demo@billsapp.dev";

    public const string DemoPassword = "Demo12345";

    public static async Task SeedAsync(AppDbContext db, UserManager<AppUser> users)
    {
        var demo = await users.FindByEmailAsync(DemoEmail);

        if (demo is null)
        {
            demo = new AppUser
            {
                UserName = DemoEmail,
                Email = DemoEmail,
                DisplayName = "Demo",
                // There is no mail server in this stack and nothing checks the
                // flag, but leaving it false would be a lie in the one table
                // where the answer is knowable.
                EmailConfirmed = true,
            };

            var created = await users.CreateAsync(demo, DemoPassword);

            if (!created.Succeeded)
            {
                // Worth failing startup over: without this account the seeded
                // bills have no owner to belong to, and the documented
                // credentials do not work.
                throw new InvalidOperationException(
                    "Could not create the demo user: "
                    + string.Join("; ", created.Errors.Select(e => e.Description)));
            }
        }

        // The one account in this app that must not be lockable.
        //
        // Everywhere else, five wrong passwords and a fifteen-minute pause is
        // exactly right. Here the password is printed in the README, so there is
        // nothing to guess and nothing to protect — all the lockout can do is
        // hand any visitor a fifteen-minute kill switch on the front door of the
        // demo, and a reviewer who arrives during someone else's joke reads it
        // as an app that does not work.
        //
        // Only this account: LockoutEnabled is per user, and UserManager checks
        // it before it looks at the failure count, so every registered account
        // keeps the protection.
        //
        // Set on every boot rather than in the object initializer above, because
        // CreateAsync overwrites the flag from Lockout.AllowedForNewUsers — and
        // because a database that predates this line needs repairing rather than
        // leaving locked.
        if (demo.LockoutEnabled)
        {
            demo.LockoutEnabled = false;
            await users.UpdateAsync(demo);
        }

        var personalSpace = await db.Spaces
            .SingleOrDefaultAsync(s => s.PersonalOwnerId == demo.Id);

        if (personalSpace is null)
        {
            var now = DateTime.UtcNow;
            personalSpace = new Space
            {
                Name = "Personal",
                IsPersonal = true,
                PersonalOwnerId = demo.Id,
                Version = 1,
                CreateTime = now,
            };

            db.Spaces.Add(personalSpace);
            await db.SaveChangesAsync();

            db.SpaceMembers.Add(new SpaceMember
            {
                SpaceId = personalSpace.Id,
                UserId = demo.Id,
                JoinedAt = now,
            });
            await db.SaveChangesAsync();
        }

        // IgnoreQueryFilters, and scoped to the demo user's Personal space by hand.
        //
        // Two things are going on. The space filter reads ICurrentSpace,
        // which is 0 here because startup is not a request — so without
        // IgnoreQueryFilters these queries match nothing and would reseed on
        // every single boot. And once the filter is off, "are there any rows" is
        // the wrong question: one registered user's data would leave the demo
        // account empty.
        //
        // Bills and purchases are checked separately, so a database seeded before
        // the ledger existed still gets its demo purchases on the next boot.
        if (!await db.Bills.IgnoreQueryFilters().AnyAsync(b => b.SpaceId == personalSpace.Id))
        {
            // CreateTime and Version are stamped by AppDbContext.StampAuditFields,
            // so they are deliberately absent here. Due dates are spread across
            // the last five months and the next one so the dashboard's monthly
            // chart and the table's pager both have real data to work with.
            var bills = new Faker<Bill>()
                .RuleFor(b => b.SpaceId, _ => personalSpace.Id)
                .RuleFor(b => b.PayeeName, f => f.Company.CompanyName())
                .RuleFor(b => b.DueDate, f => f.Date.Between(
                    DateTime.UtcNow.AddMonths(-5),
                    DateTime.UtcNow.AddMonths(1)))
                .RuleFor(b => b.PaymentDue, f => Math.Round(f.Random.Decimal(10, 500), 2))
                .RuleFor(b => b.Paid, f => f.Random.Bool())
                .FinishWith((_, b) => b.PaidByUserId = b.Paid ? demo.Id : null);

            var fakeBills = bills.Generate(25);

            db.Bills.AddRange(fakeBills);

            // Paid bills are spending. The same rule the bill endpoints apply,
            // applied by hand because nothing here goes through an endpoint —
            // and dated the due date, as the backfill dates bills it finds
            // already paid.
            db.Expenses.AddRange(fakeBills
                .Where(BillSpending.ShouldHaveExpense)
                .Select(b => BillSpending.NewExpense(b, UtcDateTime.Normalize(b.DueDate).Date)));

            await db.SaveChangesAsync();
        }

        if (!await db.Expenses.IgnoreQueryFilters().AnyAsync(e => e.SpaceId == personalSpace.Id && e.BillId == null))
        {
            db.Expenses.AddRange(DemoPurchases.Generate(personalSpace.Id, demo.Id, UtcDateTime.Today));
            await db.SaveChangesAsync();
        }
    }
}
