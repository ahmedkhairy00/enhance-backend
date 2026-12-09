using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The rules that decide what a unit is and when an appointment stops, tested without a database. These are the ones a
/// wrong answer costs money on: the same flat counted twice, the same buyer claimed twice, a page left up a day after
/// the term ended.
/// </summary>
public sealed class OwnershipRulesTests
{
    private static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");

    [Fact]
    public void A_unit_is_identified_by_its_project_building_and_number_when_the_owner_has_them()
    {
        var key = UnitKey.For("Palm Hills", "B12", "304", "12 Street", "Cairo", "New Cairo", 145);

        Assert.NotNull(key);
        Assert.Equal(UnitIdentitySource.UnitNumber, key!.Value.Source);
        Assert.StartsWith("u:", key.Value.Key);
    }

    [Fact]
    public void The_same_unit_typed_two_ways_produces_one_key()
    {
        // Arabic is folded the way an Egyptian owner types it: the hamza forms are one alef, and Arabic-Indic digits
        // are the digits they mean.
        var first = UnitKey.For("أبراج النيل", "ب١٢", "٣٠٤", null, "القاهرة", null, 145);
        var second = UnitKey.For("ابراج النيل", "ب12", "304", null, "القاهرة", null, 145);

        Assert.NotNull(first);
        Assert.Equal(first!.Value.Key, second!.Value.Key);
    }

    [Fact]
    public void A_unit_without_a_project_or_a_number_falls_back_to_the_address_and_the_area()
    {
        var key = UnitKey.For(null, null, null, "12 Gameat El Dowal", "Cairo", "Mohandessin", 120.04);

        Assert.NotNull(key);
        Assert.Equal(UnitIdentitySource.Address, key!.Value.Source);
        // The area is rounded to a tenth of a square metre, so 120.04 and 120 are the same flat.
        Assert.Equal(UnitKey.For(null, null, null, "12 gameat el dowal", "Cairo", "Mohandessin", 120)!.Value.Key,
            key.Value.Key);
    }

    [Fact]
    public void A_unit_with_neither_identity_is_refused_rather_than_guessed()
    {
        Assert.Null(UnitKey.For(null, null, null, null, "Cairo", null, 145));
        Assert.Null(UnitKey.For("Palm Hills", null, null, "12 Street", "Cairo", null, 0));
    }

    [Theory]
    [InlineData("+20 100 000 0000", "00201000000000")]
    [InlineData("01000000000", "+201000000000")]
    [InlineData("٠١٠٠٠٠٠٠٠٠٠", "01000000000")]
    public void One_buyer_written_differently_is_one_buyer(string left, string right) =>
        Assert.Equal(UnitKey.Buyer(left, null), UnitKey.Buyer(right, null));

    [Fact]
    public void A_buyer_with_neither_a_phone_nor_an_address_cannot_be_claimed() =>
        Assert.Null(UnitKey.Buyer("nonsense", "not-an-email"));

    [Fact]
    public void An_offer_runs_for_seven_or_fourteen_days_and_nothing_else()
    {
        var created = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));

        Assert.True(OfferTerms.IsOfferedTerm(created, created.AddDays(7)));
        Assert.True(OfferTerms.IsOfferedTerm(created, created.AddDays(14)));
        Assert.False(OfferTerms.IsOfferedTerm(created, created.AddDays(3)));
        Assert.False(OfferTerms.IsOfferedTerm(created, created.AddDays(10)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50.5)]
    [InlineData(-5)]
    public void A_discount_has_to_be_a_discount(decimal percentage) =>
        Assert.NotNull(OfferTerms.Check(percentage));

    [Theory]
    [InlineData(0.5)]
    [InlineData(10)]
    [InlineData(50)]
    public void A_discount_within_the_range_is_accepted(decimal percentage) =>
        Assert.Null(OfferTerms.Check(percentage));

    [Fact]
    public void An_appointment_runs_for_one_to_three_months()
    {
        var terms = new AppointmentTerms();
        var start = new DateOnly(2026, 1, 1);

        Assert.Null(terms.CheckTerm(start, start.AddMonths(1).AddDays(-1)));
        Assert.Null(terms.CheckTerm(start, start.AddMonths(3).AddDays(-1)));
        Assert.NotNull(terms.CheckTerm(start, start));
        Assert.NotNull(terms.CheckTerm(start, start.AddMonths(4)));
    }

    [Fact]
    public void An_appointment_lives_until_the_end_of_its_last_day_in_the_market_not_in_utc()
    {
        var appointment = new UnitAppointment
        {
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 1, 31),
            Status = AppointmentStatus.Active
        };

        Assert.Equal(new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.FromHours(2)),
            AppointmentClock.ExpiresAt(appointment, Cairo));

        // 23:30 on the last day in Cairo is still inside the term.
        Assert.True(AppointmentClock.IsLive(appointment, new DateTimeOffset(2026, 1, 31, 23, 30, 0, TimeSpan.FromHours(2)), Cairo));
        Assert.False(AppointmentClock.IsLive(appointment, new DateTimeOffset(2026, 2, 1, 0, 30, 0, TimeSpan.FromHours(2)), Cairo));
    }

    [Fact]
    public void A_status_that_says_active_cannot_keep_a_lapsed_appointment_alive()
    {
        var appointment = new UnitAppointment
        {
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 1, 31),
            Status = AppointmentStatus.Active
        };

        var after = new DateTimeOffset(2026, 2, 10, 9, 0, 0, TimeSpan.FromHours(2));

        Assert.Equal(AppointmentPhase.Lapsed, AppointmentClock.Phase(appointment, after, Cairo, 7));
        Assert.False(AppointmentClock.IsLive(appointment, after, Cairo));
    }

    [Fact]
    public void An_appointment_is_nudged_a_week_before_it_lapses_and_not_before()
    {
        var appointment = new UnitAppointment
        {
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 1, 31),
            Status = AppointmentStatus.Active
        };

        Assert.Equal(AppointmentPhase.Running,
            AppointmentClock.Phase(appointment, new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.FromHours(2)), Cairo, 7));
        Assert.Equal(AppointmentPhase.Nudging,
            AppointmentClock.Phase(appointment, new DateTimeOffset(2026, 1, 28, 9, 0, 0, TimeSpan.FromHours(2)), Cairo, 7));
    }

    [Fact]
    public void An_appointment_that_has_not_started_is_not_a_permission_yet()
    {
        var appointment = new UnitAppointment
        {
            StartDate = new DateOnly(2026, 2, 1),
            EndDate = new DateOnly(2026, 2, 28),
            Status = AppointmentStatus.Active
        };

        Assert.Equal(AppointmentPhase.NotStarted,
            AppointmentClock.Phase(appointment, new DateTimeOffset(2026, 1, 20, 9, 0, 0, TimeSpan.FromHours(2)), Cairo, 7));
        Assert.False(AppointmentClock.IsLive(appointment, new DateTimeOffset(2026, 1, 20, 9, 0, 0, TimeSpan.FromHours(2)), Cairo));
    }

    [Fact]
    public void A_declined_or_withdrawn_appointment_is_never_live()
    {
        var declined = new UnitAppointment
        {
            StartDate = new DateOnly(2026, 1, 1),
            EndDate = new DateOnly(2026, 3, 1),
            Status = AppointmentStatus.Declined
        };

        Assert.False(AppointmentClock.IsLive(declined, new DateTimeOffset(2026, 1, 15, 9, 0, 0, TimeSpan.FromHours(2)), Cairo));
    }
}
