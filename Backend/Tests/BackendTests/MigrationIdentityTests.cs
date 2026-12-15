using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace GamingCafe.Api.Tests;

/// <summary>
/// Migration history is append-only: databases in the field have recorded these ids in __EFMigrationsHistory, so an id
/// may never be renamed, removed or re-ordered, and a new migration must sort after every one that already shipped.
/// No database is needed; this reads the migration attributes from the API assembly.
/// </summary>
public class MigrationIdentityTests
{
    /// <summary>
    /// Every migration that has shipped, in the order EF applies them (ordinal order of the id). Append new ids at the
    /// end only when they ship; never edit or reorder an existing line. 20261208102000_MembershipAndWalletsFoundation is
    /// compiled out unless EnableExperimentalMembership=true and is therefore not part of the shipped history.
    /// </summary>
    private static readonly string[] ShippedHistory =
    [
        "20261202120000_InitialPostgreSqlSchema",
        "20261203120000_BranchFoundation",
        "20261203120000_PricingSnapshotAndQuotes",
        "20261203121000_StationFoundation",
        "20261203122000_EnrollmentRevision",
        "20261203170000_K01LayoutsAndTelemetry",
        "20261203202951_BusinessModulesAndArenaActions",
        "20261204190000_CommandLifecycle",
        "20261204200000_CommandObservation",
        "20261206160000_SessionRevision",
        "20261206170000_DeviceSessionRevision",
        "20261206180000_SessionTransferEvent",
        "20261207120000_SessionOperationIdempotency",
        "20261207130000_DurableSessionCompletionLock",
        "20261207140000_SessionInvoiceFinalization",
        "20261208100000_AuthRefreshAndBranchScope",
        "20261208100000_SessionEventTypesUnion",
        "20261208101000_BranchScopeBusinessModules",
        "20261208120000_SessionFinalInvoices",
        "20261209100000_ApprovedGameLaunchCatalog",
        "20261209110000_GameCatalogArtwork",
        "20261209140000_UserNotificationsAndCustomerWallets",
        "20261209180000_HumanSecurityRevision",
        "20261210120000_ReferentialIntegrityFollowUp",
        "20261213120000_BookingOccupancyProtection",
        "20261213140010_CustomerPortalAndDeviceEnrollment",
        "20261213181133_SessionActivationRecovery",
        "20261213190238_CustomerSelfServiceExtensions",
        "20261214051748_FoodOrderingAndPhotos",
        "20261215090000_RemoteCommandTypes"
    ];

    /// <summary>
    /// The only two timestamps shared by two migrations. They were applied under these ids and cannot be renamed;
    /// EF orders each pair by the name after the timestamp. No other pair is allowed.
    /// </summary>
    private static readonly string[] KnownSharedTimestamps = ["20261203120000", "20261208100000"];

    private const string CompiledOutUnlessExperimental = "20261208102000_MembershipAndWalletsFoundation";

    private static List<(string Id, Type Type)> Migrations() =>
        typeof(GamingCafeDbContext).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(Migration)))
            .Select(type => (Id: type.GetCustomAttribute<MigrationAttribute>()?.Id, Type: type))
            .Where(entry => entry.Id is not null && entry.Id != CompiledOutUnlessExperimental)
            .Select(entry => (Id: entry.Id!, entry.Type))
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void EveryMigration_IsWellFormed_BelongsToTheContext_AndIsNamedAfterItsClass()
    {
        var all = Migrations();
        all.Should().NotBeEmpty();
        foreach (var (id, type) in all)
        {
            id.Should().MatchRegex(@"^\d{14}_[A-Za-z][A-Za-z0-9]*$", $"{type.Name}: id must be yyyyMMddHHmmss_Name");
            id[15..].Should().Be(type.Name, "the class is named after the part of the id that follows the timestamp");
            type.GetCustomAttribute<DbContextAttribute>()?.ContextType.Should().Be(typeof(GamingCafeDbContext), $"{id} must belong to GamingCafeDbContext");
        }
    }

    [Fact]
    public void MigrationIds_AreUnique()
    {
        Migrations().GroupBy(entry => entry.Id, StringComparer.Ordinal).Where(group => group.Count() > 1)
            .Select(group => group.Key).Should().BeEmpty();
    }

    private static string[] SharedTimestamps(IEnumerable<string> ids) =>
        ids.GroupBy(id => id[..14]).Where(group => group.Count() > 1).Select(group => group.Key)
            .OrderBy(timestamp => timestamp, StringComparer.Ordinal).ToArray();

    private static bool IsAppendOnly(IReadOnlyList<string> sortedIds)
    {
        var lastShipped = ShippedHistory[^1];
        return sortedIds.Take(ShippedHistory.Length).SequenceEqual(ShippedHistory) &&
               sortedIds.Skip(ShippedHistory.Length).All(id => string.CompareOrdinal(id, lastShipped) > 0);
    }

    [Fact]
    public void NoNewMigration_ReusesAnExistingTimestamp()
    {
        SharedTimestamps(Migrations().Select(entry => entry.Id)).Should().Equal(KnownSharedTimestamps,
            "two migrations with one timestamp apply in name order, which is easy to break; give a new migration a timestamp of its own");
    }

    [Fact]
    public void ShippedHistory_IsAnUnchangedPrefix_AndEveryNewMigrationSortsAfterIt()
    {
        var ids = Migrations().Select(entry => entry.Id).ToList();

        ids.Take(ShippedHistory.Length).Should().Equal(ShippedHistory,
            "shipped migrations must keep their ids and their order; a new migration cannot be inserted before one that already shipped");
        ids.Skip(ShippedHistory.Length).Where(id => string.CompareOrdinal(id, ShippedHistory[^1]) <= 0).Should().BeEmpty(
            "a migration not yet in ShippedHistory must have a later timestamp than the last shipped one");
        IsAppendOnly(ids).Should().BeTrue();
    }

    [Fact]
    public void ShippedHistory_ItselfIsStrictlyOrdered()
    {
        for (var i = 1; i < ShippedHistory.Length; i++)
            string.CompareOrdinal(ShippedHistory[i - 1], ShippedHistory[i]).Should().BeNegative($"{ShippedHistory[i]} must sort after {ShippedHistory[i - 1]}");
    }

    // The two guards above must actually be able to fail: feed them histories that break each rule.
    [Fact]
    public void Guards_RejectABackdatedRenamedOrRemovedMigration()
    {
        static List<string> Sorted(IEnumerable<string> ids) => ids.OrderBy(id => id, StringComparer.Ordinal).ToList();

        IsAppendOnly(Sorted(ShippedHistory.Append("20261231090000_NextMigration"))).Should().BeTrue("a later migration is the normal case");
        IsAppendOnly(Sorted(ShippedHistory.Append("20261203130000_InsertedInTheMiddle"))).Should().BeFalse("backdated");
        IsAppendOnly(ShippedHistory.Skip(1).ToList()).Should().BeFalse("removed");
        IsAppendOnly(Sorted(ShippedHistory.Select(id => id == ShippedHistory[3] ? "20261203121000_StationFoundationRenamed" : id))).Should().BeFalse("renamed");
    }

    [Fact]
    public void Guards_RejectANewSharedTimestamp()
    {
        SharedTimestamps(ShippedHistory).Should().Equal(KnownSharedTimestamps);
        SharedTimestamps(ShippedHistory.Append("20261210120000_SecondOneWithTheSameTimestamp"))
            .Should().Contain("20261210120000").And.HaveCount(KnownSharedTimestamps.Length + 1);
    }
}
