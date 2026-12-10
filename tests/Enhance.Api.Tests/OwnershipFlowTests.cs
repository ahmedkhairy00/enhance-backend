using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Features.Ownership;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The moves a person actually makes, through the services that guard them: the owner setting a number, a broker
/// asking for a different one, a discount that must not become a price, an appointment that must stop being one.
/// </summary>
public sealed class OwnershipFlowTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(2));
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly End = new(2026, 2, 28);

    [Fact]
    public async Task Registering_a_unit_writes_its_first_price_as_an_event()
    {
        await using var harness = new OwnershipHarness();
        await using var db = harness.AsOwner(harness.OwnerA);
        var register = new UnitRegister(db, harness.OptionsAccessor);

        var outcome = await register.RegisterAsync(harness.OwnerA,
            new UnitDraft("Sodic", "C1", "11", null, "Cairo", "Sheikh Zayed", 90, 2, 2, 1, PropertyType.Apartment, 3_200_000m),
            Now);

        Assert.True(outcome.Ok);
        var unit = outcome.Value!;
        Assert.Equal(3_200_000m, unit.AskingPrice);
        Assert.Equal(Now, unit.PriceChangedAt);
        var priceEvent = Assert.Single(await db.UnitPriceEvents.Where(e => e.UnitId == unit.Id).ToListAsync());
        Assert.Equal(3_200_000m, priceEvent.Price);
        Assert.Equal(PriceEventSource.OwnerSet, priceEvent.Source);
    }

    [Fact]
    public async Task An_unverified_owner_cannot_register_a_flat()
    {
        await using var harness = new OwnershipHarness();
        await using (var setup = harness.AsPlatform())
        {
            var owner = await setup.OwnerAccounts.IgnoreQueryFilters().FirstAsync(o => o.Id == harness.OwnerA);
            owner.Status = OwnerVerificationStatus.PendingReview;
            await setup.SaveChangesAsync();
        }

        await using var db = harness.AsOwner(harness.OwnerA);
        var outcome = await new UnitRegister(db, harness.OptionsAccessor).RegisterAsync(harness.OwnerA,
            new UnitDraft("Sodic", "C1", "11", null, "Cairo", null, 90, null, null, null, PropertyType.Apartment, 3_000_000m), Now);

        Assert.Equal(Refusals.OwnerNotVerified, outcome.Refusal!.Code);
    }

    [Fact]
    public async Task The_owners_new_number_reaches_every_appointed_listing_and_no_other()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        var appointed = await harness.SeedListingAsync(harness.CompanyA, harness.UnitId, 4_900_000m);
        var unappointed = await harness.SeedListingAsync(harness.CompanyC, harness.UnitId, 4_800_000m);

        await using (var db = harness.AsOwner(harness.OwnerA))
            Assert.True((await new PriceBook(db, harness.OptionsAccessor)
                .SetByOwnerAsync(harness.OwnerA, harness.UnitId, 5_200_000m, "Market moved", Now)).Ok);

        await using var check = harness.AsPlatform();
        var appointedListing = await check.Properties.IgnoreQueryFilters().FirstAsync(p => p.Id == appointed);
        Assert.Equal(5_200_000m, appointedListing.Price);
        Assert.Equal(Now, appointedListing.PriceChangedAt);

        // A company with no appointment on this unit is not touched: it is not advertising this flat.
        var otherListing = await check.Properties.IgnoreQueryFilters().FirstAsync(p => p.Id == unappointed);
        Assert.Equal(4_800_000m, otherListing.Price);
    }

    [Fact]
    public async Task A_broker_can_ask_for_a_price_and_cannot_make_one()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);

        await using (var db = harness.AsCompany(harness.CompanyA))
        {
            var outcome = await new PriceBook(db, harness.OptionsAccessor)
                .RequestAsync(harness.CompanyA, harness.BrokerA, harness.UnitId, 4_500_000m, "Buyer offered less", Now);

            Assert.True(outcome.Ok);
            Assert.Equal(PriceChangeRequestStatus.Pending, outcome.Value!.Status);
        }

        await using var check = harness.AsPlatform();
        var unit = await check.OwnerUnits.IgnoreQueryFilters().FirstAsync(u => u.Id == harness.UnitId);
        Assert.Equal(OwnershipHarness.AskingPrice, unit.AskingPrice);
        // A request is not a price: no event was written, so nothing moved.
        Assert.Equal(0, await check.UnitPriceEvents.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_broker_cannot_ask_twice_at_once_and_the_owner_accepting_is_what_moves_the_price()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);

        Guid requestId;
        await using (var db = harness.AsCompany(harness.CompanyA))
        {
            var book = new PriceBook(db, harness.OptionsAccessor);
            requestId = (await book.RequestAsync(harness.CompanyA, harness.BrokerA, harness.UnitId, 4_500_000m, null, Now)).Value!.Id;
            var second = await book.RequestAsync(harness.CompanyA, harness.BrokerA, harness.UnitId, 4_400_000m, null, Now);
            Assert.Equal(Refusals.PriceRequestAlreadyPending, second.Refusal!.Code);
        }

        await using (var db = harness.AsOwner(harness.OwnerA))
        {
            var outcome = await new PriceBook(db, harness.OptionsAccessor)
                .DecideAsync(harness.OwnerA, requestId, accept: true, "Agreed for this buyer", Now);
            Assert.True(outcome.Ok);
            Assert.Equal(PriceEventSource.BrokerRequestAccepted, outcome.Value!.Source);
            Assert.Equal(requestId, outcome.Value.PriceChangeRequestId);
        }

        await using var check = harness.AsPlatform();
        var unit = await check.OwnerUnits.IgnoreQueryFilters().FirstAsync(u => u.Id == harness.UnitId);
        Assert.Equal(4_500_000m, unit.AskingPrice);
    }

    [Fact]
    public async Task An_offer_without_a_registered_buyer_is_refused()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);

        await using var db = harness.AsOwner(harness.OwnerA);
        var book = new OfferBook(db, harness.OptionsAccessor);

        Assert.Equal(Refusals.OfferNeedsBuyer,
            (await book.CreateAsync(harness.OwnerA, harness.UnitId, 10m, 7, null, Now)).Refusal!.Code);
        Assert.Equal(Refusals.OfferNeedsBuyer,
            (await book.CreateAsync(harness.OwnerA, harness.UnitId, 10m, 7, Guid.Empty, Now)).Refusal!.Code);

        // An id that is not a buyer registered on this unit is not a buyer.
        Assert.Equal(Refusals.OfferNeedsBuyer,
            (await book.CreateAsync(harness.OwnerA, harness.UnitId, 10m, 7, Guid.NewGuid(), Now)).Refusal!.Code);

        await using var check = harness.AsPlatform();
        Assert.Equal(0, await check.UnitDiscountOffers.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task A_discount_is_measured_against_the_asking_price_and_never_against_a_published_one()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        var buyer = await harness.SeedEnquiryAsync(harness.CompanyA, "+201000000000", Now);

        // The company published a stale number. It must not become the base of the owner's discount.
        await harness.SeedListingAsync(harness.CompanyA, harness.UnitId, 4_000_000m);

        await using (var db = harness.AsOwner(harness.OwnerA))
        {
            var outcome = await new OfferBook(db, harness.OptionsAccessor)
                .CreateAsync(harness.OwnerA, harness.UnitId, 10m, 7, buyer, Now);

            Assert.True(outcome.Ok);
            var offer = outcome.Value!;
            Assert.Equal(buyer, offer.UnitEnquiryId);
            Assert.Equal(OwnershipHarness.AskingPrice, offer.ReferencePrice);
            Assert.Equal(4_500_000m, offer.OfferedPrice);
            Assert.Equal(Now.AddDays(7), offer.ExpiresAt);
        }

        await using var check = harness.AsPlatform();
        var unit = await check.OwnerUnits.IgnoreQueryFilters().FirstAsync(u => u.Id == harness.UnitId);
        Assert.Equal(OwnershipHarness.AskingPrice, unit.AskingPrice);
        // The offer wrote no price event, so the public "last changed" date does not move for a discount.
        Assert.Equal(0, await check.UnitPriceEvents.IgnoreQueryFilters().CountAsync());

        var listing = await check.Properties.IgnoreQueryFilters().FirstAsync(p => p.UnitId == harness.UnitId);
        Assert.Equal(4_000_000m, listing.Price);
    }

    [Fact]
    public async Task An_offer_never_reaches_the_public_page()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        var buyer = await harness.SeedEnquiryAsync(harness.CompanyA, "+201000000000", Now);
        var listingId = await harness.SeedListingAsync(harness.CompanyA, harness.UnitId, OwnershipHarness.AskingPrice);

        DateTimeOffset? priceChangedBefore;
        await using (var before = harness.AsCompany(harness.CompanyA))
            priceChangedBefore = (await before.Properties.FirstAsync(p => p.Id == listingId)).PriceChangedAt;

        UnitDiscountOffer offer;
        await using (var db = harness.AsOwner(harness.OwnerA))
        {
            var outcome = await new OfferBook(db, harness.OptionsAccessor)
                .CreateAsync(harness.OwnerA, harness.UnitId, 15m, 7, buyer, Now);
            Assert.True(outcome.Ok);
            offer = outcome.Value!;
        }

        // Read the listing the way the public page reads it: one workspace's published rows, no owner in sight.
        await using (var published = harness.AsCompany(harness.CompanyA))
        {
            var page = await published.Properties.FirstAsync(p => p.Id == listingId && p.IsPublished);
            Assert.Equal(OwnershipHarness.AskingPrice, page.Price);
            Assert.Equal(priceChangedBefore, page.PriceChangedAt);
            // The offer is real, and it is 15% below the number the page shows. It is simply not on the page.
            Assert.True(offer.OfferedPrice < page.Price);
        }
    }

    [Fact]
    public async Task An_offer_reaches_the_broker_who_registered_the_buyer_and_nobody_else()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        await harness.SeedAppointmentAsync(harness.CompanyB, AppointmentMode.Shared, Start, End);

        var buyersBuyer = await harness.SeedEnquiryAsync(harness.CompanyA, "+201000000000", Now);

        await using (var db = harness.AsOwner(harness.OwnerA))
            Assert.True((await new OfferBook(db, harness.OptionsAccessor)
                .CreateAsync(harness.OwnerA, harness.UnitId, 5m, 14, buyersBuyer, Now)).Ok);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var offers = await new OfferBook(alpha, harness.OptionsAccessor)
                .ForCompanyAsync(harness.CompanyA, harness.UnitId, Now);
            var only = Assert.Single(offers);
            Assert.Equal(5m, only.Percentage);
            Assert.Equal(buyersBuyer, only.UnitEnquiryId);
        }

        // Company B is appointed to the same flat and sees nothing: the offer names a buyer, not a market.
        await using (var beta = harness.AsCompany(harness.CompanyB))
            Assert.Empty(await new OfferBook(beta, harness.OptionsAccessor)
                .ForCompanyAsync(harness.CompanyB, harness.UnitId, Now));

        await using (var gamma = harness.AsCompany(harness.CompanyC))
            Assert.Empty(await new OfferBook(gamma, harness.OptionsAccessor)
                .ForCompanyAsync(harness.CompanyC, harness.UnitId, Now));
    }

    [Fact]
    public async Task An_offer_stops_on_its_seventh_day_and_the_sweep_says_so_in_the_table()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        var buyer = await harness.SeedEnquiryAsync(harness.CompanyA, "+201000000000", Now);

        await using (var db = harness.AsOwner(harness.OwnerA))
            Assert.True((await new OfferBook(db, harness.OptionsAccessor)
                .CreateAsync(harness.OwnerA, harness.UnitId, 8m, 7, buyer, Now)).Ok);

        var daySix = Now.AddDays(6);
        var dayEight = Now.AddDays(8);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
            Assert.Single(await new OfferBook(alpha, harness.OptionsAccessor).ForCompanyAsync(harness.CompanyA, harness.UnitId, daySix));

        await using (var alpha = harness.AsCompany(harness.CompanyA))
            Assert.Empty(await new OfferBook(alpha, harness.OptionsAccessor).ForCompanyAsync(harness.CompanyA, harness.UnitId, dayEight));

        await using (var sweepDb = harness.AsPlatform())
            Assert.Equal(1, (await new ExpirySweep(sweepDb, harness.OptionsAccessor).RunAsync(dayEight)).OffersExpired);

        await using var check = harness.AsPlatform();
        Assert.Equal(DiscountOfferStatus.Expired,
            (await check.UnitDiscountOffers.IgnoreQueryFilters().FirstAsync()).Status);
    }

    [Fact]
    public async Task A_company_without_a_verified_licence_cannot_be_appointed()
    {
        await using var harness = new OwnershipHarness();
        await using var db = harness.AsCompany(harness.UnlicensedCompany);

        var outcome = await new AppointmentBook(db, harness.OptionsAccessor).RequestAsync(harness.UnlicensedCompany,
            harness.BrokerA, harness.UnitId, AppointmentMode.Shared, Start, End, 2.5m, 0, Now);

        Assert.Equal(Refusals.CompanyNotVerified, outcome.Refusal!.Code);
    }

    [Fact]
    public async Task An_exclusive_appointment_keeps_every_other_company_out()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Exclusive, Start, End);

        await using (var db = harness.AsCompany(harness.CompanyB))
        {
            var book = new AppointmentBook(db, harness.OptionsAccessor);
            var exclusive = await book.RequestAsync(harness.CompanyB, harness.BrokerB, harness.UnitId,
                AppointmentMode.Exclusive, Start, End, 2.5m, 0, Now);
            Assert.Equal(Refusals.ExclusiveAppointmentHeld, exclusive.Refusal!.Code);

            // Shared is still open: exclusivity means nobody else may hold it exclusively, not that nobody else may
            // advertise it. The request waits for the owner either way.
            var shared = await book.RequestAsync(harness.CompanyB, harness.BrokerB, harness.UnitId,
                AppointmentMode.Shared, Start, End, 2.5m, 0, Now);
            Assert.True(shared.Ok);
            Assert.Equal(AppointmentStatus.AwaitingOwnerApproval, shared.Value!.Status);
        }
    }

    [Fact]
    public async Task The_market_cap_stops_a_fourth_company_holding_the_same_unit()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        await harness.SeedAppointmentAsync(harness.CompanyB, AppointmentMode.Shared, Start, End);
        await harness.SeedAppointmentAsync(harness.CompanyC, AppointmentMode.Shared, Start, End);

        await using var db = harness.AsCompany(harness.CompanyD);
        var outcome = await new AppointmentBook(db, harness.OptionsAccessor).RequestAsync(harness.CompanyD,
            harness.BrokerB, harness.UnitId, AppointmentMode.Shared, Start, End, 2.5m, 0, Now);

        Assert.Equal(Refusals.TooManyCompaniesAppointed, outcome.Refusal!.Code);
    }

    [Fact]
    public async Task The_owner_approval_records_who_when_and_from_where()
    {
        await using var harness = new OwnershipHarness();
        Guid appointmentId;

        await using (var db = harness.AsCompany(harness.CompanyA))
        {
            var outcome = await new AppointmentBook(db, harness.OptionsAccessor).RequestAsync(harness.CompanyA,
                harness.BrokerA, harness.UnitId, AppointmentMode.Shared, Start, End, 2.5m, 0, Now);
            Assert.True(outcome.Ok);
            Assert.Equal(AppointmentStatus.AwaitingOwnerApproval, outcome.Value!.Status);
            appointmentId = outcome.Value.Id;
        }

        // A company may not approve itself: the row is not even visible to it as an owner decision.
        await using (var alpha = harness.AsCompany(harness.CompanyA))
            Assert.Equal(Refusals.AppointmentNotYours,
                (await new AppointmentBook(alpha, harness.OptionsAccessor).ApproveAsync(harness.OwnerA, appointmentId,
                    "10.0.0.1", "agent", null, Now)).Refusal!.Code);

        await using (var db = harness.AsOwner(harness.OwnerA))
        {
            var outcome = await new AppointmentBook(db, harness.OptionsAccessor).ApproveAsync(harness.OwnerA,
                appointmentId, "197.41.10.20", "Mozilla/5.0", "Agreed for three months", Now);
            Assert.True(outcome.Ok);

            var decision = outcome.Value!;
            Assert.Equal(AppointmentDecisionKind.Approved, decision.Kind);
            Assert.Equal(AppointmentActor.Owner, decision.Actor);
            Assert.Equal(harness.OwnerA, decision.ActorOwnerAccountId);
            Assert.Equal("197.41.10.20", decision.IpAddress);
            Assert.Equal("Mozilla/5.0", decision.UserAgent);
            Assert.Equal(Now, decision.DecidedAt);
        }

        await using var check = harness.AsPlatform();
        var appointment = await check.UnitAppointments.IgnoreQueryFilters().FirstAsync();
        Assert.Equal(AppointmentStatus.Active, appointment.Status);
        Assert.Equal(harness.OwnerA, appointment.ApprovedByOwnerAccountId);
    }

    [Fact]
    public async Task A_company_that_withdraws_stops_being_allowed_to_publish()
    {
        await using var harness = new OwnershipHarness();
        var appointment = await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var register = new UnitRegister(alpha, harness.OptionsAccessor);
            Assert.True(await register.MayPublishAsync(harness.CompanyA, harness.UnitId, Now));
        }

        await using (var alpha = harness.AsCompany(harness.CompanyA))
            Assert.True((await new AppointmentBook(alpha, harness.OptionsAccessor)
                .WithdrawAsync(appointment.Id, "197.41.10.20", "agent", "Sold it ourselves", Now)).Ok);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
            Assert.False(await new UnitRegister(alpha, harness.OptionsAccessor)
                .MayPublishAsync(harness.CompanyA, harness.UnitId, Now));
    }

    [Fact]
    public async Task The_first_company_to_register_a_buyer_owns_the_lead_and_the_second_one_knows_it()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);
        await harness.SeedAppointmentAsync(harness.CompanyB, AppointmentMode.Shared, Start, End);

        await using (var alpha = harness.AsCompany(harness.CompanyA))
        {
            var outcome = await new LeadClaimBook(alpha, harness.OptionsAccessor).RegisterAsync(harness.CompanyA,
                harness.UnitId, null, "Buyer One", "+20 100 000 0000", null, Now);
            Assert.True(outcome.Ok);
            Assert.True(outcome.Value!.IsFirstForBuyer);
            Assert.Equal(harness.CompanyA, outcome.Value.LeadOwnerTenantId);
        }

        await using (var beta = harness.AsCompany(harness.CompanyB))
        {
            var outcome = await new LeadClaimBook(beta, harness.OptionsAccessor).RegisterAsync(harness.CompanyB,
                harness.UnitId, null, "Buyer One", "01000000000", null, Now.AddHours(2));
            Assert.True(outcome.Ok);
            Assert.False(outcome.Value!.IsFirstForBuyer);
            Assert.Equal(harness.CompanyA, outcome.Value.LeadOwnerTenantId);
        }

        // A different buyer is a different lead, for the company that registered them.
        await using (var beta = harness.AsCompany(harness.CompanyB))
        {
            var outcome = await new LeadClaimBook(beta, harness.OptionsAccessor).RegisterAsync(harness.CompanyB,
                harness.UnitId, null, "Buyer Two", "+20 100 000 0009", null, Now.AddHours(3));
            Assert.True(outcome.Value!.IsFirstForBuyer);
            Assert.Equal(harness.CompanyB, outcome.Value.LeadOwnerTenantId);
        }
    }

    [Fact]
    public async Task An_enquiry_without_a_phone_or_an_address_cannot_be_claimed()
    {
        await using var harness = new OwnershipHarness();
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, Start, End);

        await using var alpha = harness.AsCompany(harness.CompanyA);
        var outcome = await new LeadClaimBook(alpha, harness.OptionsAccessor).RegisterAsync(harness.CompanyA,
            harness.UnitId, null, "Buyer", "call me", "not-an-email", Now);

        Assert.Equal(Refusals.EnquiryNeedsBuyer, outcome.Refusal!.Code);
    }

    [Fact]
    public async Task The_sweep_unpublishes_what_the_clock_has_ended_and_leaves_everything_else_alone()
    {
        await using var harness = new OwnershipHarness();

        // Ended last month, still marked active because nothing has swept since.
        await harness.SeedAppointmentAsync(harness.CompanyA, AppointmentMode.Shared, new DateOnly(2025, 11, 1),
            new DateOnly(2025, 12, 31));
        // Running, and within a week of its last day.
        await harness.SeedAppointmentAsync(harness.CompanyB, AppointmentMode.Shared, new DateOnly(2025, 12, 1),
            new DateOnly(2026, 1, 5));

        var lapsedListing = await harness.SeedListingAsync(harness.CompanyA, harness.UnitId, 5_000_000m);
        var liveListing = await harness.SeedListingAsync(harness.CompanyB, harness.UnitId, 5_000_000m);
        var legacyListing = await harness.SeedListingAsync(harness.CompanyC, null, 3_000_000m);

        SweepReport report;
        await using (var db = harness.AsPlatform())
            report = await new ExpirySweep(db, harness.OptionsAccessor).RunAsync(Now);

        Assert.Equal(1, report.AppointmentsExpired);
        Assert.Equal(1, report.ListingsUnpublished);
        Assert.Single(report.AppointmentsToNudge);

        await using var check = harness.AsPlatform();
        Assert.False((await check.Properties.IgnoreQueryFilters().FirstAsync(p => p.Id == lapsedListing)).IsPublished);
        Assert.True((await check.Properties.IgnoreQueryFilters().FirstAsync(p => p.Id == liveListing)).IsPublished);
        // A listing about a flat no owner registered is the company's own business and is not touched.
        Assert.True((await check.Properties.IgnoreQueryFilters().FirstAsync(p => p.Id == legacyListing)).IsPublished);

        Assert.Equal(AppointmentStatus.Expired,
            (await check.UnitAppointments.IgnoreQueryFilters()
                .FirstAsync(a => a.CompanyTenantId == harness.CompanyA)).Status);
    }
}
