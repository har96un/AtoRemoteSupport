using HizliBaglan.Core.Input;
using HizliBaglan.Core.Protocol;
using Xunit;

namespace HizliBaglan.Tests;

public sealed class MouseArbitratorTests
{
    [Fact]
    public void LocalMovementExceedingThreshold_GrantsPriority_AndBlocksRemoteMove()
    {
        DateTime now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var arbitrator = new MouseArbitrator(
            localPriorityDuration: TimeSpan.FromMilliseconds(1500),
            movementThresholdPx: 6,
            utcNow: () => now);

        // Baseline cursor observation
        Assert.True(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 100, 100));
        Assert.False(arbitrator.IsLocalPriorityActive);

        // Local movement > 6px (10px right)
        now = now.AddMilliseconds(50);
        Assert.False(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 110, 100));
        Assert.True(arbitrator.IsLocalPriorityActive);

        // Subsequent remote moves remain blocked during the 1500ms window
        now = now.AddMilliseconds(1000);
        Assert.False(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 110, 100));
        Assert.True(arbitrator.IsLocalPriorityActive);
    }

    [Fact]
    public void RemoteMove_ResumesAfter1500msIdle()
    {
        DateTime now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var arbitrator = new MouseArbitrator(
            localPriorityDuration: TimeSpan.FromMilliseconds(1500),
            movementThresholdPx: 6,
            utcNow: () => now);

        arbitrator.ObserveCursor(200, 200);
        arbitrator.ObserveCursor(220, 200);
        Assert.True(arbitrator.IsLocalPriorityActive);

        // Still blocked at 1499ms
        now = now.AddMilliseconds(1499);
        Assert.True(arbitrator.IsLocalPriorityActive);
        Assert.False(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 220, 200));

        // Exactly at 1500ms idle -> remote move resumes
        now = now.AddMilliseconds(1);
        Assert.False(arbitrator.IsLocalPriorityActive);
        Assert.True(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 220, 200));
    }

    [Fact]
    public void RecordRemoteInjection_DoesNotTriggerFalseLocalPriority()
    {
        DateTime now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var arbitrator = new MouseArbitrator(
            localPriorityDuration: TimeSpan.FromMilliseconds(1500),
            movementThresholdPx: 6,
            utcNow: () => now);

        arbitrator.ObserveCursor(50, 50);
        arbitrator.RecordRemoteInjection(600, 400);

        Assert.False(arbitrator.IsLocalPriorityActive);

        // Minor OS rounding/DPI jitter near the injected point (<= 6px) must NOT trigger local priority
        now = now.AddMilliseconds(20);
        Assert.True(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 603, 402));
        Assert.False(arbitrator.IsLocalPriorityActive);

        // Genuine customer move (> 6px away from injected point) DOES trigger local priority
        now = now.AddMilliseconds(20);
        Assert.False(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 625, 402));
        Assert.True(arbitrator.IsLocalPriorityActive);
    }

    [Fact]
    public void TinyCursorJitterWithinThreshold_DoesNotTriggerLocalPriority()
    {
        DateTime now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var arbitrator = new MouseArbitrator(
            localPriorityDuration: TimeSpan.FromMilliseconds(1500),
            movementThresholdPx: 6,
            utcNow: () => now);

        arbitrator.ObserveCursor(300, 300);

        // Exact boundary: 6px (6^2 + 0^2 = 36 <= 36)
        now = now.AddMilliseconds(10);
        Assert.True(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 306, 300));
        Assert.False(arbitrator.IsLocalPriorityActive);

        // Diagonal jitter within 6px (3^2 + 4^2 = 25 <= 36)
        now = now.AddMilliseconds(10);
        Assert.True(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 303, 304));
        Assert.False(arbitrator.IsLocalPriorityActive);
    }

    [Fact]
    public void ContinuousLocalMovement_ExtendsPriorityWindow()
    {
        DateTime now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var arbitrator = new MouseArbitrator(
            localPriorityDuration: TimeSpan.FromMilliseconds(1500),
            movementThresholdPx: 6,
            utcNow: () => now);

        arbitrator.ObserveCursor(100, 100);
        arbitrator.ObserveCursor(120, 100); // priority until +1500ms

        now = now.AddMilliseconds(1000);
        arbitrator.ObserveCursor(140, 100); // extends priority until +2500ms from start

        // At +1600ms from start (600ms after second move), priority must still be active
        now = now.AddMilliseconds(600);
        Assert.True(arbitrator.IsLocalPriorityActive);
        Assert.False(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 140, 100));

        // 1500ms after the second move (+2500ms from start), priority expires
        now = now.AddMilliseconds(900);
        Assert.False(arbitrator.IsLocalPriorityActive);
        Assert.True(arbitrator.ShouldApplyRemoteMouse(MouseActionKind.Move, 140, 100));
    }
}
