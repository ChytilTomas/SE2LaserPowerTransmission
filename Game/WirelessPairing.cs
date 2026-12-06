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
    private sealed record InfoState(bool Transmitter, bool Paired, string Partner, Status Link, FundedLink.LinkInfo Power);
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
                Volatile.Write(ref request.Reply.Info, new InfoState(transmitter, peer != Guid.Empty, partner is null ? "" : Name(partner), status,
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
        var pair = new Button { Content = "Pair receiver", Margin = new Thickness(8, 0, 0, 0) };
        var unpair = new Button { Content = "Unpair", HorizontalAlignment = HorizontalAlignment.Left };
        var picker = new DockPanel { Children = { pair, receivers } };
        DockPanel.SetDock(pair, Dock.Right);

        var output = new SliderControl
        {
            Minimum = (double)balance.MinOutputKW, Maximum = (double)balance.MaxGrossRxKW,
            Increment = (double)balance.OutputStepKW, Value = (double)balance.MaxGrossRxKW
        };
        var outputValue = new TextBlock();
        var protect = new Toggle();
        var minimum = new SliderControl { Minimum = 5, Maximum = 95, Increment = 5, Value = (double)balance.DefaultMinBatteryPct };
        var minimumValue = new TextBlock();
        var settings = new StackPanel
        {
            IsVisible = false, Spacing = 6,
            Children =
            {
                Labelled("Maximum transmission output", outputValue), output,
                Labelled("Battery protection", protect.Control),
                Labelled("Minimum battery charge", minimumValue), minimum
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
            IsVisible = false, Spacing = 8, Margin = new Thickness(0, 4, 10, 16),
            Children = { picker, unpair, hint, error, settings }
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
                foreach (var label in labels) label.FontSize = native.FontSize;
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
            SetText(minimumValue, $"{current.MinBatteryPct:0} %");
            minimum.IsEnabled = protect.Checked;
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

    // Information area: all read-only telemetry, in the native right-hand panel under the stock block status.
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

    private static void AddInfo(ControlPanelRightScreen __instance, bool loadXaml)
    {
        if (!loadXaml || InfoAdded.TryGetValue(__instance, out _))
            return;
        InfoAdded.Add(__instance, new object());
        if (__instance.GetLogicalDescendants().OfType<ScrollViewer>().FirstOrDefault(view => view.Content is ItemsControl) is not
            { Content: ItemsControl items } scroll)
        {
            Log.Write("Info panel: no ScrollViewer with an ItemsControl in ControlPanelRightScreen; telemetry panel not added. " +
                "ScrollViewers: " + string.Join(", ", __instance.GetLogicalDescendants().OfType<ScrollViewer>().Select(v => v.Content?.GetType().Name ?? "null")));
            return;
        }
        Log.Write("Info panel: added to the terminal right panel.");

        var groups = new List<(StackPanel Box, Role Role)>();
        var rows = new List<(Grid Host, TextBlock Value, Role Role, Func<InfoState, Val> Text)>();
        StackPanel? box = null;
        var role = Role.Both;

        void Group(string title, Role groupRole)
        {
            role = groupRole;
            box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var header = new TextBlock { Text = title, FontWeight = FontWeight.Bold, Foreground = Accent, Margin = new Thickness(0, 0, 0, 2) };
            header.Classes.Add("ResourceInfo");
            box.Children.Add(header);
            groups.Add((box, groupRole));
        }

        // Short label column, value column wraps instead of running out of the panel.
        void Row(string label, Func<InfoState, Val> text, Role? rowRole = null)
        {
            var name = new TextBlock { Text = label, Foreground = Muted, Margin = new Thickness(0, 0, 12, 0) };
            var value = new TextBlock { TextWrapping = TextWrapping.Wrap };
            name.Classes.Add("ResourceInfo");
            value.Classes.Add("ResourceInfo");
            var host = new Grid { ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "label" }, new ColumnDefinition(GridLength.Star) } };
            Grid.SetColumn(value, 1);
            host.Children.Add(name);
            host.Children.Add(value);
            box!.Children.Add(host);
            rows.Add((host, value, rowRole ?? role, text));
        }

        static Val Mode(OpState state) => state switch
        {
            OpState.Off => new("○ Off", Muted), OpState.Standby => new("● Standby", Blue), OpState.Starting => new("● Starting", Amber),
            OpState.Running => new("● Active", Green), _ => new("✗ Shut down", Red)
        };
        static OpState Own(InfoState i) => i.Transmitter ? i.Power.TxOp : i.Power.RxOp;
        static long Required(InfoState i) => i.Transmitter ? i.Power.TxRequired : i.Power.RxRequired;
        static long Supplied(InfoState i) => (i.Transmitter ? i.Power.TxSupplied : i.Power.RxSupplied) ? Required(i) : 0;
        static Val Plain(string text) => new(text);
        static string Short(string text) => text.Length <= 28 ? text : text[..27] + "…";
        // The plugin's reasons are long sentences (they go to the log); the terminal shows a few words.
        static string Brief(string reason)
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

        Group("LINK", Role.Both);
        Row("Status", i =>
        {
            string c = Brief(i.Link.Connection);
            if (c == "Connected") return new("● Connected", Green);
            if (!i.Paired) return new("○ Unpaired", Muted);
            if (c is "TX off" or "RX off") return new("○ " + c, Muted);
            if (c is "Paired" or "Starting" or "Paused" or "Aligning" or "Stopping" or "Needs power" or "TX needs power" or "RX needs power")
                return new("● " + Short(c), Amber);
            return new("✗ " + Short(c), Red);
        });
        Row("To", i => i.Paired ? Plain(Short(i.Partner)) : new("None", Muted), Role.Tx);
        Row("From", i => i.Paired ? Plain(Short(i.Partner)) : new("None", Muted), Role.Rx);
        Row("Range", i => double.IsFinite(i.Link.Distance) ? Plain(Units.Distance((decimal)i.Link.Distance)) : new("-", Muted));
        Row("Aim", i => i.Link.Alignment == "Aligned" ? new("✓ Aligned", Green) : i.Link.Alignment == "Unavailable" ? new("-", Muted) : new("… " + Short(Brief(i.Link.Alignment)), Amber));
        Row("Path", i => i.Link.Path switch
        {
            "Clear" => new("✓ Clear", Green), "Blocked" => new("✗ Blocked", Red), _ => new("-", Muted)
        });

        Group("OPERATING POWER", Role.Both);
        Row("Mode", i => Mode(Own(i)));
        Row("Max", i => Plain(Units.Power(i.Transmitter
            ? FundedLink.Balance.TxActiveRaw(double.IsFinite(i.Link.Distance) ? (decimal)i.Link.Distance : FundedLink.Balance.MinDistanceM)
            : FundedLink.Balance.RxActiveRaw)));
        Row("Asked", i => Required(i) > 0 ? Plain(Units.Power(Required(i))) : new("0", Muted));
        Row("Got", i => Required(i) == 0 ? new("0", Muted)
            : Supplied(i) >= Required(i) ? new($"✓ {Units.Power(Supplied(i))}", Green)
            : new($"✗ {Units.Power(Supplied(i))} of {Units.Power(Required(i))}", Red));

        Group("TRANSMIT ▲", Role.Tx);
        Row("Draw", i => i.Power.TxDraw > 0 ? new(Units.Power(i.Power.TxDraw), Green) : new("0", Muted));
        Row("Total", i => Plain(Units.Power(Supplied(i) + i.Power.TxDraw)));
        Row("Eff.", i => Plain(Units.Percent(Fx.Dec(i.Power.Efficiency))));
        Row("Loss", i => i.Power.LossPower > 0 ? new(Units.Power(i.Power.LossPower), Amber) : new("0", Muted));
        Row("Limit", i => Plain(Units.Power(i.Power.Rated)));

        Group("RECEIVE ▼", Role.Rx);
        Row("Gross", i => i.Power.RxGross > 0 ? new(Units.Power(i.Power.RxGross), Green) : new("0", Muted));
        Row("Net", i => Plain(Units.Power(i.Power.RxGross - Supplied(i))));
        Row("Eff.", i => Plain(Units.Percent(Fx.Dec(i.Power.Efficiency))));

        // One transfer session: restarts on every (re)activation, zero while no transfer runs.
        Group("SESSION", Role.Both);
        Row("Time", i => i.Power.SessionTicks > 0 ? new(Units.Duration(i.Power.SessionTicks), Green) : new("-", Muted));
        Row("Sent", i => i.Power.SessionTicks > 0 ? Plain(Units.Energy(i.Power.EnergyTx)) : new("-", Muted), Role.Tx);
        Row("Lost", i => i.Power.SessionTicks > 0 ? Plain(Units.Energy(i.Power.EnergyLoss)) : new("-", Muted), Role.Tx);
        Row("Got", i => i.Power.SessionTicks > 0 ? Plain(Units.Energy(i.Power.EnergyRx)) : new("-", Muted), Role.Rx);

        Group("BATTERY GUARD", Role.Tx);
        Row("Mode", i => !i.Power.Settings.ProtectBattery ? new("○ Off", Muted)
            : i.Power.Limiting ? new("▼ Limiting", Red) : new("● Active", Green));
        Row("Min", i => i.Power.Settings.ProtectBattery ? Plain($"{i.Power.Settings.MinBatteryPct:0} %") : new("-", Muted));
        Row("Charge", i => !i.Power.Settings.ProtectBattery ? new("-", Muted)
            : i.Power.ChargePct is { } charge ? new($"{charge:0.#} %", i.Power.Limiting ? Red : Green) : new("No batteries", Muted));

        Group("DIAGNOSTICS", Role.Both);
        Row("Status", i =>
        {
            var found = new List<string>();
            if (Own(i) is OpState.Starting or OpState.Starved && (i.Transmitter ? i.Power.TxDiagnostic : i.Power.RxDiagnostic) is { } own)
                found.Add($"{(i.Transmitter ? "TX" : "RX")}: {own}");
            if ((i.Transmitter ? i.Power.RxDiagnostic : i.Power.TxDiagnostic) is { } other &&
                (i.Transmitter ? i.Power.RxOp : i.Power.TxOp) is OpState.Starting or OpState.Starved)
                found.Add($"{(i.Transmitter ? "RX" : "TX")}: {other}");
            if (i.Transmitter && i.Power.Limiting)
                found.Add("Battery low");
            if (i.Power.Fault is not null)
                found.Add("Link fault, toggle TX");
            return found.Count == 0 ? new("✓ OK", Green) : new("✗ " + string.Join("\n✗ ", found), Red);
        });

        var panel = new StackPanel { IsVisible = false };
        Grid.SetIsSharedSizeScope(panel, true);
        foreach (var (group, _) in groups)
            panel.Children.Add(group);
        scroll.Content = null;
        scroll.Content = new StackPanel { Children = { items, panel } };

        EntityId selected = default;
        Session? server = null;
        var reply = new Mailbox();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        bool loggedSelection = false, loggedInfo = false;
        timer.Tick += (_, _) => Refresh();
        Action? unwatch = null;
        void Begin()
        {
            unwatch?.Invoke();
            unwatch = WatchSelection(__instance, Refresh);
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
                foreach (var (group, groupRole) in groups)
                    group.IsVisible = groupRole == Role.Both || (groupRole == Role.Tx) == info.Transmitter;
                foreach (var (host, value, rowRole, text) in rows)
                {
                    bool visible = rowRole == Role.Both || (rowRole == Role.Tx) == info.Transmitter;
                    if (host.IsVisible != visible)
                        host.IsVisible = visible;
                    if (visible)
                    {
                        var shown = text(info);
                        SetText(value, shown.Text);
                        if (!ReferenceEquals(value.Tag, shown.Brush))
                        {
                            value.Tag = shown.Brush;
                            if (shown.Brush is null) value.ClearValue(TextBlock.ForegroundProperty);   // the theme's own text colour
                            else value.Foreground = shown.Brush;
                        }
                    }
                }
            }
            if (server is not null && selected != default)
                Requests.Enqueue(new Request(server, selected, null, reply) { Info = true });
        }
    }
#endif
}
#endif

