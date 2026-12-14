using FluentAssertions;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Xunit;

namespace GamingCafe.Api.Tests;

public sealed class StationOccupancyRulesTests
{
    private static readonly DateTime T = new(2026, 12, 13, 16, 0, 0, DateTimeKind.Utc);
    private static StationOccupancyRules.Interval Booking(int startMinutes, int lengthMinutes) => new(T.AddMinutes(startMinutes), T.AddMinutes(startMinutes + lengthMinutes));

    [Fact]
    public void Specification_example_session_ends_1600_booking_at_1630_buffer_5_allows_25_minutes()
    {
        var latest = StationOccupancyRules.LatestPermittedEnd(T, new[] { Booking(30, 60) }, TimeSpan.FromMinutes(5));
        latest.Should().Be(T.AddMinutes(25));
        StationOccupancyRules.MaxAdditionalMinutes(T, latest).Should().Be(25);
        (15 <= StationOccupancyRules.MaxAdditionalMinutes(T, latest)).Should().BeTrue("a 15-minute extension may be permitted");
        (30 <= StationOccupancyRules.MaxAdditionalMinutes(T, latest)).Should().BeFalse("a 30-minute extension must be rejected");
    }

    [Fact]
    public void Nothing_booked_means_only_the_general_cap_applies() =>
        StationOccupancyRules.MaxAdditionalMinutes(T, StationOccupancyRules.LatestPermittedEnd(T, [], TimeSpan.FromMinutes(5))).Should().Be(480);

    [Fact]
    public void The_nearest_future_booking_decides_and_past_bookings_are_ignored()
    {
        var latest = StationOccupancyRules.LatestPermittedEnd(T, new[] { Booking(-120, 60), Booking(90, 30), Booking(45, 30) }, TimeSpan.FromMinutes(5));
        latest.Should().Be(T.AddMinutes(40));
    }

    [Fact]
    public void A_booking_inside_the_buffer_leaves_zero_minutes_never_negative()
    {
        var latest = StationOccupancyRules.LatestPermittedEnd(T, new[] { Booking(3, 30) }, TimeSpan.FromMinutes(5));
        StationOccupancyRules.MaxAdditionalMinutes(T, latest).Should().Be(0);
    }

    [Fact]
    public void Intervals_are_half_open_so_back_to_back_does_not_overlap()
    {
        StationOccupancyRules.Overlaps(Booking(0, 60), Booking(60, 60)).Should().BeFalse();
        StationOccupancyRules.Overlaps(Booking(0, 60), Booking(59, 60)).Should().BeTrue();
        StationOccupancyRules.Overlaps(StationOccupancyRules.WithBuffer(Booking(0, 60), TimeSpan.FromMinutes(5)), Booking(64, 30)).Should().BeTrue();
        StationOccupancyRules.Overlaps(StationOccupancyRules.WithBuffer(Booking(0, 60), TimeSpan.FromMinutes(5)), Booking(65, 30)).Should().BeFalse();
    }

    [Fact]
    public void A_paused_session_occupies_the_station_for_its_remaining_time_from_now()
    {
        var session = new GamingSession { SessionStatus = "PAUSED", AllocatedDurationMinutes = 60, ElapsedSeconds = 20 * 60, EndTimeUtc = T };
        var now = T.AddMinutes(30);
        StationOccupancyGuard.CurrentOccupancyEnd(session, now).Should().Be(now.AddMinutes(40));
        var active = new GamingSession { SessionStatus = "ACTIVE", EndTimeUtc = T.AddMinutes(10) };
        StationOccupancyGuard.CurrentOccupancyEnd(active, T).Should().Be(T.AddMinutes(10));
    }
}
