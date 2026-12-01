using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Text.Json;
using Darkwing.Core;

public static class ReachedBodyAggregate
{
    static string ProjectRoot = Directory.GetCurrentDirectory();
    static string Session;
    static string ReferenceDir;
    static string LegacyReferenceDir;
    static string OutputRoot;
    static string RevisionOverride;
    static bool CReferencePpu;
    static long DiagnosticAnchorPoll = -1, DiagnosticAnchorCommit;
    static string Required(string path)
    {
        path = Path.GetFullPath(path, ProjectRoot);
        if (!File.Exists(path)) throw new FileNotFoundException("Missing preserved input; see Art/Tools/DarkwingResearch/README.xhtml (do not recreate a baseline silently)", path);
        return path;
    }
    static string SessionFile(string name) => Required(Path.Combine(Session, name));
    static string ReferenceFile(string name) => Required(Path.Combine(ReferenceDir, name));
    static string LegacyFile(string name) => Required(Path.Combine(LegacyReferenceDir, name));
    static string Output(string path)
    {
        path = Path.GetFullPath(path, ProjectRoot);
        if (!path.StartsWith(ProjectRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Output must be a new CSV in the assigned project");
        if (File.Exists(path)) throw new IOException("Output exists; use a new path instead of overwriting evidence: " + path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        return path;
    }
    static string[] Configure(string[] args)
    {
        var rest = new List<string>();
        var options = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) { rest.Add(args[i]); continue; }
            if (args[i] == "--c-reference-ppu") { CReferencePpu = true; continue; }
            if (args[i] is not ("--project-root" or "--session" or "--reference-dir" or "--legacy-reference-dir" or "--output-root" or "--revision" or "--clock-anchor"))
                throw new ArgumentException("Unknown option " + args[i]);
            if (i + 1 == args.Length || args[i + 1].StartsWith("--")) throw new ArgumentException("Missing value for " + args[i]);
            string key = args[i]; options.Add(key, args[++i]);
        }
        if (options.TryGetValue("--clock-anchor", out string anchor))
        {
            string[] pair = anchor.Split('=');
            if (pair.Length != 2 || !long.TryParse(pair[0], out DiagnosticAnchorPoll)
                || !long.TryParse(pair[1], out DiagnosticAnchorCommit) || DiagnosticAnchorPoll < 1)
                throw new ArgumentException("--clock-anchor needs <poll>=<measured FF19 cycle>");
        }
        RevisionOverride = options.GetValueOrDefault("--revision");
        ProjectRoot = Path.GetFullPath(options.GetValueOrDefault("--project-root", ProjectRoot));
        if (!File.Exists(Path.Combine(ProjectRoot, "AGENTS.md")) || !Directory.Exists(Path.Combine(ProjectRoot, "Art/Unity/CodeZero/Darkwing")))
            throw new ArgumentException("Use the assigned project root (cwd or --project-root)");
        Directory.SetCurrentDirectory(ProjectRoot);
        string mode = rest.Count == 0 ? "m1" : rest[0];
        Session = Path.GetFullPath(options.GetValueOrDefault("--session", "Art/Playthroughs/" + (mode == "m1" ? "20261022T164819Z" : "20261019T212535Z")), ProjectRoot);
        ReferenceDir = Path.GetFullPath(options.GetValueOrDefault("--reference-dir", "Art/Research/DarkwingDuck/reference/cost-harness/data"), ProjectRoot);
        LegacyReferenceDir = Path.GetFullPath(options.GetValueOrDefault("--legacy-reference-dir", Path.Combine(ReferenceDir, "legacy-m1")), ProjectRoot);
        OutputRoot = Path.GetFullPath(options.GetValueOrDefault("--output-root", "Art/Temp/cost-harness"), ProjectRoot);
        if (rest.Count > 0 && mode == "m1") rest.RemoveAt(0);
        else if (rest.Count > 0 && mode is not ("city" or "clock" or "census" or "slots" or "audiodiff" or "sectionaudio" or "dialogaudio" or "eightdir" or "wolfthrow" or "shooter" or "carrier46" or "world3actors" or "probe" or "state09" or "state09cases" or "cardrelease" or "ground00" or "airborne0b" or "ccea" or "dispatch" or "buffers" or "retime" or "bufdiff" or "bufcontrols" or "paletteprofile"))
            throw new ArgumentException("Modes: city, clock native|oracle, census, slots, audiodiff, sectionaudio, dialogaudio, eightdir, wolfthrow, shooter, carrier46, world3actors, probe, state09, state09cases, cardrelease, ground00, airborne0b, ccea, dispatch, buffers, retime, bufdiff, bufcontrols, paletteprofile, m1 (legacy inputs missing)");
        return rest.ToArray();
    }
    static byte[] Data(string name) => File.ReadAllBytes("Art/Unity/CodeZero/Darkwing/Data/" + name + ".bytes");
    static FieldInfo Metric(object target, string name) => target.GetType().GetField("<" + name + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

    static (DarkwingGame game, GameFlow flow) NewGame()
    {
        var data = DataLoader.Load(Data("chr_full"), Data("levelsets"), Data("screens"), Data("levels"), Data("anims"));
        var decoder = new RoomDecoder(Data("prg_bank0"), Data("prg_bank1"), Data("world_bank7"), Data("levelsets"));
        var game = new DarkwingGame(data)
        {
            Bank5 = Data("prg_bank5"), Bank7 = Data("world_bank7"), Bank3 = Data("audio_bank3"),
            Bank6 = Data("prg_bank6"), Bank2 = Data("prg_bank2"), Bank4 = Data("prg_bank4"),
            ObjectTypeTable = Data("object_types"), MapNametable = Data("map_nametable"), MapPalette = Data("map_palette"),
            MapChrBank0 = WorldState.MapSpriteChrBank, MapChrBank1 = WorldState.MapChrBank
        };
        game.Ppu.WriteRegister(0x2000, 0x90);
        game.Ppu.WriteRegister(0x2001, 0x1E);
        var flow = new GameFlow(game, decoder);
        if (CReferencePpu)
        {
            game.PhysicalFrames.OddFrameDotSkip = false;
            game.PhysicalFrames.CReferencePolling = true;
        }
        if (DiagnosticAnchorPoll >= 0)
            game.DiagnosticYieldCommit = poll => poll == DiagnosticAnchorPoll ? DiagnosticAnchorCommit : null;
        return (game, flow);
    }

    /// <summary>$CA8C→$CABB minus the bank-1 script: depends only on the player's cell and grid.</summary>
    static int EnvironmentTail(DarkwingGame game, out string reason)
        => ActorTailTiming.MeasureEnvironmentTail(game.Player.CellGridByte, game.TileMap.World.GridAddress, game.Player.CellIndex, 0, out reason);

    public static void Main(string[] args)
    {
        try { Run(args); }
        catch (Exception error)
        {
            Console.Error.WriteLine("ERROR: " + error);
            Environment.ExitCode = 2;
        }
    }

    // Produce a new physical recording. Its consumers use only input.bin from cold boot.
    static void Retime(string[] args)
    {
        bool traceCycles = args.Length == 6 && args[5] == "clock-cycles";
        bool traceClock = args.Length == 6 && (args[5] == "clock" || traceCycles);
        if ((args.Length != 5 && !traceClock) || !int.TryParse(args[1], out int first) ||
            !int.TryParse(args[2], out int length) || first < 1 || first > length)
            throw new ArgumentException("retime FIRST_PHYSICAL TOTAL_PHYSICAL FCEUX_LAG.csv OUT.csv [clock|clock-cycles] --session ORIGINAL");
        if (DiagnosticAnchorPoll >= 0) throw new ArgumentException("Controller recordings require cold boot without an anchor");
        byte[] buttons = File.ReadAllBytes(SessionFile("input.bin"));
        string[] rows = File.ReadAllLines(Required(args[3]));
        if (first > buttons.Length || rows.Length != buttons.Length + 1 || rows[0] != "frame,lagged,lagcount")
            throw new InvalidDataException("The FCEUX lag table must cover the complete source recording");
        var lagged = new bool[buttons.Length];
        for (int i = 0; i < lagged.Length; i++)
        {
            string[] cells = rows[i + 1].Split(',');
            if (cells.Length != 3 || !int.TryParse(cells[0], out int frame) || frame != i + 1 ||
                (cells[1] != "1" && cells[1] != "0"))
                throw new InvalidDataException("Invalid FCEUX lag record for frame " + (i + 1));
            lagged[i] = cells[1] == "1";
        }
        string output = Output(args[4]);
        string directory = Path.ChangeExtension(output, null);
        if (Directory.Exists(directory)) throw new IOException("Output session exists: " + directory);
        Directory.CreateDirectory(directory);
        var (game, flow) = NewGame();
        using var pad = File.Open(Path.Combine(directory, "input.bin"), FileMode.CreateNew, FileAccess.Write);
        using var states = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write));
        states.WriteLine("physical,source,buttons,read,world,cleared,mask,x,y" +
            (traceClock ? ",nmiBefore,clockAfter,clockReason,bodyPrefixReason" : "") +
            (traceCycles ? ",playerCycles,prefixCycles,tailCycles,deadlineMin,deadlineMax,commitMin,commitMax,phaseCount,cardBodyCycles,pubEven,pubOdd,audioCycles" : ""));
        int source = 0;
        for (int physical = 1; physical <= length; physical++)
        {
            if (physical >= first)
                while (source < buttons.Length && lagged[source]) source++;
            byte button = source < buttons.Length ? buttons[source] : (byte)0;
            long before = game.InputPollCount;
            var world = flow.World;
            string pre = $"{world.CurrentWorld},{world.CompletedCount},{world.CompletedMask},{game.Player.X},{game.Player.Y}";
            byte nmiBefore = game.NmiCounter;
            pad.WriteByte(button);
            game.AdvanceFrame(NesButtons.FromByte(button));
            bool read = game.InputPollCount != before;
            states.Write($"{physical},{(source < buttons.Length ? source + 1 : 0)},{button},{(read ? 1 : 0)},{pre}");
            if (traceClock)
            {
                string reason = game.Clock.Stage == MissionClock.Phase.Unsupported ? game.Clock.Unsupported : "";
                reason = (reason ?? "").Replace("\"", "\"\"");
                string prefix = game.LastClockBodyPrefixUnsupported ?? "";
                if (prefix == "CAFC player") prefix += ": " + game.Player.PlayerDispatchTimingUnsupported;
                prefix = prefix.Replace("\"", "\"\"");
                states.Write($",{nmiBefore},{game.Clock.Stage},\"{reason}\",\"{prefix}\"");
                if (traceCycles)
                {
                    var clock = game.Clock;
                    states.Write($",{game.Player.LastPlayerDispatchCycles},{game.LastClockBodyPrefixCycles},{game.MissionTail?.Cycles ?? -1}");
                    states.Write($",{clock.MinDeadline},{clock.MaxDeadline},{clock.FirstCommit},{clock.LastCommit},{clock.Candidates}");
                    states.Write($",{game.LastClockCardBodyCycles},{game.LastClockPublicationEven},{game.LastClockPublicationOdd},{(game.NmiAudioTimingSupported ? game.LastNmiAudioServiceCycles : -1)}");
                }
            }
            states.WriteLine();
            if (source < buttons.Length && (physical < first || read)) source++;
        }
    }

    static void Run(string[] args)
    {
        args = Configure(args);
        if (args.Length > 0 && args[0] == "city") { City(args); return; }
        if (args.Length > 0 && args[0] == "clock") { ClockRun(args); return; }
        if (args.Length > 0 && args[0] == "state09") { State09(args); return; }
        if (args.Length > 0 && args[0] == "state09cases") { State09Cases(args); return; }
        if (args.Length > 0 && args[0] == "cardrelease") { CardRelease(args); return; }
        if (args.Length > 0 && args[0] == "ground00") { Ground00(args); return; }
        if (args.Length > 0 && args[0] == "airborne0b") { Airborne0B(args); return; }
        if (args.Length > 0 && args[0] == "ccea") { Ccea(args); return; }
        if (args.Length > 0 && args[0] == "dispatch") { Dispatch(args); return; }
        if (args.Length > 0 && args[0] == "buffers") { Buffers(args); return; }
        if (args.Length > 0 && args[0] == "retime") { Retime(args); return; }
        if (args.Length > 0 && args[0] == "bufdiff") { BufferDiff(args); return; }
        if (args.Length > 0 && args[0] == "bufcontrols") { BufferControls(args); return; }
        if (args.Length > 0 && args[0] == "paletteprofile") { PaletteProfile(args); return; }
        if (args.Length > 0 && args[0] == "census") { Census(args); return; }
        if (args.Length > 0 && args[0] == "slots") { Slots(args); return; }
        if (args.Length > 0 && args[0] == "audiodiff") { AudioDiff(args); return; }
        if (args.Length > 0 && args[0] == "sectionaudio") { SectionAudioContract(); return; }
        if (args.Length > 0 && args[0] == "dialogaudio") { DialogAudioContract(); return; }
        if (args.Length > 0 && args[0] == "eightdir") { EightDirContract(); return; }
        if (args.Length > 0 && args[0] == "wolfthrow") { WolfThrowContract(); return; }
        if (args.Length > 0 && args[0] == "shooter") { ShooterContract(); return; }
        if (args.Length > 0 && args[0] == "carrier46") { Carrier46Contract(); return; }
        if (args.Length > 0 && args[0] == "world3actors") { World3ActorsContract(); return; }
        if (args.Length > 0 && args[0] == "probe") { ProbeAt(args); return; }
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 38886 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "137190299728c9ea6285ebf057fa25b1efaf916b9aeb2ad6d21fa46efb7f6275")
            throw new Exception("Unexpected native input");
        var sourceTimes = new Dictionary<int, Dictionary<string, long>>();
        foreach (string line in File.ReadLines(LegacyFile("full_phases.csv")).Skip(1))
        {
            var row = line.Split(',');
            int poll = int.Parse(row[0]);
            if (poll < 16502 || poll > 17234) continue;
            string pc = row[2];
            if (pc is not ("FECF" or "CAE2" or "CADF" or "FF19")) continue;
            if (!sourceTimes.ContainsKey(poll)) sourceTimes[poll] = new();
            if (!sourceTimes[poll].TryAdd(pc, long.Parse(row[1]))) throw new Exception("Duplicate source point " + poll + " " + pc);
        }
        var actorTimes = new Dictionary<int, Dictionary<string, long>>();
        foreach (string line in File.ReadLines(LegacyFile("actor_prefix.csv")).Skip(1))
        {
            var row = line.Split(',');
            int poll = int.Parse(row[0]);
            if (!actorTimes.ContainsKey(poll)) actorTimes[poll] = new();
            if (!actorTimes[poll].TryAdd(row[2], long.Parse(row[1]))) throw new Exception("Duplicate actor boundary");
        }
        var bank5 = File.ReadLines(LegacyFile("full_bank5.csv")).Skip(1).Select(line => line.Split(','))
            .Where(row => long.Parse(row[1]) >= actorTimes[16502]["CABB"] && long.Parse(row[1]) <= actorTimes[17233]["CABB"])
            .ToDictionary(row => long.Parse(row[1]), row => int.Parse(row[2]));
        if (actorTimes.Count != 732 || bank5.Count != 732) throw new Exception("Source completeness");
        using var sourceRam = File.OpenRead(LegacyFile("buffers.bin"));
        using var rows = new StreamWriter(Output(Path.Combine(OutputRoot, "reached_body_aggregate.csv")));
        rows.WriteLine("poll,inputHead,bodyToOam,bank1Tail,walk,rngToYield,bodyToCommit,sourceBodyToOam,sourceWalk,sourceBodyToCommit");
        int exactPrefix = 0, exactWalk = 0, exactCommit = 0;
        for (int poll = 1; poll <= 17233; poll++)
        {
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (poll < 16502) continue;
            if (game.Player.PendingEvent != 0 || (sbyte)game.Player.PendingMissionFlag < 0 || game.Player.IntroCardPhase)
                throw new Exception("Nonordinary native path");
            int tail = EnvironmentTail(game, out string tailReason);
            if (tail < 0 || game.Enemies.LastBank1ScriptCycles < 0) throw new Exception("Unpriced native environment " + poll + " " + tailReason);
            int measuredTail = game.Enemies.LastBank1ScriptCycles + tail;
            if (!game.TryMeasurePaletteServiceCycles(0,0,out int palette,out string reason)) throw new Exception(reason);
            sourceRam.Position = (poll - 1L) * 4384;
            var ram = new byte[2048]; sourceRam.ReadExactly(ram);
            if (ram[0x30] != 0 || ram[0xF5] != 0 || ram[0xF6] != 0) throw new Exception("Unproven source wrapper/context scope");
            int bodyPrefix = game.LastMissionHeadCycles + 6 + game.Player.LastPlayerDispatchCycles
                + 3 + 3 + 3 + 3 + game.Player.LastScrollServiceCycles
                + 6 + game.Objects.LastPlacementSpawnCycles + 3 + 3 + 3 + 2
                + game.LastZoneServiceCycles + palette
                + 6 + game.Enemies.LastBank6ScriptCycles + 2 + 6 + 55 + measuredTail;
            int expectedPrefix = checked((int)(actorTimes[poll]["CABB"] - sourceTimes[poll]["CAE2"]));
            if (bodyPrefix != expectedPrefix) throw new Exception("Prefix " + poll + " " + bodyPrefix + "/" + expectedPrefix);
            exactPrefix++;
            int walk = 6 + game.Oam.WalkCycles;
            int expectedWalk = bank5[actorTimes[poll]["CABB"]];
            if (walk != expectedWalk) throw new Exception("Walk " + poll + " " + walk + "/" + expectedWalk);
            exactWalk++;
            int rngToYield = RngToYield();
            int bodyToCommit = bodyPrefix + walk + 8 + rngToYield + 55;
            long commit = sourceTimes[poll].GetValueOrDefault("FF19", -1);
            if (commit < 0) commit = sourceTimes[poll + 1]["FF19"] - 3002;
            int expectedCommit = checked((int)(commit - sourceTimes[poll]["CAE2"]));
            if (bodyToCommit != expectedCommit) throw new Exception("Commit " + poll + " " + bodyToCommit + "/" + expectedCommit);
            exactCommit++;
            rows.WriteLine($"{poll},{game.LastMissionResumePrefixCycles},{bodyPrefix},{measuredTail},{walk},{rngToYield},{bodyToCommit},{expectedPrefix},{expectedWalk},{expectedCommit}");
        }
        Console.WriteLine($"PASS actual native costs prefix={exactPrefix}/732 bank5={exactWalk}/732 bodyCommit={exactCommit}/732. Fixture assumptions: source30/F5/F6 zero guarded; no production phase seed or interrupt integration. Last source NMI3002 is subtracted for validation only.");
    }

    /// <summary>$CAD8→$CADF from the native E4/E5 after the walk (the RNG has already rotated once).</summary>
    static int RngToYield()
    {
        byte beforeE4 = (byte)((EnemyBehaviors.RngE4 << 1) | (EnemyBehaviors.RngE5 >> 7));
        byte beforeE5 = (byte)((EnemyBehaviors.RngE5 << 1) | (EnemyBehaviors.RngE6 >> 7));
        return 6 + 2 + 2 + 4 + 2 + 3 + 4 + 2 + 3 + 2
            + (((beforeE4 ^ beforeE5) & 2) == 0 ? 3 : 2 + 2)
            + 4 * (6 + 2 + 2) + 3 * 3 + 2 + 6 + 2 + 3;
    }

    /// <summary>City coverage (research only): every native per-frame price next to the original
    /// interval of the same poll. No source value is fed to the game.</summary>
    static void City(string[] args)
    {
        int first = args.Length > 1 ? int.Parse(args[1]) : 1924;
        // first==0: record every poll from power-on (thresholds only matter there)
        int last = args.Length > 2 ? int.Parse(args[2]) : 6400;
        string output = Output(args.Length > 3 ? args[3] : Path.Combine(OutputRoot, "city_cost_coverage.csv"));
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var head = Metric(game, "LastMissionHeadCycles");
        var audioAddresses = new[] { 0xC0, 0xC7, 0xC8, 0xC9, 0xCA, 0xCB, 0xCC, 0xCD, 0xCE, 0xCF, 0xD0, 0xD1, 0xD2, 0xD3, 0xD4, 0xD5, 0xD6, 0xD7, 0xD8 };
        var audioType = game.Audio.GetType();
        var audioFields = audioAddresses.Select(a => audioType.GetField("_" + a.ToString("x2"), BindingFlags.Instance | BindingFlags.NonPublic)).ToArray();
        var page7 = (byte[])audioType.GetField("_p7", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game.Audio);
        using var original = File.OpenRead(SessionFile("replay1/buffers.bin"));
        var ram = new byte[2048];
        using var rows = new StreamWriter(output);
        rows.WriteLine("poll,T,skip,resetEdge,resetStage,audioState,stage,head,hook,player,playerWhy,scroll,scrollWhy,spawn,spawnWhy,zone,zoneWhy,palette,paletteWhy,bank6,bank6Why,bank1,bank1Why,tail,tailWhy,walk,bank4,rng,pub0,pub1,pubWhy,timers,audio,blank,cell,world,audioLine,part0,part1");
        for (int poll = 1; poll <= last; poll++)
        {
            head.SetValue(game, int.MinValue);
            string audioState = "";
            if (poll >= first)
            {
                original.Position = (poll - 1L) * 4384; original.ReadExactly(ram);
                for (int index = 0; index < audioAddresses.Length && audioState == ""; index++)
                    if ((byte)audioFields[index].GetValue(game.Audio) != ram[audioAddresses[index]]) audioState = audioAddresses[index].ToString("X2");
                for (int index = 0; index < 128 && audioState == ""; index++)
                    if (page7[index] != ram[0x700 + index]) audioState = (0x700 + index).ToString("X3");
                if (audioState == "") audioState = "=";
            }
            long threshold = game.PhysicalFrames?.EdgeMaster ?? -1;
            string resetEdge = flow.ResetClock == null ? "" : flow.ResetClock.PhysicalEdgeMaster + "," + flow.ResetClock.Stage;
            if (resetEdge == "") resetEdge = ",";
            int pub0 = -1, pub1 = -1; string pubWhy = null;
            if (poll >= first)
            {
                if (!game.TryMeasureNativeNmiPublication(0, 0, 0, 0, out pub0, out pubWhy)) pub0 = -1;
                if (!game.TryMeasureNativeNmiPublication(1, 0, 0, 0, out pub1, out _)) pub1 = -1;
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (poll < first) continue;
            bool ran = game.LastMissionHeadCycles != int.MinValue;
            string P(string s) => s == null ? "" : s.Replace(',', ';');
            if (!ran) { rows.WriteLine($"{poll},{threshold},{(game.PhysicalFrames?.LastSkipped == true ? 1 : 0)},{resetEdge},{audioState},{flow.Stage},,,,,,,,,,,,,,,,,,,,,,{pub0},{pub1},{P(pubWhy)},,{game.LastNmiAudioServiceCycles},{game.BlankDepth},,"); continue; }
            int palette = game.TryMeasurePaletteServiceCycles(0, 0, out int pal, out string palWhy) ? pal : -1;
            int tail = game.TileMap != null ? EnvironmentTail(game, out string tailWhy) : -1;
            tailWhy = null;
            if (tail < 0 && game.TileMap != null) EnvironmentTail(game, out tailWhy);
            int timers = NmiTiming.ProcessTimerCycles(new byte[] { FrameScheduler.Waiting, 0, 0, 0 }, new byte[] { 1, 0, 0, 0 });
            byte cell = game.TileMap != null ? game.TileMap.GridByte(game.Player.CellIndex) : (byte)0;
            rows.WriteLine(string.Join(",", poll, threshold, game.PhysicalFrames?.LastSkipped == true ? 1 : 0, resetEdge, audioState, flow.Stage, game.LastMissionHeadCycles, game.LastInputHookCycles,
                game.Player.LastPlayerDispatchCycles, P(game.Player.PlayerDispatchTimingUnsupported),
                game.Player.LastScrollServiceCycles, P(game.Player.ScrollTimingUnsupported),
                game.Objects.LastPlacementSpawnCycles, P(game.Objects.PlacementSpawnTimingUnsupportedReason),
                game.LastZoneServiceCycles, P(game.ZoneTimingUnsupported), palette, P(palWhy),
                game.Enemies.LastBank6ScriptCycles, P(game.Enemies.Bank6TimingUnsupported),
                game.Enemies.LastBank1ScriptCycles, P(game.Enemies.Bank1TimingUnsupported), tail, P(tailWhy),
                6 + game.Oam.WalkCycles, game.Oam.UseBank4Tables ? 1 : 0, RngToYield(), pub0, pub1, P(pubWhy), timers,
                game.LastNmiAudioServiceCycles, game.BlankDepth, cell.ToString("X2"), game.TileMap?.World.Id, game.Audio.TimingUnsupportedLine,
                game.Player.TimingParts[0], game.Player.TimingParts[1]));
        }
        Console.WriteLine("city coverage written " + output);
    }


    static readonly FieldInfo BandTable = typeof(LevelTileMap).GetField("_bandTable", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Copy of Art/AgentScripts/StandRoute.cs record mapping (RAM fields + NT2048 + OAM + PAL),
    /// so the existing stand.py comparator reads a dotnet Core run.</summary>
    static void WriteStandRecord(DarkwingGame game, GameFlow flow, byte[] ram, BinaryWriter buffers)
    {
        var p = game.Player;
        ram[0x50]=p.State;ram[0x51]=p.StateTimer;ram[0x95]=game.FrameParity;
        ram[0x9A]=(byte)(game.MissionPublicationBlocked ? 1 : 0);
        ram[0x14]=game.PressedP1;ram[0x16]=game.HeldP1;
        ram[0x52]=p.DirBits;ram[0x56]=p.AirSubState;ram[0x7C]=p.InvulnFrames;
        ram[0x53]=p.WeaponActive;ram[0x54]=p.WeaponSelected;ram[0x5F]=p.GasActive;
        ram[0x60]=p.GasEnergyHi;ram[0x61]=p.GasEnergyLo;ram[0x63]=p.SteelbeakReleased;ram[0x98]=p.GasToggle;
        ram[0x9B]=p.DeathSoundGate;
        ram[0x3B]=p.IntroHoldFlag;ram[0xED]=BossBehaviors.InvulnTimer;ram[0xEE]=BossBehaviors.DamageAccum;
        ram[0xEF]=(byte)BossBehaviors.ProjectileSlot;
        ram[0x31]=flow.World.CurrentWorld;ram[0x38]=flow.World.CompletedCount;ram[0x69]=flow.World.CompletedMask;
        ram[0x6B]=p.ScoreLifeState;ram[0xFC]=(byte)p.ScrollX;ram[0xFD]=(byte)(p.ScrollX>>8);
        ram[0xFA]=p.ScrollY;ram[0xFB]=p.ScrollYRow;
        ram[0xE4]=EnemyBehaviors.RngE4;ram[0xE5]=EnemyBehaviors.RngE5;
        ram[0xE6]=EnemyBehaviors.RngE6;ram[0xE7]=EnemyBehaviors.RngE7;
        ram[0x25]=p.StageCursor;ram[0x22]=p.CellIndex;ram[0x23]=p.CellIndexNext;
        if (game.TileMap != null) Array.Copy((byte[])BandTable.GetValue(game.TileMap), 0, ram, 0x140, 16);
        ram[0x1F]=p.ColsToStream;ram[0x28]=p.LastRedrawScroll;ram[0x20]=p.PrevScrollMode;
        ram[0x2B]=p.ScrollState;ram[0x2F]=p.ScrollMode;
        ram[0x6D]=p.CheckpointId;ram[0x5B]=p.PendingEvent;
        ram[0x66]=p.PendingMissionFlag;ram[0x9C]=p.BonusReturnSection;
        ram[0x70]=game.Objects.CursorFwd;ram[0x71]=game.Objects.CursorRev;
        p.BonusHudParts.CopyTo(ram, 0x5E8);
        for(int i=0;i<16;i++)
        {
            var s=game.Objects.Slots[i];
            bool player = i == 0;
            int x = player ? p.X : s.X, y = player ? p.Y : s.Y;
            ram[0x400 + i] = player ? game.Player.Flags : s.Flags;
            ram[0x4F0 + i] = (byte)x; ram[0x500 + i] = (byte)(x >> 8);
            ram[0x510 + i] = (byte)y; ram[0x520 + i] = (byte)(y >> 8);
            ram[0x410+i]=s.AnimFrame;ram[0x420+i]=s.AnimNumber;ram[0x430+i]=s.AnimTimer;
            ram[0x440+i]=s.ScreenY;ram[0x450+i]=s.ScreenX;
            ram[0x460+i]=i==0?p.YFrac:s.YFrac;ram[0x470+i]=i==0?p.XFrac:s.XFrac;
            ram[0x480+i]=s.T480;ram[0x490+i]=s.T490;ram[0x4A0+i]=s.T4A0;
            ram[0x4B0+i]=s.T4B0;ram[0x4C0+i]=s.HitFlash;
            ram[0x4D0+i]=(byte)((s.Active?0x80:0)|(s.StateLow&0x7F));ram[0x4E0+i]=s.Behavior;
            ram[0x530+i]=i==0?p.XVelFrac:s.XVelFrac;ram[0x540+i]=i==0?p.XVelInt:s.XVelInt;
            ram[0x550+i]=i==0?p.YVelFrac:s.YVelFrac;ram[0x560+i]=unchecked((byte)(i==0?p.YVelInt:s.YVelInt));
            ram[0x570+i]=s.BehaviorParam;ram[0x580+i]=s.Direction;ram[0x590+i]=s.PlacementIndex;ram[0x5A0+i]=s.Health;
        }
        Array.Copy(game.Hud.Param,0,ram,0x5B0,game.Hud.Param.Length);
        for(int i=0;i<5;i++)ram[0x5C4+i*2]=p.ScoreDigits[i];
        ram[0x5E4]=p.EnergyColLeft;ram[0x5E6]=p.EnergyColRight;
        buffers.Write(ram);buffers.Write(game.Ppu.NametableRam,0,2048);
        buffers.Write(game.Ppu.Oam);buffers.Write(game.Ppu.PaletteRam);
    }

    static Dictionary<int, Dictionary<string, List<long>>> SourcePoints(string path)
    {
        var points = new Dictionary<int, Dictionary<string, List<long>>>();
        foreach (string line in File.ReadLines(path).Skip(1))
        {
            var row = line.Split(',');
            int poll = int.Parse(row[0]);
            if (!points.TryGetValue(poll, out var map)) points[poll] = map = new();
            if (!map.TryGetValue(row[2], out var list)) map[row[2]] = list = new();
            list.Add(long.Parse(row[1]));
        }
        return points;
    }

    /// <summary>City replay from reset with the mission clock (research). Mode "native" leaves the
    /// game untouched; mode "oracle" replaces unsupported or differing prices with the original's
    /// (fixture only, to exercise the deadline/continuation mechanism past missing prices).</summary>
    static void ClockRun(string[] args)
    {
        string mode = args.Length > 1 ? args[1] : "native";
        if (mode is not ("native" or "oracle")) throw new ArgumentException("clock mode must be native or oracle");
        int last = args.Length > 2 ? int.Parse(args[2]) : 6420;
        string output = Output(args.Length > 3 ? args[3] : Path.Combine(OutputRoot, "city_clock_" + mode + ".csv"));
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var source = SourcePoints(ReferenceFile("phases/city_phases.csv"));
        var commits = new Dictionary<int, List<long>>();
        foreach (string line in File.ReadLines(ReferenceFile("phases/city_idle_phase.csv")).Skip(1))
        {
            var row = line.Split(',');
            if (row[2] != "commit") continue;
            int poll = int.Parse(row[0]);
            if (!commits.TryGetValue(poll, out var list)) commits[poll] = list = new();
            list.Add(long.Parse(row[1]));
        }
        long Point(int poll, string pc) => source.TryGetValue(poll, out var map) && map.TryGetValue(pc, out var list) ? list[0] : -1;
        int overrides = 0, prefixOverrides = 0, audioOverrides = 0, pubOverrides = 0;
        if (mode == "oracle")
        {
            game.DiagnosticBodyPrefix = (poll, native) =>
            {
                long fecf = Point((int)poll, "FECF"), cabb = Point((int)poll, "CABB");
                if (fecf < 0 || cabb < 0) return native;
                int value = (int)(cabb - fecf);
                if (value != native) { prefixOverrides++; overrides++; }
                return value;
            };
            game.DiagnosticNmiAudio = (poll, native) =>
            {
                long dc = Point((int)poll, "C0DC"), rti = Point((int)poll, "C114");
                if (dc < 0 || rti < 0) return native;
                int value = (int)(rti + 6 - dc);
                if (value != native) { audioOverrides++; overrides++; }
                return value;
            };
            game.DiagnosticPublication = (poll, parity, native) =>
            {
                long c000 = Point((int)poll, "C000"), a1 = Point((int)poll, "C0A1");
                if (c000 < 0 || a1 < 0) return native;
                if ((c000 & 1) != parity) return native;
                int value = (int)(a1 - c000);
                if (value != native) { pubOverrides++; overrides++; }
                return value;
            };
        }
        using var original = File.OpenRead(SessionFile("replay1/buffers.bin"));
        var ram = new byte[2048];
        string bufferDir = Path.ChangeExtension(output, null);
        if (Directory.Exists(bufferDir)) throw new IOException("Buffer directory exists; use a new output path: " + bufferDir);
        Directory.CreateDirectory(bufferDir);
        using var buffers = new BinaryWriter(File.Create(Path.Combine(bufferDir, "buffers.bin")));
        var standRam = new byte[2048];
        using var rows = new StreamWriter(output);
        rows.WriteLine("poll,stage,candidates,firstCommit,lastCommit,sourceCommit,inSet,anchors,timed,running,unsupportedPoll,unsupported,e4,sourceE4,prefixNative,prefixWhy");
        string lastReason = null;
        for (int poll = 1; poll <= last; poll++)
        {
            original.Position = (poll - 1L) * 4384; original.ReadExactly(ram);
            byte e4 = EnemyBehaviors.RngE4;
            WriteStandRecord(game, flow, standRam, buffers);
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            var clock = game.Clock;
            long src = -1;
            if (commits.TryGetValue(poll, out var list)) src = list[list.Count - 1];
            string inSet = "";
            if (clock.Stage == MissionClock.Phase.Waiting && src >= 0)
                inSet = (src >= clock.FirstCommit && src <= clock.LastCommit) ? (clock.Candidates == 1 ? (clock.FirstCommit == src ? "exact" : "MISS") : "range") : "MISS";
            if (poll >= 1900 || clock.Unsupported != lastReason)
                rows.WriteLine(string.Join(",", poll, clock.Stage, clock.Candidates, clock.FirstCommit, clock.LastCommit, src, inSet,
                    clock.Anchors, clock.TimedPasses, clock.RunningPasses, clock.UnsupportedPoll, (clock.Unsupported ?? "").Replace(',', ';'),
                    e4.ToString("X2"), ram[0xE4].ToString("X2"), game.LastClockBodyPrefixCycles, (game.LastClockBodyPrefixUnsupported ?? "").Replace(',', ';')));
            lastReason = clock.Unsupported;
            if (clock.Stage == MissionClock.Phase.Unsupported && mode == "oracle") clock.ClearRefusal();
        }
        Console.WriteLine($"clock {mode} written {output}; overrides prefix={prefixOverrides} audio={audioOverrides} publication={pubOverrides}");
    }

    /// <summary>Bound through reflection so this single exporter file compiles on both the baseline
    /// revision (no state-09 measure yet) and the after revision. A missing measure is an error, never
    /// a silent pass.</summary>
    static readonly MethodInfo Measure09Method = typeof(PlayerCore).GetMethod("TryMeasureWorldEntryFall09Cycles");

    static bool Measure09(PlayerCore player, bool? queueAccepts, out int cycles, out string unsupported)
    {
        if (Measure09Method == null) throw new InvalidOperationException("TryMeasureWorldEntryFall09Cycles is absent from this revision");
        var argv = new object[] { queueAccepts, 0, null };
        bool accepted = (bool)Measure09Method.Invoke(player, argv);
        cycles = (int)argv[1]; unsupported = (string)argv[2];
        return accepted;
    }

    /// <summary>The one comparator both gates use: agreement only on a real, non-negative price.
    /// Its own negative control lives in state09 (perturbed input) and state09cases (paired
    /// fixture mutation), so a shifted expectation cannot pass it by construction.</summary>
    public static string Verdict(int actual, int expected) => actual == expected && actual >= 0 ? "exact" : "MISMATCH";

    /// <summary>ZERO-43 focused gate for $D517 (city route, polls 1941..1977). Positive: the native
    /// price equals the original CA59−CA40−18, and the same pre-frame call reproduces the price the
    /// frame itself charged (the measure is read-only). Negative: state, slot activity, landing nibble
    /// and hook bit are perturbed and restored before the frame runs, so every condition outside the
    /// slice must refuse; and the $D523 plain branch is flipped to feed the comparator an input it
    /// must reject. A shifted expectation must not pass, otherwise the gate is vacuous.</summary>
    static void State09(string[] args)
    {
        string output = Output(args.Length > 1 ? args[1] : Path.Combine(OutputRoot, "state09_gate.csv"));
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var source = SourcePoints(ReferenceFile("phases/city_phases.csv"));
        var player = game.Player;
        using var rows = new StreamWriter(output);
        rows.WriteLine("poll,state,fallByte,native,oracle,verdict,perturbedInputControl,reproducible,negative,refused");
        int exact = 0, reproduced = 0, refused = 0, shiftedMiss = 0, priced = 0, queueRefusals = 0;
        for (int poll = 1; poll <= 1977; poll++)
        {
            bool gate = poll >= 1941;
            byte savedState = player.State, savedFlags = player.Flags, savedLow = player.Objects.Slots[0].StateLow;
            bool savedActive = player.Objects.Slots[0].Active;
            var slot = player.Objects.Slots[0];
            long oracle = gate ? source[poll]["CA59"][0] - source[poll]["CA40"][0] - 18 : -1;
            int preFrame = -1, perturbed = -1;
            string control = "NOT RUN";
            var negatives = new List<string>();
            if (gate)
            {
                preFrame = Measure09(player, true, out int measured, out _) ? measured : -1;
                void Control(string name, Action perturb)
                {
                    perturb();
                    bool accepted = Measure09(player, true, out _, out string why);
                    player.State = savedState; player.Flags = savedFlags; slot.StateLow = savedLow; slot.Active = savedActive;
                    negatives.Add(name + "=" + (accepted ? "ACCEPTED" : Safe(why)));
                    if (!accepted && why != null) refused++;
                }
                Control("state0B", () => player.State = 0x0B);
                Control("inactive", () => slot.Active = false);
                Control("landed", () => slot.StateLow = (byte)(savedLow | 0x01));
                Control("hookbit", () => player.Flags = (byte)(savedFlags | 0x20));
                if (Measure09(player, null, out _, out string noQueue)) negatives.Add("noQueueOwner=ACCEPTED");
                else { negatives.Add("noQueueOwner=" + Safe(noQueue)); queueRefusals++; }
                // Zero-47: a real negative control of the same comparator, replacing the old
                // "oracle + 1 != native". On this very pre-frame state one input byte is made
                // deliberately wrong in a branch-relevant way ($D523 plain <-> $D525 probe), the
                // measure runs again and Verdict must reject it against the untouched price.
                // Relevance is required too: a perturbation that leaves the price alone proves
                // nothing, so such a row is reported instead of passing.
                byte velBefore = unchecked((byte)player.YVelInt);
                player.YVelInt = unchecked((sbyte)(velBefore >= 0xFA ? 0x05 : 0xFA));
                if (Measure09(player, true, out int measuredPerturbed, out _)) perturbed = measuredPerturbed;
                player.YVelInt = unchecked((sbyte)velBefore);
                control = Verdict(perturbed, preFrame);
                if (control == "MISMATCH" && perturbed != preFrame) shiftedMiss++;
                negatives.Add("velBefore=" + velBefore.ToString("X2") + " perturbedVel=" +
                    (velBefore >= 0xFA ? "05" : "FA") + " perturbed=" + perturbed);
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (!gate) continue;
            int native = player.LastPlayerDispatchCycles;
            string verdict = Verdict(native, (int)oracle);
            if (verdict == "exact") { exact++; if (preFrame == native) reproduced++; }
            if (native >= 0) priced++;
            rows.WriteLine(string.Join(",", poll, savedState.ToString("X2"), ((byte)player.YVelInt).ToString("X2"), native, oracle,
                verdict, control, preFrame == native ? 1 : 0,
                Safe(string.Join(";", negatives))));
        }
        Console.WriteLine($"state09 gate: priced={priced}/37 exact={exact}/37 reproducible={reproduced}/37 comparatorRejectsPerturbedInput={shiftedMiss}/37 " +
            $"negativeRefusals={refused}/148 landingOwnerRefusals={queueRefusals} output={output}");
        if (exact != 37 || reproduced != 37 || shiftedMiss != 37 || refused != 148 || queueRefusals != 1)
        { Console.Error.WriteLine("state09 gate FAIL"); Environment.ExitCode = 1; }
        else Console.WriteLine("state09 gate PASS");
    }

    /// <summary>Map data for the synthetic cases: the class the executed $EBE8 returned at each of
    /// its own probe coordinates, handed back to the port's probe. This is map data, not ROM
    /// behaviour — the geometry, branch structure and cycle totals still come from the C# under
    /// test, and every expected value comes from the bank-7 walk. A coordinate the original never
    /// probed is counted as a fallback rather than quietly answered with a plausible class.</summary>
    sealed class FixtureMap : ITileMap
    {
        readonly Dictionary<long, byte> classes = new();
        public byte Fallback;
        public ITileMap Inner;
        public int Calls, Hits, Fallbacks, InnerCalls;
        public long LastFallback;
        public readonly List<long> Queried = new();     // in query order, so a caller can tell which probe asked what
        static long Key(int x, int y) => ((long)(uint)x << 32) | (uint)y;
        public static long KeyOf(int x, int y) => Key(x, y);
        public void Add(int x, int y, int cls) => classes[Key(x, y)] = (byte)cls;
        public byte TypeAt(int x, int y)
        {
            Calls++;
            Queried.Add(Key(x, y));
            if (classes.TryGetValue(Key(x, y), out byte cls)) { Hits++; return cls; }
            if (Inner != null) { InnerCalls++; return Inner.TypeAt(x, y); }
            Fallbacks++; LastFallback = Key(x, y);
            return Fallback;
        }
    }

    /// <summary>One fixture case, flattened from what the walker wrote.</summary>
    sealed class Case
    {
        public string Id, Kind, Fields, Audio, Fill, Expect, Refuse, Mutation, Pair;
        public int Poll, ExpectPrice, Fallback;
        public int[][] Probes;
        public string[] Labels;
        public bool RouteMap => Fill == "route";
        public bool Priced => Expect == "price";
        public int Actual = -1;
        public bool Accepted;
        public string Why = "", VerdictText = "NOT RUN";
    }

    record PlayerSnapshot(byte State, byte Gravity, byte Flags, byte YFrac, bool Active, byte Low,
                          ushort X, ushort Y, byte YVelFrac, sbyte YVelInt, byte ScrollY, byte ScrollYRow);

    static PlayerSnapshot Snapshot(PlayerCore p, ObjectSystem.Slot s) =>
        new(p.State, p.GravityFrac, p.Flags, p.YFrac, s.Active, s.StateLow, p.X, p.Y,
            p.YVelFrac, p.YVelInt, p.ScrollY, p.ScrollYRow);

    static void Restore(PlayerCore p, ObjectSystem.Slot s, ITileMap map, PlayerSnapshot v)
    {
        p.State = v.State; p.GravityFrac = v.Gravity; p.Flags = v.Flags; p.YFrac = v.YFrac;
        s.Active = v.Active; s.StateLow = v.Low; p.X = v.X; p.Y = v.Y; p.YVelFrac = v.YVelFrac;
        p.YVelInt = v.YVelInt; p.ScrollY = v.ScrollY; p.ScrollYRow = v.ScrollYRow; p.TileMap = map;
    }

    /// <summary>Writes the fixture's own input fields onto the live player, byte for byte, using
    /// the same $04D0 split the exporter reads (bit7 active, bits 0-6 state) and the same
    /// $04F0/$0500, $0510/$0520 little-endian pairs.</summary>
    static void Apply(PlayerCore p, ObjectSystem.Slot s, Case c)
    {
        var v = c.Fields.Split(' ');
        byte B(int i) => Convert.ToByte(v[i], 16);
        p.State = B(0); p.GravityFrac = B(1); p.Flags = B(2); p.YFrac = B(3);
        s.Active = (B(4) & 0x80) != 0; s.StateLow = (byte)(B(4) & 0x7F);
        p.X = (ushort)(B(5) | B(6) << 8); p.Y = (ushort)(B(7) | B(8) << 8);
        p.YVelFrac = B(9); p.YVelInt = unchecked((sbyte)B(10)); p.ScrollY = B(11); p.ScrollYRow = B(12);
    }

    static Case ReadCase(System.Text.Json.JsonElement e)
    {
        var expect = e.GetProperty("expect");
        var map = e.GetProperty("map");
        return new Case
        {
            Id = e.GetProperty("id").GetString(),
            Kind = e.GetProperty("kind").GetString(),
            Poll = e.GetProperty("poll").GetInt32(),
            Fields = e.GetProperty("fields").GetString(),
            Audio = e.GetProperty("audio").GetString(),
            Fill = map.ValueKind == System.Text.Json.JsonValueKind.String ? map.GetString()
                 : map.GetProperty("fill").GetString(),
            Fallback = map.ValueKind == System.Text.Json.JsonValueKind.Object
                ? map.GetProperty("fallback").GetInt32() : 0,
            Pair = e.GetProperty("pair").GetString(),
            Expect = expect.EnumerateObject().First().Name,
            Refuse = expect.TryGetProperty("refuse", out var r) ? r.GetString() : "",
            ExpectPrice = expect.TryGetProperty("price", out var p) ? p.GetInt32() : -1,
            Mutation = e.TryGetProperty("mutation", out var m) ? m.GetString() : "",
            Labels = e.GetProperty("labels").EnumerateArray().Select(x => x.GetString()).ToArray(),
            Probes = e.GetProperty("probes").EnumerateArray()
                .Select(x => x.EnumerateArray().Select(n => n.GetInt32()).ToArray()).ToArray(),
        };
    }

    /// <summary>ZERO-47: executable controls of TryMeasureWorldEntryFall09Cycles on inputs the
    /// bank-7 walker priced. Three tallies stay separate on purpose: the cycle formula (fixture
    /// map data, so a disagreement cannot be blamed on the tile map), LevelTileMap.TypeAt itself
    /// (the port's class at the coordinates the executed $EBE8 used), and the audio-queue owner
    /// (free, busy, and no owner at all). Nothing here computes an expected value from the C#:
    /// every expectation was written by state09_source_price.py from original RAM plus bank 7.</summary>
    static void State09Cases(string[] args)
    {
        string fixture = Required(args.Length > 1 ? args[1]
            : "Art/Tools/DarkwingResearch/cost/fixtures/state09_csharp_cases.json");
        string output = Output(args.Length > 2 ? args[2] : Path.Combine(OutputRoot, "state09_cases.csv"));
        var cases = new List<Case>();
        var labelSeen = new List<string>();
        string bank7Wanted, tool;
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fixture)))
        {
            var root = doc.RootElement;
            foreach (var item in root.GetProperty("cases").EnumerateArray()) cases.Add(ReadCase(item));
            foreach (var label in root.GetProperty("labels").EnumerateArray()) labelSeen.Add(label.GetString());
            bank7Wanted = root.GetProperty("bank7_sha256").GetString();
            tool = root.GetProperty("tool").GetString();
        }
        var byId = cases.ToDictionary(c => c.Id);
        var byPoll = cases.GroupBy(c => c.Poll).ToDictionary(g => g.Key, g => g.ToList());
        int maxPoll = cases.Max(c => c.Poll);
        var (game, flow) = NewGame();
        string bank7Got = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(game.Bank7)).ToLowerInvariant();
        if (bank7Got != bank7Wanted)
            throw new Exception("Fixture bank-7 provenance mismatch: harness " + bank7Got + ", " + tool + " wrote " + bank7Wanted);
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360) throw new Exception("Unexpected city input length " + input.Length);
        var player = game.Player;
        int formulaOk = 0, formulaAll = 0, routeOk = 0, routeAll = 0;
        int typeAtOk = 0, typeAtAll = 0, typeAtCases = 0;
        int audioOk = 0, audioAll = 0, ownerOk = 0, ownerAll = 0;
        int controlOk = 0, controlAll = 0, fallbackCases = 0, unassertable = 0;
        var asserted = new Dictionary<string, int>();
        using var rows = new StreamWriter(output);
        rows.WriteLine("id,kind,poll,map,audio,expect,actual,verdict,probeCalls,fallbacks,labels,note");
        for (int poll = 1; poll <= maxPoll; poll++)
        {
            if (byPoll.TryGetValue(poll, out var batch))
                foreach (var c in batch)
                {
                    // Re-read the slot every case: the level load can hand the player a new
                    // ObjectSystem, and a slot captured before the replay would then be stale.
                    var slot = player.Objects.Slots[0];
                    var saved = Snapshot(player, slot);
                    var liveMap = player.TileMap;   // the row/world load may have replaced it
                    Apply(player, slot, c);
                    var fake = c.RouteMap ? null : new FixtureMap { Fallback = (byte)c.Fallback };
                    if (fake != null)
                    {
                        foreach (var probe in c.Probes) fake.Add(probe[2], probe[3], probe[1]);
                        player.TileMap = fake;
                    }
                    bool? accepts = c.Audio == "accepts" ? true : c.Audio == "busy" ? false : (bool?)null;
                    c.Accepted = Measure09(player, accepts, out c.Actual, out c.Why);
                    if (c.Priced)
                        c.VerdictText = c.Accepted ? Verdict(c.Actual, c.ExpectPrice)
                                                   : "REFUSED-WHERE-PRICED " + Safe(c.Why);
                    else if (c.Expect == "refuse")
                        c.VerdictText = c.Accepted ? "PRICED-WHERE-REFUSED " + c.Actual : "refused";
                    else c.VerdictText = "UNASSERTABLE " + Safe(c.Expect);
                    if (c.Expect == "unsupported") unassertable++;
                    bool agreed = c.VerdictText == "exact" || c.VerdictText == "refused";
                    if (c.Kind is "route" or "negative" or "refusal") { routeAll++; if (agreed) routeOk++; }
                    else { formulaAll++; if (agreed) formulaOk++; }
                    if (agreed) foreach (string label in c.Labels) asserted[label] = asserted.GetValueOrDefault(label) + 1;
                    // The port's own tile map, at the coordinates the executed $EBE8 used.
                    if (c.RouteMap && c.Probes.Any(p => p[4] == 1))
                    {
                        typeAtCases++;
                        foreach (var probe in c.Probes.Where(p => p[4] == 1))
                        {
                            typeAtAll++;
                            byte got = liveMap.TypeAt(probe[2], probe[3]);
                            if (got == probe[1]) typeAtOk++;
                            else rows.WriteLine(string.Join(",", c.Id, "TYPEAT-MISMATCH", poll, "route", c.Audio,
                                probe[1], got, "class at $" + probe[2].ToString("X") + "/$" + probe[3].ToString("X"),
                                "", "", Safe(string.Join(";", c.Labels)), ""));
                        }
                    }
                    // The landing sound has to be refused outright when no owner was wired.
                    if (agreed && c.Priced && c.Labels.Any(l => l.StartsWith("F85C") || l.StartsWith("F866")))
                    {
                        ownerAll++;
                        bool refused = !Measure09(player, null, out _, out string why) && why != null;
                        if (refused) ownerOk++;
                        else rows.WriteLine(string.Join(",", c.Id, "OWNER-ACCEPTED", poll, c.Fill, "none",
                            "refuse", c.Actual, "ACCEPTED", "", "", Safe(string.Join(";", c.Labels)), Safe(why)));
                    }
                    if (fake != null && fake.Fallbacks > 0) fallbackCases++;
                    rows.WriteLine(string.Join(",", c.Id, c.Kind, poll, c.Fill, c.Audio,
                        c.Priced ? c.ExpectPrice.ToString() : Safe(c.Expect), c.Accepted ? c.Actual.ToString() : "",
                        c.VerdictText, fake?.Calls ?? 0, fake?.Fallbacks ?? 0,
                        Safe(string.Join(";", c.Labels)), Safe(c.Mutation + (c.Refuse == "" ? "" : " | " + c.Refuse))));
                    Restore(player, slot, liveMap, saved);
                }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
        }
        // Pairs: every audio sibling and every fixture mutation is checked against its own case,
        // so the comparator sees a deliberate relevant error on real measured numbers.
        foreach (var c in cases.Where(c => c.Kind == "audio"))
        {
            audioAll++;
            var other = byId[c.Pair];
            if (c.VerdictText == "exact" && other.VerdictText == "exact" && c.Actual != other.Actual) audioOk++;
        }
        foreach (var c in cases.Where(c => c.Kind == "negative"))
        {
            controlAll++;
            var original = byId[c.Pair];
            string againstUntouched = Verdict(c.Actual, original.ExpectPrice);
            string againstOwn = Verdict(c.Actual, c.ExpectPrice);
            if (againstUntouched == "MISMATCH" && againstOwn == "exact" && c.Actual != original.Actual &&
                original.VerdictText == "exact") controlOk++;
            else rows.WriteLine(string.Join(",", c.Id, "COMPARATOR-FAIL", c.Poll, c.Fill, c.Audio,
                original.ExpectPrice, c.Actual, againstUntouched + "/" + againstOwn, "", "",
                Safe(string.Join(";", c.Labels)), "paired " + original.VerdictText + "/" + original.Actual));
        }
        rows.Flush();
        var uncovered = labelSeen.Where(l => !asserted.ContainsKey(l)).ToList();
        Console.WriteLine("state09cases " + tool + " cases=" + cases.Count + " output=" + output);
        Console.WriteLine("  formula (fixture map data, expected from bank-7 walk) " +
            Report(formulaOk, formulaAll) + "; route (real LevelTileMap, native price) " + Report(routeOk, routeAll));
        Console.WriteLine("  TileMap.TypeAt vs executed $EBE8 class " + Report(typeAtOk, typeAtAll) +
            " over " + typeAtCases + " cases; audio busy/free pairs " + Report(audioOk, audioAll) +
            ", missing-owner refusals " + Report(ownerOk, ownerAll));
        Console.WriteLine("  comparator negative controls " + Report(controlOk, controlAll) +
            "; fixture-coordinate fallbacks " + fallbackCases + "; unassertable cases " + unassertable);
        foreach (string label in labelSeen.OrderBy(l => l))
            Console.WriteLine("  branch " + label.PadRight(40) + (asserted.GetValueOrDefault(label) == 0
                ? "UNCOVERED by an agreeing case" : "asserted by " + asserted[label] + " case(s)"));
        if (uncovered.Count > 0) Console.Error.WriteLine("uncovered branches: " + string.Join("; ", uncovered));
        bool pass = formulaAll > 0 && routeAll > 0 && typeAtAll > 0 && audioAll > 0 && ownerAll > 0 && controlAll > 0
            && formulaOk == formulaAll && routeOk == routeAll && typeAtOk == typeAtAll && audioOk == audioAll
            && ownerOk == ownerAll && controlOk == controlAll && unassertable == 0 && uncovered.Count == 0;
        Console.WriteLine("state09cases " + (pass ? "PASS" : "FAIL"));
        Environment.ExitCode = pass ? 0 : 1;
    }

    static string Report(int ok, int all) => all == 0 ? "NOT RUN (0 cases)" : ok + "/" + all + (ok == all ? " PASS" : " FAIL");

    /// <summary>ZERO-54 focused gate for the reached crouch entry $CBD7→$CC44 inside
    /// <c>TryMeasureGround00WithQueueCycles</c>. Three claims are kept in different columns and are
    /// never merged: <c>route</c> compares the price the actual city frame charged with the
    /// independent banked walker, whose rows already carry the original CA59−CA40−18 oracle, and with
    /// the original CABB−FECF body prefix; <c>synthetic</c> compares native with the walker only, for
    /// input shapes the route never carried, and refuses the shapes whose branch price is not derived
    /// here; <c>comparator</c> is the banked pass rejecting its own source+1, which controls the
    /// comparison and says nothing about the guard. Expectations come from the canonical
    /// <c>--ground00</c> JSON, never from the port. Perturbations are pre-frame, restored and re-read
    /// before the frame runs.</summary>
    static void Ground00(string[] args)
    {
        string banked = Required(args.Length > 1 ? args[1] : Path.Combine(OutputRoot, "ground00_source.json"));
        string output = Output(args.Length > 2 ? args[2] : Path.Combine(OutputRoot, "ground00_gate.csv"));
        int wantedBoundary = args.Length > 3 ? int.Parse(args[3]) : -1;
        var route = new List<(int poll, byte held, byte pressed, int source, int preCbe1, long oracle)>();
        var shapes = new List<(int poll, string name, byte held, byte pressed, int source, string branch, byte? animation)>();
        var declaredPolls = new List<int>();
        int comparatorControls = 0, comparatorRejects = 0;
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(banked)))
        {
            foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
            {
                if (!row.TryGetProperty("branch", out var branch) || branch.GetString() != "CC44") continue;
                string status = row.GetProperty("status").GetString();
                if (status != "EXACT") throw new Exception("Banked pass poll " + row.GetProperty("poll").GetInt32()
                    + " is " + status + " against the original oracle, not EXACT");
                route.Add((row.GetProperty("poll").GetInt32(),
                    Convert.ToByte(row.GetProperty("held").GetString(), 16),
                    Convert.ToByte(row.GetProperty("pressed").GetString(), 16),
                    row.GetProperty("source").GetInt32(), row.GetProperty("pre_cbe1").GetInt32(),
                    row.GetProperty("oracle").GetInt64()));
            }
            foreach (var control in doc.RootElement.GetProperty("controls").EnumerateArray())
            {
                string name = control.GetProperty("variant").GetString();
                if (name.StartsWith("comparator"))
                { comparatorControls++; if (control.GetProperty("ok").GetBoolean()) comparatorRejects++; continue; }
                if (!control.GetProperty("ok").GetBoolean())
                    throw new Exception("Banked pass control " + name + " disagrees with its own listing expectation");
                if (control.GetProperty("source").ValueKind != System.Text.Json.JsonValueKind.Number) continue;
                shapes.Add((control.GetProperty("poll").GetInt32(), name,
                    Convert.ToByte(control.GetProperty("held").GetString(), 16),
                    Convert.ToByte(control.GetProperty("pressed").GetString(), 16),
                    control.GetProperty("source").GetInt32(), control.GetProperty("branch").GetString(),
                    control.TryGetProperty("animation", out var pose) ? pose.GetByte() : null));
            }
            var summary = doc.RootElement.GetProperty("summary");
            if (summary.GetProperty("verdict").GetString() != "PASS" || summary.GetProperty("controls_failed").GetInt32() != 0)
                throw new Exception("Banked pass does not report its own PASS: " + summary.GetRawText());
            declaredPolls = summary.GetProperty("cc44_polls").EnumerateArray().Select(e => e.GetInt32()).ToList();
        }
        if (route.Count == 0) throw new Exception("Banked pass carries no CC44 route poll");
        route.Sort((a, b) => a.poll.CompareTo(b.poll));
        if (!declaredPolls.SequenceEqual(route.Select(r => r.poll)))
            throw new Exception("Banked pass declares CC44 polls " + string.Join(";", declaredPolls)
                + " but its rows parse to " + string.Join(";", route.Select(r => r.poll)));
        if (comparatorControls == 0 || comparatorRejects != comparatorControls)
            throw new Exception("Banked pass comparator does not reject its own source+1");
        var acceptWhy = new Dictionary<string, string> {
            ["down fresh"] = "$CBE1 not taken → $CBE3 JMP $CC44",
            ["down held"] = "same low $16 nibble without an edge; the route never carried it",
            ["down+B pressed"] = "$14&40 is not read before the $CC44 return; route never carried it",
            ["down, A held"] = "$16&80 is not read before the $CC44 return; route never carried it",
            ["down+select/start"] = "upper $16 nibble is not read before the $CC44 return",
            ["idle"] = "unchanged $CBEF neighbour of the new branch",
            ["up"] = "$CBDD takes #08 to $CC3A: set the cape pose and state 3",
            ["crouch from shot pose"] = "$CDD5 shot-pose handling precedes the $CC44 crouch",
        };
        var refuseWhy = new Dictionary<string, string> {
            ["up+down"] = "$16&0F=$0C is neither $CC3A nor $CC44: not derived with Down",
            ["down+right"] = "$CBCE direction≠0 walks $CC53: $05 is not the derived crouch slice",
            ["down+left"] = "$CBCE direction≠0 walks $CC53: $06 is not the derived crouch slice",
            ["down+A pressed"] = "$CBB7 $14&80 jumps $CBBD: owned by the jump wrapper",
        };
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var source = SourcePoints(ReferenceFile("phases/city_phases.csv"));
        var player = game.Player;
        var routeByPoll = route.ToDictionary(r => r.poll);
        var shapesByPoll = shapes.GroupBy(s => s.poll).ToDictionary(g => g.Key, g => g.ToList());
        int lastPoll = Math.Max(route[^1].poll, Math.Max(wantedBoundary, 0));
        using var rows = new StreamWriter(output);
        rows.WriteLine("kind,poll,held,pressed,native,banked,verdict,clockPrefix,originalPrefix,note");
        void Row(string kind, int poll, string held, string pressed, string native, string banked, string verdict,
            string clockPrefix, string originalPrefix, string note) =>
            rows.WriteLine(string.Join(",", kind, poll, held, pressed, native, banked, verdict, clockPrefix, originalPrefix, Safe(note)));
        int routeOk = 0, routeAll = 0, reproOk = 0, reproAll = 0, identityOk = 0, identityAll = 0;
        int synthOk = 0, synthAll = 0, guardOk = 0, guardAll = 0, stableOk = 0, stableAll = 0;
        int ownerOk = 0, ownerAll = 0, clockOk = 0, clockAll = 0, queueFreeOk = 0, queueFreeAll = 0;
        int clockBeforeOk = 0, clockBeforeAll = 0;
        int routePricedOk = 0, routePricedAll = 0;
        var blocked = new List<string>();
        const int guardsPerPoll = 2; // invalid state and inactive player; shot poses have banked prices
        int boundary = -1; string boundaryReason = null;
        string Snapshot(PlayerCore p) { var s = p.Objects.Slots[0];
            return $"{p.State:X2};{p.Flags:X2};{p.X:X4};{p.Y:X4};{p.YFrac:X2};{p.YVelInt:X2};{p.YVelFrac:X2};{s.Active};{s.AnimNumber:X2};{s.AnimFrame};{s.AnimTimer}"; }
        for (int poll = 1; poll <= lastPoll; poll++)
        {
            bool isRoute = routeByPoll.TryGetValue(poll, out var focus);
            byte heldByte = input[poll - 1];
            byte pressedByte = (byte)(heldByte & ~(poll == 1 ? 0 : input[poll - 2]));
            int preFrame = -1; string preWhy = null;
            if (isRoute)
            {
                string before = Snapshot(player);
                bool accepted = player.TryMeasureGround00WithQueueCycles(heldByte, pressedByte, true, out preFrame, out preWhy);
                stableAll++;
                string after = Snapshot(player);
                if (after == before) stableOk++;
                else Row("readOnly", poll, "", "", "", "", "MISMATCH", "", "", "state moved by the measure: " + before + " -> " + after);
                if (!accepted) Row("route-preframe", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), "-1",
                    focus.source.ToString(), "MISMATCH", "", "", "refused before the frame: " + (preWhy ?? "null"));
                // The $CC44 tail is pure writes plus RTS, so it must not need the queue owner: the same
                // pair with no owner has to return the same price, never a silent third value.
                bool crouchNoOwner = player.TryMeasureGround00WithQueueCycles(heldByte, pressedByte, null, out int crouchNoOwnerPrice, out string crouchNoOwnerWhy);
                queueFreeAll++;
                if (crouchNoOwner && crouchNoOwnerPrice == preFrame) queueFreeOk++;
                Row("crouchNoQueueOwner", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"),
                    (crouchNoOwner ? crouchNoOwnerPrice : -1).ToString(), preFrame.ToString(),
                    crouchNoOwner && crouchNoOwnerPrice == preFrame ? "exact" : "MISMATCH", "", "",
                    "owner absent: " + (crouchNoOwnerWhy ?? "priced"));
                // The neighbouring $CBE6/$CC16 shot path must still behave as before: a refusal without an
                // owner is correct, a price without an owner must equal the price with one.
                byte shotHeld = 0x00, shotPressed = 0x40;
                bool withQueue = player.TryMeasureGround00WithQueueCycles(shotHeld, shotPressed, true, out int shotPriced, out string shotWithWhy);
                bool noQueue = player.TryMeasureGround00WithQueueCycles(shotHeld, shotPressed, null, out int shotNoQueue, out string shotNoQueueWhy);
                if (!withQueue) Row("shotOwner-notreached", poll, "00", "40", "-1", "-1", "", "", "",
                    "shot neighbour refuses on this state: " + (shotWithWhy ?? "null"));
                else
                {
                    ownerAll++;
                    bool guarded = !noQueue || shotNoQueue == shotPriced;
                    if (guarded) ownerOk++;
                    Row("shotOwner", poll, "00", "40", (noQueue ? shotNoQueue : -1).ToString(), shotPriced.ToString(),
                        guarded ? "exact" : "MISMATCH", "", "", "noQueue=" + (noQueue ? "priced" : "refused: " + (shotNoQueueWhy ?? "null")));
                }
                void Control(string name, string expectStart, Action perturb)
                {
                    var s = player.Objects.Slots[0];
                    byte st = player.State; bool act = s.Active; byte anim = s.AnimNumber;
                    perturb();
                    bool ok = player.TryMeasureGround00WithQueueCycles(heldByte, pressedByte, true, out int priced, out string why);
                    player.State = st; s.Active = act; s.AnimNumber = anim;
                    guardAll++;
                    bool refused = !ok && why != null && why.StartsWith(expectStart);
                    if (refused) guardOk++;
                    Row("guard", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), (ok ? priced : -1).ToString(),
                        "", refused ? "exact" : "MISMATCH", "", "", name + " must refuse with " + expectStart
                        + ", got " + (ok ? "a price" : why ?? "null"));
                }
                Control("state01", "CB8B state outside00 slice", () => player.State = 0x01);
                Control("inactive", "CAFC inactive player", () => player.Objects.Slots[0].Active = false);
                if (shapesByPoll.TryGetValue(poll, out var batch))
                    foreach (var shape in batch)
                    {
                        bool mustRefuse = refuseWhy.TryGetValue(shape.name, out string whyRefuse);
                        if (!mustRefuse && !acceptWhy.ContainsKey(shape.name))
                            throw new Exception("Input shape " + shape.name + " has no declared expectation");
                        var slot = player.Objects.Slots[0];
                        byte savedAnimation = slot.AnimNumber;
                        if (shape.animation.HasValue) slot.AnimNumber = shape.animation.Value;
                        bool got = player.TryMeasureGround00WithQueueCycles(shape.held, shape.pressed, true, out int priced, out string unsupported);
                        slot.AnimNumber = savedAnimation;
                        synthAll++;
                        // A refusal only counts when it comes from the guard under test: a refusal by an
                        // unrelated slice check would otherwise pass the control for the wrong reason.
                        bool agree = mustRefuse ? !got && unsupported != null && unsupported.StartsWith("CBB7")
                            : got && priced == shape.source;
                        if (agree) synthOk++;
                        Row(mustRefuse ? "synthetic-refusal" : "synthetic-price", poll, shape.held.ToString("X2"),
                            shape.pressed.ToString("X2"), priced.ToString(), shape.source.ToString(),
                            agree ? "exact" : "MISMATCH", "", "", shape.name + " banked branch " + shape.branch + ": "
                            + (mustRefuse ? whyRefuse + ", got " + (got ? "a price" : unsupported ?? "null")
                                : acceptWhy[shape.name] + ", branch " + (got ? "priced" : unsupported ?? "refused")));
                    }
                Row("comparator", poll, "", "", (focus.source + 1).ToString(), focus.source.ToString(),
                    Verdict(focus.source, focus.source + 1), "", "",
                    "the banked pass rejects its own source+1; this controls the comparison, not the guard");
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (boundary < 0 && poll >= route[0].poll && game.LastClockBodyPrefixCycles < 0
                && game.LastClockBodyPrefixUnsupported == "CAFC player")
            { boundary = poll; boundaryReason = player.PlayerDispatchTimingUnsupported; }
            // Before the first refusal every priced prefix must equal the original. Later revivals
            // remain diagnostics for their own out-of-scope slices, not a ground00 failure.
            bool havePoints = source.TryGetValue(poll, out var points) && points.ContainsKey("CABB") && points.ContainsKey("FECF");
            int originalPrefix = havePoints ? (int)(points["CABB"][0] - points["FECF"][0]) : -1;
            if (havePoints && game.LastClockBodyPrefixCycles >= 0)
            {
                clockAll++; if (Verdict(game.LastClockBodyPrefixCycles, originalPrefix) == "exact") clockOk++;
                if (boundary < 0 || poll < boundary)
                {
                    clockBeforeAll++; if (Verdict(game.LastClockBodyPrefixCycles, originalPrefix) == "exact") clockBeforeOk++;
                }
            }
            if (!isRoute) continue;
            int native = player.LastPlayerDispatchCycles;
            string verdict = Verdict(native, focus.source);
            routeAll++; if (verdict == "exact") routeOk++;
            reproAll++; if (preFrame == native && native >= 0) reproOk++;
            identityAll++;
            bool identity = game.HeldP1 == heldByte && game.PressedP1 == pressedByte;
            if (identity) identityOk++;
            if (game.LastClockBodyPrefixCycles >= 0)
            {
                routePricedAll++;
                if (Verdict(game.LastClockBodyPrefixCycles, originalPrefix) == "exact") routePricedOk++;
            }
            else blocked.Add(poll + " (clock already refused at " + boundary + ")");
            Row("route-measured", poll, heldByte.ToString("X2"), game.PressedP1.ToString("X2"), native.ToString(),
                focus.source.ToString(), verdict, game.LastClockBodyPrefixCycles.ToString(), originalPrefix.ToString(),
                "banked pre-$CBE1 " + focus.preCbe1 + " + tail 50, original oracle " + focus.oracle
                + ", pre-frame price " + preFrame + " reproducible=" + (preFrame == native)
                + ", inputIdentity=" + identity + " (held=" + game.HeldP1.ToString("X2") + " pressed=" + game.PressedP1.ToString("X2") + ")");
        }
        Console.WriteLine("banked pass " + banked + " sha256 " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(banked))).ToLowerInvariant()
            + ", route polls " + string.Join(";", route.Select(r => r.poll)));
        Console.WriteLine("ground00 gate: route=" + Report(routeOk, routeAll)
            + " routePollsPricedByClock=" + Report(routePricedOk, routePricedAll)
            + " clockBeforeFirstRefusal=" + Report(clockBeforeOk, clockBeforeAll)
            + " everyClockPrefixDiagnostic=" + Report(clockOk, clockAll)
            + " reproducible=" + Report(reproOk, reproAll) + " inputIdentity=" + Report(identityOk, identityAll)
            + " readOnly=" + Report(stableOk, stableAll) + " synthetic=" + Report(synthOk, synthAll)
            + " guards=" + Report(guardOk, guardAll) + " crouchNeedsNoQueueOwner=" + Report(queueFreeOk, queueFreeAll)
            + " shotOwner=" + Report(ownerOk, ownerAll));
        Console.WriteLine("first CAFC refusal at or after poll " + route[0].poll + ": " + boundary + ", reason "
            + (boundaryReason ?? "none") + "; the banked comparator rejects its own source+1 in "
            + comparatorRejects + "/" + comparatorControls + " rows (a control of the comparison, not of the guard)");
        if (blocked.Count > 0) Console.WriteLine("route polls the clock could not price because it had already refused: "
            + string.Join(";", blocked) + " - the price claim for those polls is the player part against the banked pass only");
        bool pass = routeAll == route.Count && routeOk == routeAll
            && routePricedAll > 0 && routePricedOk == routePricedAll
            && clockBeforeAll > 0 && clockBeforeOk == clockBeforeAll
            && reproOk == reproAll && identityOk == identityAll && stableOk == stableAll
            && synthAll == shapes.Count && synthOk == synthAll
            && guardAll == guardsPerPoll * routeAll && guardOk == guardAll
            && queueFreeAll == routeAll && queueFreeOk == queueFreeAll
            && ownerAll > 0 && ownerOk == ownerAll && boundary > 0 && boundaryReason != null
            && (wantedBoundary < 0 || boundary == wantedBoundary);
        Console.WriteLine("ground00 gate " + (pass ? "PASS" : "FAIL") + " output=" + output);
        Environment.ExitCode = pass ? 0 : 1;
    }

    /// <summary>ZERO-60 focused gate for the reached airborne state $0B: the right steering
    /// $D77C→$F200 price, the checkpoint-$0E veto that returns through $D7B6 without ever calling
    /// $F200, and the $D79E fresh-B tail. Claim kinds stay in separate columns and are never merged:
    /// <c>routeRight</c> compares the price the actual city frame charged with the independent banked
    /// walker (whose rows already carry the original CA59−CA40−18 oracle); <c>routeIdle</c> and
    /// <c>routeLanding</c> are the untouched neighbours of the new branch; <c>synthetic</c> covers the
    /// banked input/RAM shapes the route never carried (idle, left, right+left, both veto flags and
    /// each veto condition negated); <c>freshB</c>, <c>vetoIgnoresB</c>, <c>guards</c>, <c>geometry</c>
    /// and <c>rightNeedsNoQueueOwner</c> are structural contracts, not original prices;
    /// <c>comparator</c> is the banked pass rejecting its own source+1. Expectations come from the
    /// canonical <c>--airborne0b</c> JSON, never from the port. Perturbations are pre-frame, restored
    /// and re-read before the frame runs.</summary>
    static void Airborne0B(string[] args)
    {
        string banked = Required(args.Length > 1 ? args[1] : Path.Combine(OutputRoot, "airborne0b_source.json"));
        string output = Output(args.Length > 2 ? args[2] : Path.Combine(OutputRoot, "airborne0b_gate.csv"));
        int wantedBoundary = args.Length > 3 ? int.Parse(args[3]) : -1;
        // The RAM edits the accepted --airborne0b control table applies, mapped onto the native fields
        // the same conditions read: $6D is CheckpointId, $0400 is Flags. -1 keeps the route value.
        var variantInput = new Dictionary<string, (byte held, byte pressed, int checkpoint, int flags)> {
            ["idle"] = (0x00, 0x00, -1, -1),
            ["right"] = (0x01, 0x00, -1, -1),
            ["left"] = (0x02, 0x00, -1, -1),
            ["right+left uses right"] = (0x03, 0x00, -1, -1),
            ["checkpoint veto flags50"] = (0x01, 0x00, 0x0E, 0x50),
            ["checkpoint veto flags10"] = (0x01, 0x00, 0x0E, 0x10),
            ["flags50 without checkpoint0E"] = (0x01, 0x00, -1, 0x50),
            ["checkpoint0E without veto flags"] = (0x01, 0x00, 0x0E, -1),
        };
        var right = new List<(int poll, byte held, byte pressed, int source, int preD76e, int block, long oracle)>();
        var idle = new List<(int poll, int source, long oracle)>();
        var land = new List<(int poll, byte held, byte pressed, int source, long oracle)>();
        var shapes = new List<(int poll, string name, byte held, byte pressed, int checkpoint, int flags, int source, string branch)>();
        var probesByPoll = new Dictionary<int, (List<(int x, int y, int point)> ceiling, List<(int x, int y, int point)> side)>();
        var declaredRight = new List<int>();
        int landingBusy = -1, landingDelta = 0, comparatorControls = 0, comparatorRejects = 0;
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(banked)))
        {
            foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
            {
                int poll = row.GetProperty("poll").GetInt32();
                string status = row.GetProperty("status").GetString();
                if (status != "EXACT") throw new Exception("Banked pass poll " + poll + " is " + status
                    + " against the original oracle, not EXACT");
                var ceiling = new List<(int x, int y, int point)>();
                var side = new List<(int x, int y, int point)>();
                foreach (var probe in row.GetProperty("probes").EnumerateArray())
                {
                    var entry = (probe.GetProperty("x").GetInt32(), probe.GetProperty("y").GetInt32(),
                        probe.GetProperty("point").GetInt32());
                    if (entry.Item3 <= 2) side.Add(entry); else ceiling.Add(entry);
                }
                probesByPoll[poll] = (ceiling, side);
                var item = (poll, Convert.ToByte(row.GetProperty("held").GetString(), 16),
                    Convert.ToByte(row.GetProperty("pressed").GetString(), 16),
                    row.GetProperty("source").GetInt32(), row.GetProperty("oracle").GetInt64());
                switch (row.GetProperty("branch").GetString())
                {
                    case "D77C right":
                        right.Add((item.poll, item.Item2, item.Item3, item.Item4,
                            row.GetProperty("pre_d76e").GetInt32(), row.GetProperty("direction_block").GetInt32(), item.Item5));
                        break;
                    case "D79A idle": idle.Add((item.poll, item.Item4, item.Item5)); break;
                    case "D6FB land": land.Add(item); break;
                    default: throw new Exception("Banked pass row " + poll + " has branch "
                        + row.GetProperty("branch").GetString() + ", outside the $0B slice");
                }
            }
            foreach (var control in doc.RootElement.GetProperty("controls").EnumerateArray())
            {
                string name = control.GetProperty("variant").GetString();
                if (name.StartsWith("comparator"))
                { comparatorControls++; if (control.GetProperty("ok").GetBoolean()) comparatorRejects++; continue; }
                if (!control.GetProperty("ok").GetBoolean())
                    throw new Exception("Banked pass control " + name + " disagrees with its own listing expectation");
                if (name == "landing queue busy")
                {
                    landingBusy = control.GetProperty("source").GetInt32();
                    landingDelta = control.GetProperty("delta").GetInt32();
                    continue;
                }
                if (!variantInput.TryGetValue(name, out var vi))
                    throw new Exception("Input shape " + name + " has no declared native mapping");
                shapes.Add((control.GetProperty("poll").GetInt32(), name, vi.held, vi.pressed, vi.checkpoint, vi.flags,
                    control.GetProperty("source").GetInt32(), control.GetProperty("branch").GetString()));
            }
            var summary = doc.RootElement.GetProperty("summary");
            if (summary.GetProperty("verdict").GetString() != "PASS" || summary.GetProperty("controls_failed").GetInt32() != 0)
                throw new Exception("Banked pass does not report its own PASS: " + summary.GetRawText());
            declaredRight = summary.GetProperty("right_polls").EnumerateArray().Select(e => e.GetInt32()).ToList();
        }
        if (right.Count == 0) throw new Exception("Banked pass carries no D77C right route poll");
        if (land.Count == 0 || landingBusy < 0) throw new Exception("Banked pass carries no landing row and queue-busy control");
        if (landingDelta != -15) throw new Exception("Banked landing queue-busy delta is " + landingDelta + ", not -15");
        if (comparatorControls == 0 || comparatorRejects != comparatorControls)
            throw new Exception("Banked pass comparator does not reject its own source+1");
        right.Sort((a, b) => a.poll.CompareTo(b.poll));
        if (!declaredRight.SequenceEqual(right.Select(r => r.poll)))
            throw new Exception("Banked pass declares right polls " + string.Join(";", declaredRight)
                + " but its rows parse to " + string.Join(";", right.Select(r => r.poll)));

        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var source = SourcePoints(ReferenceFile("phases/city_phases.csv"));
        var player = game.Player;
        var rightByPoll = right.ToDictionary(r => r.poll);
        var idleByPoll = idle.ToDictionary(r => r.poll);
        var landByPoll = land.ToDictionary(r => r.poll);
        var shapesByPoll = shapes.GroupBy(s => s.poll).ToDictionary(g => g.Key, g => g.ToList());
        var bankedByPoll = right.Select(r => r.poll).Concat(idle.Select(r => r.poll)).Concat(land.Select(r => r.poll))
            .ToDictionary(poll => poll, poll => idleByPoll.TryGetValue(poll, out var i) ? i.source
                : landByPoll.TryGetValue(poll, out var l) ? l.source : rightByPoll[poll].source);
        int lastPoll = Math.Max(right[^1].poll, Math.Max(land.Max(r => r.poll), Math.Max(wantedBoundary, 0)));
        using var rowsOut = new StreamWriter(output);
        rowsOut.WriteLine("kind,poll,held,pressed,native,banked,verdict,clockPrefix,originalPrefix,note");
        void Row(string kind, int poll, string held, string pressed, string native, string bankedValue, string verdict,
            string clockPrefix, string originalPrefix, string note) =>
            rowsOut.WriteLine(string.Join(",", kind, poll, held, pressed, native, bankedValue, verdict, clockPrefix, originalPrefix, Safe(note)));
        int routeOk = 0, routeAll = 0, idleOk = 0, idleAll = 0, landOk = 0, landAll = 0;
        int reproOk = 0, reproAll = 0, identityOk = 0, identityAll = 0, stableOk = 0, stableAll = 0;
        int synthOk = 0, synthAll = 0, guardOk = 0, guardAll = 0, freshOk = 0, freshAll = 0;
        int vetoBIgnoresOk = 0, vetoBIgnoresAll = 0, queueFreeOk = 0, queueFreeAll = 0, geometryOk = 0, geometryAll = 0;
        int busyOk = 0, busyAll = 0, ownerOk = 0, ownerAll = 0, landBAll = 0, landBOk = 0;
        int clockOk = 0, clockAll = 0, routePricedOk = 0, routePricedAll = 0;
        var blocked = new List<string>();
        const int guardsPerPoll = 4, freshPerPoll = 4;
        int boundary = -1; string boundaryReason = null;
        string Snapshot(PlayerCore p) { var s = p.Objects.Slots[0];
            return $"{p.State:X2};{p.Flags:X2};{p.CheckpointId:X2};{p.X:X4};{p.Y:X4};{p.XFrac:X2};{p.XVelInt:X2};{p.XVelFrac:X2}"
                + $";{p.YFrac:X2};{p.YVelInt:X2};{p.YVelFrac:X2};{s.Active};{s.AnimNumber:X2};{s.AnimFrame};{s.AnimTimer}"; }
        void Measure(string kind, int poll, byte held, byte pressed, bool? owner, int expect, string expectRefuse,
            string name, ref int ok, ref int all, int clockPrefixValue = int.MinValue, int originalPrefixValue = int.MinValue)
        {
            bool accepted = player.TryMeasureAirborne0BCycles(held, pressed, owner, out int priced, out string why);
            all++;
            string verdict = expectRefuse != null
                ? (!accepted && why != null && why.StartsWith(expectRefuse) ? "exact" : "MISMATCH")
                : (accepted ? Verdict(priced, expect) : "MISMATCH");
            if (verdict == "exact") ok++;
            Row(kind, poll, held.ToString("X2"), pressed.ToString("X2"), (accepted ? priced : -1).ToString(),
                expectRefuse != null ? "refuse" : expect.ToString(), verdict,
                clockPrefixValue == int.MinValue ? "" : clockPrefixValue.ToString(),
                originalPrefixValue == int.MinValue ? "" : originalPrefixValue.ToString(),
                name + ": " + (expectRefuse != null ? "must refuse with " + expectRefuse + ", got "
                    + (accepted ? "a price " + priced : why ?? "null")
                    : acceptNote(name, accepted, priced, why, expect)));
        }
        string acceptNote(string name, bool accepted, int priced, string why, int expect)
            => accepted ? name + " banked price " + expect + ", native " + priced
                : name + " refused where the banked pass priced " + expect + ": " + (why ?? "null");
        for (int poll = 1; poll <= lastPoll; poll++)
        {
            bool isRight = rightByPoll.TryGetValue(poll, out var focus);
            byte heldByte = input[poll - 1];
            byte pressedByte = (byte)(heldByte & ~(poll == 1 ? 0 : input[poll - 2]));
            bool isBanked = bankedByPoll.TryGetValue(poll, out int bankedPrice);
            int preFrame = -1;
            if (isBanked)
            {
                string before = Snapshot(player);
                bool accepted = player.TryMeasureAirborne0BCycles(heldByte, pressedByte, true, out preFrame, out string preWhy);
                stableAll++;
                string after = Snapshot(player);
                if (after == before) stableOk++;
                else Row("readOnly", poll, "", "", "", "", "MISMATCH", "", "", "state moved by the measure: " + before + " -> " + after);
                if (!accepted) Row("route-preframe", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), "-1",
                    bankedPrice.ToString(), "MISMATCH", "", "", "refused before the frame: " + (preWhy ?? "null"));
                reproAll++;
                Row("reproducible", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), preFrame.ToString(),
                    bankedPrice.ToString(), accepted && Verdict(preFrame, bankedPrice) == "exact" ? "exact" : "MISMATCH",
                    "", "", "pre-frame price must equal the price the frame itself charges");
                if (accepted && Verdict(preFrame, bankedPrice) == "exact") reproOk++;
                if (isRight)
                {
                    // $F200 never calls $F850: the ordinary steering must not gain a queue owner.
                    Measure("rightNeedsNoQueueOwner", poll, heldByte, pressedByte, null, preFrame, null,
                        "price without an audio owner equals the price with one", ref queueFreeOk, ref queueFreeAll);
                }
            }
            if (isRight)
            {
                var batch = shapesByPoll.TryGetValue(poll, out var b) ? b
                    : new List<(int poll, string name, byte held, byte pressed, int checkpoint, int flags, int source, string branch)>();
                foreach (var shape in batch)
                {
                    byte checkpoint = player.CheckpointId, flags = player.Flags;
                    if (shape.checkpoint >= 0) player.CheckpointId = (byte)shape.checkpoint;
                    if (shape.flags >= 0) player.Flags = (byte)shape.flags;
                    Measure("synthetic", poll, shape.held, shape.pressed, true, shape.source, null,
                        shape.name + " banked branch " + shape.branch, ref synthOk, ref synthAll);
                    player.CheckpointId = checkpoint; player.Flags = flags;
                }
                // Fresh B belongs to $D79E: every ordinary shape has to be refused by that test, by name,
                // and the $0E/$50 veto has to price exactly as it does without B because it returns first.
                var vetoShape = batch.FirstOrDefault(s => s.name == "checkpoint veto flags50");
                if (vetoShape.name != "checkpoint veto flags50")
                    throw new Exception("Banked pass carries no checkpoint-veto-flags50 control for poll " + poll);
                foreach ((string name, byte held, byte pressed, string refuse) in
                    new (string, byte, byte, string)[] {
                        ("ordinary right + fresh B", 0x01, 0x40, "D79E airborne shot"),
                        ("idle + fresh B", 0x00, 0x40, "D79E airborne shot"),
                        ("left + fresh B", 0x02, 0x40, "D79E airborne shot"),
                        ("fresh up at $D642", 0x00, 0x08, "D642 fresh up/reach pose") })
                {
                    Measure("freshB-refusal", poll, held, pressed, true, -1, refuse, name, ref freshOk, ref freshAll);
                }
                {
                    byte checkpoint = player.CheckpointId, flags = player.Flags;
                    player.CheckpointId = 0x0E; player.Flags = 0x50;
                    bool accepted = player.TryMeasureAirborne0BCycles(0x01, 0x40, true, out int priced, out string why);
                    vetoBIgnoresAll++;
                    bool agree = accepted && priced == vetoShape.source;
                    if (agree) vetoBIgnoresOk++;
                    Row("vetoIgnoresFreshB", poll, "01", "40", (accepted ? priced : -1).ToString(), vetoShape.source.ToString(),
                        agree ? "exact" : "MISMATCH", "", "",
                        "$D7B6 returns before $D79A reads $14&$40, so the veto price cannot depend on B: " + (why ?? "priced"));
                    player.CheckpointId = checkpoint; player.Flags = flags;
                }
                void Control(string name, string expectStart, Action perturb)
                {
                    var s = player.Objects.Slots[0];
                    byte st = player.State; bool act = s.Active; byte flags = player.Flags; byte anim = s.AnimNumber;
                    byte checkpoint = player.CheckpointId;
                    perturb();
                    bool ok = player.TryMeasureAirborne0BCycles(heldByte, pressedByte, true, out int priced, out string why);
                    player.State = st; s.Active = act; player.Flags = flags; s.AnimNumber = anim; player.CheckpointId = checkpoint;
                    guardAll++;
                    bool refused = !ok && why != null && why.StartsWith(expectStart);
                    if (refused) guardOk++;
                    Row("guard", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), (ok ? priced : -1).ToString(),
                        "", refused ? "exact" : "MISMATCH", "", "", name + " must refuse with " + expectStart
                        + ", got " + (ok ? "a price" : why ?? "null"));
                }
                Control("state01", "D626 state outside 0B slice", () => player.State = 0x01);
                Control("inactive", "CAFC inactive player", () => player.Objects.Slots[0].Active = false);
                Control("hookFlag", "EB52 pre-hook flag", () => player.Flags |= 0x20);
                Control("pose0D", "D756 reach pose", () => player.Objects.Slots[0].AnimNumber = 0x0D);
                // The $F200 side probe reaches $F248 only when a probe class is solid. On the rising
                // polls the whole path stays inside $EB52, so the tile map can be replaced by a fixture
                // that answers exactly the coordinates the executed ROM probed.
                if (probesByPoll.TryGetValue(poll, out var probes))
                {
                    ITileMap liveMap = player.TileMap;    // the row/world load replaces it, so read it per poll
                    var wanted = probes.ceiling.Concat(probes.side)
                        .Select(c => FixtureMap.KeyOf(c.x, c.y)).Distinct().ToHashSet();
                    var bare = new FixtureMap { Fallback = 0 };
                    player.TileMap = bare;
                    bool bareOk = player.TryMeasureAirborne0BCycles(heldByte, pressedByte, true, out int barePrice, out string bareWhy);
                    player.TileMap = liveMap;
                    if (!bareOk && bareWhy != null && bareWhy.StartsWith("D6C9"))
                    {
                        Row("geometry-skipped", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), "-1", "", "", "", "",
                            "this poll falls through $D6C9, whose cell test reads the real LevelTileMap, so a fixture map "
                            + "cannot host the side-probe controls here");
                    }
                    else
                    {
                        geometryAll++;
                        bool sameCoords = bareOk && bare.Queried.Distinct().ToHashSet().SetEquals(wanted)
                            && barePrice == focus.source;
                        if (sameCoords) geometryOk++;
                        Row("geometry", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), (bareOk ? barePrice : -1).ToString(),
                            focus.source.ToString(), sameCoords ? "exact" : "MISMATCH", "", "",
                        "fixture map (all class 0) must price the route value, asked exactly the " + wanted.Count
                        + " coordinates the executed $EB52 recorded and nothing else, asked=" + bare.Queried.Distinct().Count()
                        + (bareOk ? "" : " refused: " + (bareWhy ?? "null")));
                        (string name, int x, int y, int cls, string refuse)[] cases = {
                        ("side point 0 solid", probes.side[0].x, probes.side[0].y, 3, "F248 solid side snap"),
                        ("side point 1 solid", probes.side[1].x, probes.side[1].y, 3, "F248 solid side snap"),
                        ("side point 2 solid", probes.side[2].x, probes.side[2].y, 3, "F248 solid side snap"),
                        ("side point 0 class 2", probes.side[0].x, probes.side[0].y, 2, null),
                        ("side point 0 class 4", probes.side[0].x, probes.side[0].y, 4, "EB52 class outside verified slice"),
                        ("ceiling point 9 class 2", probes.ceiling[0].x, probes.ceiling[0].y, 2, "EB52 class outside verified slice"),
                    };
                        foreach (var c in cases)
                        {
                            var fake = new FixtureMap { Fallback = 0 };
                            fake.Add(c.x, c.y, c.cls);
                            player.TileMap = fake;
                            bool priced = player.TryMeasureAirborne0BCycles(heldByte, pressedByte, true, out int cycles, out string why);
                            player.TileMap = liveMap;
                            geometryAll++;
                            bool agree = (c.refuse == null ? priced : !priced && why != null && why.StartsWith(c.refuse))
                                && ReferenceEquals(player.TileMap, liveMap);
                            if (agree) geometryOk++;
                            Row("geometry", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), (priced ? cycles : -1).ToString(),
                                c.cls.ToString(), agree ? "exact" : "MISMATCH", "", "",
                                c.name + " must " + (c.refuse == null ? "be priced below the snap bound" : "refuse with " + c.refuse)
                                + ", got " + (priced ? "a price " + cycles : why ?? "null")
                                + ", live map restored=" + ReferenceEquals(player.TileMap, liveMap));
                        }
                        geometryAll++;
                        if (liveMap is LevelTileMap) geometryOk++;
                        Row("geometry", poll, heldByte.ToString("X2"), pressedByte.ToString("X2"), "", "",
                            liveMap is LevelTileMap ? "exact" : "MISMATCH", "", "",
                            "the fixture probe may only run while the real LevelTileMap is installed, got "
                            + (liveMap?.GetType().Name ?? "null"));
                    }
                }
                Row("comparator", poll, "", "", (focus.source + 1).ToString(), focus.source.ToString(),
                    Verdict(focus.source, focus.source + 1), "", "",
                    "the banked pass rejects its own source+1; this controls the comparison, not the guard");
            }
            if (landByPoll.TryGetValue(poll, out var landing))
            {
                Measure("landingBusyQueue", poll, landing.held, landing.pressed, false, landingBusy, null,
                    "busy $F850 queue costs exactly the banked delta " + landingDelta, ref busyOk, ref busyAll);
                Measure("landingNeedsOwner", poll, landing.held, landing.pressed, null, -1,
                    "F850 native audio queue owner unavailable", "missing owner stays a refusal, not a free queue",
                    ref ownerOk, ref ownerAll);
                Measure("landingIgnoresFreshB", poll, landing.held, 0x40, true, landing.source, null,
                    "$D6FB never reads $14&$40, so the landing price is B-independent (structural, not a banked shape)",
                    ref landBOk, ref landBAll);
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (boundary < 0 && poll >= right[0].poll && game.LastClockBodyPrefixCycles < 0
                && game.LastClockBodyPrefixUnsupported == "CAFC player")
            { boundary = poll; boundaryReason = player.PlayerDispatchTimingUnsupported; }
            bool havePoints = source.TryGetValue(poll, out var points) && points.ContainsKey("CABB") && points.ContainsKey("FECF");
            int originalPrefix = havePoints ? (int)(points["CABB"][0] - points["FECF"][0]) : -1;
            if (havePoints && game.LastClockBodyPrefixCycles >= 0)
            { clockAll++; if (Verdict(game.LastClockBodyPrefixCycles, originalPrefix) == "exact") clockOk++; }
            if (!isBanked) continue;
            int native = player.LastPlayerDispatchCycles;
            string verdict = Verdict(native, bankedPrice);
            bool isIdleNeighbour = idleByPoll.ContainsKey(poll);
            if (isRight) { routeAll++; if (verdict == "exact") routeOk++; }
            else if (isIdleNeighbour) { idleAll++; if (verdict == "exact") idleOk++; }
            else { landAll++; if (verdict == "exact") landOk++; }
            identityAll++;
            bool identity = game.HeldP1 == heldByte && game.PressedP1 == pressedByte;
            if (identity) identityOk++;
            if (isRight)
            {
                if (game.LastClockBodyPrefixCycles >= 0)
                {
                    routePricedAll++;
                    if (Verdict(game.LastClockBodyPrefixCycles, originalPrefix) == "exact") routePricedOk++;
                }
                else blocked.Add(poll + " (clock already refused at " + boundary + ")");
            }
            Row(isRight ? "routeRight" : isIdleNeighbour ? "routeIdle" : "routeLanding",
                poll, heldByte.ToString("X2"), game.PressedP1.ToString("X2"), native.ToString(), bankedPrice.ToString(),
                verdict, game.LastClockBodyPrefixCycles.ToString(), originalPrefix.ToString(),
                (isRight ? "banked pre-$D76E " + focus.preD76e + " + steering block " + focus.block
                    + " (F200 included) + tail 14" : "neighbour branch of the new steering")
                + ", original oracle " + (isRight ? focus.oracle : idleByPoll.TryGetValue(poll, out var iRow) ? iRow.oracle : landByPoll[poll].oracle)
                + ", pre-frame price " + preFrame
                + ", inputIdentity=" + identity + " (held=" + game.HeldP1.ToString("X2") + " pressed=" + game.PressedP1.ToString("X2") + ")");
        }
        Console.WriteLine("banked pass " + banked + " sha256 " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(banked))).ToLowerInvariant()
            + ", right polls " + string.Join(";", right.Select(r => r.poll)));
        Console.WriteLine("airborne0b gate: routeRight=" + Report(routeOk, routeAll)
            + " routeIdle=" + Report(idleOk, idleAll) + " routeLanding=" + Report(landOk, landAll)
            + " routePollsPricedByClock=" + Report(routePricedOk, routePricedAll)
            + " everyClockPrefixAgainstOriginal=" + Report(clockOk, clockAll)
            + " reproducible=" + Report(reproOk, reproAll) + " inputIdentity=" + Report(identityOk, identityAll)
            + " readOnly=" + Report(stableOk, stableAll) + " synthetic=" + Report(synthOk, synthAll)
            + " guards=" + Report(guardOk, guardAll) + " freshB=" + Report(freshOk, freshAll)
            + " vetoIgnoresFreshB=" + Report(vetoBIgnoresOk, vetoBIgnoresAll)
            + " rightNeedsNoQueueOwner=" + Report(queueFreeOk, queueFreeAll)
            + " geometry=" + Report(geometryOk, geometryAll)
            + " landingBusy=" + Report(busyOk, busyAll) + " landingNeedsOwner=" + Report(ownerOk, ownerAll)
            + " landingIgnoresFreshB=" + Report(landBOk, landBAll));
        Console.WriteLine("first CAFC refusal at or after poll " + right[0].poll + ": " + boundary + ", reason "
            + (boundaryReason ?? "none") + "; the banked comparator rejects its own source+1 in "
            + comparatorRejects + "/" + comparatorControls + " rows (a control of the comparison, not of the guard)");
        if (blocked.Count > 0) Console.WriteLine("route polls the clock could not price because it had already refused: "
            + string.Join(";", blocked) + " - the price claim for those polls is the player part against the banked pass only");
        bool pass = routeAll == right.Count && routeOk == routeAll
            && idleAll == idle.Count && idleOk == idleAll
            && landAll == land.Count && landOk == landAll
            && reproAll == bankedByPoll.Count && reproOk == reproAll
            && routePricedAll == right.Count && routePricedOk == routePricedAll
            && clockAll > 0 && clockOk == clockAll
            && identityAll == bankedByPoll.Count && identityOk == identityAll && stableOk == stableAll
            && synthAll == shapes.Count && synthOk == synthAll
            && guardAll == guardsPerPoll * routeAll && guardOk == guardAll
            && freshAll == freshPerPoll * routeAll && freshOk == freshAll
            && vetoBIgnoresAll == routeAll && vetoBIgnoresOk == vetoBIgnoresAll
            && queueFreeAll == right.Count && queueFreeOk == queueFreeAll
            // At least the rising polls carry the fixture-map geometry controls; the falling path needs
            // the real LevelTileMap for its $D6C9 cell test, so a fixture cannot host those cases.
            && geometryAll >= 8 && geometryAll % 8 == 0 && geometryOk == geometryAll
            && shapes.Any(s => s.branch == "D77C veto")
            && busyAll == land.Count && busyOk == busyAll && ownerAll == land.Count && ownerOk == ownerAll
            && landBAll == land.Count && landBOk == landBAll
            && boundary > 0 && boundaryReason != null && (wantedBoundary < 0 || boundary == wantedBoundary);
        Console.WriteLine("airborne0b gate " + (pass ? "PASS" : "FAIL") + " output=" + output);
        Environment.ExitCode = pass ? 0 : 1;
    }

    /// <summary>ZERO-66: native $CCBA → $F200/$F254 → $CCEA prices against the banked walker.
    /// Every route and synthetic expectation comes from --ccea. Hurt and actor carry-hit remain
    /// named refusals: this gate does not turn their full-frame source price into a native estimate.</summary>
    static void Ccea(string[] args)
    {
        string banked = Required(args.Length > 1 ? args[1] : Path.Combine(OutputRoot, "ccea.json"));
        string output = Output(args.Length > 2 ? args[2] : Path.Combine(OutputRoot, "ccea_gate.csv"));
        int wantedBoundary = args.Length > 3 ? int.Parse(args[3]) : -1;
        var route = new Dictionary<int, System.Text.Json.JsonElement>();
        var controls = new Dictionary<int, List<System.Text.Json.JsonElement>>();
        var declared = new List<int>();
        int declaredRows = 0, declaredControls = 0;
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(banked)))
        {
            var summary = doc.RootElement.GetProperty("summary");
            if (summary.GetProperty("verdict").GetString() != "PASS" || summary.GetProperty("controls_failed").GetInt32() != 0)
                throw new Exception("Banked CCEA pass does not report PASS");
            declaredRows = summary.GetProperty("rows").GetInt32();
            declaredControls = summary.GetProperty("controls").GetInt32();
            declared = summary.GetProperty("nonempty_polls").EnumerateArray().Select(e => e.GetInt32()).ToList();
            foreach (var element in doc.RootElement.GetProperty("rows").EnumerateArray())
            {
                var row = element.Clone();
                if (row.GetProperty("status").GetString() != "EXACT" || !row.GetProperty("input_equal").GetBoolean()
                    || row.GetProperty("source").GetInt32() != row.GetProperty("oracle").GetInt32()
                    || row.GetProperty("actor_pair_hit").GetBoolean() || row.GetProperty("edge_flip").GetBoolean()
                    || row.GetProperty("hurt").GetBoolean())
                    throw new Exception("Unexpected banked CCEA route row " + row.GetProperty("poll"));
                route.Add(row.GetProperty("poll").GetInt32(), row);
            }
            foreach (var element in doc.RootElement.GetProperty("controls").EnumerateArray())
            {
                var control = element.Clone();
                if (!control.GetProperty("ok").GetBoolean()) throw new Exception("Banked CCEA control failed: " + control);
                int poll = control.GetProperty("poll").GetInt32();
                if (!controls.TryGetValue(poll, out var list)) controls[poll] = list = new();
                list.Add(control);
            }
        }
        int controlCount = controls.Values.Sum(v => v.Count);
        if (route.Count != declaredRows || controlCount != declaredControls || route.Count != 1399 || controlCount != 1213)
            throw new Exception($"CCEA bank cardinality {route.Count}/{declaredRows} rows, {controlCount}/{declaredControls} controls");
        var actualNonempty = route.Values.Where(r => r.GetProperty("side").EnumerateArray().Any(s => s.GetProperty("class").GetInt32() != 0))
            .Select(r => r.GetProperty("poll").GetInt32()).ToList();
        if (!declared.SequenceEqual(actualNonempty)) throw new Exception("CCEA nonempty poll list does not match the rows");

        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var source = SourcePoints(ReferenceFile("phases/city_phases.csv"));
        var player = game.Player;
        int lastPoll = Math.Max(route.Keys.Max(), Math.Max(wantedBoundary, 0));
        using var rowsOut = new StreamWriter(output);
        rowsOut.WriteLine("kind,poll,held,pressed,native,banked,verdict,clockPrefix,originalPrefix,note");
        void Row(string kind, int poll, string held, string pressed, string native, string expected, string verdict,
            string clock = "", string original = "", string note = "") =>
            rowsOut.WriteLine(string.Join(",", kind, poll, held, pressed, native, expected, verdict, clock, original, Safe(note)));
        int routeOk = 0, routeAll = 0, reproOk = 0, reproAll = 0, identityOk = 0, identityAll = 0, stableOk = 0, stableAll = 0;
        int clockOk = 0, clockAll = 0, pricedOk = 0, pricedAll = 0, fullBeforeOk = 0, fullBeforeAll = 0;
        int clockBeforeOk = 0, clockBeforeAll = 0, pricedBeforeOk = 0, pricedBeforeAll = 0;
        int geometryOk = 0, geometryAll = 0, ownerOk = 0, ownerAll = 0, inputOk = 0, inputAll = 0, comparatorOk = 0, comparatorAll = 0;
        int actorOk = 0, actorAll = 0, classGuardOk = 0, classGuardAll = 0, queueFreeOk = 0, queueFreeAll = 0;
        int boundary = -1; string boundaryReason = null;
        var blocked = new List<int>();
        string Snapshot()
        {
            string text = $"{player.State:X2};{player.Flags:X2};{player.CheckpointId:X2};{player.InvulnFrames:X2};{player.WallBlocked:X2};"
                + $"{player.X:X4};{player.Y:X4};{player.XFrac:X2};{player.XVelInt:X2};{player.XVelFrac:X2};"
                + $"{player.YFrac:X2};{player.YVelInt:X2};{player.YVelFrac:X2};{player.ScrollY:X2};{player.ScrollYRow:X2}";
            foreach (var s in player.Objects.Slots)
                text += $";{s.Active}:{s.Flags:X2}:{s.Behavior:X2}:{s.BehaviorParam:X2}:{s.X:X4}:{s.Y:X4}:{s.AnimNumber:X2}:{s.AnimFrame}:{s.AnimTimer}";
            return text;
        }
        bool CallSlice(byte callHeld, byte callPressed, out int callPrice, out string callWhy) =>
            player.TryMeasureReachedCceaSliceCycles(callHeld, callPressed, out callPrice, out callWhy);
        void VerdictRow(string rowKind, int rowPoll, byte rowHeld, byte rowPressed, bool rowAccepted, int rowPrice, string rowWhy, int rowExpected,
            ref int ok, ref int all, string note)
        {
            all++;
            bool rowExact = rowAccepted && rowPrice == rowExpected;
            if (rowExact) ok++;
            Row(rowKind, rowPoll, rowHeld.ToString("X2"), rowPressed.ToString("X2"), rowAccepted ? rowPrice.ToString() : "-1", rowExpected.ToString(),
                rowExact ? "exact" : "MISMATCH", "", "", note + (rowAccepted ? "" : "; native refusal=" + (rowWhy ?? "null")));
        }
        for (int poll = 1; poll <= lastPoll; poll++)
        {
            byte routeHeld = input[poll - 1];
            byte routePressed = (byte)(routeHeld & ~(poll == 1 ? 0 : input[poll - 2]));
            bool isRoute = route.TryGetValue(poll, out var row);
            int routeFullPrice = isRoute ? row.GetProperty("source").GetInt32() : -1;
            int routeSlice = isRoute ? row.GetProperty("slice").GetInt32() : -1;
            bool preAccepted = false; int prePrice = -1; string preWhy = null;
            if (isRoute)
            {
                // Original RAM identifies the banked expectation only. Never seed native state from it:
                // the two engines may legitimately be on different states at the same poll.
                string nativeContext = $"state={player.State:X2} X={player.X:X4} Y={player.Y:X4} XF={player.XFrac:X2} camera={player.ScrollYRow:X2}{player.ScrollY:X2}";
                string before = Snapshot();
                preAccepted = CallSlice(routeHeld, routePressed, out prePrice, out preWhy);
                if (!preAccepted && preWhy != null && preWhy.StartsWith("EB52 class outside"))
                {
                    var liveMap = player.TileMap;
                    var trace = new FixtureMap { Inner = liveMap };
                    player.TileMap = trace;
                    CallSlice(routeHeld, routePressed, out _, out _);
                    player.TileMap = liveMap;
                    if (trace.Queried.Count > 0)
                    {
                        long query = trace.Queried[^1];
                        int x = (int)(query >> 32), y = (int)(uint)query;
                        preWhy += $"; {nativeContext}; lastProbe={x:X4},{y:X4} class={liveMap.TypeAt(x, y)}";
                    }
                }
                stableAll++; if (Snapshot() == before) stableOk++;
                else Row("readOnly", poll, "", "", "", "", "MISMATCH", "", "", "pre-frame slice measure mutated player/slots");
                reproAll++;
                Row("reproducible", poll, routeHeld.ToString("X2"), routePressed.ToString("X2"), prePrice.ToString(), routeSlice.ToString(),
                    preAccepted && prePrice == routeSlice ? "exact" : "MISMATCH", "", "", "pre-frame slice refusal=" + (preWhy ?? "none"));
                if (preAccepted && prePrice == routeSlice) reproOk++;
            }
            if (controls.TryGetValue(poll, out var batch))
            {
                var side = row.GetProperty("side").EnumerateArray().Select(s => (
                    x: s.GetProperty("x").GetInt32(), y: s.GetProperty("y").GetInt32(),
                    point: s.GetProperty("point").GetInt32(), cell: s.GetProperty("cell").GetInt32(),
                    nibble: s.GetProperty("nibble").GetString())).ToArray();
                foreach (var control in batch)
                {
                    string kind = control.GetProperty("kind").GetString();
                    string variant = control.GetProperty("variant").GetString();
                    if (kind == "comparator")
                    {
                        comparatorAll++;
                        bool reject = Verdict(routeSlice, routeSlice + 1) == "MISMATCH";
                        if (reject) comparatorOk++;
                        Row("comparator", poll, "", "", (routeSlice + 1).ToString(), routeSlice.ToString(), reject ? "exact" : "MISMATCH",
                            "", "", "native comparator must reject banked slice+1");
                        continue;
                    }
                    if (kind == "synthetic-input")
                    {
                        byte held = routeHeld, pressed = routePressed;
                        byte checkpoint = player.CheckpointId, flags = player.Flags, wall = player.WallBlocked;
                        switch (variant)
                        {
                            case "no direction (A only)": held &= 0xFC; pressed = 0; break;
                            case "right+left uses right": held |= 3; pressed = 0; break;
                            case "left": held = (byte)((held & 0xFC) | 2); pressed = 0; break;
                            case "right": held = (byte)((held & 0xFC) | 1); pressed = 0; break;
                            case "$9E bit7 blocks": player.WallBlocked = 0x80; break;
                            case "fresh B -> CF3A": held |= 0x40; pressed = 0x40; break;
                            case "A released while falling: same price": held &= 0x7F; pressed = 0; break;
                            case "checkpoint 0E + flags 50 veto": player.CheckpointId = 0x0E; player.Flags = 0x50; break;
                            case "checkpoint 0E + flags 10 veto": player.CheckpointId = 0x0E; player.Flags = 0x10; break;
                            case "checkpoint 0E, route flags": player.CheckpointId = 0x0E; break;
                            default: throw new Exception("Unmapped CCEA input control " + variant);
                        }
                        bool accepted = CallSlice(held, pressed, out int price, out string why);
                        bool hasSlice = control.TryGetProperty("slice", out var slice) && slice.ValueKind != System.Text.Json.JsonValueKind.Null;
                        if (hasSlice)
                            VerdictRow("synthetic-input", poll, held, pressed, accepted, price, why, slice.GetInt32(), ref inputOk, ref inputAll, variant);
                        else
                        {
                            string required = variant switch
                            {
                                "no direction (A only)" => "CD16 no horizontal direction",
                                "$9E bit7 blocks" => "wall veto",
                                "checkpoint 0E + flags 50 veto" => "CCCA checkpoint0E facing veto",
                                "checkpoint 0E + flags 10 veto" => "CCCA checkpoint0E facing veto",
                                "fresh B -> CF3A" => "CC57 moving shot before reached CCEA slice",
                                _ => throw new Exception("Unmapped no-CCEA input control " + variant)
                            };
                            inputAll++;
                            bool refused = !accepted && why != null && (required == "wall veto"
                                ? why.Contains("wall veto") : why.StartsWith(required));
                            if (refused) inputOk++;
                            Row("synthetic-input", poll, held.ToString("X2"), pressed.ToString("X2"), accepted ? price.ToString() : "-1", "no CCEA",
                                refused ? "exact" : "MISMATCH", "", "", variant + "; required=" + required + "; got=" + (accepted ? "price" : why ?? "null"));
                        }
                        player.CheckpointId = checkpoint; player.Flags = flags; player.WallBlocked = wall;
                        continue;
                    }
                    if (kind == "synthetic-geometry")
                    {
                        bool classPattern = control.TryGetProperty("classes", out var classes);
                        bool zeroGeometry = !classPattern && variant.EndsWith("side 000 (all update)");
                        if (!classPattern && !zeroGeometry)
                        {
                            var cells = control.GetProperty("cells").EnumerateArray()
                                .Select(c => (cell: c[0].GetInt32(), nibble: c[1].GetString())).ToArray();
                            bool structuralLeft = variant.StartsWith("left ") || side[0].point >= 3;
                            bool routeLeft = side[0].point >= 3;
                            int structuralExpected = routeSlice;
                            byte structuralHeld = routeHeld, structuralPressed = routePressed;
                            if (structuralLeft != routeLeft)
                            {
                                string inputVariant = structuralLeft ? "left" : "right";
                                var inputControl = batch.Single(c => c.GetProperty("kind").GetString() == "synthetic-input"
                                    && c.GetProperty("variant").GetString() == inputVariant);
                                structuralExpected = inputControl.GetProperty("slice").GetInt32();
                                structuralHeld = (byte)((routeHeld & 0xFC) | (structuralLeft ? 2 : 1));
                                structuralPressed = (byte)(routePressed & 0xFC);
                            }
                            bool notDistinct = cells.Length == 3 && cells.Distinct().Count() < 3;
                            bool sameCells = structuralLeft != routeLeft || cells.SequenceEqual(side.Select(s => (s.cell, s.nibble)));
                            bool skipAccepted = CallSlice(structuralHeld, structuralPressed, out int skipPrice, out string skipWhy);
                            bool skipExact = notDistinct && sameCells && skipAccepted && skipPrice == structuralExpected;
                            geometryAll++; if (skipExact) geometryOk++;
                            Row("synthetic-geometry", poll, structuralHeld.ToString("X2"), structuralPressed.ToString("X2"),
                                skipAccepted ? skipPrice.ToString() : "-1", structuralExpected.ToString(), skipExact ? "exact" : "MISMATCH", "", "",
                                variant + $"; structural non-distinct={notDistinct} sameCells={sameCells}; live-map refusal=" + (skipWhy ?? "none"));
                            continue;
                        }
                        bool left = variant.StartsWith("left ") || side[0].point >= 3;
                        byte held = (byte)((routeHeld & 0xFC) | (left ? 2 : 1)), pressed = (byte)(routePressed & 0xFC);
                        byte timer = player.InvulnFrames;
                        player.InvulnFrames = timer != 0 ? timer : (byte)0x3C;
                        int nextLeft = (ushort)(player.X - 1 - ((player.XFrac - 0x80) < 0 ? 1 : 0));
                        var coordinates = side.Select(s => (x: left ? nextLeft - 12 : s.x, y: s.y)).ToArray();
                        var liveMap = player.TileMap;
                        var fake = new FixtureMap { Inner = liveMap };
                        for (int i = 0; i < 3; i++) fake.Add(coordinates[i].x, coordinates[i].y, classPattern ? classes[i].GetInt32() : 0);
                        player.TileMap = fake;
                        bool accepted = CallSlice(held, pressed, out int price, out string why);
                        player.TileMap = liveMap; player.InvulnFrames = timer;
                        int expected = classPattern ? control.GetProperty("want_slice").GetInt32() : control.GetProperty("slice").GetInt32();
                        var wantedQueries = coordinates.Select(c => FixtureMap.KeyOf(c.x, c.y)).ToArray();
                        bool sideReadsExact = fake.Queried.Count >= 3
                            && fake.Queried.Skip(fake.Queried.Count - 3).SequenceEqual(wantedQueries);
                        // Ground vertical may legally read an override before the horizontal slice. The final
                        // three map reads must nevertheless be exactly the three side probes, with no fallback.
                        bool mapExact = fake.Fallbacks == 0 && fake.Hits >= 3 && sideReadsExact;
                        geometryAll++;
                        bool exact = accepted && price == expected && mapExact;
                        if (exact) geometryOk++;
                        Row("synthetic-geometry", poll, held.ToString("X2"), pressed.ToString("X2"), accepted ? price.ToString() : "-1",
                            expected.ToString(), exact ? "exact" : "MISMATCH", "", "", variant + $"; overrideReads={fake.Hits} sideTail={sideReadsExact} fallbacks={fake.Fallbacks}; refusal=" + (why ?? "none"));
                        continue;
                    }
                    if (kind == "synthetic-owner")
                    {
                        ownerAll++;
                        if (control.TryGetProperty("delta", out var delta))
                        {
                            int enqueues = control.GetProperty("enqueues").GetInt32();
                            bool deltaExact = delta.GetInt32() == 15 * enqueues;
                            if (deltaExact) ownerOk++;
                            Row("synthetic-owner", poll, "", "", "hurt-refusal", delta.GetInt32().ToString(), deltaExact ? "exact" : "MISMATCH",
                                "", "", variant + "; native accept/busy cases above must both refuse at CCF4");
                            continue;
                        }
                        bool left = variant.StartsWith("left ") || side[0].point >= 3;
                        byte held = (byte)((routeHeld & 0xFC) | (left ? 2 : 1)), pressed = (byte)(routePressed & 0xFC);
                        byte timer = player.InvulnFrames; player.InvulnFrames = 0;
                        int nextLeft = (ushort)(player.X - 1 - ((player.XFrac - 0x80) < 0 ? 1 : 0));
                        var coordinates = side.Select(s => (x: left ? nextLeft - 12 : s.x, y: s.y)).ToArray();
                        var liveMap = player.TileMap;
                        var fake = new FixtureMap { Inner = liveMap };
                        for (int i = 0; i < 3; i++) fake.Add(coordinates[i].x, coordinates[i].y, i == 0 ? 4 : 0);
                        player.TileMap = fake;
                        bool accepted = CallSlice(held, pressed, out int price, out string why);
                        player.TileMap = liveMap; player.InvulnFrames = timer;
                        var wantedQueries = coordinates.Select(c => FixtureMap.KeyOf(c.x, c.y)).ToArray();
                        bool sideReadsExact = fake.Queried.Count >= 3
                            && fake.Queried.Skip(fake.Queried.Count - 3).SequenceEqual(wantedQueries);
                        bool mapExact = fake.Fallbacks == 0 && fake.Hits >= 3 && sideReadsExact;
                        bool exact = !accepted && why != null && why.StartsWith("CCF4 hurt") && mapExact;
                        if (exact) ownerOk++;
                        Row("synthetic-owner", poll, held.ToString("X2"), pressed.ToString("X2"), accepted ? price.ToString() : "-1", "CCF4 refusal",
                            exact ? "exact" : "MISMATCH", "", "", variant + $"; sideTail={sideReadsExact}; got=" + (accepted ? "price" : why ?? "null"));
                        continue;
                    }
                    throw new Exception("Unknown CCEA control kind " + kind);
                }
            }
            if (poll == declared[0])
            {
                // The horizontal tail has no audio-owner parameter at all.
                bool ordinaryAccepted = CallSlice(routeHeld, routePressed, out int ordinaryPrice, out string ordinaryWhy);
                queueFreeAll++; if (ordinaryAccepted && ordinaryPrice == routeSlice) queueFreeOk++;
                Row("ordinaryNeedsNoQueueOwner", poll, routeHeld.ToString("X2"), routePressed.ToString("X2"),
                    ordinaryAccepted ? ordinaryPrice.ToString() : "-1", routeSlice.ToString(), ordinaryAccepted && ordinaryPrice == routeSlice ? "exact" : "MISMATCH",
                    "", "", "ordinary horizontal tail must not invent an audio owner; refusal=" + (ordinaryWhy ?? "none"));
                var slots = player.Objects.Slots;
                var s1 = slots[1]; var s2 = slots[2];
                var saved1 = (s1.Active, s1.Flags, s1.Behavior, s1.BehaviorParam, s1.X, s1.Y);
                var saved2 = (s2.Active, s2.Flags, s2.Behavior, s2.BehaviorParam, s2.X, s2.Y);
                s1.Active = false; s2.Active = true; s2.Flags = 0x80; s2.BehaviorParam = 0x80; s2.X = player.X; s2.Y = player.Y;
                ordinaryAccepted = CallSlice(routeHeld, routePressed, out ordinaryPrice, out ordinaryWhy);
                (s1.Active, s1.Flags, s1.Behavior, s1.BehaviorParam, s1.X, s1.Y) = saved1;
                (s2.Active, s2.Flags, s2.Behavior, s2.BehaviorParam, s2.X, s2.Y) = saved2;
                actorAll++; bool actorExact = !ordinaryAccepted && ordinaryWhy == "F744 side actor contact"; if (actorExact) actorOk++;
                Row("actorCarryHit", poll, routeHeld.ToString("X2"), routePressed.ToString("X2"), ordinaryAccepted ? ordinaryPrice.ToString() : "-1", "F744 refusal",
                    actorExact ? "exact" : "MISMATCH", "", "", "slot-2 carry-set contact must refuse, got=" + (ordinaryAccepted ? "price" : ordinaryWhy ?? "null"));
                var liveMap = player.TileMap;
                var actorSide = row.GetProperty("side").EnumerateArray().Select(s => (
                    x: s.GetProperty("x").GetInt32(), y: s.GetProperty("y").GetInt32(), point: s.GetProperty("point").GetInt32())).ToArray();
                foreach (int cls in new[] { 5, 8 })
                {
                    var fake = new FixtureMap { Inner = liveMap };
                    foreach (var s in actorSide) fake.Add(s.x, s.y, s.point == actorSide[0].point ? cls : 0);
                    player.TileMap = fake;
                    ordinaryAccepted = CallSlice(routeHeld, routePressed, out ordinaryPrice, out ordinaryWhy);
                    player.TileMap = liveMap;
                    classGuardAll++; bool exact = !ordinaryAccepted && ordinaryWhy != null && ordinaryWhy.StartsWith("EB52 class outside"); if (exact) classGuardOk++;
                    Row("unsupportedClass", poll, routeHeld.ToString("X2"), routePressed.ToString("X2"), ordinaryAccepted ? ordinaryPrice.ToString() : "-1",
                        cls.ToString(), exact ? "exact" : "MISMATCH", "", "", "class " + cls + " must refuse, got=" + (ordinaryAccepted ? "price" : ordinaryWhy ?? "null"));
                }
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (boundary < 0 && poll >= 1924 && game.LastClockBodyPrefixCycles < 0 && game.LastClockBodyPrefixUnsupported == "CAFC player")
            { boundary = poll; boundaryReason = player.PlayerDispatchTimingUnsupported; }
            bool havePoints = source.TryGetValue(poll, out var points) && points.ContainsKey("CABB") && points.ContainsKey("FECF");
            int originalPrefix = havePoints ? (int)(points["CABB"][0] - points["FECF"][0]) : -1;
            if (havePoints && game.LastClockBodyPrefixCycles >= 0)
            {
                clockAll++; if (game.LastClockBodyPrefixCycles == originalPrefix) clockOk++;
                if (boundary < 0 || poll < boundary)
                {
                    clockBeforeAll++; if (game.LastClockBodyPrefixCycles == originalPrefix) clockBeforeOk++;
                }
            }
            if (!isRoute) continue;
            routeAll++; identityAll++;
            bool identity = game.HeldP1 == routeHeld && game.PressedP1 == routePressed;
            if (identity) identityOk++;
            if (preAccepted && prePrice == routeSlice) routeOk++;
            Row("route-ccea", poll, routeHeld.ToString("X2"), game.PressedP1.ToString("X2"), preAccepted ? prePrice.ToString() : "-1", routeSlice.ToString(),
                preAccepted && prePrice == routeSlice ? "exact" : "MISMATCH", game.LastClockBodyPrefixCycles.ToString(), originalPrefix.ToString(),
                $"side={row.GetProperty("side_cycles").GetInt32()} inputIdentity={identity} sliceRefusal={preWhy ?? "none"}");

            int nativeFull = player.LastPlayerDispatchCycles;
            bool fullRequired = boundary < 0 || poll < boundary;
            if (fullRequired)
            {
                fullBeforeAll++;
                if (nativeFull == routeFullPrice) fullBeforeOk++;
            }
            string fullVerdict = nativeFull == routeFullPrice ? "exact" : fullRequired ? "MISMATCH" : "diagnostic-refusal";
            Row("route-full", poll, routeHeld.ToString("X2"), game.PressedP1.ToString("X2"), nativeFull.ToString(), routeFullPrice.ToString(),
                fullVerdict, game.LastClockBodyPrefixCycles.ToString(), originalPrefix.ToString(),
                "full-frame diagnostic; refusal=" + (player.PlayerDispatchTimingUnsupported ?? "none"));
            if (game.LastClockBodyPrefixCycles >= 0)
            {
                pricedAll++; if (game.LastClockBodyPrefixCycles == originalPrefix) pricedOk++;
                if (fullRequired)
                {
                    pricedBeforeAll++; if (game.LastClockBodyPrefixCycles == originalPrefix) pricedBeforeOk++;
                }
            }
            else if (boundary >= 0 && poll >= boundary) blocked.Add(poll);
        }
        Console.WriteLine("banked pass " + banked + " sha256 " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(banked))).ToLowerInvariant());
        Console.WriteLine("ccea gate: routeSlice=" + Report(routeOk, routeAll) + " fullFrameBeforeFirstRefusal=" + Report(fullBeforeOk, fullBeforeAll)
            + " routeClockBeforeFirstRefusal=" + Report(pricedBeforeOk, pricedBeforeAll)
            + " routeClockDiagnostic=" + Report(pricedOk, pricedAll)
            + " clockBeforeFirstRefusal=" + Report(clockBeforeOk, clockBeforeAll)
            + " everyClockPrefixDiagnostic=" + Report(clockOk, clockAll) + " reproducible=" + Report(reproOk, reproAll)
            + " inputIdentity=" + Report(identityOk, identityAll) + " readOnly=" + Report(stableOk, stableAll)
            + " syntheticGeometry=" + Report(geometryOk, geometryAll) + " syntheticOwner=" + Report(ownerOk, ownerAll)
            + " syntheticInput=" + Report(inputOk, inputAll) + " comparator=" + Report(comparatorOk, comparatorAll)
            + " actorCarryHit=" + Report(actorOk, actorAll) + " unsupportedClasses=" + Report(classGuardOk, classGuardAll)
            + " ordinaryNeedsNoQueueOwner=" + Report(queueFreeOk, queueFreeAll));
        Console.WriteLine("first CAFC refusal at or after poll 1924: " + boundary + ", reason " + (boundaryReason ?? "none"));
        Console.WriteLine("route polls the clock could not price at/after its first refusal: " + blocked.Count + "; first=" + string.Join(";", blocked.Take(12)));
        bool pass = routeAll == 1399 && routeOk == routeAll && reproAll == routeAll && reproOk == reproAll
            && identityAll == routeAll && identityOk == identityAll && stableAll == routeAll && stableOk == stableAll
            && fullBeforeAll > 0 && fullBeforeOk == fullBeforeAll && pricedBeforeAll > 0 && pricedBeforeOk == pricedBeforeAll
            && clockBeforeAll > 0 && clockBeforeOk == clockBeforeAll
            && geometryAll == 545 && geometryOk == geometryAll && ownerAll == 111 && ownerOk == ownerAll
            && inputAll == 490 && inputOk == inputAll && comparatorAll == 67 && comparatorOk == comparatorAll
            && actorAll == 1 && actorOk == 1 && classGuardAll == 2 && classGuardOk == 2 && queueFreeAll == 1 && queueFreeOk == 1
            && boundary > 0 && boundaryReason != null && (wantedBoundary < 0 || boundary == wantedBoundary);
        Console.WriteLine("ccea gate " + (pass ? "PASS" : "FAIL") + " output=" + output);
        Environment.ExitCode = pass ? 0 : 1;
    }

    /// <summary>Read the real Core palette model beside original records on the same pre-input poll.
    /// The original bytes are observations only; they never seed or drive the native game.</summary>
    static void PaletteProfile(string[] args)
    {
        if (args.Length != 4) throw new ArgumentException("paletteprofile needs <first> <last> <out.csv>");
        int first = int.Parse(args[1]), last = int.Parse(args[2]);
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (first < 2 || last < first || last >= input.Length)
            throw new ArgumentException("Need 2 <= first <= last < input length, including real predecessor/successor samples");
        string originalPath = SessionFile("replay1/buffers.bin");
        using var original = File.OpenRead(originalPath);
        if (original.Length != (long)input.Length * 4384)
            throw new InvalidDataException("Original capture length must equal input length * 4384");
        string output = Output(args[3]);
        var (game, flow) = NewGame();
        var ramRecord = new byte[4384];
        var mirror = new byte[32]; var source = new byte[32];
        using (var rows = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write)))
        {
            rows.WriteLine("poll,nativeState,nativeX,nativeY,original18,native18,original0300,native0300,original0320,native0320,original3f00,native3f00");
            for (int poll = 1; poll <= last + 1; poll++)
            {
                if (poll >= first - 1)
                {
                    original.Position = (poll - 1L) * 4384;
                    original.ReadExactly(ramRecord);
                    game.GetPaletteModel(mirror, source);
                    rows.WriteLine(string.Join(",", poll, game.Player.State.ToString("X2"), game.Player.X, game.Player.Y,
                        ramRecord[0x18].ToString("X2"), game.PaletteUploadFlag.ToString("X2"),
                        Convert.ToHexString(ramRecord.AsSpan(0x300, 32)), Convert.ToHexString(mirror),
                        Convert.ToHexString(ramRecord.AsSpan(0x320, 32)), Convert.ToHexString(source),
                        Convert.ToHexString(ramRecord.AsSpan(4352, 32)), Convert.ToHexString(game.Ppu.PaletteRam)));
                }
                game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            }
        }
        original.Position = 0;
        string originalSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(original)).ToLowerInvariant();
        string inputSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant();
        Console.WriteLine($"paletteprofile samples={last - first + 3} pre-input polls={first - 1}..{last + 1} inputSha={inputSha} originalSha={originalSha} output={output}");
        Console.WriteLine("Scope: observed palette/model bytes only; no CPU write or C059 invocation count, no state seed or original-to-port equivalence claim.");
    }

    /// <summary>ZERO-46 full-record exporter. Replays any available route input from reset and writes,
    /// for every poll, the same 4384-byte record the existing stand comparator reads
    /// (RAM 2048 + NT 2048 + OAM 256 + PAL 32) through the existing WriteStandRecord, using the same
    /// pre-frame convention as "clock". Port-to-port regression only: no original bytes are read here,
    /// and the record carries zero-page audio state, not synthesised PCM.</summary>
    static void Buffers(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("buffers needs FRAMES or FIRST..LAST and OUT.csv");
        var bounds = args[1].Split("..", StringSplitOptions.None);
        bool slice = bounds.Length == 2;
        int first = slice ? int.Parse(bounds[0]) : 1;
        int last = int.Parse(bounds[^1]);
        if (bounds.Length > 2 || first < 1 || last < first) throw new ArgumentException("Invalid buffer poll range");
        int frames = last - first + 1;
        string output = Output(args.Length > 2 ? args[2] : Path.Combine(OutputRoot, "buffers_column.csv"));
        // Optional sparse framebuffer samples verify an identified Player build against this Core.
        // These are native 256x240 NES palette indices, captured at the same pre-input boundary.
        var captures = args.Length > 3 ? args[3].Split(',').Select(int.Parse).ToHashSet() : new HashSet<int>();
        if (captures.Any(poll => poll < first || poll > last)) throw new ArgumentException("Capture poll outside export range");
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (slice ? input.Length < last : input.Length != frames)
            throw new ArgumentException("Session input is " + input.Length + " bytes, requested " + args[1]);
        string inputSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant();
        string directory = Path.ChangeExtension(output, null);
        if (Directory.Exists(directory)) throw new IOException("Buffer directory exists; use a new output path: " + directory);
        Directory.CreateDirectory(directory);
        string records = Path.Combine(directory, "buffers.bin");
        bool captureCollision = args.Length > 4 && args[4] == "collision-window";
        bool captureFrames = args.Length > 4 && args[4] == "frame-stream";
        using var indexedFile = captureFrames ? File.Create(Path.Combine(directory, "frames.indices.gz")) : null;
        using var indexed = captureFrames ? new System.IO.Compression.GZipStream(indexedFile,
            System.IO.Compression.CompressionLevel.Fastest) : null;
        using var pictures = captureFrames ? new BinaryWriter(indexed) : null;
        if (pictures != null)
        {
            pictures.Write("DWIX1"u8);
            pictures.Write(first);
            pictures.Write(last);
        }
        using var collision = captureCollision ? File.Create(Path.Combine(directory, "collision.bin")) : null;
        using var flowState = args.Length > 4 && args[4] == "flow-state"
            ? new StreamWriter(Path.Combine(directory, "flow.csv")) : null;
        flowState?.WriteLine("poll,completedFlag,lastSoundId,controllerReads");
        using var vram = args.Length > 4 && args[4] == "vram-queue"
            ? File.Create(Path.Combine(directory, "vram-queue.bin")) : null;
        byte[] emptyWindow = captureCollision ? new byte[256] : null;
        using (var file = new BinaryWriter(File.Create(records)))
        {
            var ram = new byte[2048];
            for (int poll = 1; poll <= last; poll++)
            {
                if (poll >= first)
                {
                    WriteStandRecord(game, flow, ram, file);
                    flowState?.WriteLine($"{poll},{flow.World.GameCompletedFlag},{game.AudioLastId},{game.InputPollCount}");
                    if (vram != null)
                    {
                        var queue = game.NativeVram;
                        vram.WriteByte(queue.Pending);
                        vram.WriteByte(queue.TilesAwaitingPublication ? (byte)1 : (byte)0);
                        vram.Write(queue.Bytes);
                        vram.Write(queue.Attributes);
                    }
                    if (collision != null)
                        collision.Write(game.TileMap == null ? emptyWindow.AsSpan() : game.TileMap.CollisionWindow);
                    if (pictures != null) pictures.Write(game.Framebuffer);
                    if (captures.Contains(poll)) File.WriteAllBytes(Path.Combine(directory, "frame_" + poll + ".indices"), game.Framebuffer);
                }
                game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            }
        }
        long bytes = new FileInfo(records).Length;
        if (bytes != (long)frames * 4384) throw new Exception("Record size " + bytes + " != frames*4384");
        using var contents = File.OpenRead(records);
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(contents)).ToLowerInvariant();
        using var rows = new StreamWriter(output);
        rows.WriteLine("frames,recordBytes,bytes,sha256,inputSha256,input,revision" + (slice ? ",firstPoll,lastPoll" : ""));
        rows.WriteLine(string.Join(",", frames, 4384, bytes, sha, inputSha, Safe(Session), Safe(Revision())) + (slice ? $",{first},{last}" : ""));
        Console.WriteLine("buffers " + records + " frames=" + frames + " bytes=" + bytes + " sha256=" + sha);
    }

    /// <summary>Revision stamped by <c>--revision</c>; a generated baseline copy has no Git metadata of
    /// its own, so the caller must name the revision it was extracted from. Only a tree that really is
    /// a checkout falls back to <c>git rev-parse</c>, and an override always wins.</summary>
    static string Revision()
    {
        if (!string.IsNullOrEmpty(RevisionOverride)) return RevisionOverride;
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo("git", "rev-parse HEAD")
            { WorkingDirectory = ProjectRoot, RedirectStandardOutput = true, UseShellExecute = false };
            using var process = System.Diagnostics.Process.Start(info);
            string text = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return text.Length == 40 ? text : "";
        }
        catch { return ""; }
    }

    /// <summary>Pair-level sanity before any byte comparison: both sides must hold at least one whole
    /// 4384-byte record and the same number of them, so a missing tail, an empty export or an extra
    /// complete record fails as a length error instead of silently comparing fewer frames.</summary>
    static void ValidateRecordPair(long beforeLength, long afterLength)
    {
        if (beforeLength == 0 || afterLength == 0)
            throw new Exception("Empty record stream: before=" + beforeLength + " after=" + afterLength + " bytes");
        if (beforeLength != afterLength)
            throw new Exception("Record length differs: " + beforeLength + " vs " + afterLength +
                " (" + (Math.Abs(afterLength - beforeLength) % 4384 == 0
                    ? (Math.Abs(afterLength - beforeLength) / 4384) + " whole record(s) extra"
                    : "not a whole number of records") + ")");
        if (beforeLength % 4384 != 0) throw new Exception("Truncated record stream: " + beforeLength + " bytes is not a multiple of 4384");
    }

    /// <summary>Strict record comparison over any two streams: rejects an empty stream, a length that is
    /// not a whole number of 4384-byte records; otherwise reports the first mismatch (poll, byte offset,
    /// section, before/after value) plus per-section diff counts.</summary>
    static (long records, long diffRecords, long diffBytes, string first) CompareRecords(
        Stream before, Stream after, long length, StreamWriter report)
    {
        if (length == 0) throw new Exception("Empty record stream: 0 bytes");
        if (length % 4384 != 0) throw new Exception("Truncated record stream: " + length + " bytes is not a multiple of 4384");
        const int ram = 2048, nt = 2048, oam = 256, pal = 32;
        long records = length / 4384, diffRecords = 0, diffBytes = 0;
        string first = "";
        var left = new byte[4384]; var right = new byte[4384];
        for (long index = 0; index < records; index++)
        {
            before.Position = index * 4384; after.Position = index * 4384;
            before.ReadExactly(left); after.ReadExactly(right);
            if (left.AsSpan().SequenceEqual(right)) continue;
            diffRecords++;
            for (int offset = 0; offset < 4384; offset++)
            {
                if (left[offset] == right[offset]) continue;
                diffBytes++;
                string section = offset < ram ? "RAM" : offset < ram + nt ? "NT" : offset < ram + nt + oam ? "OAM" : "PAL";
                if (first == "") first = "poll" + (index + 1) + " offset" + offset + " " + section + " " +
                    left[offset].ToString("X2") + "->" + right[offset].ToString("X2");
                report?.WriteLine((index + 1) + "," + offset + "," + section + "," + left[offset].ToString("X2") + "," + right[offset].ToString("X2"));
            }
        }
        return (records, diffRecords, diffBytes, first);
    }

    static void BufferDiff(string[] args)
    {
        if (args.Length < 3) throw new ArgumentException("bufdiff needs <before.bin> <after.bin> [out.csv]");
        string beforePath = Path.GetFullPath(args[1]), afterPath = Path.GetFullPath(args[2]);
        if (!File.Exists(beforePath)) throw new FileNotFoundException("Missing baseline record file", beforePath);
        if (!File.Exists(afterPath)) throw new FileNotFoundException("Missing after record file", afterPath);
        long beforeLength = new FileInfo(beforePath).Length, afterLength = new FileInfo(afterPath).Length;
        ValidateRecordPair(beforeLength, afterLength);
        string output = args.Length > 3 ? Output(args[3]) : null;
        using var report = output == null ? null : new StreamWriter(output);
        if (report != null) report.WriteLine("poll,offset,section,before,after");
        using var a = File.OpenRead(beforePath); using var b = File.OpenRead(afterPath);
        var result = CompareRecords(a, b, beforeLength, report);
        string shaA = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(beforePath))).ToLowerInvariant();
        string shaB = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(afterPath))).ToLowerInvariant();
        Console.WriteLine($"bufdiff records={result.records} diffRecords={result.diffRecords} diffBytes={result.diffBytes} " +
            $"first={result.first} beforeSha={shaA} afterSha={shaB} bytes={beforeLength}");
        if (result.diffRecords != 0) { Console.Error.WriteLine("bufdiff FAIL: port-to-port records differ"); Environment.ExitCode = 1; }
        else Console.WriteLine("bufdiff PASS: every exported byte identical");
    }

    /// <summary>Detector controls for the record comparator. Derived in memory from one real record
    /// file so no stray mutated evidence is left behind: a missing file, a truncated stream, a changed
    /// OAM byte and a changed PAL byte must be rejected/named, and the file against itself must pass.</summary>
    static void BufferControls(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("bufcontrols needs <records.bin>");
        string path = Path.GetFullPath(args[1]);
        byte[] data = File.ReadAllBytes(path);
        int failures = 0;
        void Check(string name, bool ok, string detail)
        {
            Console.WriteLine("control " + name + ": " + (ok ? "OK" : "FAIL") + " " + detail);
            if (!ok) failures++;
        }
        using (var self = new MemoryStream(data))
        using (var same = new MemoryStream((byte[])data.Clone()))
        {
            var ok = CompareRecords(self, same, data.Length, null);
            Check("identical-must-pass", ok.diffRecords == 0 && ok.diffBytes == 0, "records=" + ok.records + " diffBytes=" + ok.diffBytes);
        }
        bool missingRejected = false; string missingDetail = "opened";
        try { using var missing = File.OpenRead(path + ".absent"); missing.Close(); }
        catch (FileNotFoundException) { missingRejected = true; missingDetail = "FileNotFound"; }
        catch (Exception error) { missingRejected = true; missingDetail = error.GetType().Name; }
        Check("missing-file", missingRejected, missingDetail);
        Check("reference-file-shaped", data.Length > 0 && data.Length % 4384 == 0, "length=" + data.Length + " records=" + data.Length / 4384);

        // Length/pair controls run on in-memory slices of the same comparator; no mutated large files.
        bool Rejected(Action action)
        {
            try { action(); return false; } catch (Exception) { return true; }
        }
        Check("empty-pair", Rejected(() => ValidateRecordPair(0, 0)), "empty both sides must throw");
        Check("empty-vs-records", Rejected(() => ValidateRecordPair(0, data.Length)), "empty before a full export must throw");
        Check("records-vs-empty", Rejected(() => ValidateRecordPair(data.Length, 0)), "empty after a full export must throw");
        Check("extra-complete-record", Rejected(() => ValidateRecordPair(data.Length, data.Length + 4384)), "one extra whole record must throw");
        Check("missing-complete-record", Rejected(() => ValidateRecordPair(data.Length, data.Length - 4384)), "one dropped whole record must throw");
        Check("truncated-pair", Rejected(() => ValidateRecordPair(data.Length, data.Length - 1)), "off-by-one tail must throw");
        Check("unaligned-self", Rejected(() => { using var a = new MemoryStream(data); using var b = new MemoryStream(data); CompareRecords(a, b, data.Length - 1, null); }), "unaligned length must throw");
        Check("empty-stream-compare", Rejected(() => { using var a = new MemoryStream(); using var b = new MemoryStream(); CompareRecords(a, b, 0, null); }), "zero-byte compare must throw");

        var truncated = new byte[data.Length - 1];
        Array.Copy(data, truncated, truncated.Length);
        bool truncatedRejected = false; string truncatedDetail = "accepted";
        try { using var a = new MemoryStream(truncated); using var b = new MemoryStream(truncated); CompareRecords(a, b, truncated.Length, null); }
        catch (Exception error) { truncatedRejected = true; truncatedDetail = error.Message.Substring(0, Math.Min(52, error.Message.Length)); }
        Check("truncated-record", truncatedRejected, truncatedDetail);

        // A relevant change on exactly one poll must be found and named, not averaged away.
        foreach (var (name, offset) in new[] { ("changed-oam-byte", 2048 + 2048 + 8), ("changed-pal-byte", 2048 + 2048 + 256 + 1), ("changed-nt-byte", 2048 + 5), ("changed-ram-byte", 0x4D0) })
        {
            var mutated = (byte[])data.Clone();
            mutated[offset] ^= 0xFF;
            using var a = new MemoryStream(data); using var b = new MemoryStream(mutated);
            var result = CompareRecords(a, b, data.Length, null);
            Check(name, result.diffRecords == 1 && result.diffBytes == 1 && result.first.Contains("poll1 offset" + offset), result.first);
        }
        Console.WriteLine(failures == 0 ? "bufcontrols PASS" : "bufcontrols FAIL " + failures);
        if (failures != 0) Environment.ExitCode = 1;
    }

    /// <summary>Bound through reflection for the same reason as Measure09: a revision that does not
    /// have the card-release owner or the prefix assembler must fail loudly, not pass quietly.</summary>
    static readonly MethodInfo PrefixMethod =
        typeof(DarkwingGame).GetMethod("MeasureClockBodyPrefix", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly MethodInfo CardOwnerMethod =
        typeof(PlayerCore).GetMethod("BeginCardContinuationTiming", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo CardWaitField = typeof(PlayerCore).GetField("_cardWait", BindingFlags.Instance | BindingFlags.NonPublic);
    static readonly FieldInfo CardPhaseField = typeof(PlayerCore).GetField("_cardPhase", BindingFlags.Instance | BindingFlags.NonPublic);

    static (int price, string why) MeasurePrefix(DarkwingGame game)
    {
        if (PrefixMethod == null) throw new InvalidOperationException("MeasureClockBodyPrefix is absent from this revision");
        var argv = new object[] { null };
        return ((int)PrefixMethod.Invoke(game, argv), (string)argv[0]);
    }

    static void MeasureCardOwner(PlayerCore player)
    {
        if (CardOwnerMethod == null) throw new InvalidOperationException("BeginCardContinuationTiming is absent from this revision");
        CardOwnerMethod.Invoke(player, null);
    }

    /// <summary>The native prices the body-prefix assembler adds, after the common 6 + hook + 18 and
    /// the owner span: [0] DA70 scroll, [1] 8090 spawn, [2] EDF1 zone, [3] palette service,
    /// [4] bank 6 script, [5] bank 1 script, [6] environment tail.</summary>
    static int[] PrefixParts(DarkwingGame game, PlayerCore player)
    {
        var enemies = game.Enemies;
        return new[]
        {
            player.LastScrollServiceCycles, game.Objects.LastPlacementSpawnCycles, game.LastZoneServiceCycles,
            game.TryMeasurePaletteServiceCycles(0, 0, out int palette, out _) ? palette : -1,
            enemies?.LastBank6ScriptCycles ?? -1, enemies?.LastBank1ScriptCycles ?? -1,
            game.TileMap == null ? -1 : EnvironmentTail(game, out _)
        };
    }

    static string PartsText(string label, int[] parts) => label + " scroll=" + parts[0] + " spawn=" + parts[1] +
        " zone=" + parts[2] + " palette=" + parts[3] + " bank6=" + parts[4] + " bank1=" + parts[5] + " tail=" + parts[6];

    /// <summary>ZERO-52 focused controls for the owner of the body prefix on the frame the mission
    /// intro card releases. Positive: on that frame the assembled C# prefix equals the original
    /// $CABB−$FECF, and $LastCardResumeCycles + 12 equals the original $CA59−$FECF — the common
    /// 6 + hook + 18 appears once, because a doubled prefix would miss 4986 by 549.
    ///
    /// The negatives are asserted as three separate things, because ZERO-51 showed that bundling them
    /// into one "refused" verdict proves nothing: on the release frame the pre-frame probe always
    /// refuses with a foreign reason (the mission head never ran on the previous hold frame, so
    /// $LastMissionHeadCycles is still −1), which masked any price or cause a broken guard produced.
    /// Family A (the real release frame) therefore asserts the continuation flag, the guard's own
    /// refusal text and the continuation span the owner computed, per shape, and records the assembler
    /// refusal as the known stale-head mask instead of counting it as evidence.
    /// Family B (an ordinary pre-frame whose untouched head branch the assembler priced without any
    /// refusal, i.e. every component it consumed is valid) asserts the choice itself: with a
    /// release-shaped owner the assembler must move off head + 6 + player onto the continuation span,
    /// and for each withdrawn shape it must charge exactly the untouched head price. Here the ordinary
    /// branch is not a failure — per contract it legitimately owns the frame — so the expectation is a
    /// specific number, and a hold span that leaked into the body would change that number.
    /// Control: the next poll is ordinary, still priced by head + 6 + player, and still equals the
    /// original. No source price is fed to the game and no poll number selects a branch.</summary>
    static void CardRelease(string[] args)
    {
        string output = Output(args.Length > 1 ? args[1] : Path.Combine(OutputRoot, "card_release_controls.csv"));
        int replayTo = args.Length > 2 ? int.Parse(args[2]) : 2125;
        int first = args.Length > 3 ? int.Parse(args[3]) : 2110;
        int last = args.Length > 4 ? int.Parse(args[4]) : 2125;
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != 29360 || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant() != "510925941e2397b6d86aae459cbd4dde291a6574963a01b104f5f7d3b88a9100")
            throw new Exception("Unexpected city input");
        var player = game.Player;
        var source = SourcePoints(ReferenceFile("phases/city_phases.csv"));
        long Point(int poll, string pc) => source.TryGetValue(poll, out var map) && map.TryGetValue(pc, out var list) ? list[0] : -1;
        using var rows = new StreamWriter(output);
        rows.WriteLine("poll,preWait,preState,preCardPhase,world,weapon,continuation,cardWhy,released,resume,hook,head,player," +
            "prefixPre,prefixWhyPre,prefixFrame,origCa59,verdictCa59,origCabb,verdictCabb,tailPre,tailFrame,timedThisFrame," +
            "controls,ownerSelection,validContextControls");
        int releaseFrames = 0, releaseFramesPriced = 0, releaseCa59Exact = 0, releaseCabbExact = 0, releaseNoPhase = 0;
        int ordinaryPolls = 0, ordinaryExact = 0, holdUntimed = 0, holdViolations = 0, negativeRefusals = 0, negativesExpected = 0;
        int ownerSpans = 0, anchorExact = 0, frameCabbExact = 0, preFrameDeltaExact = 0, preFrameDeltaOther = 0;
        // Family A on the release frame: three separate assertions per shape, plus the mask record.
        int negativeFlags = 0, negativeReasons = 0, negativeSpans = 0, negativeMasked = 0;
        // Family B on a poll whose untouched head branch is fully priced by the assembler itself.
        int validPolls = 0, validSelected = 0, validNegatives = 0, validFlags = 0, validReasons = 0, validSpans = 0,
            validPrices = 0, validLeaks = 0, validLeaksExpected = 0;
        var controlProblems = new List<string>();
        string ownerNote = "";
        var releaseLog = new List<string>();
        for (int poll = 1; poll <= replayTo; poll++)
        {
            bool gate = poll >= first && poll <= last;
            byte waitBefore = (byte)CardWaitField.GetValue(player);
            byte stateBefore = player.State, worldBefore = player.WorldId, weaponBefore = player.WeaponSelected;
            bool phaseBefore = (bool)CardPhaseField.GetValue(player);
            int timedBefore = game.Clock.TimedPasses;
            var negatives = new List<string>();
            var validRows = new List<string>();
            int prefixPre = -1, resume = -1, tailPre = -1; string prefixWhyPre = null;
            string ownerSelection = "skip";
            void Restore()
            {
                CardWaitField.SetValue(player, waitBefore);
                player.State = stateBefore; player.WorldId = worldBefore; player.WeaponSelected = weaponBefore;
                CardPhaseField.SetValue(player, phaseBefore);
            }
            bool ownerPre = false;
            int[] preParts = null;
            if (gate)
            {
                MeasureCardOwner(player);
                (prefixPre, prefixWhyPre) = MeasurePrefix(game);
                resume = game.LastCardResumeCycles;
                tailPre = game.TileMap == null ? -1 : EnvironmentTail(game, out _);
                preParts = PrefixParts(game, player);
                // The negatives only mean something where the untouched owner is actually released:
                // on an ordinary poll withdrawing the card owner legitimately leaves the head + 6 +
                // player span, so a refusal there would be an artefact of the probe, not a control.
                ownerPre = player.LastCardContinuationReleased;
                int headSpan = game.LastMissionHeadCycles, playerSpan = player.LastPlayerDispatchCycles;
                const string ReleaseContextRefusal = "D554 mission release context";
                // name, perturbation, and what the real source contract owes for it: the guard's own
                // refusal text and the continuation span the owner leaves behind (61 = 2+4+6+49 is the
                // measured hold span, which must stay out of the body; −1 means nothing was priced).
                var shapes = new (string name, Action perturb, string guardReason, int span)[]
                {
                    ("holdWait2", () => CardWaitField.SetValue(player, (byte)2), null, 61),
                    ("holdWait20", () => CardWaitField.SetValue(player, (byte)0x14), null, 61),
                    ("worldId7", () => player.WorldId = 7, ReleaseContextRefusal, -1),
                    ("weapon4", () => player.WeaponSelected = 4, ReleaseContextRefusal, -1),
                    ("wait0", () => CardWaitField.SetValue(player, (byte)0), null, -1),
                    ("state0B", () => player.State = 0x0B, null, -1),
                    ("cardPhaseOff", () => CardPhaseField.SetValue(player, false), null, -1),
                };
                void ReleaseFrameControl(string name, Action perturb, string guardReason, int span)
                {
                    if (!ownerPre) return;
                    negativesExpected++;
                    perturb();
                    MeasureCardOwner(player);
                    var (price, why) = MeasurePrefix(game);
                    bool released = player.LastCardContinuationReleased;
                    string actualReason = player.CardTimingUnsupported;
                    int actualSpan = player.LastCardContinuationCycles;
                    Restore();
                    bool flagOk = !released, reasonOk = actualReason == guardReason, spanOk = actualSpan == span;
                    if (flagOk) negativeFlags++;
                    if (reasonOk) negativeReasons++;
                    if (spanOk) negativeSpans++;
                    if (flagOk && reasonOk && spanOk) negativeRefusals++;
                    else controlProblems.Add("release-frame@" + poll + " " + name + " flag=" + released +
                        " reason=" + (actualReason ?? "-") + " span=" + actualSpan);
                    // ZERO-51: on this frame the assembler refuses for a foreign reason - the previous
                    // frame was a hold, so the head it would fall back to is still −1. Recorded, never
                    // counted as proof; the price proof lives in the fully valid poll below.
                    if (price < 0 && why == "CAE2 head") negativeMasked++;
                    negatives.Add(name + "=flag:" + (flagOk ? "ok" : "BAD(" + released + ")") +
                        ",reason:" + (reasonOk ? "ok" : "BAD(" + (actualReason ?? "-") + ")") +
                        ",span:" + (spanOk ? span : "BAD(" + actualSpan + ")") +
                        ",assembler=" + price + "(" + (why ?? "-") + ")");
                }
                // The assembler's own head branch priced this pre-frame without naming any refusal, which
                // is its attestation that every component it consumed is valid. Only the owner it selects
                // can move the price, so each shape below is decided by the guard or by the owner choice.
                bool fullyValid = !ownerPre && prefixPre >= 0 && prefixWhyPre == null
                    && headSpan >= 0 && playerSpan >= 0 && worldBefore <= 6 && weaponBefore <= 3;
                if (fullyValid)
                {
                    validPolls++;
                    void ReleaseShape(byte wait)
                    {
                        player.State = 0x09; CardPhaseField.SetValue(player, true); CardWaitField.SetValue(player, wait);
                    }
                    ReleaseShape(1);
                    MeasureCardOwner(player);
                    var (contPrice, contWhy) = MeasurePrefix(game);
                    int contSpan = player.LastCardContinuationCycles;
                    bool contReleased = player.LastCardContinuationReleased;
                    Restore();
                    int expected = prefixPre - headSpan - 6 - playerSpan + contSpan;
                    bool stable = game.LastMissionHeadCycles == headSpan && player.LastPlayerDispatchCycles == playerSpan;
                    bool selected = contReleased && contSpan > 0 && contWhy == null && contPrice == expected
                        && contPrice != prefixPre && stable;
                    if (selected) validSelected++;
                    else controlProblems.Add("owner-selection@" + poll + " price=" + contPrice + " expected=" + expected +
                        " headPrice=" + prefixPre + " span=" + contSpan + " released=" + contReleased +
                        " why=" + (contWhy ?? "-") + " stable=" + stable);
                    ownerSelection = (selected ? "ok" : "BAD") + "(" + prefixPre + "->" + contPrice + "==" + expected + ",span=" + contSpan + ")";
                    void ValidControl(string name, Action perturb, string guardReason, int span)
                    {
                        validNegatives++;
                        ReleaseShape(1);
                        perturb();
                        MeasureCardOwner(player);
                        var (price, why) = MeasurePrefix(game);
                        bool released = player.LastCardContinuationReleased;
                        string actualReason = player.CardTimingUnsupported;
                        int actualSpan = player.LastCardContinuationCycles;
                        Restore();
                        bool flagOk = !released, reasonOk = actualReason == guardReason, spanOk = actualSpan == span;
                        // Withdrawing the owner must land the assembler on exactly the untouched head
                        // price: the ordinary branch is legitimately valid here, so a refusal would be
                        // a defect, and a different number would mean the card span leaked into the body.
                        bool priceOk = price == prefixPre && why == null;
                        bool leakOk = true;
                        if (actualSpan >= 0)
                        {
                            validLeaksExpected++;
                            int leak = prefixPre - headSpan - 6 - playerSpan + actualSpan;
                            leakOk = leak != prefixPre && price == prefixPre;
                            if (leakOk) validLeaks++;
                        }
                        if (flagOk) validFlags++;
                        if (reasonOk) validReasons++;
                        if (spanOk) validSpans++;
                        if (priceOk) validPrices++;
                        if (!flagOk || !reasonOk || !spanOk || !priceOk || !leakOk)
                            controlProblems.Add("valid-context@" + poll + " " + name + " flag=" + released +
                                " reason=" + (actualReason ?? "-") + " span=" + actualSpan + " price=" + price +
                                " headPrice=" + prefixPre + " why=" + (why ?? "-") + " leakOk=" + leakOk);
                        validRows.Add(name + "=flag:" + (flagOk ? "ok" : "BAD(" + released + ")") +
                            ",reason:" + (reasonOk ? "ok" : "BAD(" + (actualReason ?? "-") + ")") +
                            ",span:" + (spanOk ? span : "BAD(" + actualSpan + ")") +
                            ",price:" + (priceOk ? prefixPre : "BAD(" + price + "!=" + prefixPre + ")") +
                            ",leak:" + (leakOk ? (actualSpan >= 0 ? "excluded" : "n/a") : "BAD"));
                    }
                    foreach (var shape in shapes) ValidControl(shape.name, shape.perturb, shape.guardReason, shape.span);
                }
                foreach (var shape in shapes) ReleaseFrameControl(shape.name, shape.perturb, shape.guardReason, shape.span);
                MeasureCardOwner(player);
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            bool releasedFrame = player.LastCardContinuationReleased;
            bool timed = game.Clock.TimedPasses > timedBefore;
            if (releasedFrame)
            {
                releaseFrames++;
                if (game.LastClockBodyPrefixCycles >= 0) releaseFramesPriced++;
                long ca59 = Point(poll, "FECF") >= 0 && Point(poll, "CA59") >= 0 ? Point(poll, "CA59") - Point(poll, "FECF") : -1;
                long cabb = Point(poll, "FECF") >= 0 && Point(poll, "CABB") >= 0 ? Point(poll, "CABB") - Point(poll, "FECF") : -1;
                if (ca59 < 0 && cabb < 0) releaseNoPhase++;
                else
                {
                    if (ca59 >= 0 && Verdict(game.LastCardResumeCycles + 12, (int)ca59) == "exact") releaseCa59Exact++;
                    if (cabb >= 0 && Verdict(game.LastClockBodyPrefixCycles, (int)cabb) == "exact") releaseCabbExact++;
                }
                releaseLog.Add(poll + ":prefix=" + game.LastClockBodyPrefixCycles + "/" + cabb +
                    " anchor=" + (game.LastCardResumeCycles < 0 ? -1 : game.LastCardResumeCycles + 12) + "/" + ca59);
            }
            if (gate)
            {
                int[] frameParts = PrefixParts(game, player);
                int tailFrame = frameParts[6];
                long origCa59 = Point(poll, "FECF") >= 0 && Point(poll, "CA59") >= 0 ? Point(poll, "CA59") - Point(poll, "FECF") : -1;
                long origCabb = Point(poll, "FECF") >= 0 && Point(poll, "CABB") >= 0 ? Point(poll, "CABB") - Point(poll, "FECF") : -1;
                if (ownerPre)
                {
                    ownerSpans++;
                    // resume already holds 6 + hook + 18 and the 12 is CA43..CA57, so a prefix that
                    // counted the common part twice would miss this anchor by exactly 549.
                    if (origCa59 >= 0 && Verdict(resume + 12, (int)origCa59) == "exact") anchorExact++;
                    if (origCabb >= 0 && Verdict(game.LastClockBodyPrefixCycles, (int)origCabb) == "exact") frameCabbExact++;
                    // The assembler runs mid-frame, so a pre-frame probe legitimately lags by exactly
                    // the two actor scripts this frame's own dispatch produces (bank 6 at $CE39 and
                    // the bank 1 tail). Everything else must be equal and substituting just those two
                    // must close the gap: that names the deviation instead of tolerating it.
                    bool othersEqual = preParts[0] == frameParts[0] && preParts[1] == frameParts[1]
                        && preParts[2] == frameParts[2] && preParts[3] == frameParts[3] && preParts[6] == frameParts[6];
                    if (origCabb >= 0 && othersEqual && Verdict(
                            prefixPre + frameParts[4] - preParts[4] + frameParts[5] - preParts[5], (int)origCabb) == "exact")
                        preFrameDeltaExact++;
                    else preFrameDeltaOther++;
                    ownerNote = "prefixPre=" + prefixPre + " charged=" + game.LastClockBodyPrefixCycles +
                        " original=" + origCabb + " othersEqual=" + othersEqual + " | " +
                        PartsText("pre", preParts) + " | " + PartsText("frame", frameParts);
                }
                if (!ownerPre && timed)
                {
                    ordinaryPolls++;
                    if (origCabb >= 0 && Verdict(game.LastClockBodyPrefixCycles, (int)origCabb) == "exact") ordinaryExact++;
                }
                if (!releasedFrame && waitBefore > 1) { holdUntimed++; if (timed) holdViolations++; }
                string verdictCa59 = origCa59 < 0 ? "NO PHASE" : ownerPre ? Verdict(resume + 12, (int)origCa59) : "NO OWNER";
                string verdictCabb = origCabb < 0 ? "NO PHASE" : Verdict(game.LastClockBodyPrefixCycles, (int)origCabb);
                rows.WriteLine(string.Join(",", poll, waitBefore.ToString("X2"), stateBefore.ToString("X2"), phaseBefore ? 1 : 0,
                    worldBefore, weaponBefore, player.LastCardContinuationCycles, Safe(player.CardTimingUnsupported), releasedFrame ? 1 : 0,
                    resume, game.LastInputHookCycles, game.LastMissionHeadCycles, player.LastPlayerDispatchCycles,
                    prefixPre, Safe(prefixWhyPre), game.LastClockBodyPrefixCycles, origCa59, verdictCa59, origCabb, verdictCabb,
                    tailPre, tailFrame, timed ? 1 : 0, Safe(string.Join(";", negatives)),
                    Safe(ownerSelection), Safe(string.Join(";", validRows))));
            }
        }
        Console.WriteLine($"card-release owner spans={ownerSpans} anchorExact(6+hook+18+cont+12)={anchorExact}/{ownerSpans} " +
            $"framePrefixExact={frameCabbExact}/{ownerSpans} preFrameDeltaClosed={preFrameDeltaExact}/{ownerSpans} " +
            $"preFrameDeltaUnexplained={preFrameDeltaOther} [{ownerNote}]");
        Console.WriteLine($"card-release frames in replay: releaseFrames={releaseFrames} priced={releaseFramesPriced} " +
            $"ca59Exact={releaseCa59Exact} cabbExact={releaseCabbExact} noPhase={releaseNoPhase} [{string.Join(" ", releaseLog)}]");
        Console.WriteLine($"card-release ordinary control: pricedPolls={ordinaryPolls} exact={ordinaryExact}/{ordinaryPolls} " +
            $"holdUntimed={holdUntimed} holdTimedViolations={holdViolations} negativeRefusals={negativeRefusals}/{negativesExpected} output={output}");
        Console.WriteLine($"card-release release-frame negatives (real context): flag={negativeFlags}/{negativesExpected} " +
            $"reason={negativeReasons}/{negativesExpected} span={negativeSpans}/{negativesExpected} " +
            $"assemblerRefusalMaskedByStaleHead={negativeMasked}/{negativesExpected}");
        Console.WriteLine($"card-release valid-context assembler controls: polls={validPolls} " +
            $"ownerSelection={validSelected}/{validPolls} negatives={validNegatives}/{validPolls * 7} " +
            $"flag={validFlags}/{validNegatives} reason={validReasons}/{validNegatives} span={validSpans}/{validNegatives} " +
            $"headPrice={validPrices}/{validNegatives} holdSpanExcludedFromBody={validLeaks}/{validLeaksExpected}");
        foreach (string problem in controlProblems.Take(12)) Console.Error.WriteLine("CONTROL FAIL: " + problem);
        if (ownerSpans == 0 || anchorExact != ownerSpans || frameCabbExact != ownerSpans
            || preFrameDeltaExact != ownerSpans || preFrameDeltaOther != 0
            || releaseFrames != ownerSpans || releaseCabbExact != releaseFrames || releaseCa59Exact != releaseFrames
            || releaseFramesPriced != releaseFrames || ordinaryPolls == 0 || ordinaryExact != ordinaryPolls
            || holdViolations != 0 || negativesExpected != ownerSpans * 7 || negativeRefusals != negativesExpected
            || negativeFlags != negativesExpected || negativeReasons != negativesExpected || negativeSpans != negativesExpected
            || validPolls == 0 || validSelected != validPolls || validNegatives != validPolls * 7
            || validFlags != validNegatives || validReasons != validNegatives || validSpans != validNegatives
            || validPrices != validNegatives || validLeaksExpected != validPolls * 2 || validLeaks != validLeaksExpected
            || controlProblems.Count != 0)
        { Console.Error.WriteLine("cardrelease gate FAIL"); Environment.ExitCode = 1; }
        else Console.WriteLine("cardrelease gate PASS");
    }

    /// <summary>Shared-timing regression column: replays any available route input from reset and writes
    /// the native player-dispatch price and refusal per poll. Diffing two columns is the preservation check.</summary>
    static void Dispatch(string[] args)
    {
        int frames = args.Length > 1 ? int.Parse(args[1]) : throw new ArgumentException("dispatch needs <frames> <out.csv>");
        string output = Output(args.Length > 2 ? args[2] : Path.Combine(OutputRoot, "dispatch_column.csv"));
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        if (input.Length != frames) throw new Exception("Session input is " + input.Length + " bytes, requested " + frames + " frames");
        Console.WriteLine("dispatch session=" + Session + " bytes=" + input.Length +
            " sha256=" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)).ToLowerInvariant());
        var head = Metric(game, "LastMissionHeadCycles");
        using var rows = new StreamWriter(output);
        rows.WriteLine("poll,ran,state,player,playerWhy");
        for (int poll = 1; poll <= frames; poll++)
        {
            head.SetValue(game, int.MinValue);
            byte state = game.Player.State;
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            rows.WriteLine(string.Join(",", poll, game.LastMissionHeadCycles != int.MinValue ? 1 : 0, state.ToString("X2"),
                game.Player.LastPlayerDispatchCycles, Safe(game.Player.PlayerDispatchTimingUnsupported)));
        }
        Console.WriteLine("dispatch column written " + output + " frames=" + frames);
    }

    static string Safe(string s) => s == null ? "" : s.Replace(',', ';');

    /// <summary>Reached actor behaviours/states and player states per poll window (pre-frame).</summary>
    static void Census(string[] args)
    {
        int first = int.Parse(args[1]), last = int.Parse(args[2]);
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        var actors = new SortedDictionary<string, (int count, int first, int last)>();
        var players = new SortedDictionary<string, (int count, int first, int last)>();
        void Add(SortedDictionary<string, (int count, int first, int last)> map, string key, int poll)
        {
            var v = map.GetValueOrDefault(key);
            map[key] = (v.count + 1, v.count == 0 ? poll : v.first, poll);
        }
        for (int poll = 1; poll <= last; poll++)
        {
            if (poll >= first && game.Objects != null)
            {
                for (int slot = 1; slot < ObjectSystem.SlotCount; slot++)
                {
                    var s = game.Objects.Slots[slot];
                    if (!s.Active) continue;
                    Add(actors, $"{(s.Behavior >= 0x47 ? "bank1" : "bank6")} {s.Behavior:X2}/{s.StateLow & 0x0F:X1} slot{(slot < 5 ? slot.ToString() : "5+")}", poll);
                }
                Add(players, $"state {game.Player.State:X2}", poll);
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (poll >= first && game.Player.PlayerDispatchTimingUnsupported != null && game.LastMissionHeadCycles >= 0)
                Add(players, "why " + game.Player.PlayerDispatchTimingUnsupported, poll);
        }
        foreach (var pair in actors) Console.WriteLine($"{pair.Key}: {pair.Value.count} [{pair.Value.first}..{pair.Value.last}]");
        foreach (var pair in players) Console.WriteLine($"{pair.Key}: {pair.Value.count} [{pair.Value.first}..{pair.Value.last}]");
    }

    /// <summary>Native per-slot bank-6 prices (pre-behaviour state) for comparison with the original
    /// $8008/$8027/$8032 segments. Columns: behaviour/state are the values the handler saw.</summary>
    static void Slots(string[] args)
    {
        int first = int.Parse(args[1]), last = int.Parse(args[2]);
        string output = Output(args.Length > 3 ? args[3] : Path.Combine(OutputRoot, "city_bank6_native.csv"));
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        using var rows = new StreamWriter(output);
        bool includeClock = args.Length > 4 && args[4] == "clock";
        string clockColumns = includeClock ? ",prefixCycles,prefixWhy,clockPhase,clockWhy,firstCommit,lastCommit,minDeadline,maxDeadline,tailCycles,threshold,pubEven,pubOdd,audioCycles,zoneCallCycles,bank1Total,bank1Why,bank1SlotCycles" : "";
        rows.WriteLine("poll,slot,behavior,state,active,envelope,behaviorCycles,post,why,playerState,bank6Total,dir,yvel,anim,frame,timer" + clockColumns);
        var before = new (byte behavior, byte state, bool active, byte dir, sbyte yvel, byte anim, byte frame, byte timer)[16];
        for (int poll = 1; poll <= last; poll++)
        {
            if (game.Objects != null)
                for (int slot = 1; slot < 16; slot++)
                {
                    var o = game.Objects.Slots[slot];
                    before[slot] = (o.Behavior, o.StateLow, o.Active, o.Direction, o.YVelInt, o.AnimNumber, o.AnimFrame, o.AnimTimer);
                }
            byte playerState = game.Player.State;
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
            if (poll < first || game.Enemies == null || game.LastMissionHeadCycles < 0) continue;
            var e = game.Enemies;
            string clockValues = includeClock ? "," + string.Join(",", game.LastClockBodyPrefixCycles,
                (game.LastClockBodyPrefixUnsupported ?? "").Replace(',', ';'), game.Clock.Stage,
                (game.Clock.Unsupported ?? "").Replace(',', ';'), game.Clock.FirstCommit, game.Clock.LastCommit,
                game.Clock.MinDeadline, game.Clock.MaxDeadline, game.MissionTail?.Cycles ?? -1,
                game.PhysicalFrames.PollNmiThreshold, game.LastClockPublicationEven, game.LastClockPublicationOdd,
                game.NmiAudioTimingSupported ? game.LastNmiAudioServiceCycles : -1, game.LastZoneServiceCycles,
                e.LastBank1ScriptCycles, (e.Bank1TimingUnsupported ?? "").Replace(',', ';')) : "";
            for (int slot = 1; slot < 16; slot++)
                rows.WriteLine(string.Join(",", poll, slot, before[slot].behavior.ToString("X2"), before[slot].state.ToString("X2"),
                    before[slot].active ? 1 : 0, e.Bank6EnvelopeCycles[slot], e.Bank6BehaviorCycles[slot], e.Bank6PostCycles[slot],
                    (e.Bank6SlotUnsupported[slot] ?? "").Replace(',', ';'), playerState.ToString("X2"), e.LastBank6ScriptCycles,
                    before[slot].dir.ToString("X2"), before[slot].yvel, before[slot].anim.ToString("X2"), before[slot].frame.ToString("X2"), before[slot].timer) + clockValues
                    + (includeClock ? "," + e.Bank1SlotCycles[slot] : ""));
        }
        Console.WriteLine("slots written " + output);
    }

    /// <summary>Native vs original persistent audio fields ($C0,$C7-$E3,$0700-$077F) around a window.
    /// Optional arguments select an external C RAM oracle and its 2048-byte record stride; the default
    /// remains the session's 4384-byte replay1 records. C/native values are printed in that order.</summary>
    static void AudioDiff(string[] args)
    {
        int first = int.Parse(args[1]), last = int.Parse(args[2]);
        string originalPath = args.Length > 3 ? Path.GetFullPath(args[3]) : SessionFile("replay1/buffers.bin");
        int originalStride = args.Length > 4 ? int.Parse(args[4]) : 4384;
        if (originalStride is not (2048 or 4384)) throw new ArgumentException("Audio reference stride must be 2048 or 4384");
        long referenceBytes = new FileInfo(originalPath).Length;
        if (referenceBytes < (long)last * originalStride) throw new ArgumentException("Truncated audio reference");
        var (game, flow) = NewGame();
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        var audioType = game.Audio.GetType();
        var addresses = new List<int> { 0xC0 }; for (int a = 0xC7; a <= 0xD8; a++) addresses.Add(a);
        var fields = addresses.ToDictionary(a => a, a => audioType.GetField("_" + a.ToString("x2"), BindingFlags.Instance | BindingFlags.NonPublic));
        var page7 = (byte[])audioType.GetField("_p7", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game.Audio);
        var gameType = typeof(DarkwingGame);
        var queue = (byte[])gameType.GetField("_audioQueue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
        var lastId = gameType.GetField("_audioLastId", BindingFlags.Instance | BindingFlags.NonPublic);
        var queueWrite = gameType.GetField("_audioWrite", BindingFlags.Instance | BindingFlags.NonPublic);
        var queueRead = gameType.GetField("_audioRead", BindingFlags.Instance | BindingFlags.NonPublic);
        using var original = File.OpenRead(originalPath);
        var ram = new byte[2048];
        for (int poll = 1; poll <= last; poll++)
        {
            if (poll >= first)
            {
                original.Position = (poll - 1L) * originalStride; original.ReadExactly(ram);
                var diffs = new List<string>();
                foreach (int a in addresses) { byte n = (byte)fields[a].GetValue(game.Audio); if (n != ram[a]) diffs.Add($"{a:X2}:{ram[a]:X2}/{n:X2}"); }
                for (int i = 0; i < 128; i++) if (page7[i] != ram[0x700 + i]) diffs.Add($"{0x700 + i:X3}:{ram[0x700 + i]:X2}/{page7[i]:X2}");
                byte nativeLastId = (byte)lastId.GetValue(game);
                if (nativeLastId != ram[0xD9]) diffs.Add($"D9:{ram[0xD9]:X2}/{nativeLastId:X2}");
                int nativeWrite = (int)queueWrite.GetValue(game), nativeRead = (int)queueRead.GetValue(game);
                if (nativeWrite != ram[0xDA]) diffs.Add($"DA:{ram[0xDA]:X2}/{nativeWrite:X2}");
                if (nativeRead != ram[0xDB]) diffs.Add($"DB:{ram[0xDB]:X2}/{nativeRead:X2}");
                for (int i = 0; i < 8; i++) if (queue[i] != ram[0xDC + i]) diffs.Add($"q{i}:{ram[0xDC + i]:X2}/{queue[i]:X2}");
                Console.WriteLine(poll + " " + string.Join(" ", diffs));
            }
            game.AdvanceFrame(NesButtons.FromByte(input[poll - 1]));
        }
    }

    /// <summary>Two reached candidates on opposite sides of $FF70 retain their own NMI price.
    /// Equal even/odd publication prices isolate the ROM-derived deferred-path premium of 38.</summary>
    static void SectionClockContract()
    {
        var frames = new PhysicalFrameClock(11997, 0) { CReferencePolling = true }; // poll threshold=1000
        var clock = new SectionLoadClock(frames);
        var prelude = new ResetResidentTiming.BodyWork(0, true, -1, 0xDE86, 0, 0xB4);
        if (!clock.Begin(new long[] { 981, 982 }, prelude) || clock.Candidates != 2)
            throw new Exception("section clock must retain both entry candidates");
        clock.AdvanceCandidate(0, 5, 0xFF5B, 0xFF59);
        clock.AdvanceCandidate(0, 3, 0xFF72, 0xFF70);
        clock.AdvanceCandidate(0, 3, 0xFF74, 0xFF72);
        clock.AdvanceCandidate(0, 2, 0xFF76, 0xFF74);
        clock.AdvanceCandidate(0, 6, 0xEA4E, 0xFF76);
        clock.AdvanceCandidate(1, 5, 0xFF5B, 0xFF59);
        clock.AdvanceCandidate(1, 4, 0xFF5E, 0xFF5B);
        clock.AdvanceCandidate(1, 2, 0xFF5F, 0xFF5E);
        clock.AdvanceCandidate(1, 4, 0xFF62, 0xFF5F);
        clock.AdvanceCandidate(1, 2, 0xFF63, 0xFF62);
        clock.AdvanceCandidate(1, 4, 0xFF66, 0xFF63);
        long expectedDelta = clock.CandidateCycle(1) - clock.CandidateCycle(0) + 38;
        if (!clock.BeginNmi(0, 0) || !clock.CanonicalImmediateNmiAudio)
            throw new Exception("split bank states must admit a common immediate NMI audio evaluation");
        if (!clock.CompleteNmi(100) || clock.CandidateCycle(1) - clock.CandidateCycle(0) != expectedDelta)
            throw new Exception("deferred NMI plus $FF74…$FF76 must cost exactly 38 extra cycles");
        clock.AdvanceCandidate(1, 2, 0xFF67, 0xFF66);
        clock.AdvanceCandidate(1, 4, 0xFF6A, 0xFF67);
        clock.AdvanceCandidate(1, 2, 0xFF6B, 0xFF6A);
        clock.AdvanceCandidate(1, 4, 0xFF6E, 0xFF6B);
        clock.AdvanceCandidate(1, 2, 0xFF70, 0xFF6E);
        clock.AdvanceCandidate(1, 3, 0xFF72, 0xFF70);
        clock.AdvanceCandidate(1, 3, 0xFF74, 0xFF72);
        clock.AdvanceCandidate(1, 2, 0xFF76, 0xFF74);
        clock.AdvanceCandidate(1, 6, 0xEA4E, 0xFF76);
        frames.CompleteFrame(false);
        if (!clock.Complete(0)) throw new Exception("canonical deferred tail did not rejoin at $FF76: " + clock.Unsupported);
        Console.WriteLine("sectionclock PASS 4/4: split candidates retained; deferred path delta=38; rejoin=$FF76");
    }

    /// <summary>$E3BA/$E3BF: a section load owns exactly one ROM-selected audio task.</summary>
    static void SectionAudioContract()
    {
        var (game, flow) = NewGame();
        var queue = (byte[])typeof(DarkwingGame).GetField("_audioQueue", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(game);
        if (!queue.All(v => v == 0x88)) throw new Exception("section audio fixture ring is not empty");
        game.PlaySound(4);
        game.LoadSection(2);
        if (game.Player.SectionRingEvent != 0x0F) throw new Exception("E3BA section 2 must read music $0F");
        if (game.AudioLastId != 0x0F || queue[0] != 4 || queue[1] != 0x0F || !queue.Skip(2).All(v => v == 0x88))
            throw new Exception("E3BF must enqueue exactly one section music task after the prior task");
        SectionClockContract();
        Console.WriteLine("sectionaudio PASS 4/4: ROM section 2 queues music $0F exactly once");
    }

    /// <summary>$C995/$C997: the dialog transition owns exactly one $F2 audio task.</summary>
    static void DialogAudioContract()
    {
        var (game, flow) = NewGame();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var queue = (byte[])typeof(DarkwingGame).GetField("_audioQueue", flags).GetValue(game);
        if (!queue.All(v => v == 0x88)) throw new Exception("dialog audio fixture ring is not empty");
        game.PlaySound(0xF0);
        typeof(GameFlow).GetField("_dialogStage", flags).SetValue(flow, 2);
        typeof(GameFlow).GetMethod("StepResidentDialog", flags).Invoke(flow, new object[] { default(NesButtons) });
        if (game.AudioLastId != 0xF2) throw new Exception("C995/C997 must set dialog audio command $F2");
        if (queue[0] != 0xF0 || queue[1] != 0xF2 || !queue.Skip(2).All(v => v == 0x88))
            throw new Exception("C997 must enqueue exactly one $F2 after the prior title command");
        Console.WriteLine("dialogaudio PASS 4/4: dialog transition queues $F2 exactly once after $F0");
    }

    /// <summary>$8BDA: all vertical branches retain the $F539/$F55E screen-radix rules.</summary>
    static void EightDirContract()
    {
        var (game, flow) = NewGame();
        int passed = 0;
        void Check(byte direction, ushort y, byte yFrac, ushort expectedY, byte expectedYFrac,
                   ushort expectedX, byte expectedXFrac)
        {
            var slot = game.Objects.Slots[10];
            slot.Active = true;
            slot.Behavior = 0x0B;
            slot.Direction = direction;
            slot.X = 0x0F7D; slot.XFrac = 0xA4;
            slot.Y = y; slot.YFrac = yFrac;
            slot.XVelInt = 3; slot.XVelFrac = 0xE2;
            slot.YVelInt = 3; slot.YVelFrac = 0xE2;
            EnemyBehaviors.Dispatch(10, slot, 0x0B, game.Enemies);
            if (slot.X != expectedX || slot.XFrac != expectedXFrac ||
                slot.Y != expectedY || slot.YFrac != expectedYFrac)
                throw new Exception($"8BDA direction {direction:X2}: " +
                    $"actual {slot.X:X4}.{slot.XFrac:X2}/{slot.Y:X4}.{slot.YFrac:X2}, " +
                    $"expected {expectedX:X4}.{expectedXFrac:X2}/{expectedY:X4}.{expectedYFrac:X2}");
            passed++;
        }
        Check(0x04, 0x01EC, 0x5C, 0x0200, 0x3E, 0x0F7D, 0xA4);
        Check(0x05, 0x01EC, 0x5C, 0x0200, 0x3E, 0x0F81, 0x86);
        Check(0x06, 0x01EC, 0x5C, 0x0200, 0x3E, 0x0F79, 0xC2);
        Check(0x08, 0x0100, 0x5C, 0x00EC, 0x7A, 0x0F7D, 0xA4);
        Check(0x09, 0x0100, 0x5C, 0x00EC, 0x7A, 0x0F81, 0x86);
        Check(0x0A, 0x0100, 0x5C, 0x00EC, 0x7A, 0x0F79, 0xC2);
        Console.WriteLine("eightdir PASS 6/6: $F539/$F55E screen-radix boundaries preserved");
    }

    /// <summary>$9A85-$9AA1: Wolfduck's re-arm skips DEC unless the helper is at Xlo=$28.</summary>
    static void WolfThrowContract()
    {
        var (game, flow) = NewGame();
        var body = typeof(BossBehaviors).GetMethod("WolfduckThrow", BindingFlags.Static | BindingFlags.NonPublic);
        int passed = 0;
        void Check(byte timer, byte helperX, byte expectedTimer, byte expectedState, byte expectedAnim)
        {
            var slot = game.Objects.Slots[14];
            slot.Active = true;
            slot.Behavior = 1;
            slot.AnimNumber = 0x6B;
            slot.StateLow = 0x82;
            slot.T480 = timer;
            game.Objects.Slots[15].X = helperX;
            body.Invoke(null, new object[] { slot, game.Enemies });
            if (slot.T480 != expectedTimer || slot.StateLow != expectedState || slot.AnimNumber != expectedAnim)
                throw new Exception($"9A85 timer={timer:X2} helper={helperX:X2}: actual " +
                    $"{slot.T480:X2}/{slot.StateLow:X2}/{slot.AnimNumber:X2}, expected " +
                    $"{expectedTimer:X2}/{expectedState:X2}/{expectedAnim:X2}");
            passed++;
        }
        Check(0x00, 0x93, 0x15, 0x82, 0x6B);
        Check(0x00, 0x28, 0x14, 0x83, 0x67);
        Check(0x0A, 0x93, 0x09, 0x82, 0x6B);
        Console.WriteLine("wolfthrow PASS 3/3: $9A94 re-arm return and $9A9E fall-through preserved");
    }

    /// <summary>$9EAD-$9EBF: DistX<$48 enters $8C; the idle reset reads palette $0301, not $0341.</summary>
    static void ShooterContract()
    {
        var (game, flow) = NewGame();
        var body = typeof(EnemyBehaviors).GetMethod("Shooter", BindingFlags.Static | BindingFlags.NonPublic);
        int passed = 0;
        var slot = game.Objects.Slots[15];
        void Setup(byte distance)
        {
            slot.Active = true;
            slot.Behavior = 0x29;
            slot.StateLow = 1;
            slot.AnimNumber = 0x8B;
            slot.X = (ushort)(0x0200 - distance);
            slot.Y = 0x0178;
            slot.T480 = 0x3C;
            slot.YVelInt = 0;
            slot.YVelFrac = 0x80;
            game.Player.X = 0x0200;
        }
        void Check(byte distance, byte expectedAnim)
        {
            game.Objects.ClearSpawnMask();
            game.Enemies.PaletteMirror[1] = 0;
            Setup(distance);
            slot.AnimFrame = 0; slot.AnimTimer = 0;
            body.Invoke(null, new object[] { slot, game.Enemies });
            if (slot.AnimNumber != expectedAnim || slot.Y != 0x0178 || slot.T480 != 0x3C
                || slot.AnimFrame != 0 || slot.AnimTimer != 0)
                throw new Exception($"9EAD distance={distance:X2}: actual " +
                    $"{slot.AnimNumber:X2}/{slot.Y:X4}/{slot.T480:X2}/{slot.AnimFrame:X2}/{slot.AnimTimer:X2}, expected " +
                    $"{expectedAnim:X2}/0178/3C/00/00");
            passed++;
        }
        void CheckGate(byte palette, bool markSpawn, byte expectedFrame, byte expectedTimer)
        {
            game.Objects.ClearSpawnMask();
            if (markSpawn) game.Objects.MarkSpawned(10); // $0341=$04 must not alias $0301
            game.Enemies.PaletteMirror[1] = palette;
            Setup(0x48);
            slot.AnimFrame = 2; slot.AnimTimer = 3;
            body.Invoke(null, new object[] { slot, game.Enemies });
            if (slot.AnimNumber != 0x8B || slot.AnimFrame != expectedFrame || slot.AnimTimer != expectedTimer)
                throw new Exception($"9EB7 palette={palette:X2} spawnMask={markSpawn}: actual " +
                    $"{slot.AnimNumber:X2}/{slot.AnimFrame:X2}/{slot.AnimTimer:X2}, expected " +
                    $"8B/{expectedFrame:X2}/{expectedTimer:X2}");
            passed++;
        }
        void CheckRelease()
        {
            game.Objects.ClearSpawnMask();
            game.Enemies.PaletteMirror[1] = 0;
            Setup(0);
            slot.StateLow = 0x81; slot.AnimNumber = 0x8C; slot.AnimFrame = 7;
            slot.X = 0x03E8; slot.Y = 0x026A;
            slot.T480 = 0; slot.T490 = 0; slot.Direction = 2;
            slot.XVelFrac = 0x80; slot.XVelInt = 0;
            slot.YVelFrac = 0x80; slot.YVelInt = 0;
            game.Player.X = 0x03AC; game.Player.Y = 0x02B4; // poll 46764 geometry
            body.Invoke(null, new object[] { slot, game.Enemies });
            if (slot.Direction != 6 || slot.XVelFrac != 0xD4 || slot.XVelInt != 2
                || slot.YVelFrac != 0xD4 || slot.YVelInt != 2 || slot.T490 != 1
                || slot.X != 0x03E5 || slot.Y != 0x026C)
                throw new Exception($"9EC0 completed charge: dir={slot.Direction:X2}, " +
                    $"vel={slot.XVelFrac:X2}/{slot.XVelInt:X2}/{slot.YVelFrac:X2}/{slot.YVelInt:X2}, " +
                    $"T490={slot.T490:X2}, pos={slot.X:X4}/{slot.Y:X4}; expected 06 D4/02/D4/02 01 03E5/026C");
            passed++;
        }
        Check(0x47, 0x8C);
        Check(0x48, 0x8B);
        Check(0x49, 0x8B);
        CheckGate(0, true, 0, 0);
        CheckGate(1, false, 2, 3);
        CheckRelease();
        Console.WriteLine("shooter PASS 6/6: DistX/$0301 gates and $9EC0 release with same-frame $8BDA movement preserved");
    }

    /// <summary>$9822-$98DA: behavior 46 grab/hold gates and both direct palette/$18 paths.</summary>
    static void Carrier46Contract()
    {
        var (game, flow) = NewGame();
        var body = typeof(EnemyBehaviors).GetMethod("GrabbedCarrier", BindingFlags.Static | BindingFlags.NonPublic);
        var setUpload = typeof(DarkwingGame).GetMethod("SetPaletteUploadFlag", BindingFlags.Instance | BindingFlags.NonPublic);
        var slot = game.Objects.Slots[14];
        var palette4 = new byte[16];
        var palette11 = new byte[16];
        game.Sections.ReadBgPaletteByIndex(4, palette4);
        game.Sections.ReadBgPaletteByIndex(0x11, palette11);
        int passed = 0, sfx = -1;
        game.Enemies.Sfx = id => sfx = id;

        void Setup(byte playerState, byte timer, sbyte yVelocity, byte dx, byte dy)
        {
            for (int index = 5; index < 16; index++)
            {
                game.Objects.Slots[index].Active = false;
                game.Objects.Slots[index].StateLow = 0x80;
                game.Objects.Slots[index].AnimNumber = 0;
                game.Objects.Slots[index].T480 = 0;
            }
            slot.Active = true; slot.StateLow = 0x81; slot.Behavior = 0x46;
            slot.AnimNumber = 0x98; slot.T480 = timer; slot.X = 0x0330; slot.Y = 0x0238;
            game.Player.State = playerState; game.Player.X = (ushort)(slot.X + dx);
            game.Player.Y = (ushort)(slot.Y + dy); game.Player.YVelInt = yVelocity;
            game.Player.InvulnFrames = 0; sfx = -1;
            setUpload.Invoke(game, new object[] { (byte)0xA5 });
        }
        void Invoke() => body.Invoke(null, new object[] { slot, game.Enemies });
        void Require(bool condition, string name)
        {
            if (!condition) throw new Exception("carrier46 " + name + ": " +
                $"state={game.Player.State:X2} stateLow={slot.StateLow:X2} T480={slot.T480:X2} " +
                $"sfx={sfx:X2} upload={game.PaletteUploadFlag:X2}");
            passed++;
        }
        void RequirePalette(byte[] expected, byte upload)
        {
            if (!game.Enemies.PaletteMirror.Take(16).SequenceEqual(expected) || game.PaletteUploadFlag != upload)
                throw new Exception($"carrier46 palette: upload={game.PaletteUploadFlag:X2}, expected={upload:X2}");
        }

        Setup(1, 0, 2, 1, 0x16); Invoke(); // poll 46219 geometry
        Require(game.Player.State == 4 && slot.T480 == 1 && sfx == 0x2C, "46219 grab");
        RequirePalette(palette4, 0xFF);

        Setup(4, 1, 2, 1, 0x16); Invoke();
        Require(game.Player.State == 4 && slot.StateLow == 0x81 && slot.T480 == 1 && sfx == -1
            && game.PaletteUploadFlag == 0xA5, "9896 State4 hold");

        Setup(1, 0, 2, 0x0C, 0x16); Invoke();
        Require(game.Player.State == 1 && slot.T480 == 0 && sfx == -1, "9845 DistX12");
        RequirePalette(palette11, palette11[15]);

        Setup(1, 0, -2, 1, 0x17); Invoke();
        Require(game.Player.State == 1 && slot.T480 == 0 && sfx == -1
            && game.PaletteUploadFlag == 0xA5, "9882 rising Y17 rejected");

        Setup(1, 0, -2, 1, 0x14); Invoke();
        Require(game.Player.State == 4 && slot.T480 == 1 && sfx == 0x2C, "9879 rising Y14 grab");
        RequirePalette(palette4, 0xFF);

        Setup(1, 1, 2, 1, 0x16); Invoke();
        Require(game.Player.State == 1 && slot.StateLow == 0x80 && slot.T480 == 1, "98AA positive release");

        Setup(1, 1, -2, 1, 0x16); Invoke();
        Require(game.Player.State == 1 && slot.StateLow == 0x81 && slot.T480 == 1, "98AA negative hold");

        Setup(0x0B, 1, 2, 1, 0x16); Invoke();
        Require(game.Player.State == 0x0B && slot.StateLow == 0x80 && slot.T480 == 1, "989F State0B release");

        Setup(4, 0, 2, 0x0C, 0x16);
        game.Objects.Slots[13].Active = true; game.Objects.Slots[13].StateLow = 1;
        game.Objects.Slots[13].AnimNumber = 0x98; game.Objects.Slots[13].T480 = 1;
        Invoke(); // target reaches $988E; active slot 13 must be counted by $98B6 BMI $98DB
        Require(game.Player.State == 4 && game.PaletteUploadFlag == 0xA5, "98B0 active carrier suppresses palette11");

        game.Objects.Slots[13].Active = false;
        game.Objects.Slots[13].StateLow = 0x81;
        Invoke();
        Require(game.PaletteUploadFlag == palette11[15], "98B0 retired carrier releases palette11");
        RequirePalette(palette11, palette11[15]);
        Console.WriteLine($"carrier46 PASS {passed}/{passed}: grab, hold, release and palette writes");
    }

    static void World3ActorsContract()
    {
        var (game, _) = NewGame();
        var actor = game.Objects.Slots[15];
        var child = game.Objects.Slots[14];
        int sounds = 0, passed = 0;
        game.Enemies.Sfx = id => { if (id == 0x12) sounds++; };
        void Check(bool ok, string branch)
        {
            if (!ok) throw new Exception("world3actors " + branch);
            passed++;
        }
        void Step() => EnemyBehaviors.Dispatch(15, actor, actor.Behavior, game.Enemies);
        void Grab(int dx, int dy, sbyte velocity, bool expected)
        {
            actor.Behavior = 0x36; actor.Active = true; actor.StateLow = 0x80;
            actor.X = 0x0178; actor.Y = 0x0B8C; actor.T480 = 0;
            game.Player.X = (ushort)(actor.X + dx); game.Player.Y = (ushort)(actor.Y + dy);
            game.Player.State = 1; game.Player.YVelInt = velocity; sounds = 0;
            Step();
            Check(actor.StateLow == 0x81 && game.Player.State == (expected ? 4 : 1)
                && actor.T480 == (expected ? 1 : 0) && sounds == (expected ? 1 : 0), $"$A2C0 dx={dx} dy={dy} vel={velocity}");
        }
        Grab(-114, 18, 3, false); // actual route geometry at poll 75298
        Grab(11, 12, 3, true);
        Grab(12, 12, 3, false);
        Grab(0, -15, 3, false);
        Grab(7, 15, -1, true);
        Grab(8, 15, -1, false);
        Grab(7, 14, -1, false);
        Grab(7, 20, -1, false);
        Grab(0, 19, 3, true);
        game.Player.Y = 0x0BEF; game.Player.YFrac = 0x80;
        Step();
        Check(game.Player.Y == 0x0B00 && game.Player.YFrac == 0 && actor.T490 == 15, "$A321 low-byte wrap");
        actor.T490 = 0; Step();
        Check(child.Active && child.Behavior == 0x38 && child.X == 0x0198 && child.Y == 0x0B48
            && child.Flags == 0xB0 && child.Health == 0x80 && child.PlacementIndex == 0x80, "$A3A0 short throw");
        actor.StateLow = 0x81; actor.Behavior = 0x3E; Step();
        Check(actor.T4A0 == 0xFF && !game.Objects.Slots[13].Active, "$A3EC one existing child");
        actor.StateLow = 0x81; child.Active = false; Step();
        Check(child.Active && child.Behavior == 0x15 && child.X == 0x01B8 && child.Y == 0x0B28, "$A36C long throw");
        actor.Behavior = 0x26; actor.StateLow = 0x81; actor.AnimNumber = 0x7A; actor.T480 = 0;
        EnemyBehaviors.RngE4 = EnemyBehaviors.RngE5 = 0;
        Step();
        Check(actor.AnimNumber == 0x7B && actor.T480 == 0x1D, "$A0CA reload and decrement");
        child.Active = false; actor.AnimFrame = 6; actor.AnimTimer = 4; actor.Flags = 0x90; actor.Y = 0x0B01;
        Step();
        Check(child.Active && child.Behavior == 0x0B && child.Y == 0x0BFF && child.XVelInt == 3, "$A13A projectile row");
        actor.Behavior = 0x38; actor.StateLow = 0x80; actor.Y = 0x0B48;
        Step();
        Check(actor.StateLow == 0x81 && actor.T480 == 0xA4 && actor.T4B0 == 0xA4 && actor.YVelFrac == 0xA4,
            "$A431 dispatch accumulator");
        actor.Y = 0x0B86; actor.YFrac = 0; game.Player.YVelInt = 1;
        Step();
        Check(actor.StateLow == 0x81 && actor.Y == 0x0B87, "$A467 below turn height");
        Step();
        Check(actor.StateLow == 0x82 && actor.Y == 0x0B89 && actor.YVelFrac == 0x80 && actor.YVelInt == 0,
            "$A46B turn at the low-byte height");
        actor.Y = 0x0B84; actor.YFrac = 0x80; actor.T480 = 0; actor.T4A0 = 1;
        game.Player.X = (ushort)(actor.X - 3); game.Player.Y = 0x0B86; game.Player.YVelInt = -4; game.Player.State = 0x0B;
        Step();
        Check(actor.Y == 0x0B84 && game.Player.State == 4 && game.Player.Y == 0x0B94 && actor.T480 == 1,
            "$A510 attach under riser");
        actor.Y = 0x0B48; actor.YFrac = 0x80; actor.T4A0 = 2; game.Player.YVelFrac = 0;
        Step();
        Check(!actor.Active && game.Player.State == 1 && game.Player.YVelInt == -1 && game.Player.YVelFrac == 0xAB,
            "$A4AA release at return height");
        Console.WriteLine($"world3actors PASS {passed}: bank 6 flinger, riser and roamer");
    }

    /// <summary>Diagnostic: before poll N, evaluate a private PlayerCore price by reflection.</summary>
    static void ProbeAt(string[] args)
    {
        int poll = int.Parse(args[1]);
        int traceFrom = args.Length > 2 ? int.Parse(args[2]) : poll;
        var (game, flow) = NewGame();
        var quietPublication = new NmiTiming.Publication(0, 0, 0, 0, 0, 0, 0, 0, _ => 0xFF);
        const long measuredCHandler = 1119095517;
        int hardwareAtC = NmiTiming.PublicationCycles(quietPublication, measuredCHandler);
        int cAtC = NmiTiming.PublicationCycles(quietPublication, measuredCHandler, true);
        if (hardwareAtC != 640 || cAtC != 641
            || NmiTiming.PublicationCycles(quietPublication, 0) != 641
            || NmiTiming.PublicationCycles(quietPublication, 0, true) != 640)
            throw new Exception("C post-STA OAM DMA parity contract");
        Console.WriteLine("clockParity PASS 4/4: C handler 1119095517 publication=641; hardware=640; opposite parity controls");
        Console.WriteLine($"inputPrice={InputTiming.Poll(1, 0, 1, 0).HookCycles} dispatchFEA5={MissionClock.DispatchCycles(90)}");
        game.LoaderInstructionObserver = (pc, cycle, cycles) =>
        {
            if (game.PhysicalFrames.PreviousOrdinal >= traceFrom
                && (pc is 0xDE86 or 0xEA53 or 0xEA5F or 0xEAA5 or 0xEAA8 or 0xEAAE or 0xEAB4 or 0xEABA or 0xEAD6 or 0xE790
                    || game.PhysicalFrames.PollNmiThreshold - cycle <= 100))
                Console.WriteLine($"loaderTrace poll={game.PhysicalFrames.PreviousOrdinal} pc={pc:X4} cycle={cycle} cost={cycles} cursor={game.Player.StageCursor:X2} cell={game.Player.CellIndexNext:X2} band={Convert.ToHexString(game.TileMap.NativeQueueBandTiles)}");
        };
        byte[] input = File.ReadAllBytes(SessionFile("input.bin"));
        var originalSfx = game.Enemies.Sfx;
        game.Enemies.Sfx = id =>
        {
            if (game.PhysicalFrames.PreviousOrdinal >= traceFrom)
                Console.WriteLine($"sfxTrace poll={game.PhysicalFrames.PreviousOrdinal} id={id:X2} state={game.Player.State:X2} " +
                    $"X={game.Player.X:X4} Y={game.Player.Y:X4} vel={game.Player.YVelInt:X2} pal1={game.Enemies.PaletteMirror[1]:X2} " +
                    $"c12={game.Objects.Slots[12].T480:X2} c14={game.Objects.Slots[14].T480:X2}");
            originalSfx?.Invoke(id);
        };
        var originalPaletteLoad = game.Enemies.LoadBackgroundPalette;
        game.Enemies.LoadBackgroundPalette = index =>
        {
            byte last = originalPaletteLoad(index);
            if (game.PhysicalFrames.PreviousOrdinal >= traceFrom)
                Console.WriteLine($"paletteTrace poll={game.PhysicalFrames.PreviousOrdinal} index={index:X2} pal1={game.Enemies.PaletteMirror[1]:X2} " +
                    $"state={game.Player.State:X2} c12={game.Objects.Slots[12].T480:X2} c14={game.Objects.Slots[14].T480:X2}");
            return last;
        };
        var commitSetField = typeof(MissionClock).GetField("_commits", BindingFlags.Instance | BindingFlags.NonPublic);
        for (int p = 1; p < poll; p++)
        {
            if (p == 37578)
            {
                var previousCommits = (List<long>)commitSetField.GetValue(game.Clock);
                long nextThreshold = game.PhysicalFrames.PollNmiThreshold;
                Console.WriteLine($"preSection threshold={nextThreshold} commits={string.Join(",", previousCommits)} accepts={string.Join(",", previousCommits.Select(commit => MissionClock.Accept(commit, nextThreshold, out _, CReferencePpu)))}");
            }
            game.AdvanceFrame(NesButtons.FromByte(input[p - 1]));
            if (p >= 35660 && game.Clock.UnsupportedPoll == p)
                Console.WriteLine($"clockRefusal poll={p} reason={game.Clock.Unsupported} bodyWhy={game.LastClockBodyPrefixUnsupported ?? "-"} playerWhy={game.Player.PlayerDispatchTimingUnsupported ?? "-"} state={game.Player.State:X2} input={input[p - 1]:X2} anchors={game.Clock.Anchors}");
            if (p >= traceFrom)
            {
                var commits = (List<long>)commitSetField.GetValue(game.Clock);
                Console.WriteLine($"clockTrace poll={p} stage={game.Clock.Stage} outcome={game.Clock.LastOutcome} anchors={game.Clock.Anchors} candidates={game.Clock.Candidates} commits={game.Clock.FirstCommit}/{game.Clock.LastCommit} commitSet={string.Join(",", commits)} accept={game.Clock.AcceptMin}/{game.Clock.AcceptMax} acceptCount={game.Clock.AcceptCount} resume={game.LastNmiResumeCycle} entry={game.LastSectionEntryCycle} entrySet={string.Join(",", game.LastSectionEntryCycles)} section={game.SectionClock?.Active}/{game.SectionClock?.StreamCycle} sectionCandidates={game.SectionClock?.Candidates} sectionMax={game.SectionClock?.StreamCycleMax} sectionUnsupported={game.SectionClock?.Unsupported ?? "-"} prefix={game.LastClockBodyPrefixCycles} player={game.Player.LastPlayerDispatchCycles} parts={game.Player.TimingParts[0]}/{game.Player.TimingParts[1]} input={input[p - 1]:X2} state={game.Player.State:X2} X={game.Player.X:X4} Y={game.Player.Y:X4} vel={game.Player.YVelInt:X2}/{game.Player.YVelFrac:X2} head={game.LastMissionHeadCycles} scroll={game.Player.LastScrollServiceCycles} spawn={game.Objects.LastPlacementSpawnCycles} unsupported={game.Clock.Unsupported ?? "-"} unsupportedPoll={game.Clock.UnsupportedPoll}");
                if (p == 37561)
                {
                    byte[] source = new byte[32];
                    game.GetPaletteModel(new byte[32], source);
                    Console.WriteLine($"entryPalette={Convert.ToHexString(source)} entryPrice={ResetResidentTiming.MeasureSectionFadeEntry(0, source).Cycles}");
                }
            }
        }
        Console.WriteLine($"before poll={poll} physical ordinal={game.PhysicalFrames.Ordinal} previous={game.PhysicalFrames.PreviousOrdinal} skipped={game.PhysicalFrames.LastSkipped} threshold={game.PhysicalFrames.NmiThreshold} previousThreshold={game.PhysicalFrames.PreviousNmiThreshold} edge={game.PhysicalFrames.EdgeMaster} cpuOffset={game.PhysicalFrames.CpuOffset}");
        Console.WriteLine($"audio service={game.LastNmiAudioServiceCycles} supported={game.NmiAudioTimingSupported} task={game.Audio.LastTaskCycles} tick={game.Audio.LastTickCycles} audioSupported={game.Audio.TimingSupported} unsupportedLine={game.Audio.TimingUnsupportedLine}");
        Console.WriteLine($"clock stage={game.Clock.Stage} outcome={game.Clock.LastOutcome} deadline={game.Clock.MinDeadline}/{game.Clock.MaxDeadline} candidates={game.Clock.Candidates} commits={game.Clock.FirstCommit}/{game.Clock.LastCommit} accept={game.Clock.AcceptMin}/{game.Clock.AcceptMax} acceptCount={game.Clock.AcceptCount} runningPasses={game.Clock.RunningPasses} refusals={game.Clock.Refusals} unsupported={game.Clock.Unsupported ?? "-"} unsupportedPoll={game.Clock.UnsupportedPoll}");
        Console.WriteLine($"bodyPrefix={game.LastClockBodyPrefixCycles} bodyUnsupported={game.LastClockBodyPrefixUnsupported ?? "-"} playerUnsupported={game.Player.PlayerDispatchTimingUnsupported ?? "-"}");
        Console.WriteLine($"bank6 cycles={game.Enemies.LastBank6ScriptCycles} unsupported={game.Enemies.Bank6TimingUnsupported ?? "-"}");
        Console.WriteLine($"bank1 cycles={game.Enemies.LastBank1ScriptCycles} unsupported={game.Enemies.Bank1TimingUnsupported ?? "-"}");
        for (int slot = 0; slot < ObjectSystem.SlotCount; slot++)
            if (game.Enemies.Bank6SlotUnsupported[slot] != null || game.Enemies.Bank6BehaviorCycles[slot] < 0)
                Console.WriteLine($"bank6 slot={slot} post={game.Enemies.Bank6PostCycles[slot]} envelope={game.Enemies.Bank6EnvelopeCycles[slot]} behavior={game.Enemies.Bank6BehaviorCycles[slot]} unsupported={game.Enemies.Bank6SlotUnsupported[slot] ?? "-"}");
        Console.WriteLine($"sectionResume={game.LastNmiResumeCycle} sectionEntry={game.LastSectionEntryCycle} sectionActive={game.SectionClock?.Active} sectionStream={game.SectionClock?.StreamCycle} sectionPc={game.SectionClock?.InterruptedPc:X4} sectionNmi={game.SectionClock?.LastNmiServiceCycles} publication={game.SectionClock?.LastPublicationCycles}");
        Console.WriteLine($"clockPublication={game.LastClockPublicationEven}/{game.LastClockPublicationOdd} clockTimers={game.LastClockTimerCycles}");
        if (CReferencePpu) return; // Clock probes do not need the unrelated player reflection diagnostics.
        var player = game.Player;
        Console.WriteLine($"player X={player.X:X4} Y={player.Y:X4} vel={player.YVelInt}.{player.YVelFrac:X2} state={player.State:X2}");
        var t = typeof(PlayerCore);
        var vertical = t.GetMethod("ExpandedGroundVertical", BindingFlags.Instance | BindingFlags.NonPublic);
        var parms = new object[] { 0, 0, 3 };
        try { Console.WriteLine("ground vertical " + vertical.Invoke(player, parms) + " nextY=" + ((int)parms[0]).ToString("X4") + " max=" + parms[1]); }
        catch (Exception e) when (e is TargetInvocationException or TargetParameterCountException) { Console.WriteLine("ground vertical: " + (e.InnerException ?? e).Message); }
        var pair = t.GetMethod("ExpandedVerticalPair", BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(int), typeof(int), typeof(bool).MakeByRefType(), typeof(int).MakeByRefType() }, null);
        var land = t.GetMethod("PlayerActorLandCycles", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (int dy in new[] { 0, 1 })
        {
            try
            {
                var a = new object[] { (int)player.X, (int)player.Y + dy, false, 0 };
                Console.WriteLine($"pair y+{dy} " + pair.Invoke(player, a) + " hit=" + a[2] + " push=" + a[3]);
                var b = new object[] { (int)player.X, (int)player.Y + dy, (int)player.Y, (int)a[3], 0 };
                Console.WriteLine($"  land " + land.Invoke(player, b) + " y=" + ((int)b[1]).ToString("X4") + " cls=" + b[4]);
            }
            catch (Exception e) when (e is TargetInvocationException or TargetParameterCountException)
            { Console.WriteLine($"pair/land y+{dy}: " + (e.InnerException ?? e).Message); }
        }
        Console.WriteLine($"YFrac={player.YFrac:X2}");
        var probe = t.GetMethod("ExpandedProbeSet", BindingFlags.Instance | BindingFlags.NonPublic);
        for (int y = player.Y - 6; y <= player.Y + 2; y++)
        {
            var a = new object[] { (int)player.X, y, 9, 0, 0, 5, false };
            try { Console.WriteLine($"probe9 y={y:X4} " + probe.Invoke(player, a) + " max=" + a[3]); }
            catch (TargetInvocationException e) { Console.WriteLine($"probe9 y={y:X4}: " + e.InnerException.Message); }
        }
    }
}
