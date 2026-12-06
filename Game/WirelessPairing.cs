#if WIRELESS_LINK
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.BlockOctrees;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal static class WirelessPairing
{
    private const string SaveMarker = "\n[LaserPowerPair:";
    private static readonly ConditionalWeakTable<FunctionalBlockComponent, PairId> Ids = new();
    private static readonly ConcurrentQueue<Request> Requests = new();
    private static readonly ConditionalWeakTable<Session, ReservationChanges> Reservations = new();
    private sealed class ReservationChanges
    {
        internal readonly ConcurrentDictionary<Guid, byte> RemovedEndpoints = new();
        internal readonly ConcurrentDictionary<(Guid Endpoint, Guid Peer), byte> ReleasedPairs = new();
    }
    private sealed record PairId(Guid Id, Guid Peer, bool Transmitter);
    private sealed record Request(Session Server, EntityId Block, Guid? Receiver, Mailbox Reply);
    private sealed class Mailbox { internal TerminalState? State; }
    private sealed record Receiver(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record TerminalState(bool Transmitter, bool Paired, bool Owned, string Partner, Status Link, string? Error, Receiver[] Receivers);
#if DIRECTIONAL_POWER
    internal sealed record Status(string Connection, double Distance, string Alignment, string Path, string? Power = null)
#else
    internal sealed record Status(string Connection, double Distance, string Alignment, string Path)
#endif
    {
        internal string DistanceText => double.IsFinite(Distance) ? $"{Distance:N1} m" : "Unavailable";
    }

    internal static void Declare(Feature feature)
    {
        feature.Postfix(typeof(FunctionalBlockComponent), "Init", typeof(WirelessPairing), nameof(AfterInit),
            args: [typeof(FunctionalBlockObjectBuilder)]);
        feature.Postfix(typeof(FunctionalBlockComponent), "Serialize", typeof(WirelessPairing), nameof(AfterSerialize),
            args: [typeof(FunctionalBlockObjectBuilder)]);
        feature.Prefix(typeof(Session), "MarkEntityForClose", typeof(WirelessPairing), nameof(BeforeEntityClose),
            args: [typeof(Entity), typeof(bool)]);
        feature.Postfix(typeof(BlockControlsScreen), "InitializeComponent", typeof(WirelessPairing), nameof(AddControls),
            args: [typeof(bool)]);
    }

    internal static bool IsTx(FunctionalBlockComponent block) => block.Definition.Guid == OpticalTracking.TxDefinition ||
        block.Definition.Guid != OpticalTracking.RxDefinition && IsLegacyRole(block, transmitter: true);

    internal static bool IsRx(FunctionalBlockComponent block) => block.Definition.Guid == OpticalTracking.RxDefinition ||
        block.Definition.Guid != OpticalTracking.TxDefinition && IsLegacyRole(block, transmitter: false);

    private static bool IsLegacyRole(FunctionalBlockComponent block, bool transmitter) =>
        Ids.TryGetValue(block, out var saved) && saved.Peer != Guid.Empty ? saved.Transmitter == transmitter
            : block.DisplayName.RawText == (transmitter ? "LPT TX" : "LPT RX");

    internal static Guid Id(FunctionalBlockComponent block) => GetPair(block).Id;
    internal static Guid Peer(FunctionalBlockComponent block) => GetPair(block).Peer;
    private static PairId GetPair(FunctionalBlockComponent block) => Ids.GetValue(block, _ => new(Guid.NewGuid(), Guid.Empty, false));

    private static void SetPeer(FunctionalBlockComponent block, Guid peer) =>
        Ids.AddOrUpdate(block, GetPair(block) with { Peer = peer, Transmitter = IsTx(block) });

    private static void BeforeEntityClose(Session __instance, Entity entity)
    {
        if (__instance.IsUnloading || __instance.TryGet<ISecureEntityIds>() is not SinglePlayerSecureEntityIdsSessionComponent)
            return;
        if (entity.TryGet<FunctionalBlockComponent>() is { } block &&
            Ids.TryGetValue(block, out var pair))
        {
            // Grid splitting closes the old block as part of replacing it on a new grid.
            if (new StackTrace().GetFrames().Any(frame =>
                frame.GetMethod() is { Name: "SplitDisconnectedBlocks" } method &&
                method.DeclaringType == typeof(BlockOctreeComponent)))
                return;
            ConfirmRemoval(__instance, block, pair);
        }
        else if (entity.TryGet<CubeGridComponent>() is { } grid)
        {
            foreach (var child in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (child is FunctionalBlockComponent endpoint && Ids.TryGetValue(endpoint, out var saved))
                    ConfirmRemoval(__instance, endpoint, saved);
            }
        }
    }

    private static void ConfirmRemoval(Session server, FunctionalBlockComponent block, PairId pair)
    {
        Reservations.GetValue(server, _ => new()).RemovedEndpoints.TryAdd(pair.Id, 0);
        WirelessLink.EndpointClosing(server, block.Entity);
    }

    private static void ReleaseReservation(Session server, Guid endpoint, Guid peer) =>
        Reservations.GetValue(server, _ => new()).ReleasedPairs.TryAdd((endpoint, peer), 0);

    private static bool IsReleased(Session server, PairId pair) =>
        Reservations.TryGetValue(server, out var changes) &&
        (changes.RemovedEndpoints.ContainsKey(pair.Peer) || changes.ReleasedPairs.ContainsKey((pair.Id, pair.Peer)));

    internal static void ClearReleasedReservations(Session server, IEnumerable<PowerableBlockComponent> endpoints)
    {
        if (!Reservations.TryGetValue(server, out var changes))
            return;
        foreach (var block in endpoints)
        {
            if (!Ids.TryGetValue(block, out var pair) || pair.Peer == Guid.Empty ||
                !changes.ReleasedPairs.TryRemove((pair.Id, pair.Peer), out _) && !changes.RemovedEndpoints.ContainsKey(pair.Peer))
                continue;
            SetPeer(block, Guid.Empty);
            Log.Write($"Wireless reservation cleared for {pair.Id:N}.");
        }
    }

    internal static IdentityId Owner(FunctionalBlockComponent block)
    {
        var owner = block.Grid?.Entity.TryGet<OwnershipComponent>()?.Owner ?? default;
        return block.Entity.TryGet<OwnershipComponent>() is { } explicitOwner && !owner.Equals(explicitOwner.Owner)
            ? default : owner;
    }

    private static void AfterInit(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder ob,
        ref LocalizableText ____displayName)
    {
        string? text = ob.DisplayName.RawText;
        int marker = text?.LastIndexOf(SaveMarker, StringComparison.Ordinal) ?? -1;
        if (marker < 0 || text![^1] != ']')
            return;
        var ids = text.AsSpan(marker + SaveMarker.Length, text.Length - marker - SaveMarker.Length - 1);
        if (ids.Length < 67 || ids.Length > 67 && ids[67] != ':')
            return;
        if (!Guid.TryParseExact(ids[..32], "N", out var id) || ids[32] != ':' ||
            !Guid.TryParseExact(ids.Slice(33, 32), "N", out var peer) || id == Guid.Empty || peer == id ||
            ids[65] != ':' || ids[66] is not ('T' or 'R'))
            return;
        ____displayName = new LocalizableText(text[..marker]);
        Ids.AddOrUpdate(__instance, new(id, peer, ids[66] == 'T'));
        if (ids.Length > 67)
        {
            var angles = ids[68..];
            int separator = angles.IndexOf(':');
            if (separator > 0 &&
                float.TryParse(angles[..separator], NumberStyles.Float, CultureInfo.InvariantCulture, out float yaw) &&
                float.TryParse(angles[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float elevation))
                OpticalTracking.RestoreAim(__instance, new(yaw, elevation));
        }
    }

    private static void AfterSerialize(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder objectBuilder)
    {
        var aim = OpticalTracking.SavedAim(__instance);
        if (!Ids.TryGetValue(__instance, out var pair) || pair.Peer == Guid.Empty && aim is null)
            return;
        // Put metadata only in the world snapshot. Clipboard, prefab and replication serializers keep the ordinary name.
        if (!new StackTrace().GetFrames().Any(frame => frame.GetMethod() is { Name: "Serialize" } method &&
                method.DeclaringType == typeof(WorldSessionComponent)))
            return;
        // The surviving block can be serialized before the next simulation tick.
        if (pair.Peer != Guid.Empty && IsReleased(EntityMarshal.GetSessionUnsafe(__instance.Entity), pair))
        {
            if (aim is null)
                return;
            pair = pair with { Peer = Guid.Empty };
        }
        string angles = aim is { } pose ? FormattableString.Invariant($":{pose.Yaw:R}:{pose.Elevation:R}") : "";
        objectBuilder.DisplayName = new LocalizableText(
            $"{objectBuilder.DisplayName.RawText}{SaveMarker}{pair.Id:N}:{pair.Peer:N}:{(pair.Transmitter ? "T" : "R")}{angles}]");
    }

    internal static void ReadRequests(Session server, Dictionary<Guid, PowerableBlockComponent> endpoints,
        IReadOnlyDictionary<Guid, Status> statuses, bool paused)
    {
        if (Requests.IsEmpty)
            return;
        var secureIds = server.TryGet<ISecureEntityIds>() as SinglePlayerSecureEntityIdsSessionComponent;
        var owner = server.TryGet<IdentitiesSessionComponent>()?.LocalIdentity ?? default;
        while (Requests.TryDequeue(out var request))
        {
            if (!ReferenceEquals(server, request.Server) || secureIds is null || !owner.IsValid() ||
                secureIds.TryGetContextForEntityId(request.Block) is not ControlPanelListModel context ||
                secureIds.TryGetEntity(request.Block, context) is not { } entity ||
                entity.TryGet<FunctionalBlockComponent>() is not PowerableBlockComponent block ||
                !endpoints.TryGetValue(Id(block), out var registered) || !ReferenceEquals(registered, block))
            {
                Volatile.Write(ref request.Reply.State, null);
                continue;
            }

            var id = Id(block);
            var peer = Peer(block);
            bool transmitter = IsTx(block);
            bool owned = owner.Equals(Owner(block));
            string? error = null;
            if (request.Receiver is { } receiver)
            {
                if (!owned)
                    error = "Only the endpoint owner can change pairing";
                else if (receiver == Guid.Empty)
                {
                    if (peer != Guid.Empty)
                    {
                        if (endpoints.TryGetValue(peer, out var prior) && Peer(prior) == id)
                            SetPeer(prior, Guid.Empty);
                        else
                            ReleaseReservation(server, peer, id);
                        SetPeer(block, Guid.Empty);
                    }
                }
                else if (transmitter && peer == Guid.Empty && endpoints.TryGetValue(receiver, out var target) &&
                    IsRx(target) && Peer(target) == Guid.Empty && owner.Equals(Owner(target)) &&
                    !ReferenceEquals(block.Grid, target.Grid))
                {
                    SetPeer(target, id);
                    SetPeer(block, receiver);
                }
                else
                    error = "Receiver unavailable or already paired";
                peer = Peer(block);
            }

            endpoints.TryGetValue(peer, out var partner);
            if (partner is not null && (Peer(partner) != id || !owner.Equals(Owner(partner))))
                partner = null;
            var statusKey = transmitter ? id : peer;
            var status = peer == Guid.Empty ? new Status("Unpaired", double.NaN, "Unavailable", "Not checked")
                : partner is null ? new Status("Paired endpoint unavailable", double.NaN, "Unavailable", "Not checked")
                : paused ? new Status("Paused", WirelessLink.Distance(block, partner), "Unavailable", "Not checked")
                : statuses.TryGetValue(statusKey, out var current) ? current
                : new Status("Paired", WirelessLink.Distance(block, partner), "Pending", "Not checked");
            var choices = transmitter && owned && peer == Guid.Empty
                ? endpoints.Values.Where(rx => IsRx(rx) && Peer(rx) == Guid.Empty && owner.Equals(Owner(rx)) &&
                    !ReferenceEquals(block.Grid, rx.Grid))
                    .Select(rx => (Block: rx, Distance: WirelessLink.Distance(block, rx)))
                    .OrderBy(item => item.Distance).ThenBy(item => item.Block.DisplayName.RawText)
                    .Select(item => new Receiver(Id(item.Block), $"{Name(item.Block)} · {item.Distance:N1} m")).ToArray()
                : [];
            Volatile.Write(ref request.Reply.State, new TerminalState(transmitter, peer != Guid.Empty, owned,
                partner is null ? "" : Name(partner), status, error, choices));
        }
    }

    private static string Name(FunctionalBlockComponent block) =>
        $"{block.DisplayName.EvaluateText()} · {block.Grid.DisplayName.EvaluateText()}";

    private static void AddControls(BlockControlsScreen __instance, bool loadXaml)
    {
        if (!loadXaml || __instance.Content is not Grid grid ||
            grid.Children.OfType<ScrollViewer>().FirstOrDefault() is not { Content: Control controls } scroll)
            return;

        var partner = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var connection = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var distance = new TextBlock();
        var alignment = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var obstruction = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var receivers = new ComboBox
        {
            PlaceholderText = "Select receiver", MaxDropDownHeight = 300,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var pair = new Button { Content = "Pair receiver", Margin = new Thickness(8, 0, 0, 0) };
        var unpair = new Button { Content = "Unpair", HorizontalAlignment = HorizontalAlignment.Left };
        var picker = new DockPanel { Children = { pair, receivers } };
        DockPanel.SetDock(pair, Dock.Right);
        var details = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        AddDetail("Distance", distance);
        AddDetail("Alignment", alignment);
        AddDetail("Obstruction", obstruction);
#if DIRECTIONAL_POWER
        var power = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AddDetail("Power", power);
#endif

        var panel = new StackPanel
        {
            IsVisible = false, Spacing = 8, Margin = new Thickness(0, 4, 10, 16),
            Children = { partner, connection, details, picker, unpair, error }
        };

        void AddDetail(string label, TextBlock value)
        {
            int row = details.RowDefinitions.Count;
            details.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var title = new TextBlock { Text = label, Margin = new Thickness(0, 2, 16, 2) };
            value.Margin = new Thickness(0, 2);
            Grid.SetRow(title, row);
            Grid.SetRow(value, row);
            Grid.SetColumn(value, 1);
            details.Children.Add(title);
            details.Children.Add(value);
        }

        scroll.Content = null;
        scroll.Content = new StackPanel { Children = { panel, controls } };

        EntityId selected = default;
        Session? server = null;
        var reply = new Mailbox();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Refresh();
        __instance.AttachedToVisualTree += (_, _) => { Refresh(); timer.Start(); };
        __instance.DetachedFromVisualTree += (_, _) => { timer.Stop(); panel.IsVisible = false; };
        pair.Click += (_, _) => { if (receivers.SelectedItem is Receiver choice) Send(choice.Id); };
        unpair.Click += (_, _) => Send(Guid.Empty);

        void Send(Guid? choice)
        {
            if (server is not null && selected != default)
                Requests.Enqueue(new Request(server, selected, choice, reply));
        }

        void Refresh()
        {
            var nextServer = Sessions.Server;
            EntityId next = __instance.DataContext is ControlPanelViewModel vm && vm.BlockTerminalSelection.Count == 1 &&
                vm.BlockTerminalSelection[0] is ControlPanelEntityViewModel row ? row.Model.EntityId : default;
            if (server != nextServer || selected != next)
            {
                server = nextServer;
                selected = next;
                reply = new Mailbox();
                receivers.ItemsSource = null;
            }
            var state = Volatile.Read(ref reply.State);
            panel.IsVisible = state is not null;
            if (state is not null)
            {
                partner.Text = state.Partner;
                partner.IsVisible = state.Partner.Length != 0;
                connection.Text = state.Link.Connection;
                distance.Text = state.Link.DistanceText;
                alignment.Text = state.Link.Alignment;
                obstruction.Text = state.Link.Path;
#if DIRECTIONAL_POWER
                power.Text = state.Link.Power ?? "Idle";
#endif
                details.IsVisible = state.Paired;
                error.Text = state.Error;
                error.IsVisible = state.Error is not null;
                picker.IsVisible = state.Transmitter && state.Owned && !state.Paired;
                unpair.IsVisible = state.Owned && state.Paired;
                if (!receivers.IsDropDownOpen && (receivers.ItemsSource is not Receiver[] old ||
                    !old.SequenceEqual(state.Receivers)))
                {
                    var previous = receivers.SelectedItem as Receiver;
                    receivers.ItemsSource = state.Receivers;
                    receivers.SelectedItem = state.Receivers.FirstOrDefault(item => item.Id == previous?.Id);
                }
                pair.IsEnabled = receivers.SelectedItem is Receiver;
            }
            Send(null);
        }
    }
}
#endif

