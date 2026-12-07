#if WIRELESS_LINK
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Keen.Game2.Client.UI.Library.Controls.ContentControls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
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
#if DIRECTIONAL_POWER
using SE2LaserPowerTransmission.Electrical;
#endif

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
    private sealed record Request(Session Server, EntityId Block, Guid? Receiver, Mailbox Reply)
    {
#if DIRECTIONAL_POWER
        /// <summary>New TX options from the configuration area (null = none).</summary>
        internal TxSettings? Settings { get; init; }
        /// <summary>The information panel asks for live telemetry only; no pairing or settings change.</summary>
        internal bool Info { get; init; }
#endif
    }
    private sealed class Mailbox
    {
        internal TerminalState? State;
#if DIRECTIONAL_POWER
        internal InfoState? Info;
#endif
    }
    private sealed record Receiver(Guid Id, string Label)
    {
        public override string ToString() => Label;
    }

#if DIRECTIONAL_POWER
    private sealed record TerminalState(bool Transmitter, bool Paired, bool Owned, string Partner, Status Link, string? Error, Receiver[] Receivers, TxSettings Settings);
    private sealed record InfoState(bool Transmitter, bool Paired, string Name, string Grid, string Partner, string PartnerGrid, Status Link, FundedLink.LinkInfo Power);
#else
    private sealed record TerminalState(bool Transmitter, bool Paired, bool Owned, string Partner, Status Link, string? Error, Receiver[] Receivers);
#endif
    internal sealed record Status(string Connection, double Distance, string Alignment, string Path)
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
#if DIRECTIONAL_POWER
        feature.Postfix(typeof(BlockControlsScreen), "InitializeComponent", typeof(WirelessPairing), nameof(AddConfig),
            args: [typeof(bool)]);
        // Read-only telemetry goes to the native right-hand information panel, not to the configuration area.
        feature.Postfix(typeof(ControlPanelRightScreen), "InitializeComponent", typeof(WirelessPairing), nameof(AddInfo),
            args: [typeof(bool)]);
#else
        feature.Postfix(typeof(BlockControlsScreen), "InitializeComponent", typeof(WirelessPairing), nameof(AddControls),
            args: [typeof(bool)]);
#endif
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

#if DIRECTIONAL_POWER
    /// <summary>Transmitter ids paired by the player in this session (everything else was loaded from the save).</summary>
    internal static readonly HashSet<Guid> PairedNow = new();
#endif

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
#if DIRECTIONAL_POWER
        if (ids.Length > 67)
            RestoreExtras(__instance, ids[68..].ToString());
#else
        if (ids.Length > 67)
        {
            var angles = ids[68..];
            int separator = angles.IndexOf(':');
            if (separator > 0 &&
                float.TryParse(angles[..separator], NumberStyles.Float, CultureInfo.InvariantCulture, out float yaw) &&
                float.TryParse(angles[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out float elevation))
                OpticalTracking.RestoreAim(__instance, new(yaw, elevation));
        }
#endif
    }
#if DIRECTIONAL_POWER
    // Marker tail after the ids: ":yaw:elevation" (or ":-:-" without aim), then optional letter-tagged tokens:
    // o = TX output limit kW, b = battery protection 0/1, m = minimum battery %, e = cumulative energy raw kJ.
    private static void RestoreExtras(FunctionalBlockComponent block, string tail)
    {
        var parts = tail.Split(':');
        int next = 0;
        if (parts.Length >= 2 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float yaw) &&
            float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float elevation))
        {
            OpticalTracking.RestoreAim(block, new(yaw, elevation));
            next = 2;
        }
        else if (parts.Length >= 2 && parts[0] == "-")
            next = 2;
        var state = FundedLink.StateOf(block);
        var settings = state.Settings;
        for (int i = next; i < parts.Length; i++)
        {
            if (parts[i].Length < 2) continue;
            string value = parts[i][1..];
            switch (parts[i][0])
            {
                case 'o' when decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var output):
                    settings = settings with { OutputKW = output }; break;
                case 'b': settings = settings with { ProtectBattery = value == "1" }; break;
                case 'm' when decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minimum):
                    settings = settings with { MinBatteryPct = minimum }; break;
                case 'e' when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total):
                    state.Cumulative = total; break;
            }
        }
        state.Settings = settings.Normalize(FundedLink.Balance);
    }

    private static string Extras(FunctionalBlockComponent block)
    {
        var state = FundedLink.StateOf(block);
        var s = state.Settings;
        var inv = CultureInfo.InvariantCulture;
        string text = IsTx(block) && state.CustomSettings
            ? string.Create(inv, $":o{s.OutputKW}:b{(s.ProtectBattery ? 1 : 0)}:m{s.MinBatteryPct}") : "";
        long total = Volatile.Read(ref state.Cumulative);
        return total != 0 ? string.Create(inv, $"{text}:e{total}") : text;
    }
#endif

    private static void AfterSerialize(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder objectBuilder)
    {
        var aim = OpticalTracking.SavedAim(__instance);
#if DIRECTIONAL_POWER
        string extras = Extras(__instance);
        if (!Ids.TryGetValue(__instance, out var pair) || pair.Peer == Guid.Empty && aim is null && extras.Length == 0)
            return;
#else
        if (!Ids.TryGetValue(__instance, out var pair) || pair.Peer == Guid.Empty && aim is null)
            return;
#endif
        // Put metadata only in the world snapshot. Clipboard, prefab and replication serializers keep the ordinary name.
        if (!new StackTrace().GetFrames().Any(frame => frame.GetMethod() is { Name: "Serialize" } method &&
                method.DeclaringType == typeof(WorldSessionComponent)))
            return;
        // The surviving block can be serialized before the next simulation tick.
        if (pair.Peer != Guid.Empty && IsReleased(EntityMarshal.GetSessionUnsafe(__instance.Entity), pair))
        {
#if DIRECTIONAL_POWER
            if (aim is null && extras.Length == 0)
#else
            if (aim is null)
#endif
                return;
            pair = pair with { Peer = Guid.Empty };
        }
        string angles = aim is { } pose ? FormattableString.Invariant($":{pose.Yaw:R}:{pose.Elevation:R}") : "";
#if DIRECTIONAL_POWER
        if (aim is null && extras.Length != 0)
            angles = ":-:-";
        angles += extras;
#endif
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
#if DIRECTIONAL_POWER
                Volatile.Write(ref request.Reply.Info, null);
#endif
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
                    error = "Owner only";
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
#if DIRECTIONAL_POWER
                    if (FundedLink.PairPowerRejection(block, target, WirelessLink.Distance(block, target)) is { } noPower)
                        error = noPower;
                    else
#endif
                    {
                        SetPeer(target, id);
                        SetPeer(block, receiver);
#if DIRECTIONAL_POWER
                        PairedNow.Add(id);
#endif
                    }
                }
                else
                    error = "Receiver unavailable";
                peer = Peer(block);
            }
#if DIRECTIONAL_POWER
            if (request.Settings is { } wanted)
            {
                if (!owned || !transmitter)
                    error = "Owner only";
                else
                    FundedLink.StateOf(block).Settings = wanted.Normalize(FundedLink.Balance);
            }
#endif

            endpoints.TryGetValue(peer, out var partner);
            if (partner is not null && (Peer(partner) != id || !owner.Equals(Owner(partner))))
                partner = null;
            var statusKey = transmitter ? id : peer;
            var status = peer == Guid.Empty ? new Status("Unpaired", double.NaN, "Unavailable", "Not checked")
                : partner is null ? new Status("Paired endpoint unavailable", double.NaN, "Unavailable", "Not checked")
                : paused ? new Status("Paused", WirelessLink.Distance(block, partner), "Unavailable", "Not checked")
                : statuses.TryGetValue(statusKey, out var current) ? current
                : new Status("Paired", WirelessLink.Distance(block, partner), "Pending", "Not checked");
#if DIRECTIONAL_POWER
            if (request.Info)
            {
                Volatile.Write(ref request.Reply.Info, new InfoState(transmitter, peer != Guid.Empty, block.DisplayName.EvaluateText(), block.Grid.DisplayName.EvaluateText(),
                    partner is null ? "" : partner.DisplayName.EvaluateText(), partner is null ? "" : partner.Grid.DisplayName.EvaluateText(), status,
                    FundedLink.Snapshot(transmitter ? id : peer, transmitter ? block : partner, transmitter ? partner : block, status.Distance)));
                continue;
            }
#endif
            var choices = transmitter && owned && peer == Guid.Empty
                ? endpoints.Values.Where(rx => IsRx(rx) && Peer(rx) == Guid.Empty && owner.Equals(Owner(rx)) &&
                    !ReferenceEquals(block.Grid, rx.Grid))
                    .Select(rx => (Block: rx, Distance: WirelessLink.Distance(block, rx)))
                    .OrderBy(item => item.Distance).ThenBy(item => item.Block.DisplayName.RawText)
                    .Select(item => new Receiver(Id(item.Block), $"{Name(item.Block)} · {item.Distance:N1} m")).ToArray()
                : [];
#if DIRECTIONAL_POWER
            Volatile.Write(ref request.Reply.State, new TerminalState(transmitter, peer != Guid.Empty, owned,
                partner is null ? "" : Name(partner), status, error, choices, FundedLink.StateOf(block).Settings));
#else
            Volatile.Write(ref request.Reply.State, new TerminalState(transmitter, peer != Guid.Empty, owned,
                partner is null ? "" : Name(partner), status, error, choices));
#endif
        }
    }

    private static string Name(FunctionalBlockComponent block) =>
        $"{block.DisplayName.EvaluateText()} · {block.Grid.DisplayName.EvaluateText()}";

#if !DIRECTIONAL_POWER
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
#endif
#if DIRECTIONAL_POWER
    private static EntityId SelectedBlock(Control view) =>
        view.DataContext is ControlPanelViewModel vm && vm.BlockTerminalSelection.Count == 1 &&
        vm.BlockTerminalSelection[0] is ControlPanelEntityViewModel row ? row.Model.EntityId : default;

    private static void SetText(TextBlock block, string text)
    {
        if (block.Text != text)
            block.Text = text;   // unchanged text never touches layout
    }

    private static readonly Type? SwitchType =
        typeof(BlockControlsScreen).Assembly.GetType("Keen.Game2.Client.UI.Library.Controls.ContentControls.Switch");

    /// <summary>The native terminal switch when available (internal type), a plain CheckBox otherwise.</summary>
    private sealed class Toggle
    {
        public readonly Control Control;
        private readonly System.Reflection.PropertyInfo? _checked;
        public event Action? Changed;

        public Toggle()
        {
            if (SwitchType is not null && SwitchType.GetProperty("IsChecked") is { } property &&
                Activator.CreateInstance(SwitchType) is Control native)
            {
                Control = native;
                _checked = property;
                native.PropertyChanged += (_, e) => { if (e.Property.Name == "IsChecked") Changed?.Invoke(); };
            }
            else
            {
                var box = new CheckBox();
                Control = box;
                box.IsCheckedChanged += (_, _) => Changed?.Invoke();
            }
        }

        public bool Checked
        {
            get => _checked is null ? ((CheckBox)Control).IsChecked == true : (bool)_checked.GetValue(Control)!;
            set
            {
                if (_checked is null) ((CheckBox)Control).IsChecked = value;
                else _checked.SetValue(Control, value);
            }
        }
    }

    // Configuration area: editable controls only. Pairing, TX output limit, battery protection.
    private static void AddConfig(BlockControlsScreen __instance, bool loadXaml)
    {
        if (!loadXaml || __instance.Content is not Grid grid ||
            grid.Children.OfType<ScrollViewer>().FirstOrDefault() is not { Content: Control controls } scroll)
            return;

        var balance = FundedLink.Balance;
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Red, FontWeight = FontWeight.SemiBold };
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Muted, Text = "Pair from the transmitter's terminal.", IsVisible = false };
        var labels = new List<TextBlock> { error, hint };
        var receivers = new ComboBox
        {
            PlaceholderText = "Select receiver", MaxDropDownHeight = 300,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        // One control height for the whole area (the stock controls are 25 to 46 px). Matches the native row scale.
        const double RowHeight = 34;
        receivers.Height = RowHeight;
        var pairIcon = Glyph(LinkIcon);
        var unpairIcon = Glyph(UnlinkIcon);
        var pairText = new TextBlock { Text = "Pair", VerticalAlignment = VerticalAlignment.Center };
        var unpairText = new TextBlock { Text = "Unpair", VerticalAlignment = VerticalAlignment.Center };
        var pair = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Sized(pairIcon, 16), pairText } },
            Margin = new Thickness(8, 0, 0, 0), Height = RowHeight, MinHeight = RowHeight, Width = 104, Padding = new Thickness(6, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        var unpair = new Button
        {
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Sized(unpairIcon, 16), unpairText } },
            Height = RowHeight, MinHeight = RowHeight, Width = 120, Padding = new Thickness(6, 0), HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        var picker = new DockPanel { Children = { pair, receivers } };
        DockPanel.SetDock(pair, Dock.Right);
        var caps = new List<TextBlock>();
        TextBlock Caption(string text)
        {
            var caption = new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Foreground = Muted, Margin = new Thickness(0, 6, 0, 0) };
            caps.Add(caption);
            return caption;
        }
        var linkCaption = Caption("LINK");
        linkCaption.Margin = new Thickness(0);

        var output = new SliderControl
        {
            Minimum = (double)balance.MinOutputKW, Maximum = (double)balance.MaxGrossRxKW,
            Increment = (double)balance.OutputStepKW, Value = (double)balance.MaxGrossRxKW, Height = RowHeight, MinHeight = RowHeight
        };
        var outputValue = new TextBlock();
        var protect = new Toggle();
        var minimum = new SliderControl
        {
            Minimum = 5, Maximum = 95, Increment = 5, Value = (double)balance.DefaultMinBatteryPct, FormatString = "0' %'",
            Height = RowHeight, MinHeight = RowHeight, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        protect.Control.Height = RowHeight;
        protect.Control.MinHeight = RowHeight;
        protect.Control.Width = 84;
        protect.Control.VerticalAlignment = VerticalAlignment.Center;
        var keepLabel = new TextBlock { Text = "Keep above", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        labels.Add(keepLabel);
        // Switch, label and slider share one row; the slider takes the rest.
        var protectRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        Grid.SetColumn(keepLabel, 1);
        Grid.SetColumn(minimum, 2);
        protectRow.Children.Add(protect.Control);
        protectRow.Children.Add(keepLabel);
        protectRow.Children.Add(minimum);
        var settings = new StackPanel
        {
            IsVisible = false, Spacing = 4,
            Children =
            {
                Caption("OUTPUT"), Labelled("Max output", outputValue), output,
                Caption("BATTERY PROTECTION"), protectRow
            }
        };

        DockPanel Labelled(string label, Control value)
        {
            var title = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            labels.Add(title);
            if (value is TextBlock text) labels.Add(text);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(value, Dock.Right);
            return new DockPanel { Children = { value, title } };
        }

        var panel = new StackPanel
        {
            IsVisible = false, Spacing = 6, Margin = new Thickness(0, 4, 10, 16),
            Children = { linkCaption, picker, unpair, hint, error, settings }
        };

        scroll.Content = null;
        scroll.Content = new StackPanel { Children = { panel, controls } };

        EntityId selected = default;
        Session? server = null;
        var reply = new Mailbox();
        bool syncing = false;
        long lastEdit = 0, errorUntil = 0;
        string? shownError = null;
        var commit = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => Refresh();
        commit.Tick += (_, _) => { commit.Stop(); SendSettings(); };
        Action? unwatch = null;
        __instance.AttachedToVisualTree += (_, _) =>
        {
            unwatch?.Invoke();
            unwatch = WatchSelection(__instance, Refresh);
            // Match the native rows (e.g. "Show On HUD") so the area does not look pasted on.
            if (controls.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.FontSize > 0) is { } native)
            {
                foreach (var label in labels) label.FontSize = native.FontSize;
                foreach (var caption in caps) caption.FontSize = native.FontSize * 0.8;
                pairText.FontSize = unpairText.FontSize = native.FontSize;
            }
            Refresh();
            timer.Start();
            InjectInfoLate(__instance);
        };
        __instance.DetachedFromVisualTree += (_, _) => { unwatch?.Invoke(); unwatch = null; timer.Stop(); commit.Stop(); panel.IsVisible = false; };
        pair.Click += (_, _) => { if (receivers.SelectedItem is Receiver choice) Send(choice.Id); };
        unpair.Click += (_, _) => Send(Guid.Empty);
        output.PropertyChanged += (_, e) => { if (e.Property == SliderControl.ValueProperty) Edited(); };
        minimum.PropertyChanged += (_, e) => { if (e.Property == SliderControl.ValueProperty) Edited(); };
        protect.Changed += Edited;

        void Send(Guid? choice)
        {
            if (server is not null && selected != default)
                Requests.Enqueue(new Request(server, selected, choice, reply));
        }

        TxSettings Current() => new(balance.SnapOutput((decimal)output.Value), protect.Checked, decimal.Round((decimal)minimum.Value));

        void Show()
        {
            var current = Current();
            SetText(outputValue, Units.PowerKw(current.OutputKW));
            minimum.IsEnabled = protect.Checked;
            minimum.Opacity = protect.Checked ? 1 : 0.5;
            keepLabel.Opacity = protect.Checked ? 1 : 0.5;
        }

        // Sliders move continuously; one request goes out 250 ms after the last change.
        void Edited()
        {
            if (syncing) return;
            lastEdit = Stopwatch.GetTimestamp();
            commit.Stop();
            commit.Start();
            Show();
        }

        void SendSettings()
        {
            if (server is not null && selected != default)
                Requests.Enqueue(new Request(server, selected, null, reply) { Settings = Current() });
        }

        void Refresh()
        {
            var nextServer = Sessions.Server;
            EntityId next = SelectedBlock(__instance);
            if (server != nextServer || selected != next)
            {
                server = nextServer;
                selected = next;
                reply = new Mailbox();
                receivers.ItemsSource = null;
                lastEdit = 0;
                shownError = null;
            }
            var state = Volatile.Read(ref reply.State);
            var pace = state is null ? FastPoll : SlowPoll;   // poll quickly until the first answer
            if (timer.Interval != pace)
                timer.Interval = pace;
            panel.IsVisible = state is not null;
            if (state is not null)
            {
                // The server answers an error once; keep it on screen long enough to read.
                if (state.Error is not null)
                {
                    shownError = state.Error;
                    errorUntil = Stopwatch.GetTimestamp() + 8 * Stopwatch.Frequency;
                }
                bool showError = shownError is not null && Stopwatch.GetTimestamp() < errorUntil;
                error.Text = showError ? shownError : null;
                error.IsVisible = showError;
                hint.IsVisible = !state.Transmitter && !state.Paired;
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
                pairIcon.Stroke = pair.IsEnabled ? Accent : Muted;
                unpairIcon.Stroke = Accent;
                linkCaption.IsVisible = picker.IsVisible || unpair.IsVisible;

                settings.IsVisible = state.Transmitter;
                settings.IsEnabled = state.Owned;
                bool editing = commit.IsEnabled || lastEdit != 0 && Stopwatch.GetElapsedTime(lastEdit).TotalSeconds < 1.5;
                if (state.Transmitter && !editing)
                {
                    syncing = true;
                    try
                    {
                        if (Math.Abs(output.Value - (double)state.Settings.OutputKW) > 0.5) output.Value = (double)state.Settings.OutputKW;
                        if (Math.Abs(minimum.Value - (double)state.Settings.MinBatteryPct) > 0.5) minimum.Value = (double)state.Settings.MinBatteryPct;
                        if (protect.Checked != state.Settings.ProtectBattery) protect.Checked = state.Settings.ProtectBattery;
                    }
                    finally { syncing = false; }
                    Show();
                }
            }
            Send(null);
        }
    }

    private enum Role { Both, Tx, Rx }

    private readonly record struct Val(string Text, IBrush? Brush = null);
    // Avalonia objects need the UI thread; WirelessPairing's static constructor runs on the server thread, so build lazily.
    private static IBrush? _green, _amber, _red, _blue, _muted, _accent;
    private static IBrush Green => _green ??= new SolidColorBrush(Color.Parse("#5BD669"));
    private static IBrush Amber => _amber ??= new SolidColorBrush(Color.Parse("#F2B84B"));
    private static IBrush Red => _red ??= new SolidColorBrush(Color.Parse("#FF6B5E"));
    private static IBrush Blue => _blue ??= new SolidColorBrush(Color.Parse("#6FB8FF"));
    private static IBrush Muted => _muted ??= new SolidColorBrush(Color.Parse("#8C9AA6"));
    private static IBrush Accent => _accent ??= new SolidColorBrush(Color.Parse("#CFE6F5"));

    private static readonly TimeSpan FastPoll = TimeSpan.FromMilliseconds(100), SlowPoll = TimeSpan.FromMilliseconds(400);

    /// <summary>Call refresh the moment the terminal selection changes, instead of waiting for the next poll.</summary>
    private static Action WatchSelection(Control view, Action refresh)
    {
        var vm = view.DataContext as ControlPanelViewModel;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "BlockTerminalSelection")
                refresh();
        }
        if (vm is not null)
            vm.PropertyChanged += Changed;
        return () => { if (vm is not null) vm.PropertyChanged -= Changed; };
    }

    // The plugin's reasons are long sentences (they go to the log); the terminal shows a few words.
    private static string Brief(string reason)
    {
        string r = reason.ToLowerInvariant();
        return r switch
        {
            _ when r.Contains("simulation paused") => "Paused",
            _ when r.Contains("tx switched off") => "TX off",
            _ when r.Contains("rx switched off") => "RX off",
            _ when r.Contains("incomplete or damaged") => "Damaged",
            _ when r.Contains("static grids") => "Grid not static",
            _ when r.Contains("require survival") => "Not Survival",
            _ when r.Contains("owner") => "Owner mismatch",
            _ when r.Contains("share one electrical network") => "Same network",
            _ when r.Contains("at least 3 m") => "Too close",
            _ when r.Contains("within") && r.Contains("optical path") => "Out of range",
            _ when r.Contains("attached to grid") => "TX grid attached",
            _ when r.Contains("tx operating power lost") => "TX power lost",
            _ when r.Contains("rx operating power lost") => "RX power lost",
            _ when r.Contains("tx operating power") => "TX needs power",
            _ when r.Contains("rx operating power") => "RX needs power",
            _ when r.Contains("operating power") => "Needs power",
            _ when r.Contains("aligning") => "Aligning",
            _ when r.Contains("obstructed") => "Path blocked",
            _ when r.Contains("line-of-sight query") => "No path data",
            _ when r.Contains("faulted") => "Fault, toggle TX",
            _ when r.Contains("retiring") => "Stopping",
            _ when r.Contains("conveyor") => "No conveyor",
            _ when r.Contains("optical centres overlap") => "Too close",
            _ when r.Contains("watchdog") => "Safety unavailable",
            _ => reason
        };
    }

    // Tabler outline icons (MIT), 24x24 grid, round stroke (arcs pre-converted to cubic curves, lines only: no arc rendering involved): broadcast = transmitter, satellite = receiver,
    // target = aimed, eye / eye-off = clear / blocked path, alert-triangle = problem. Drawn from paths so nothing
    // depends on the game font having the glyph.
    private const string TxIcon = "M18.364 19.364C21.879 15.849 21.879 10.151 18.364 6.636C14.849 3.121 9.151 3.121 5.636 6.636C2.121 10.151 2.121 15.849 5.636 19.364M15.536 16.536C17.488 14.583 17.488 11.418 15.535 9.465C13.583 7.513 10.417 7.513 8.465 9.465C6.512 11.418 6.512 14.583 8.464 16.536M11 13C11 13.552 11.448 14 12 14C12.552 14 13 13.552 13 13C13 12.448 12.552 12 12 12C11.448 12 11 12.448 11 13";
    private const string RxIcon = "M3.707 6.293L6.293 3.707C6.683 3.317 7.317 3.317 7.707 3.707L13.293 9.293C13.683 9.683 13.683 10.317 13.293 10.707L10.707 13.293C10.317 13.683 9.683 13.683 9.293 13.293L3.707 7.707C3.317 7.317 3.317 6.683 3.707 6.293ZM6 10L3 13L6 16L9 13M10 6L13 3L16 6L13 9M12 12L13.5 13.5M14.5 17C15.881 17 17 15.881 17 14.5M15 21C18.314 21 21 18.314 21 15";
    private const string AimIcon = "M11 12C11 12.552 11.448 13 12 13C12.552 13 13 12.552 13 12C13 11.448 12.552 11 12 11C11.448 11 11 11.448 11 12M7 12C7 14.761 9.239 17 12 17C14.761 17 17 14.761 17 12C17 9.239 14.761 7 12 7C9.239 7 7 9.239 7 12M3 12C3 16.971 7.029 21 12 21C16.971 21 21 16.971 21 12C21 7.029 16.971 3 12 3C7.029 3 3 7.029 3 12";
    private const string EyeIcon = "M10 12C10 13.105 10.895 14 12 14C13.105 14 14 13.105 14 12C14 10.895 13.105 10 12 10C10.895 10 10 10.895 10 12M21 12C18.6 16 15.6 18 12 18C8.4 18 5.4 16 3 12C5.4 8 8.4 6 12 6C15.6 6 18.6 8 21 12";
    private const string EyeOffIcon = "M10.585 10.587C9.804 11.368 9.804 12.635 10.586 13.415C11.367 14.196 12.633 14.196 13.414 13.415M16.681 16.673C15.278 17.551 13.655 18.011 12 18C8.4 18 5.4 16 3 12C4.272 9.88 5.712 8.322 7.32 7.326M10.18 6.18C10.779 6.059 11.389 5.998 12 6C15.6 6 18.6 8 21 12C20.334 13.11 19.621 14.067 18.862 14.87M3 3L21 21";
    private const string LinkIcon = "M11 6L11.463 5.464C13.416 3.511 16.582 3.512 18.534 5.465C20.487 7.417 20.487 10.583 18.534 12.536L18 13M13 18L12.603 18.534C10.629 20.487 7.45 20.487 5.476 18.534C4.531 17.6 4 16.327 4 14.998C4 13.67 4.531 12.397 5.476 11.463L6 11";
    private const string UnlinkIcon = "M9 15L15 9M11 6L11.463 5.464C13.416 3.511 16.582 3.512 18.534 5.465C20.487 7.417 20.487 10.583 18.534 12.536L18 13M13 18L12.603 18.534C10.629 20.487 7.45 20.487 5.476 18.534C4.531 17.6 4 16.327 4 14.998C4 13.67 4.531 12.397 5.476 11.463L6 11M20 17L22 17M2 7L4 7M7 2L7 4";
    private const string WarnIcon = "M12 9L12 13M10.363 3.591L2.257 17.125C1.917 17.714 1.915 18.439 2.252 19.03C2.588 19.621 3.213 19.988 3.893 19.996L20.107 19.996C20.787 19.988 21.411 19.62 21.748 19.03C22.084 18.44 22.083 17.715 21.743 17.126L13.637 3.59C13.29 3.017 12.669 2.668 12 2.668C11.331 2.668 10.71 3.017 10.363 3.59ZM12 16L12.01 16";

    private static readonly Dictionary<string, Geometry> Shapes = new();
    private static Geometry Shape(string data) => Shapes.TryGetValue(data, out var g) ? g : Shapes[data] = Geometry.Parse(data);

    // One Path per sub-path on a fixed 24x24 canvas. The game's renderer joins the figures of a multi-figure Path
    // with straight strokes (broadcast arcs turned into a spiral), so every figure is drawn on its own.
    private sealed class Icon : Canvas
    {
        private IBrush? _stroke;
        private string? _data;

        public Icon(string data, IBrush? stroke = null)
        {
            Width = 24; Height = 24;
            _stroke = stroke;
            Set(data);
        }

        public IBrush? Stroke
        {
            get => _stroke;
            set
            {
                _stroke = value;
                foreach (var child in Children)
                    ((Avalonia.Controls.Shapes.Path)child).Stroke = value;
            }
        }

        public void Set(string data)
        {
            if (data == _data)
                return;
            _data = data;
            Children.Clear();
            foreach (var part in System.Text.RegularExpressions.Regex.Split(data, "(?=M)"))
            {
                if (part.Length == 0)
                    continue;
                Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Shape(part), Stroke = _stroke, StrokeThickness = 2.3, StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round, Stretch = Stretch.None
                });
            }
        }
    }

    private static Icon Glyph(string data, IBrush? stroke = null) => new(data, stroke);

    private static Viewbox Sized(Control glyph, double size) =>
        new() { Width = size, Height = size, Child = glyph, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };

    // A name that shrinks to the width it gets instead of running out of the panel.
    private static Viewbox Fit(TextBlock text) => new()
    {
        Child = text, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left
    };

    private static readonly Dictionary<(IBrush, byte), IBrush> Washes = new();
    private static IBrush Wash(IBrush brush, byte alpha = 0x40) =>
        brush is SolidColorBrush solid
            ? Washes.TryGetValue((brush, alpha), out var w) ? w : Washes[(brush, alpha)] = new SolidColorBrush(Color.FromArgb(alpha, solid.Color.R, solid.Color.G, solid.Color.B))
            : brush;

    private static readonly HashSet<string> RedStates = new()
    {
        "Path blocked", "Damaged", "Fault, toggle TX", "Same network", "Grid not static", "Not Survival", "Owner mismatch",
        "Too close", "Out of range", "TX grid attached", "No path data", "Safety unavailable", "TX power lost", "RX power lost", "No conveyor"
    };

    private static Val HeaderState(InfoState i)
    {
        var own = i.Transmitter ? i.Power.TxOp : i.Power.RxOp;
        bool supplied = i.Transmitter ? i.Power.TxSupplied : i.Power.RxSupplied;
        string c = Brief(i.Link.Connection);
        if (own == OpState.Off) return new("Off", Muted);
        if (!i.Paired) return new("Unpaired", Muted);
        if (own == OpState.Starved || own == OpState.Starting && !supplied) return new("No power", Red);
        if (c == "Connected") return new($"Active · {Units.Duration(i.Power.SessionTicks)}", Green);
        if (own == OpState.Starting) return new("Starting", Amber);
        if (c is "TX off" or "RX off") return new(c, Muted);
        if (RedStates.Contains(c)) return new(c, Red);
        if (c == "Paired" && own == OpState.Standby) return new("Standby", Blue);
        return new(c, Amber);
    }

    private static IBrush PartnerBrush(InfoState i)
    {
        if (!i.Paired) return Muted;
        if (i.Link.Connection == "Connected") return Green;
        var op = i.Transmitter ? i.Power.RxOp : i.Power.TxOp;
        bool supplied = i.Transmitter ? i.Power.RxSupplied : i.Power.TxSupplied;
        if (op == OpState.Off) return Muted;
        return op == OpState.Starved || op == OpState.Starting && !supplied ? Red : Amber;
    }

    private static readonly ConditionalWeakTable<ControlPanelRightScreen, object> InfoAdded = new();

    // The right panel is built once, possibly before the hook could see it: find it from the config screen and add the area then.
    private static void InjectInfoLate(Control from)
    {
        if (from.GetVisualRoot() is not Visual root)
            return;
        foreach (var right in root.GetVisualDescendants().OfType<ControlPanelRightScreen>())
            if (!InfoAdded.TryGetValue(right, out _))
            {
                Log.Write("Info panel: right panel found from the config screen (the constructor hook did not see it).");
                AddInfo(right, true);
            }
    }

    // Information area: all read-only telemetry, in the native right-hand panel under the stock block status.
    // Header card (icon and state colour, block name, grid name, state word), partner line, power bar, figures.
    private static void AddInfo(ControlPanelRightScreen __instance, bool loadXaml)
    {
        if (!loadXaml || InfoAdded.TryGetValue(__instance, out _))
            return;
        InfoAdded.Add(__instance, new object());
        if (__instance.GetLogicalDescendants().OfType<ScrollViewer>().FirstOrDefault(view => view.Content is ItemsControl) is not
            { Content: ItemsControl items } scroll)
        {
            Log.Write("Info panel: no ScrollViewer with an ItemsControl in ControlPanelRightScreen; telemetry panel not added.");
            return;
        }
        Log.Write("Info panel: added to the terminal right panel.");

        var small = new List<TextBlock>();
        var big = new List<TextBlock>();
        TextBlock Text(bool isSmall = false, bool bold = false, IBrush? brush = null)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.NoWrap };
            if (bold) text.FontWeight = FontWeight.SemiBold;
            if (brush is not null) text.Foreground = brush;
            if (isSmall) small.Add(text);
            return text;
        }

        // ---- header card
        var iconBox = new Border { Width = 56, Height = 56, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center };
        var icon = Glyph(TxIcon);
        iconBox.Child = Sized(icon, 36);
        var name = Text(bold: true);
        big.Add(name);
        var grid = Text(true, brush: Muted);
        var state = Text(true);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 12, 0, 0) };
        var headerText = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { Fit(name), Fit(grid), state } };
        Grid.SetColumn(headerText, 1);
        header.Children.Add(iconBox);
        header.Children.Add(headerText);

        // ---- partner line
        var partnerIcon = Glyph(RxIcon);
        var partnerName = Text();
        var partnerGrid = Text(true, brush: Muted);
        var distance = Text(true, brush: Muted);
        var partnerLine = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var partnerText = new StackPanel { Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { Fit(partnerName), Fit(partnerGrid) } };
        Grid.SetColumn(partnerText, 1);
        Grid.SetColumn(distance, 2);
        distance.VerticalAlignment = VerticalAlignment.Center;
        partnerLine.Children.Add(Sized(partnerIcon, 28));
        partnerLine.Children.Add(partnerText);
        partnerLine.Children.Add(distance);
        var partnerCard = new Border
        {
            Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(9, 7), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.Parse("#70000000")), Child = partnerLine
        };

        // ---- sections of labelled figures
        var sections = new List<(StackPanel Box, Func<InfoState, bool> Visible)>();
        var cells = new List<(Control Host, TextBlock Value, Func<InfoState, bool> Visible, Func<InfoState, Val> Text)>();
        WrapPanel? flow = null;
        Func<InfoState, bool> sectionRole = _ => true;

        void Section(string title, Func<InfoState, bool> visible)
        {
            var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var heading = Text(true, true, Muted);
            heading.Text = title;
            heading.LetterSpacing = 1;
            box.Children.Add(heading);
            flow = new WrapPanel { Orientation = Orientation.Horizontal };
            box.Children.Add(flow);
            sections.Add((box, visible));
            sectionRole = visible;
        }

        void Cell(string label, Func<InfoState, Val> text, Func<InfoState, bool>? visible = null)
        {
            var caption = Text(true, brush: Muted);
            caption.Text = label;
            var value = Text();
            var host = new StackPanel { Width = 150, Margin = new Thickness(0, 4, 0, 0), Children = { caption, value } };
            flow!.Children.Add(host);
            cells.Add((host, value, visible ?? (_ => true), text));
        }

        static OpState Own(InfoState i) => i.Transmitter ? i.Power.TxOp : i.Power.RxOp;
        static long Required(InfoState i) => i.Transmitter ? i.Power.TxRequired : i.Power.RxRequired;
        static long Supplied(InfoState i) => (i.Transmitter ? i.Power.TxSupplied : i.Power.RxSupplied) ? Required(i) : 0;
        static Val Plain(string text) => new(text);
        static Val Zero() => new("0", Muted);
        bool Tx(InfoState i) => i.Transmitter;
        bool Rx(InfoState i) => !i.Transmitter;

        // power: label row and bar
        var powerValue = Text(brush: Green);
        var powerLabel = Text(true, brush: Muted);
        powerLabel.Text = "Operating";
        var powerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(powerValue, 1);
        powerRow.Children.Add(powerLabel);
        powerRow.Children.Add(powerValue);
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, ShowProgressText = false, Margin = new Thickness(0, 4, 0, 0) };
        var powerBox = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var powerHeading = Text(true, true, Muted);
        powerHeading.Text = "POWER";
        powerHeading.LetterSpacing = 1;
        powerBox.Children.Add(powerHeading);
        powerBox.Children.Add(powerRow);
        powerBox.Children.Add(bar);

        Section("TRANSMISSION", Tx);
        Cell("Draw", i => i.Power.TxDraw > 0 ? new(Units.Power(i.Power.TxDraw), Green) : Zero());
        Cell("Efficiency", i => Plain(Units.Percent(Fx.Dec(i.Power.Efficiency))));
        Cell("Loss", i => i.Power.LossPower > 0 ? new(Units.Power(i.Power.LossPower), Amber) : Zero());
        Cell("Limit", i => Plain(Units.Power(i.Power.Rated)));
        Section("RECEPTION", Rx);
        Cell("Gross", i => i.Power.RxGross > 0 ? new(Units.Power(i.Power.RxGross), Green) : Zero());
        Cell("Net to grid", i => Plain(Units.Power(i.Power.RxGross - Supplied(i))));
        Cell("Efficiency", i => Plain(Units.Percent(Fx.Dec(i.Power.Efficiency))));
        Section("SESSION", i => i.Power.SessionTicks > 0);
        Cell("Sent", i => Plain(Units.Energy(i.Power.EnergyTx)), Tx);
        Cell("Lost", i => Plain(Units.Energy(i.Power.EnergyLoss)), Tx);
        Cell("Received", i => Plain(Units.Energy(i.Power.EnergyRx)), Rx);
        Section("BATTERY GUARD", i => i.Transmitter && i.Power.Settings.ProtectBattery);
        Cell("State", i => i.Power.Limiting ? new("Limiting", Red) : new("Active", Green));
        Cell("Minimum", i => Plain($"{i.Power.Settings.MinBatteryPct:0} %"));
        Cell("Charge", i => i.Power.ChargePct is { } charge ? new($"{charge:0.#} %", i.Power.Limiting ? Red : Green) : new("No batteries", Muted));

        // ---- chips and problems
        var aim = Text(true);
        var path = Text(true);
        var aimIcon = Glyph(AimIcon);
        var pathIcon = Glyph(EyeIcon);
        // Chips take the state colour: tinted fill, coloured rim, coloured icon and word.
        Border Chip(Control symbol, TextBlock text) => new()
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Opacity = 0.85, Children = { symbol, text } },
            Padding = new Thickness(7, 2), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 5, 0),
            BorderThickness = new Thickness(1)
        };
        var aimChip = Chip(Sized(aimIcon, 14), aim);
        var pathChip = Chip(Sized(pathIcon, 14), path);
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), Children = { aimChip, pathChip } };
        var problem = Text(true, brush: Red);
        problem.TextWrapping = TextWrapping.Wrap;
        var problemCard = new Border
        {
            Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(9, 7), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.Parse("#3A1B1B")), IsVisible = false,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Sized(Glyph(WarnIcon, Red), 22), problem } }
        };

        // Right margin keeps the overlay scrollbar off the text.
        var panel = new StackPanel { IsVisible = false, Margin = new Thickness(0, 0, 18, 16) };
        panel.Children.Add(header);
        panel.Children.Add(partnerCard);
        panel.Children.Add(powerBox);
        foreach (var (box, _) in sections)
            panel.Children.Add(box);
        panel.Children.Add(chips);
        panel.Children.Add(problemCard);
        scroll.Content = null;
        // Measured to the viewport width (no horizontal scrolling), so rows, names and values use the whole column.
        scroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        scroll.Content = new StackPanel { Children = { items, panel } };

        EntityId selected = default;
        Session? server = null;
        var reply = new Mailbox();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        bool loggedSelection = false, loggedInfo = false;
        IBrush? shownState = null, shownPartner = null;
        bool transmitterShown = true;
        Action? unwatch = null;
        timer.Tick += (_, _) => Refresh();

        void Begin()
        {
            unwatch?.Invoke();
            unwatch = WatchSelection(__instance, Refresh);
            // Sizes follow the native rows so the area matches the panel's own scale.
            if (items.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.FontSize > 0) is { } native)
            {
                foreach (var text in small) text.FontSize = native.FontSize * 0.8;
                foreach (var text in big) text.FontSize = native.FontSize * 1.1;
            }
            Refresh();
            timer.Start();
        }
        __instance.AttachedToVisualTree += (_, _) => Begin();
        __instance.DetachedFromVisualTree += (_, _) => { unwatch?.Invoke(); unwatch = null; timer.Stop(); panel.IsVisible = false; };
        if (__instance.GetVisualRoot() is not null)
            Begin();

        void Refresh()
        {
            var nextServer = Sessions.Server;
            EntityId next = SelectedBlock(__instance);
            if (server != nextServer || selected != next)
            {
                server = nextServer;
                selected = next;
                reply = new Mailbox();
            }
            var info = Volatile.Read(ref reply.Info);
            if (!loggedSelection && (selected != default || __instance.DataContext is not null))
            {
                loggedSelection = true;
                Log.Write($"Info panel: data context {__instance.DataContext?.GetType().Name ?? "null"}, selected block {(selected == default ? "none" : "found")}, server {(server is null ? "none" : "ok")}.");
            }
            if (!loggedInfo && info is not null)
            {
                loggedInfo = true;
                Log.Write("Info panel: first telemetry received.");
            }
            var pace = info is null ? FastPoll : TimeSpan.FromMilliseconds(500);
            if (timer.Interval != pace)
                timer.Interval = pace;
            panel.IsVisible = info is not null;
            if (info is not null)
            {
                if (transmitterShown != info.Transmitter || shownState is null)
                {
                    transmitterShown = info.Transmitter;
                    icon.Set(info.Transmitter ? TxIcon : RxIcon);
                    partnerIcon.Set(info.Transmitter ? RxIcon : TxIcon);
                }
                var head = HeaderState(info);
                SetText(name, info.Name);
                SetText(grid, info.Grid);
                SetText(state, head.Text);
                if (!ReferenceEquals(shownState, head.Brush))
                {
                    shownState = head.Brush;
                    state.Foreground = head.Brush;
                    icon.Stroke = head.Brush;
                    iconBox.Background = Wash(head.Brush!, 0x28);
                }
                var partnerBrush = PartnerBrush(info);
                SetText(partnerName, info.Paired ? info.Partner : "Not paired");
                SetText(partnerGrid, info.Paired ? info.PartnerGrid : "");
                partnerGrid.IsVisible = info.Paired;
                SetText(distance, double.IsFinite(info.Link.Distance) && info.Paired ? Units.Distance((decimal)info.Link.Distance) : "");
                if (!ReferenceEquals(shownPartner, partnerBrush))
                {
                    shownPartner = partnerBrush;
                    partnerIcon.Stroke = partnerBrush;
                }

                long required = Required(info), got = Supplied(info);
                bool full = required > 0 && got >= required;
                var powerBrush = required == 0 ? Muted : full ? Green : Red;
                SetText(powerValue, required == 0 ? "0" : $"{Units.Power(got)} / {Units.Power(required)}");
                powerValue.Foreground = powerBrush;
                bar.Value = required == 0 ? 0 : Math.Min(100, got * 100.0 / required);
                bar.Foreground = powerBrush;

                foreach (var (box, visible) in sections)
                    box.IsVisible = visible(info);
                foreach (var (host, value, visible, text) in cells)
                {
                    bool show = visible(info);
                    if (host.IsVisible != show)
                        host.IsVisible = show;
                    if (show)
                    {
                        var shown = text(info);
                        SetText(value, shown.Text);
                        if (!ReferenceEquals(value.Tag, shown.Brush))
                        {
                            value.Tag = shown.Brush;
                            if (shown.Brush is null) value.ClearValue(TextBlock.ForegroundProperty);
                            else value.Foreground = shown.Brush;
                        }
                    }
                }

                string aimText = info.Link.Alignment;
                var aimShown = aimText == "Aligned" ? new Val("Aimed", Green) : aimText == "Unavailable" ? new("Aim", Muted) : new("Aiming", Amber);
                var pathShown = info.Link.Path switch { "Clear" => new Val("Clear", Green), "Blocked" => new("Blocked", Red), _ => new("Path", Muted) };
                SetText(aim, aimShown.Text); aim.Foreground = aimShown.Brush; aimIcon.Stroke = aimShown.Brush;
                aimChip.Background = Wash(aimShown.Brush, 0x16); aimChip.BorderBrush = Wash(aimShown.Brush, 0x55);
                SetText(path, pathShown.Text); path.Foreground = pathShown.Brush; pathIcon.Stroke = pathShown.Brush;
                pathChip.Background = Wash(pathShown.Brush, 0x16); pathChip.BorderBrush = Wash(pathShown.Brush, 0x55);
                pathIcon.Set(info.Link.Path == "Blocked" ? EyeOffIcon : EyeIcon);

                var found = new List<string>();
                string role = info.Transmitter ? "TX" : "RX", other = info.Transmitter ? "RX" : "TX";
                var own = Own(info);
                if (own is OpState.Starting or OpState.Starved && Supplied(info) == 0 && Required(info) > 0)
                    found.Add($"{role} grid cannot supply {Units.Power(Required(info))}");
                var otherOp = info.Transmitter ? info.Power.RxOp : info.Power.TxOp;
                bool otherSupplied = info.Transmitter ? info.Power.RxSupplied : info.Power.TxSupplied;
                long otherRequired = info.Transmitter ? info.Power.RxRequired : info.Power.TxRequired;
                if (otherOp is OpState.Starting or OpState.Starved && !otherSupplied && otherRequired > 0)
                    found.Add($"{other} grid cannot supply {Units.Power(otherRequired)}");
                if (info.Transmitter && info.Power.Limiting)
                    found.Add("Battery below minimum");
                if (info.Power.Fault is not null)
                    found.Add("Link fault, toggle TX");
                SetText(problem, string.Join("\n", found));
                problemCard.IsVisible = found.Count > 0;
            }
            if (server is not null && selected != default)
                Requests.Enqueue(new Request(server, selected, null, reply) { Info = true });
        }
    }
#endif
}
#endif

