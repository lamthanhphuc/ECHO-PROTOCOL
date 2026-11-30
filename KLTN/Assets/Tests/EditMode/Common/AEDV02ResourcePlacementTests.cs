using System;
using EchoProtocol.AI.Common.AED;
using NUnit.Framework;

public sealed class AEDV02ResourcePlacementTests
{
    [Test]
    public void DeliveryRouteIsDirectedAndPreservesUnknown()
    {
        var manifest = new AEDV02SceneManifest();
        var marker = new AEDV02SceneMarker { X = 10, Y = 2, Z = 3 };
        var recipient = new AEDV02PlayerSource { X = 1, Y = 2, Z = 3 };
        var doors = Array.Empty<AEDV02DoorSource>();
        Assert.That(AEDV02ResourcePlacement.CanDeliverFromMarker(manifest, marker, recipient, doors,
            (from, to, _) => from[0] == 10 && to[0] == 1), Is.True);
        Assert.That(AEDV02ResourcePlacement.CanDeliverFromMarker(manifest, marker, recipient, doors,
            (from, to, _) => from[0] == 1 && to[0] == 10), Is.False);
        Assert.That(AEDV02ResourcePlacement.CanDeliverFromMarker(manifest, marker, recipient, doors,
            (_, _, _) => null), Is.Null);
    }

    [TestCase("changed-and-reachable", true)]
    [TestCase("same-placement", false)]
    [TestCase("wrong-recipient", false)]
    [TestCase("unknown-route", false)]
    [TestCase("wrong-relief-direction", false)]
    [TestCase("adverse-direction", true)]
    [TestCase("wrong-adverse-direction", false)]
    public void PlacementNeedsRecipientSpecificMaterialEffect(string mode, bool expected)
    {
        var user = Guid.NewGuid();
        var oldId = AEDV02Plan.Hash("old-marker");
        var newId = AEDV02Plan.Hash("new-marker");
        var recipient = new AEDV02PlayerSource { UserId = user, X = 1, Y = 0, Z = 1 };
        bool sideward = mode == "wrong-relief-direction" || mode == "adverse-direction";
        var manifest = new AEDV02SceneManifest { Markers = new[] {
            new AEDV02SceneMarker { Id = oldId, Zone = 2, Kind = "TOOL", AllowedToolIds = new[] { 3 },
                ResourceRole = sideward ? "MainRoute" : "SideRoom" },
            new AEDV02SceneMarker { Id = newId, Zone = 2, Kind = "TOOL", AllowedToolIds = new[] { 3 },
                ResourceRole = sideward ? "SideRoom" : "MainRoute", X = 8, Y = 0, Z = 8 } } };
        var world = new AEDV02WorldSample { Players = new[] { recipient }, Doors = Array.Empty<AEDV02DoorSource>(), Supply = new AEDV02SupplySource {
            Reservations = new[] { new AEDV02SupplyReservation { Zone = 2, ToolId = 3, MarkerId = oldId } } } };
        var need = new AEDV02ResourceNeed { UserId = mode == "wrong-recipient" ? Guid.NewGuid() : user,
            CauseEventId = Guid.NewGuid(), ToolId = 3 };
        var proposed = new[] { new AEDV02ProposedReservation { Zone = 2, ToolId = 3,
            MarkerId = mode == "same-placement" ? oldId : newId } };
        bool? Reach(double[] from, double[] to, AEDV02DoorSource[] doors) =>
            mode == "unknown-route" ? null : from[0] == 8 && to[0] == 1;

        Assert.That(AEDV02ResourcePlacement.HasMaterialPlacementEffect(manifest, world, new[] { need }, proposed, 2, Reach,
            mode == "adverse-direction" || mode == "wrong-adverse-direction"), Is.EqualTo(expected));
    }

    [Test]
    public void SupplyRoutePreservesReachableUnreachableAndUnknownStates()
    {
        var need = new AEDV02PlayerSource { X = 4 };
        bool? Reach(double[] _, double[] __, AEDV02DoorSource[] ___) => true;
        var position = new[] { 1d, 2d, 3d };
        var doors = Array.Empty<AEDV02DoorSource>();
        Assert.That(AEDV02ResourcePlacement.HasSupplyRoute(false, position, need, doors, Reach), Is.False);
        Assert.That(AEDV02ResourcePlacement.HasSupplyRoute(false, position, need, doors, (_, _, _) => null), Is.False);
        Assert.That(AEDV02ResourcePlacement.HasSupplyRoute(null, position, need, doors, (_, _, _) => false), Is.False);
        Assert.That(AEDV02ResourcePlacement.HasSupplyRoute(null, position, need, doors, Reach), Is.Null);
        Assert.That(AEDV02ResourcePlacement.HasSupplyRoute(true, position, need, doors, (_, _, _) => null), Is.Null);
        Assert.That(AEDV02ResourcePlacement.HasSupplyRoute(true, position, need, doors, Reach), Is.True);
    }
}
