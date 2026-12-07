using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;

namespace MphRecomp.Arenas.Editor
{
    // E10b SHARING: the host's map to a joiner that lacks it, over the session's side channel (IMatchNet.SendSide: LAN,
    // or online through the relay), in the lobby. The joiner whose lobby is in a map share arena it doesn't have asks for
    // it (WANT: the pieces still missing, none = all), the host sends the pieces (PIECE, paced like the replay link), the
    // joiner checks the whole file against the token's hash and keeps it (MapShare.Store) and says HAVE, which the host
    // adds to that joiner's arenas so START goes ahead (LanSession / NetMatchSession.AddArena). A lost piece is asked for
    // again when the pieces stop; the joiner says HAVE every second while the lobby is in the map (a seat that moved
    // is told again). Each answer to a WANT starts with the map's title (TITLE), so the joiner's lobby names the map
    // while the file comes (MapShare.Learn). First bytes 9-17 (ReplayLink 1-2, SeatPings 3, ShotReport 4, ShotCheck 5,
    // HitClaims 6-7, PickupClaims 8)
    //
    // 9.3 T3: a map whose public.json names a texture pack: once the map is here the joiner asks for the pack the same
    // way (PACK WANT / PACK PIECE, same pieces and pace), checks it against the hash the signed copy names and keeps it
    // beside the copy (MapShare.StorePack), and says HAVE only then, so START waits for the map and its pack. A host
    // without the pack says NO PACK; a host that never answers (an older build) is given up on after PackSilentMs: both
    // times the joiner says HAVE and plays the map's library look (faces.bin), as a device without the pack always did
    //
    // 9.3 S1: a served lobby (the match host is a server process, SecondHunt.MatchHost) on a custom map. The server holds
    // no maps of its own: its match host fetches the map file from the lobby's owner (fetchFrom: the owner's relay slot)
    // the same way, over PEER messages (NetMatchSession.SendPeer / PeerReceived: slot to slot through the relay), and keeps
    // it with its own checks (store). Guests still ask the match host (seat 0) for the map, which it sends once it has it;
    // it never has the pack (no players' pictures on the server), so a guest's PACK WANT gets PACK AT <slot> back (packAt:
    // the owner's slot) and the guest asks that device for it over PEER messages. Any device answers a PEER WANT for a map
    // or pack it has. The match host tells the owner every second who still lacks the map (LACKING: names, "the server"
    // while it lacks it itself, and how far it is), so the owner's START waits as a host's does (WaitText)
    public sealed class MapShareLink
    {
        private const byte TypeWant = 9, TypePiece = 10, TypeTitle = 11, TypeHave = 12, TypePackWant = 13, TypePackPiece = 14, TypeNoPack = 15,
            TypePackAt = 16, TypeLacking = 17;
        public const int PieceBytes = 1100;
        public const int TickMs = 40;
        private const int PiecesPerTick = 6;   // 150 pieces (165 KB) a second
        private const int AskAgainMs = 1200, AskMoreMs = 300, HaveEveryMs = 1000, MaxAsked = 300;   // (the first ask; the gaps once pieces come: the host skips any already queued)
        public const int PackSilentMs = 6000;   // no answer at all to the pack's asks: an older host, go without it
        private const int MaxPackTries = 2;     // a pack that fails its checks this often: go without it
        private const int ReportEveryMs = 1000, ReportFreshMs = 3500;   // (9.3 S1: LACKING)
        private const int PeerIdleMs = 15000;   // (9.3 S1: a peer that stopped asking: its file is dropped)
        // 9.3 S1: what LACKING names for the match host itself while it fetches the map
        public const string ServerName = "the server";
        // 9.3 S1: a LACKING "what" that starts with this: the match host refused the map (the reason follows)
        public const string RefusedMark = "!";

        private sealed class Incoming
        {
            public string Token = "";
            public bool Pack;
            public int PeerSlot = -1;   // (9.3 S1: the relay slot it comes from over PEER messages; -1 = the host, side seat 0)
            public int Total = -1, Count;
            public byte[]?[] Pieces = Array.Empty<byte[]?>();
            public long HeardAt, AskedAt, FirstAskAt;
            public bool Done;
        }

        private sealed class Outgoing
        {
            public string Token = "";
            public bool Pack;
            public byte[] Bytes = Array.Empty<byte>();
            public readonly Queue<int> Queue = new();
            public readonly HashSet<int> Queued = new();
            public readonly HashSet<int> SentOnce = new();
            public long AskedAt;
        }

        private static readonly object s_start = new();
        private static Timer? s_timer;
        // the game's link (the current LAN or online session, MapShare's files); a test makes its own pair
        public static readonly MapShareLink Default = new(
            () => (IMatchNet?)LanSession.Current ?? OnlineMatch.Current?.Net, LobbyArena,
            MapShare.Has, (bytes, token) => MapShare.Store(bytes, token), MapShare.Bytes, AddArena, MapShare.Title, MapShare.Learn,
            MapShare.PackMissing, MapShare.PackBytes, MapShare.StorePack);

        private readonly object _lock = new();
        private IMatchNet? _net;
        private NetMatchSession? _peerNet;
        private Incoming? _in;
        private readonly Dictionary<int, Outgoing> _out = new();       // host: by side seat
        private readonly Dictionary<int, Outgoing> _peerOut = new();   // 9.3 S1, any device: by relay slot (PEER asks)
        private readonly HashSet<string> _noPack = new();          // joiner: maps it plays without their pack this session
        private readonly Dictionary<string, int> _packFails = new();
        private long _haveAt, _reportAt;
        private int _lineKey = int.MinValue;
        private string? _lineText;
        // 9.3 S1, owner: the match host's last LACKING (the map, who lacks it, what is on its way, when it came)
        private (string Token, List<string> Names, string What, long At)? _report;

        private readonly Func<IMatchNet?> _session;
        private readonly Func<IMatchNet, string?> _arena;
        private readonly Func<string, bool> _has;
        private readonly Func<byte[], string, string?> _store;
        private readonly Func<string, byte[]?> _bytes;
        private readonly Action<IMatchNet, int, string> _added;
        private readonly Func<string, string?>? _title;
        private readonly Action<string, string>? _learn;
        private readonly Func<string, bool>? _packMissing;
        private readonly Func<string, byte[]?>? _packBytes;
        private readonly Func<byte[], string, string?>? _storePack;

        // 9.3 S1, a served match host's link (null elsewhere): the relay slot to fetch the lobby's map from (-1 = none now)
        public Func<IMatchNet, int>? FetchFrom { get; init; }
        // the relay slot a guest on that side seat should ask for the pack (-1 = none: NO PACK)
        public Func<IMatchNet, int, int>? PackAt { get; init; }
        // who still lacks the lobby's map (LACKING to the owner's side seat, OwnerSeat: -1 = no owner)
        public Func<IMatchNet, string, IReadOnlyList<string>>? LackingNames { get; init; }
        public Func<IMatchNet, int>? OwnerSeat { get; init; }
        // why the match host won't play that map (it failed its checks or caps), null = it may
        public Func<string, string?>? Refused { get; init; }
        // the map file is here (fetched, maybe not checked yet: has says it may be played); null = has
        public Func<string, bool>? Fetched { get; init; }
        // the map is being checked (LACKING says so)
        public Func<string, bool>? Checking { get; init; }
        // the biggest map file it takes
        public int MaxMapBytes { get; init; } = MapShare.MaxBytes;
        // a served match host: the map it fetches is over MaxMapBytes (the token, its size): it stops asking
        public Action<string, int>? TooBig { get; init; }

        public MapShareLink(Func<IMatchNet?> session, Func<IMatchNet, string?> arena, Func<string, bool> has,
            Func<byte[], string, string?> store, Func<string, byte[]?> bytes, Action<IMatchNet, int, string> added,
            Func<string, string?>? title = null, Action<string, string>? learn = null,
            Func<string, bool>? packMissing = null, Func<string, byte[]?>? packBytes = null, Func<byte[], string, string?>? storePack = null)
        {
            _session = session;
            _arena = arena;
            _has = has;
            _store = store;
            _bytes = bytes;
            _added = added;
            _title = title;
            _learn = learn;
            _packMissing = packMissing;
            _packBytes = packBytes;
            _storePack = storePack;
        }

        public static void Start()
        {
            lock (s_start) s_timer ??= new Timer(_ => Default.Tick(), null, TickMs, TickMs);
        }

        // the lobby's arena: the host's word (LAN: its lobby; online: its settings)
        public static string? LobbyArena(IMatchNet net) => net switch
        {
            LanSession lan => lan.Started ? null : (lan.LobbySettings ?? lan.Settings)?.Arena,
            NetMatchSession online => online.Started ? null : online.Settings?.Arena,
            _ => null,
        };

        // the host lets that joiner START in the map
        public static void AddArena(IMatchNet net, int seat, string token)
        {
            switch (net)
            {
            case LanSession lan: lan.AddArena(seat, token); break;
            case NetMatchSession online: online.AddArena(seat, token); break;
            }
        }

        public void Tick()
        {
            try
            {
                IMatchNet? net = _session();
                lock (_lock)
                {
                    if (net != _net)
                    {
                        if (_net != null) _net.SideReceived -= Received;
                        if (_peerNet != null) _peerNet.PeerReceived -= PeerIn;
                        _net = net;
                        _peerNet = net as NetMatchSession;
                        _in = null;
                        _out.Clear();
                        _peerOut.Clear();
                        _noPack.Clear();
                        _packFails.Clear();
                        _report = null;
                        if (net != null) net.SideReceived += Received;
                        if (_peerNet != null) _peerNet.PeerReceived += PeerIn;
                    }
                }
                if (net == null) return;
                if (net.IsHost)
                {
                    Send(net);
                    if (FetchFrom != null) Fetch(net);
                    if (LackingNames != null) Report(net);
                }
                else Ask(net);
                if (_peerNet != null) PeerSend(_peerNet);
            }
            catch (Exception ex)
            {
                Console.WriteLine("map share: link: " + ex.Message);
            }
        }

        // 9.3 T3, joiner: the lobby's line while the map or its pack comes ("getting the map 45%"; brief, for the LAN arena
        // box's size slot: "map 45%" / "textures 45%"); null: nothing coming
        public string? Line(bool brief = false)
        {
            lock (_lock)
            {
                if (_net is not { IsHost: false } || _in is not Incoming i || i.Done) return null;
                // (the lobby asks every frame: the text is made again only when it changes)
                int key = (i.Total > 0 ? i.Count * 100 / i.Total : -1) * 4 + (i.Pack ? 2 : 0) + (brief ? 1 : 0);
                if (key == _lineKey && _lineText != null) return _lineText;
                string percent = i.Total > 0 ? $" {i.Count * 100 / i.Total}%" : "...";
                _lineKey = key;
                return _lineText = brief ? (i.Pack ? "textures" : "map") + percent : $"getting {(i.Pack ? "the map's textures" : "the map")}{percent}";
            }
        }

        // 9.3 T3, host: START's wait box while joiners still get the custom map (LAN and online); null: everyone has it.
        // 9.3 S1: a served lobby's owner passes ServedLacking's names: then "what" is its own sending (the map to the
        // server, the pack to a guest) or the match host's word, and a map the server refused says why
        public static string? WaitText(string token, IReadOnlyList<string> lacking, MapShareLink? link = null)
        {
            if (lacking.Count == 0) return null;
            link ??= Default;
            string label = MapShare.Label(token).ToLowerInvariant();
            string? reported = link.Reported(token);
            if (reported != null && reported.StartsWith(RefusedMark, StringComparison.Ordinal))
            {
                return $"the server can't play {label}: {reported[RefusedMark.Length..]}.\n\npick another arena.";
            }
            string names = string.Join(", ", System.Linq.Enumerable.Take(lacking, 3)).ToLowerInvariant() + (lacking.Count > 3 ? $" +{lacking.Count - 3}" : "");
            string what = link.Sending(token) is string sending ? sending : reported is { Length: > 0 } r ? r : "the map";
            return $"waiting for {names} to get {label}: {what}.\n\nthe match starts as soon as it's there.";
        }

        // 9.3 S1, a served lobby's owner: who the match host says still lacks the lobby's custom map (empty = nobody), null =
        // no word from it in the last few seconds (an older match host: START goes ahead and it checks)
        public IReadOnlyList<string>? ServedLacking(string token)
        {
            lock (_lock)
            {
                return _report is { } r && r.Token == token && Environment.TickCount64 - r.At < ReportFreshMs ? r.Names : null;
            }
        }

        // 9.3 S1, owner: why the match host won't play that map (null = it may, or no word)
        public string? ServedRefusal(string token) => Reported(token) is string r && r.StartsWith(RefusedMark, StringComparison.Ordinal) ? r[RefusedMark.Length..] : null;

        private string? Reported(string token)
        {
            lock (_lock)
            {
                return _report is { } r && r.Token == token && Environment.TickCount64 - r.At < ReportFreshMs ? r.What : null;
            }
        }

        // 9.3 T3, host: what the slowest joiner still gets of that map ("the map's textures 30%"); null: nothing on its way.
        // 9.3 S1: and what this device sends over PEER messages (a served lobby's owner: the map to the server, the pack)
        public string? Sending(string token)
        {
            lock (_lock)
            {
                if (_net == null) return null;
                string? slowest = null;
                int least = int.MaxValue;
                IEnumerable<(Outgoing O, bool Peer)> all = System.Linq.Enumerable.Concat(
                    System.Linq.Enumerable.Select(_net.IsHost ? _out.Values : new Dictionary<int, Outgoing>().Values, o => (o, false)),
                    System.Linq.Enumerable.Select(_peerOut.Values, o => (o, true)));
                foreach ((Outgoing o, bool peer) in all)
                {
                    if (o.Token != token) continue;
                    int total = Pieces(o.Bytes.Length);
                    int done = Math.Min(o.SentOnce.Count, total) * 100 / total;
                    if (peer && done >= 100 && o.Queue.Count == 0) continue;   // (a PEER ask has no HAVE: sent is done)
                    // (the map comes before its pack: a joiner still on the map is the slower one)
                    int rank = (o.Pack ? 100 : 0) + done;
                    if (rank >= least) continue;
                    least = rank;
                    slowest = $"{(o.Pack ? "the map's textures" : "the map")} {done}%";
                }
                return slowest;
            }
        }

        // joiner: ask for the lobby's map (then its texture pack), or say it's here
        private void Ask(IMatchNet net)
        {
            string? arena = _arena(net);
            long now = Environment.TickCount64;
            if (!MapShare.IsToken(arena))
            {
                lock (_lock) _in = null;
                return;
            }
            bool map = _has(arena!);
            bool pack = false;
            if (map)
            {
                lock (_lock) pack = _packMissing != null && !_noPack.Contains(arena!);
                pack = pack && _packMissing!(arena!);
            }
            if (map && !pack)
            {
                if (now - _haveAt >= HaveEveryMs)
                {
                    _haveAt = now;
                    net.SendSide(0, Message(TypeHave, arena!, 0));
                }
                return;
            }
            byte[]? want;
            int peer;
            lock (_lock)
            {
                if (_in == null || _in.Token != arena || _in.Pack != pack)
                {
                    _in = new Incoming { Token = arena!, Pack = pack, FirstAskAt = now };
                    Console.WriteLine($"map share: asking the host for {arena}{(pack ? "'s texture pack" : "")}");
                }
                Incoming i = _in;
                if (i.Done) return;
                if (i.Pack && i.Total < 0 && now - i.FirstAskAt >= PackSilentMs)
                {
                    // (an older host doesn't know the pack's asks: the map plays with its library look)
                    Console.WriteLine($"map share: no answer {(i.PeerSlot >= 0 ? $"from slot {i.PeerSlot}" : "from the host")} about {arena}'s texture pack: going without it (library textures)");
                    _noPack.Add(arena!);
                    _in = null;
                    _haveAt = 0;
                    return;
                }
                want = AskFor(i, now);
                peer = i.PeerSlot;
            }
            if (want == null) return;
            if (peer >= 0) _peerNet?.SendPeer(peer, want);
            else net.SendSide(0, want);
        }

        // (under _lock) the next WANT for what comes in (null: not yet)
        private static byte[]? AskFor(Incoming i, long now)
        {
            if (now - Math.Max(i.HeardAt, i.AskedAt) < (i.Total > 0 ? AskMoreMs : AskAgainMs)) return null;
            i.AskedAt = now;
            var missing = new List<int>();
            for (int k = 0; i.Total > 0 && k < i.Total && missing.Count < MaxAsked; k++)
            {
                if (i.Pieces[k] == null) missing.Add(k);
            }
            byte[] want = Message(i.Pack ? TypePackWant : TypeWant, i.Token, 2 + 2 * missing.Count);
            int at = want.Length - 2 - 2 * missing.Count;
            BitConverter.TryWriteBytes(want.AsSpan(at), (ushort)missing.Count);
            for (int k = 0; k < missing.Count; k++) BitConverter.TryWriteBytes(want.AsSpan(at + 2 + 2 * k), (ushort)missing[k]);
            return want;
        }

        // 9.3 S1, a served match host: fetch the lobby's map from FetchFrom's slot (the owner) over PEER messages
        private void Fetch(IMatchNet net)
        {
            string? arena = _arena(net);
            if (!MapShare.IsToken(arena) || _has(arena!) || (Fetched?.Invoke(arena!) ?? false) || Refused?.Invoke(arena!) != null)
            {
                lock (_lock) if (_in != null) _in = null;
                return;
            }
            int slot = FetchFrom!(net);
            if (slot < 0 || _peerNet == null) return;
            long now = Environment.TickCount64;
            byte[]? want;
            lock (_lock)
            {
                if (_in == null || _in.Token != arena)
                {
                    _in = new Incoming { Token = arena!, FirstAskAt = now };
                    Console.WriteLine($"map share: asking slot {slot} (the lobby's owner) for {arena}");
                }
                if (_in.Done) return;
                _in.PeerSlot = slot;   // (a new owner: the same bytes by the token, so the pieces so far stay)
                want = AskFor(_in, now);
            }
            if (want != null) _peerNet.SendPeer(slot, want);
        }

        // 9.3 S1, a served match host: LACKING to the owner every second while the lobby is on a custom map
        private void Report(IMatchNet net)
        {
            long now = Environment.TickCount64;
            if (now - _reportAt < ReportEveryMs) return;
            string? arena = _arena(net);
            int owner = OwnerSeat?.Invoke(net) ?? -1;
            if (!MapShare.IsToken(arena) || owner < 0) return;
            _reportAt = now;
            var names = new List<string>();
            string what;
            if (Refused?.Invoke(arena!) is string why)
            {
                names.Add(ServerName);
                what = RefusedMark + why;
            }
            else
            {
                bool mine = _has(arena!);
                if (!mine) names.Add(ServerName);
                names.AddRange(LackingNames!(net, arena!));
                lock (_lock)
                {
                    what = mine ? "" : Checking?.Invoke(arena!) == true || Fetched?.Invoke(arena!) == true ? "checking the map"
                        : _in is { Total: > 0 } i ? $"the map {i.Count * 100 / i.Total}%" : "the map";
                }
                if (mine && Sending(arena!) is string s) what = s;
            }
            var body = new List<byte> { (byte)Math.Min(names.Count, 8) };
            foreach (string n in System.Linq.Enumerable.Take(names, 8))
            {
                byte[] b = Encoding.UTF8.GetBytes(n.Length > 24 ? n[..24] : n);
                body.Add((byte)b.Length);
                body.AddRange(b);
            }
            byte[] w = Encoding.UTF8.GetBytes(what.Length > 120 ? what[..120] : what);
            body.AddRange(w);
            byte[] packet = Message(TypeLacking, arena!, body.Count);
            body.CopyTo(packet, packet.Length - body.Count);
            net.SendSide(owner, packet);
        }

        // host: the next pieces to each joiner that asked
        private void Send(IMatchNet net)
        {
            List<(int Seat, byte[] Packet)> packets;
            lock (_lock) packets = Drain(_out);
            foreach ((int seat, byte[] packet) in packets) net.SendSide(seat, packet);
        }

        // 9.3 S1: the next pieces to each relay slot that asked over PEER messages (a peer quiet for a while is dropped)
        private void PeerSend(NetMatchSession net)
        {
            List<(int Slot, byte[] Packet)> packets;
            lock (_lock)
            {
                if (_peerOut.Count == 0) return;
                long now = Environment.TickCount64;
                foreach (int gone in System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(_peerOut.Keys, k => _peerOut[k].Queue.Count == 0 && now - _peerOut[k].AskedAt > PeerIdleMs)))
                {
                    _peerOut.Remove(gone);
                }
                packets = Drain(_peerOut);
            }
            foreach ((int slot, byte[] packet) in packets) net.SendPeer(slot, packet);
        }

        // (under _lock)
        private static List<(int To, byte[] Packet)> Drain(Dictionary<int, Outgoing> outs)
        {
            var packets = new List<(int, byte[])>();
            foreach ((int to, Outgoing o) in outs)
            {
                for (int n = 0; n < PiecesPerTick && o.Queue.Count > 0; n++)
                {
                    int k = o.Queue.Dequeue();
                    o.Queued.Remove(k);
                    o.SentOnce.Add(k);
                    int from = k * PieceBytes, length = Math.Min(PieceBytes, o.Bytes.Length - from);
                    byte[] packet = Message(o.Pack ? TypePackPiece : TypePiece, o.Token, 4 + 2 + length);
                    int at = packet.Length - 6 - length;
                    BitConverter.TryWriteBytes(packet.AsSpan(at), o.Bytes.Length);
                    BitConverter.TryWriteBytes(packet.AsSpan(at + 4), (ushort)k);
                    o.Bytes.AsSpan(from, length).CopyTo(packet.AsSpan(at + 6));
                    packets.Add((to, packet));
                }
            }
            return packets;
        }

        private static int Pieces(int bytes) => Math.Max(1, (bytes + PieceBytes - 1) / PieceBytes);

        // [type][token length][token][extra]
        private static byte[] Message(byte type, string token, int extra)
        {
            byte[] name = Encoding.ASCII.GetBytes(token);
            var m = new byte[2 + name.Length + extra];
            m[0] = type;
            m[1] = (byte)name.Length;
            name.CopyTo(m, 2);
            return m;
        }

        private static bool Parse(byte[] data, out string token)
        {
            token = "";
            if (data.Length < 2 || data[0] is < TypeWant or > TypeLacking) return false;
            if (data.Length < 2 + data[1]) return false;
            token = Encoding.ASCII.GetString(data, 2, data[1]);
            return MapShare.IsToken(token);
        }

        private void Received(int seat, byte[] data)
        {
            if (!Parse(data, out string token)) return;
            ReadOnlySpan<byte> rest = data.AsSpan(2 + data[1]);
            try
            {
                IMatchNet? net = _net;
                switch (data[0])
                {
                case TypeWant: if (net is { IsHost: true }) Wanted(seat, token, rest, pack: false, _out, p => net.SendSide(seat, p), seat); break;
                case TypePackWant: if (net is { IsHost: true }) Wanted(seat, token, rest, pack: true, _out, p => net.SendSide(seat, p), seat); break;
                case TypePiece: if (net is { IsHost: false }) Piece(token, rest, pack: false, from: -1); break;
                case TypePackPiece: if (net is { IsHost: false }) Piece(token, rest, pack: true, from: -1); break;
                case TypeTitle: if (net is { IsHost: false }) _learn?.Invoke(token, Encoding.UTF8.GetString(rest)); break;
                case TypeHave: Had(seat, token); break;
                case TypeNoPack: if (net is { IsHost: false }) NoPack(token, from: -1); break;
                case TypePackAt: if (net is { IsHost: false } && rest.Length >= 1) PackAtSlot(token, rest[0]); break;
                case TypeLacking: if (net is { IsHost: false }) Lacking(token, rest); break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
            {
                Console.WriteLine("map share: link: a bad message: " + ex.Message);
            }
        }

        // 9.3 S1: a PEER message (any device): an ask for a map or pack this device has, or what came of one it asked for
        private void PeerIn(int slot, byte[] data)
        {
            if (!Parse(data, out string token)) return;
            ReadOnlySpan<byte> rest = data.AsSpan(2 + data[1]);
            NetMatchSession? net = _peerNet;
            if (net == null) return;
            try
            {
                switch (data[0])
                {
                case TypeWant: Wanted(slot, token, rest, pack: false, _peerOut, p => net.SendPeer(slot, p), -1); break;
                case TypePackWant: Wanted(slot, token, rest, pack: true, _peerOut, p => net.SendPeer(slot, p), -1); break;
                case TypePiece: Piece(token, rest, pack: false, from: slot); break;
                case TypePackPiece: Piece(token, rest, pack: true, from: slot); break;
                case TypeTitle: if (!net.IsHost) _learn?.Invoke(token, Encoding.UTF8.GetString(rest)); break;
                case TypeNoPack: NoPack(token, from: slot); break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
            {
                Console.WriteLine("map share: link: a bad peer message: " + ex.Message);
            }
        }

        // an ask (key: the side seat, or the PEER slot), answered with reply. sideSeat >= 0: a host's own joiner, which a
        // served match host without the pack sends to the device that has it (PackAt)
        private void Wanted(int key, string token, ReadOnlySpan<byte> rest, bool pack, Dictionary<int, Outgoing> outs, Action<byte[]> reply, int sideSeat)
        {
            if (rest.Length < 2) return;
            bool peer = sideSeat < 0;
            if (!pack && _title?.Invoke(token) is string title)
            {
                byte[] name = Encoding.UTF8.GetBytes(title.Length > MapShare.MaxTitle ? title[..MapShare.MaxTitle] : title);
                byte[] packet = Message(TypeTitle, token, name.Length);
                name.CopyTo(packet, packet.Length - name.Length);
                reply(packet);
            }
            Outgoing o;
            bool none = false;
            int at = -1;
            lock (_lock)
            {
                if (!outs.TryGetValue(key, out Outgoing? kept) || kept.Token != token || kept.Pack != pack)
                {
                    byte[]? bytes = pack ? _packBytes?.Invoke(token) : _bytes(token);
                    if (bytes == null)
                    {
                        if (!pack) return;
                        none = true;
                        if (!peer && PackAt != null && _net != null) at = PackAt(_net, sideSeat);
                    }
                    else
                    {
                        kept = new Outgoing { Token = token, Pack = pack, Bytes = bytes };
                        outs[key] = kept;
                        Console.WriteLine($"map share: sending {token}{(pack ? "'s texture pack" : "")} ({bytes.Length} bytes) to {(peer ? $"slot {key}" : $"seat {key + 1}")}");
                    }
                }
                if (!none)
                {
                    o = kept!;
                    o.AskedAt = Environment.TickCount64;
                    int total = Pieces(o.Bytes.Length);
                    int count = BitConverter.ToUInt16(rest);
                    if (count == 0)
                    {
                        for (int k = 0; k < total; k++) if (o.Queued.Add(k)) o.Queue.Enqueue(k);
                    }
                    for (int n = 0; n < count && 2 + 2 * n + 2 <= rest.Length; n++)
                    {
                        int k = BitConverter.ToUInt16(rest[(2 + 2 * n)..]);
                        if (k < total && o.Queued.Add(k)) o.Queue.Enqueue(k);
                    }
                }
            }
            if (!none) return;
            if (at is >= 0 and <= 255)
            {
                // (9.3 S1: the server has the map but never its pack: ask that device)
                byte[] packet = Message(TypePackAt, token, 1);
                packet[^1] = (byte)at;
                reply(packet);
                return;
            }
            // (this device has the map but not its pack: the joiner plays the library look)
            reply(Message(TypeNoPack, token, 0));
        }

        // from: the PEER slot it came from, -1 = the host's side channel
        private void Piece(string token, ReadOnlySpan<byte> rest, bool pack, int from)
        {
            if (rest.Length < 6) return;
            byte[]? whole = null;
            lock (_lock)
            {
                if (_in is not Incoming i || i.Token != token || i.Pack != pack || i.Done || i.PeerSlot != from) return;
                int size = BitConverter.ToInt32(rest);
                int k = BitConverter.ToUInt16(rest[4..]);
                if (size <= 0 || size > (pack ? MapTexturePack.MaxBytes : MaxMapBytes))
                {
                    if (!pack && size > MaxMapBytes && i.Total < 0) Console.WriteLine($"map share: {token} is {size} bytes, over the {MaxMapBytes} this device takes");
                    if (!pack && size > MaxMapBytes && TooBig != null)
                    {
                        i.Done = true;   // (9.3 S1: the match host stops asking; TooBig refuses it, so the owner hears why)
                        TooBig(token, size);
                    }
                    return;
                }
                if (i.Total < 0)
                {
                    i.Total = Pieces(size);
                    i.Pieces = new byte[]?[i.Total];
                }
                if (Pieces(size) != i.Total || k >= i.Total) return;
                i.HeardAt = Environment.TickCount64;
                int length = Math.Min(PieceBytes, size - k * PieceBytes);
                if (i.Pieces[k] == null && rest.Length - 6 == length)
                {
                    i.Pieces[k] = rest[6..].ToArray();
                    i.Count++;
                }
                if (i.Count < i.Total) return;
                i.Done = true;
                whole = new byte[size];
                for (int n = 0; n < i.Total; n++) i.Pieces[n]!.CopyTo(whole, n * PieceBytes);
            }
            string? kept = pack ? _storePack?.Invoke(whole, token) : _store(whole, token);
            if (kept == null)
            {
                lock (_lock)
                {
                    _in = null;   // (asked for again from the start)
                    if (pack && (_packFails[token] = _packFails.GetValueOrDefault(token) + 1) >= MaxPackTries)
                    {
                        Console.WriteLine($"map share: {token}'s texture pack failed its checks {MaxPackTries} times: going without it (library textures)");
                        _noPack.Add(token);
                    }
                }
                return;
            }
            _haveAt = 0;
        }

        // joiner: the host (or the device it was sent to) has the map but not its pack
        private void NoPack(string token, int from)
        {
            lock (_lock)
            {
                if (_in is not { Pack: true } i || i.Token != token || i.PeerSlot != from || _noPack.Contains(token)) return;
                Console.WriteLine($"map share: {(from >= 0 ? $"slot {from}" : "the host")} doesn't have {token}'s texture pack: going without it (library textures)");
                _noPack.Add(token);
                _in = null;
            }
            _haveAt = 0;
        }

        // 9.3 S1, a served lobby's guest: the match host says which relay slot has the pack (the owner's): ask it there
        private void PackAtSlot(string token, int slot)
        {
            lock (_lock)
            {
                if (_in is not { Pack: true } i || i.Token != token || i.Done || i.PeerSlot == slot) return;
                Console.WriteLine($"map share: asking slot {slot} for {token}'s texture pack (the server doesn't keep packs)");
                i.PeerSlot = slot;
                i.AskedAt = 0;
                i.FirstAskAt = Environment.TickCount64;
            }
        }

        // 9.3 S1, a served lobby's owner: [count][len][name]... [what]
        private void Lacking(string token, ReadOnlySpan<byte> rest)
        {
            if (rest.Length < 1) return;
            int count = rest[0], at = 1;
            var names = new List<string>();
            for (int n = 0; n < count; n++)
            {
                if (at >= rest.Length || at + 1 + rest[at] > rest.Length) return;
                names.Add(Encoding.UTF8.GetString(rest.Slice(at + 1, rest[at])));
                at += 1 + rest[at];
            }
            string what = Encoding.UTF8.GetString(rest[at..]);
            lock (_lock)
            {
                _report = (token, names, what, Environment.TickCount64);
                // (refused, say too big: stop sending the server that map; only the match host asks a peer for a map)
                if (what.StartsWith(RefusedMark, StringComparison.Ordinal))
                {
                    foreach (int slot in System.Linq.Enumerable.ToList(_peerOut.Keys))
                    {
                        if (_peerOut[slot] is { Pack: false } o && o.Token == token) _peerOut.Remove(slot);
                    }
                }
            }
        }

        private void Had(int seat, string token)
        {
            if (_net is not { IsHost: true } net) return;
            _added(net, seat, token);
            lock (_lock)
            {
                if (_out.Remove(seat)) Console.WriteLine($"map share: seat {seat + 1} has {token}");
            }
        }
    }
}
