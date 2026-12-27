using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Served games (0.8.0, docs/DEDICATED_SERVERS.md D3): the match runs here, not on a player's device. A client asks for
    // it (HostGameReq with GameInfo.Served); when this server can, it starts a SecondHuntMatchHost process for the game on
    // relay slot 0 (over loopback) and the asking player joins on slot 1 as the lobby's OWNER (Game.Host): it still runs the
    // lobby (its START and settings go to the match host over the relay, NetMatchOwner.cs) but it is a joiner like the rest.
    // When it can't (served games off, at the cap, draining for an update, another version, an imported arena or mods), the
    // reply says Served = false and the player hosts as before.
    //   - One process per game (MphRead's game state is static): a crash ends only that game. The process talks to this hub
    //     over its stdin/stdout (SecondHunt.MatchHost/ControlMode.cs) and dies with it (a closed stdin = stop).
    //   - The owner leaving passes the lobby to the next player; the game closes when nobody is left. No host migration.
    //   - Results come from the match host (!result: trusted); players' own reports of a served match are ignored.
    // SecondHuntServer --matchhost <SecondHuntMatchHost> --matchhost-data <its game files' folder (paths.txt)> [--max-matches 4]
    public sealed class ServedConfig
    {
        public string Exe { get; set; } = "";
        public string Data { get; set; } = "";
        public int MaxMatches { get; set; } = 4;
        // arguments before the match host's own (the selftest runs this server's binary as a stand-in: --fake-matchhost)
        public List<string> Prefix { get; set; } = new();
        // arguments after the server's own for every served game's match host (--matchhost-args "--time 20": tests)
        public List<string> Extra { get; set; } = new();
        // the 0.3.6 netcode switches each served match's host gets (SecondHunt.MatchHost Program.Netcode.cs), null = not passed
        // (the match host's own default: 60 Hz, client positions on, limit 4): --served-snapshot-hz 60|30|20,
        // --served-client-position on|off, --served-position-limit <units>. A deploy with --served-snapshot-hz 30 puts served
        // matches back on 30 Hz snapshots; --served-client-position off turns the guests' own positions off. Each match's host
        // takes the values when it starts, so a change reaches the matches started after the server restarts.
        public int? SnapshotHz { get; set; }
        public bool? ClientPosition { get; set; }
        public float? PositionLimit { get; set; }
        // Fruity Prime's player sync (2026-10-19): --served-fruity-pin on|off, --served-fruity-hold on|off,
        // --served-latest-input on|off, --served-catchup-cap <0..60 steps> (match host defaults: all off since 10-20, a phone test showed split positions)
        public bool? FruityPin { get; set; }
        public bool? FruityHold { get; set; }
        public bool? LatestInput { get; set; }
        public int? CatchUpCap { get; set; }
        // --served-fruity-p1 on|off: Fruity Prime's movement sync for the whole match (docs/FRUITY_PORT.md P1); match host default off
        public bool? FruityP1 { get; set; }

        public static ServedConfig FromArgs(string[] args, Func<string[], string, string?> arg) => new()
        {
            Exe = arg(args, "--matchhost") ?? "",
            Data = arg(args, "--matchhost-data") ?? "",
            MaxMatches = Int32.TryParse(arg(args, "--max-matches"), out int max) ? Math.Max(0, max) : 4,
            Extra = (arg(args, "--matchhost-args") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList(),
            SnapshotHz = ParseHz(arg(args, "--served-snapshot-hz")),
            ClientPosition = ParseOnOff(arg(args, "--served-client-position")),
            PositionLimit = ParseLimit(arg(args, "--served-position-limit")),
            FruityPin = ParseOnOff(arg(args, "--served-fruity-pin")),
            FruityHold = ParseOnOff(arg(args, "--served-fruity-hold")),
            LatestInput = ParseOnOff(arg(args, "--served-latest-input")),
            CatchUpCap = ParseCap(arg(args, "--served-catchup-cap")),
            FruityP1 = ParseOnOff(arg(args, "--served-fruity-p1")),
        };

        private static int? ParseHz(string? text)
        {
            if (text == null) return null;
            int hz = Int32.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            return hz is 60 or 30 or 20 ? hz : throw new ArgumentException("--served-snapshot-hz is 60, 30 or 20");
        }

        private static bool? ParseOnOff(string? text) => text switch
        {
            null => null,
            "on" => true,
            "off" => false,
            _ => throw new ArgumentException("--served-client-position is on or off"),
        };

        private static int? ParseCap(string? text)
        {
            if (text == null) return null;
            int cap = Int32.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            return cap is >= 0 and <= 60 ? cap : throw new ArgumentException("--served-catchup-cap is 0 (off) to 60 steps");
        }

        private static float? ParseLimit(string? text)
        {
            if (text == null) return null;
            float limit = Single.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            return limit > 0 && limit <= 50 ? limit : throw new ArgumentException("--served-position-limit is above 0, at most 50 units");
        }

        // the match host's netcode arguments for this config (only the ones set: an older match host knows none of them)
        public List<string> NetcodeArgs()
        {
            var list = new List<string>();
            if (SnapshotHz is int hz) list.AddRange(new[] { "--snapshot-hz", hz.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (ClientPosition is bool on) list.AddRange(new[] { "--client-position", on ? "on" : "off" });
            if (PositionLimit is float l) list.AddRange(new[] { "--position-limit", l.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (FruityPin is bool pin) list.AddRange(new[] { "--fruity-pin", pin ? "on" : "off" });
            if (FruityHold is bool hold) list.AddRange(new[] { "--fruity-hold", hold ? "on" : "off" });
            if (LatestInput is bool latest) list.AddRange(new[] { "--latest-input", latest ? "on" : "off" });
            if (CatchUpCap is int cap) list.AddRange(new[] { "--catchup-cap", cap.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (FruityP1 is bool p1) list.AddRange(new[] { "--fruity-p1", p1 ? "on" : "off" });
            return list;
        }
    }

    public sealed partial class Hub
    {
        public ServedConfig Served { get; set; } = new();
        // no new served games (before an update: the running ones play on); new games are player-hosted meanwhile. On while
        // the drain file next to the database is there (SecondHuntServer admin drain on), or set here
        public bool Draining { get => _draining || _restart != null || DrainFile.Length > 0 && File.Exists(DrainFile); set => _draining = value; }
        private bool _draining;
        public string DrainFile { get; set; } = "";
        // (the health line's tail: served games now / the cap, and draining)
        public string ServedHealth => _servedVersion == null ? "" : $" served {ServedCount}/{Served.MaxMatches}" + (Draining ? " draining" : "");
        // the game version the match host plays (its --version), null = served games off
        private string? _servedVersion;

        private sealed class MatchHostProcess
        {
            public MatchHostProcess(string gameId, Process process)
            {
                GameId = gameId;
                Process = process;
            }

            public string GameId { get; }
            public Process Process { get; }
            public volatile bool Stopping;
        }

        // at start: which game version the match host plays (it reads its game files to know); served games stay off if it
        // doesn't answer
        public void StartServed()
        {
            if (Served.Exe.Length == 0)
            {
                Console.WriteLine("served games: off (no --matchhost)");
                return;
            }
            try
            {
                var psi = new ProcessStartInfo(Served.Exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                Served.Prefix.ForEach(psi.ArgumentList.Add);
                psi.ArgumentList.Add("--version");
                AddData(psi);
                using Process p = Process.Start(psi)!;
                Task<string> output = p.StandardOutput.ReadToEndAsync();
                Task<string> errors = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(60_000))
                {
                    p.Kill();
                    throw new IOException("no answer in 60 s");
                }
                string version = output.Result.Trim();
                if (p.ExitCode != 0 || version.Length == 0 || version.Contains('\n'))
                {
                    throw new IOException($"exit {p.ExitCode}: {(output.Result + errors.Result).Trim()}");
                }
                _servedVersion = version;
                Console.WriteLine($"served games: on, game version {version}, up to {Served.MaxMatches} at once");
                ReadServedArenas(); // (Find Game: HubServedFind.cs)
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Console.WriteLine($"served games: off: the match host didn't start ({ex.Message})");
            }
        }

        public int ServedCount
        {
            get
            {
                lock (_gamesLock)
                {
                    return _games.Values.Count(g => g.MatchHost != null);
                }
            }
        }

        // (under _gamesLock) may a new game with this info be served here
        private bool CanServe(GameInfo info) => WhyNotServed(info) == null;

        // 9.3 S1: the match host takes custom maps (SHMAP_ tokens) from the lobby's owner (its --arenas says "SHMAP_*")
        public const string CustomMapsMark = MapBlockNames.TokenPrefix + "*";
        private bool ServesCustomMaps => _servedArenas?.Contains(CustomMapsMark) == true;
        // 0.13.0 (9.3 L1): and reads listed maps from --map-store ("SHMAP_*store"; an older one would refuse the option)
        public const string MapStoreMark = MapBlockNames.TokenPrefix + "*store";
        private bool ServesMapStore => _servedArenas?.Contains(MapStoreMark) == true;

        // (under _gamesLock) why a new game with this info can't be served here, for the log's "player-hosted (...)" lines
        // (0.11.2); null = it can
        private string? WhyNotServed(GameInfo info)
        {
            if (_servedVersion == null)
            {
                return "served games are off";
            }
            if (Draining)
            {
                return "the server is draining";
            }
            if (info.Version != _servedVersion)
            {
                return $"game version {info.Version}, the match host is {_servedVersion}";
            }
            if (MapBlockNames.IsToken(info.Arena))
            {
                // (0.12.0, docs/MAP_EDITOR.md 9.3 S1: a custom map's match host fetches the file from the lobby's owner;
                // only a match host that says it can, by "SHMAP_*" in its --arenas)
                if (!ServesCustomMaps)
                {
                    return "custom maps aren't served by this match host";
                }
            }
            else if (info.ExtraArena && _servedArenas?.Contains(info.Arena) != true)
            {
                return $"arena {info.Arena} isn't on the server";
            }
            if (info.Mods != GameInfo.NoMods)
            {
                return "mods on";
            }
            int served = _games.Values.Count(g => g.MatchHost != null);
            return served >= Served.MaxMatches ? $"full: {served}/{Served.MaxMatches} served" : null;
        }

        // An out-of-date app must update to play online (server 0.11.1, owner 2026-11-23: "i just want them to have to update
        // instead of use fallback"): a host_game, join_game or find_start whose game version (OnlineMatch.VersionKey,
        // "<romKey>/<sim>") has an older sim number than the match host's is refused, so old apps can't play each other
        // phone-hosted any more. The sim number is the app's own (ReplayFile.CurrentSimVersion, the same on every ROM), so
        // it's compared whatever the romKey: an EU ROM on an old app is just as old. A newer one (a dev build ahead of the
        // server) still plays phone-hosted, a version that doesn't parse isn't judged, and a hub without a match host
        // (_servedVersion null) checks nothing. Old apps show the text after "couldn't create the game." / "couldn't search."
        public const string OutdatedCode = "old_version";
        public const string OutdatedText = "your game is out of date: update Second Hunt to the newest version to play online.";

        // (under _gamesLock or not: _servedVersion is set once at start) what = the request, for the log (0.11.4: every
        // refusal is logged, "host_game from <code>: refused, out of date (...)", so they can be counted; owner 2026-11-28)
        private void CheckUpToDate(string? version, string me, string what)
        {
            if (IsOutdated(version))
            {
                Console.WriteLine($"{what} from {me}: refused, out of date ({version}; the match host is {_servedVersion})");
                throw new OnlineException(OutdatedCode, OutdatedText);
            }
        }

        public bool IsOutdated(string? version) => SimOf(_servedVersion) is int served && SimOf(version) is int mine && mine < served;

        // the sim number after the last '/' of a game version ("MPH USA/22" -> 22), null = none
        public static int? SimOf(string? version)
        {
            int slash = version?.LastIndexOf('/') ?? -1;
            return slash >= 0 && int.TryParse(version!.AsSpan(slash + 1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int sim) ? sim : null;
        }

        // (under _gamesLock) the match host for this game on relay slot 0 (null = it didn't start: the game isn't served)
        private MatchHostProcess? StartMatchHost(Game g, Relay.Member slot0, int ownerSlot, IEnumerable<string>? extra = null)
        {
            var psi = new ProcessStartInfo(Served.Exe)
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            };
            Served.Prefix.ForEach(psi.ArgumentList.Add);
            foreach (string a in new[]
            {
                "--control", "--relay-host", "127.0.0.1", "--relay-port", _relay.Port.ToString(), "--token", RelayWire.TokenText(slot0.Token),
                "--owner", ownerSlot.ToString(), "--seats", g.Info.MaxPlayers.ToString(), "--mode", g.Info.Mode, "--arena", g.Info.Arena,
                "--stats", "60",
            })
            {
                psi.ArgumentList.Add(a);
            }
            if (_replayDir.Length > 0)
            {
                psi.ArgumentList.Add("--mailbox");
                psi.ArgumentList.Add(DropDir);
            }
            if (ServesCustomMaps && BlockedMapsFile.Length > 0)
            {
                // (9.3 S1: the takedown list, which the match host checks a custom map's file against; an older match host
                // doesn't know the option, and never says it serves custom maps)
                psi.ArgumentList.Add("--blocked-maps");
                psi.ArgumentList.Add(Path.GetFullPath(BlockedMapsFile));
            }
            if (ServesMapStore && MapDir.Length > 0)
            {
                // (0.13.0, 9.3 L1: a map on our list comes from the server's own store, not the owner's device)
                psi.ArgumentList.Add("--map-store");
                psi.ArgumentList.Add(Path.GetFullPath(MapDir));
            }
            foreach (string a in (extra ?? []).Concat(Served.NetcodeArgs()).Concat(Served.Extra))
            {
                psi.ArgumentList.Add(a);
            }
            AddData(psi);
            try
            {
                Process p = Process.Start(psi)!;
                var mh = new MatchHostProcess(g.Id, p);
                p.StandardInput.AutoFlush = true;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += (_, e) =>
                {
                    if (e.Data != null)
                    {
                        FromMatchHost(mh, e.Data);
                    }
                };
                p.ErrorDataReceived += (_, e) =>
                {
                    if (e.Data != null)
                    {
                        Console.WriteLine($"[match {mh.GameId}] {e.Data}");
                    }
                };
                p.Exited += (_, _) => MatchHostExited(mh);
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                Console.WriteLine($"served game {g.Id}: match host pid {p.Id} ({_games.Values.Count(x => x.MatchHost != null) + 1}/{Served.MaxMatches})");
                return mh;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
                Console.WriteLine($"served game {g.Id}: the match host didn't start ({ex.Message}): player-hosted");
                return null;
            }
        }

        // selftest: a line from this game's match host as if it said it; the game's match host process (null = none)
        internal void MatchHostSays(string gameId, string line)
        {
            MatchHostProcess? mh;
            lock (_gamesLock)
            {
                mh = _games.TryGetValue(gameId, out Game? g) ? g.MatchHost : null;
            }
            if (mh != null)
            {
                FromMatchHost(mh, line);
            }
        }

        internal Process? MatchHostOf(string gameId)
        {
            lock (_gamesLock)
            {
                return _games.TryGetValue(gameId, out Game? g) ? g.MatchHost?.Process : null;
            }
        }

        private void AddData(ProcessStartInfo psi)
        {
            if (Served.Data.Length > 0)
            {
                psi.ArgumentList.Add("--data");
                psi.ArgumentList.Add(Served.Data);
            }
        }

        private void FromMatchHost(MatchHostProcess mh, string line)
        {
            if (!line.StartsWith('!'))
            {
                Console.WriteLine($"[match {mh.GameId}] {line}");
                return;
            }
            string[] parts = line[1..].Split(' ', 2);
            string arg = parts.Length > 1 ? parts[1] : "";
            if (parts[0] == "replay")
            {
                // (also after the game closed: the match host's last recordings go out as it leaves)
                ServedReplay(mh.GameId, arg);
                return;
            }
            lock (_gamesLock)
            {
                if (!_games.TryGetValue(mh.GameId, out Game? g) || g.MatchHost != mh)
                {
                    return;
                }
                switch (parts[0])
                {
                case "ready":
                    Console.WriteLine($"served game {g.Id}: match host ready ({arg})");
                    break;
                case "started":
                    SetStarted(g, true);
                    FindOwnerAfterStart(g); // (a Find Game match: HubServedFind.cs)
                    break;
                case "lobby":
                    SetStarted(g, false);
                    break;
                case "result":
                    ServedResult(g, arg);
                    break;
                case "bye":
                    Console.WriteLine($"served game {g.Id}: match host leaving ({arg})");
                    break;
                }
            }
        }

        private void MatchHostExited(MatchHostProcess mh)
        {
            lock (_gamesLock)
            {
                if (_games.TryGetValue(mh.GameId, out Game? g) && g.MatchHost == mh)
                {
                    Console.WriteLine($"served game {g.Id}: match host exited ({SafeExitCode(mh.Process)})");
                    CloseGame(g, "the server's match ended");
                }
            }
        }

        private static string SafeExitCode(Process p)
        {
            try
            {
                return $"code {p.ExitCode}";
            }
            catch (InvalidOperationException)
            {
                return "code ?";
            }
        }

        // (under _gamesLock: CloseGame) the game is closed: the match host leaves (killed if it hasn't in 5 s)
        private static void StopMatchHost(MatchHostProcess mh)
        {
            mh.Stopping = true;
            try
            {
                mh.Process.StandardInput.WriteLine("stop");
                mh.Process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }
            _ = Task.Delay(5000).ContinueWith(_ =>
            {
                try
                {
                    if (!mh.Process.HasExited)
                    {
                        mh.Process.Kill();
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            });
        }

        // (under _gamesLock) the lobby's owner is now this relay slot
        private static void TellOwner(MatchHostProcess mh, int slot)
        {
            try
            {
                mh.Process.StandardInput.WriteLine($"owner {slot}");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }
        }

        // (under _gamesLock) this relay slot's player is gone: the match host closes their seat (ControlMode.cs, "left <slot>")
        private static void TellLeft(MatchHostProcess mh, int slot)
        {
            try
            {
                mh.Process.StandardInput.WriteLine($"left {slot}");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }
        }

        // the owner changed PLAYERS (UpdateGame): the match host's people cap follows (an older match host ignores the line)
        private static void TellSeats(MatchHostProcess mh, int seats)
        {
            try
            {
                mh.Process.StandardInput.WriteLine($"seats {seats}");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
            }
        }

        // shutting down: every match host leaves (they would anyway: their stdin closes with this process)
        private void StopMatchHosts()
        {
            lock (_gamesLock)
            {
                foreach (Game g in _games.Values.Where(g => g.MatchHost != null))
                {
                    StopMatchHost(g.MatchHost!);
                }
            }
        }

        // (under _gamesLock) !result {"teams":false,"rows":[{"slot":1,"place":0,"team":-1},...]}: the match host's word on a
        // finished match (only human seats; places as RESULTS shows them, a team mode's = its team's best)
        private void ServedResult(Game g, string json)
        {
            ServedResultLine? line;
            try
            {
                line = JsonSerializer.Deserialize<ServedResultLine>(json, OnlineProtocol.Json);
            }
            catch (JsonException)
            {
                line = null;
            }
            if (line?.Rows == null || !_rounds.TryGetValue(g.Id, out Round? round) || round.Reported)
            {
                return;
            }
            var rows = new List<ResultRow>();
            foreach (ServedResultRow x in line.Rows)
            {
                if (g.Slots.TryGetValue(x.Slot, out string? code) && round.Members.Contains(code) && rows.All(r => r.Code != code))
                {
                    rows.Add(new ResultRow
                    {
                        Code = code, Place = Math.Clamp(x.Place, 0, MatchResultReq.MaxRows - 1), Team = line.Teams && x.Team is >= 0 and <= 3 ? x.Team : -1, // (teams 0-3: issue 18, 12-03)
                        Stats = x.Stats,
                    });
                }
            }
            round.Reported = true;
            int pairs = rows.Count >= 2 ? CountHeadToHead(rows, line.Teams) : 0;
            CountHubStats(rows, line.Teams, line.Mode, line.Arena, line.Seconds, round.At); // (the Gaming Hub, HubStats.cs)
            if (rows.Count >= 2)
            {
                CountMatchRank(rows, line.Teams, lan: false, line.Seconds, key: null); // (0.13.6: the hub's rank, HubRecords.cs)
            }
            Console.WriteLine($"served game {g.Id}: result for {rows.Count} players ({pairs} pairs)");
        }

        private sealed class ServedResultLine
        {
            public bool Teams { get; set; }
            public List<ServedResultRow>? Rows { get; set; }
            public string? Mode { get; set; }
            public string? Arena { get; set; }
            public int Seconds { get; set; }
        }

        private sealed class ServedResultRow
        {
            public int Slot { get; set; }
            public int Place { get; set; }
            public int Team { get; set; } = -1;
            public ResultStats? Stats { get; set; }
        }
    }
}
