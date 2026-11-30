using EchoProtocol.AI.Common.AED;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AEDV02ResourcePlacementRegressionTests
{
    [Fact]
    public void DeliveryRouteUsesPlacementToRecipientDirectionAndPreservesUnknown()
    {
        var manifest = new AEDV02SceneManifest();
        var marker = new AEDV02SceneMarker { X = 10, Y = 2, Z = 3 };
        var recipient = new AEDV02PlayerSource { X = 1, Y = 2, Z = 3 };
        var route = AEDV02ResourcePlacement.CanDeliverFromMarker(manifest, marker, recipient, [],
            (from, to, _) => from[0] == 10 && to[0] == 1);
        Assert.True(route);
        Assert.False(AEDV02ResourcePlacement.CanDeliverFromMarker(manifest, marker, recipient, [],
            (from, to, _) => from[0] == 1 && to[0] == 10));
        Assert.Null(AEDV02ResourcePlacement.CanDeliverFromMarker(manifest, marker, recipient, [], (_, _, _) => null));
    }

    [Theory]
    [InlineData("changed-and-reachable", true)]
    [InlineData("same-placement", false)]
    [InlineData("wrong-recipient", false)]
    [InlineData("unknown-route", false)]
    [InlineData("wrong-relief-direction", false)]
    [InlineData("adverse-direction", true)]
    [InlineData("wrong-adverse-direction", false)]
    public void PlacementNeedsRecipientSpecificMaterialEffect(string mode, bool expected)
    {
        var user = Guid.NewGuid();
        var cause = Guid.NewGuid();
        var oldId = AEDV02Plan.Hash("old-marker");
        var newId = AEDV02Plan.Hash("new-marker");
        var recipient = new AEDV02PlayerSource { UserId = user, X = 1, Y = 0, Z = 1 };
        bool sideward = mode is "wrong-relief-direction" or "adverse-direction";
        var manifest = new AEDV02SceneManifest { Markers = [
            new AEDV02SceneMarker { Id = oldId, Zone = 2, Kind = "TOOL", AllowedToolIds = [3],
                ResourceRole = sideward ? "MainRoute" : "SideRoom" },
            new AEDV02SceneMarker { Id = newId, Zone = 2, Kind = "TOOL", AllowedToolIds = [3],
                ResourceRole = sideward ? "SideRoom" : "MainRoute", X = 8, Y = 0, Z = 8 }] };
        var world = new AEDV02WorldSample { Players = [recipient], Doors = [], Supply = new AEDV02SupplySource {
            Reservations = [new AEDV02SupplyReservation { Zone = 2, ToolId = 3, MarkerId = oldId }] } };
        var need = new AEDV02ResourceNeed { UserId = mode == "wrong-recipient" ? Guid.NewGuid() : user,
            CauseEventId = cause, ToolId = 3 };
        var proposed = new[] { new AEDV02ProposedReservation { Zone = 2, ToolId = 3,
            MarkerId = mode == "same-placement" ? oldId : newId } };
        bool? Reach(double[] from, double[] to, AEDV02DoorSource[] doors) =>
            mode == "unknown-route" ? null : from[0] == 8 && to[0] == 1;

        Assert.Equal(expected, AEDV02ResourcePlacement.HasMaterialPlacementEffect(manifest, world, [need], proposed, 2, Reach,
            mode is "adverse-direction" or "wrong-adverse-direction"));
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, null, false)]
    [InlineData(null, false, false)]
    [InlineData(true, null, null)]
    [InlineData(null, true, null)]
    [InlineData(true, true, true)]
    public void SupplyReachabilityRemainsTriState(bool? helperToSupply, bool? supplyToRecipient, bool? expected)
    {
        bool? route = AEDV02ResourcePlacement.HasSupplyRoute(helperToSupply, [1, 2, 3],
            new AEDV02PlayerSource { X = 4 }, [], (_, _, _) => supplyToRecipient);
        Assert.Equal(expected, route);
    }
}
