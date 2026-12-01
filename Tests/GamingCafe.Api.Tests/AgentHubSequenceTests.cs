using System;
using FluentAssertions;
using GamingCafe.Api.Hubs;
using Xunit;

namespace GamingCafe.Api.Tests;

public class AgentHubSequenceTests
{
    [Fact]
    public void HeartbeatSequence_ValidatesFirstSequentialDuplicateOutOfOrderAndMissing()
    {
        AgentHub.ResetSequenceTrackingForTesting();
        var deviceId = Guid.NewGuid();

        var missing = AgentHub.ValidateAndAdvanceSequence(deviceId, 0);
        missing.Accepted.Should().BeFalse();
        missing.Status.Should().Be("MISSING_SEQUENCE");

        var first = AgentHub.ValidateAndAdvanceSequence(deviceId, 1);
        first.Accepted.Should().BeTrue();
        first.Status.Should().Be("ACCEPTED");

        var second = AgentHub.ValidateAndAdvanceSequence(deviceId, 2);
        second.Accepted.Should().BeTrue();

        var dup = AgentHub.ValidateAndAdvanceSequence(deviceId, 2);
        dup.Accepted.Should().BeFalse();
        dup.Status.Should().Be("DUPLICATE");

        var ooo = AgentHub.ValidateAndAdvanceSequence(deviceId, 1);
        ooo.Accepted.Should().BeFalse();
        ooo.Status.Should().Be("OUT_OF_ORDER");

        var third = AgentHub.ValidateAndAdvanceSequence(deviceId, 3);
        third.Accepted.Should().BeTrue();
    }
}
