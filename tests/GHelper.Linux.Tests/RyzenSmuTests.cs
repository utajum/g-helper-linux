// Curve Optimizer per core: finding the active slots, writing one offset per
// core, and what happens when the SMU refuses a write.

using GHelper.Linux.Helpers;
using GHelper.Linux.Platform.Linux;

namespace GHelper.Linux.Tests;

public static class RyzenSmuTests
{
    private const int Vermeer = 12, Raphael = 20, Phoenix = 21, GraniteRidge = 23;

    // Ryzen 9 7845HX: 6 of 8 cores per CCD.
    private static readonly int[] Slots7845HX = [0, 1, 2, 4, 6, 7, 8, 9, 10, 11, 14, 15];

    /// <summary>The SMU behind the ryzen_smu driver. The driver reports OK for a rejected
    /// command too; the argument then comes back unchanged.</summary>
    private sealed class FakeSmu(int[] active, short offset = 0)
    {
        public readonly Dictionary<int, short> Offsets = active.ToDictionary(s => s, _ => offset);
        public readonly HashSet<int> Refuses = [];
        /// <summary>The SMU writes this instead of anything lower.</summary>
        public short Lowest = short.MinValue;
        public bool Silent;
        /// <summary>The SMU stops working after this many writes. The driver still reports OK.</summary>
        public int DiesAfterWrites = int.MaxValue;
        public int Writes;
        public readonly HashSet<int> SlotsAsked = [];
        public readonly HashSet<int> SlotsSet = [];
        /// <summary>The next read with this argument gets no answer.</summary>
        public uint? LoseReplyTo;
        /// <summary>The status of a read with something in the offset field, without an answer. Null: the SMU ignores the field.</summary>
        public uint? OffsetFieldStatus;
        /// <summary>The status of a set-all, which then changes nothing. Null: it works.</summary>
        public uint? SetAllStatus;

        public (uint, uint[]?) Send(uint command, uint arg)
        {
            if (Silent)
                return (0, null);
            int slot = (int)(arg >> 28) * 8 + (int)((arg >> 20) & 0xF);
            uint result = arg;
            if (command == 0xD5)
                SlotsAsked.Add(slot);
            if (command == 0x06)
                SlotsSet.Add(slot);
            if (command == 0xD5 && arg == LoseReplyTo)
            {
                LoseReplyTo = null;
                return (1, [result, 0, 0, 0, 0, 0]);
            }
            if (command == 0xD5 && OffsetFieldStatus is { } status && (arg & 0xFFFFF) != 0)
                return (status, status == 1 ? [result, 0, 0, 0, 0, 0] : null);
            if (command == 0x07 && SetAllStatus is { } failed)
                return (failed, null);
            if (command != 0xD5 && ++Writes > DiesAfterWrites)
                DiesAfterWrites = 0;
            if (DiesAfterWrites == 0)
                return (1, [result, 0, 0, 0, 0, 0]);
            switch (command)
            {
                case 0xD5 when Offsets.TryGetValue(slot, out short value):
                    result = (ushort)value;
                    break;
                case 0x06:
                    if (Offsets.ContainsKey(slot) && !Refuses.Contains(slot))
                        Offsets[slot] = Math.Max(Lowest, (short)(arg & 0xFFFF));
                    break;
                case 0x07:
                    foreach (int s in Offsets.Keys.Except(Refuses).ToList())
                        Offsets[s] = Math.Max(Lowest, (short)(arg & 0xFFFF));
                    break;
            }
            return (1, [result, 0, 0, 0, 0, 0]);
        }
    }

    /// <summary>OS topology with two threads per core, numbered like Linux does: all first threads, then all second ones.</summary>
    private static void WriteTopology(params int[] coresPerCcd)
    {
        string root = SysfsHelper.HostPath("/sys/devices/system/cpu");
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
        int total = coresPerCcd.Sum(), cpu = 0;
        for (int ccd = 0; ccd < coresPerCcd.Length; ccd++)
            for (int core = 0; core < coresPerCcd[ccd]; core++, cpu++)
                foreach (int thread in new[] { cpu, cpu + total })
                {
                    string dir = Path.Combine(root, "cpu" + thread);
                    Directory.CreateDirectory(Path.Combine(dir, "topology"));
                    Directory.CreateDirectory(Path.Combine(dir, "cache/index3"));
                    File.WriteAllText(Path.Combine(dir, "topology/core_id"), $"{ccd * 8 + core}\n");
                    File.WriteAllText(Path.Combine(dir, "cache/index3/id"), $"{ccd}\n");
                }
        Directory.CreateDirectory(Path.Combine(root, "cpufreq"));
        File.WriteAllText(Path.Combine(root, "present"), $"0-{2 * total - 1}\n");
        File.WriteAllText(Path.Combine(root, "online"), $"0-{2 * total - 1}\n");
    }

    private static string Map(RyzenSmu smu) =>
        smu.FindCores() is { } cores ? string.Join(' ', cores.Select(c => $"{c.Cpu}={c.Slot}")) : "none";

    public static void RunAll()
    {
        Console.WriteLine();
        Console.WriteLine("--- Ryzen Curve Optimizer per core ---");

        const string map7845HX = "0=0 1=1 2=2 3=4 4=6 5=7 6=8 7=9 8=10 9=11 10=14 11=15";

        Harness.Scenario("RyzenSmu_CoresSkipSlotsThatAreOff", _ =>
        {
            WriteTopology(6, 6);
            Harness.AssertEqual(map7845HX, Map(new RyzenSmu(Raphael, new FakeSmu(Slots7845HX, -27).Send)), "offsets set");
            Harness.AssertEqual(map7845HX, Map(new RyzenSmu(Raphael, new FakeSmu(Slots7845HX).Send)), "offsets 0");
        });

        // Ryzen 5 7600X: a second CCD does not exist, so the SMU is not asked about it.
        Harness.Scenario("RyzenSmu_AsksOnlyForCcdsThatExist", _ =>
        {
            WriteTopology(6);
            var fake = new FakeSmu([0, 1, 3, 4, 5, 7], -10);
            Harness.AssertEqual("0=0 1=1 2=3 3=4 4=5 5=7", Map(new RyzenSmu(Raphael, fake.Send)), "one CCD");
            Harness.Assert(fake.SlotsAsked.All(s => s < 8), "no read for CCD 1");
        });

        // Ryzen 7 7700X and Ryzen 9 7950X: no core is turned off.
        Harness.Scenario("RyzenSmu_FullCcds", _ =>
        {
            foreach (int[] ccds in new int[][] { [8], [8, 8] })
            {
                WriteTopology(ccds);
                int[] slots = Enumerable.Range(0, ccds.Sum()).ToArray();
                Harness.AssertEqual(string.Join(' ', slots.Select(s => $"{s}={s}")), Map(new RyzenSmu(Raphael, new FakeSmu(slots).Send)), $"{slots.Length} cores");
            }
        });

        Harness.Scenario("RyzenSmu_NoCoresWhileACpuIsOffline", _ =>
        {
            WriteTopology(6, 6);
            File.WriteAllText(SysfsHelper.HostPath("/sys/devices/system/cpu/online"), "0-10,12-23\n");
            var fake = new FakeSmu(Slots7845HX, -27);
            var smu = new RyzenSmu(Raphael, fake.Send);
            Harness.AssertEqual("none", Map(smu), "CPU 11 offline");
            Harness.Assert(fake.SlotsAsked.Count == 0, "the SMU is not asked");
            WriteTopology(6, 6);
            Harness.AssertEqual(map7845HX, Map(smu), "online again");
        });

        // An offset of 0 in slot 0 looks the same as no answer. With one core hidden from Linux, leaving
        // slot 0 out would fit too, and every core would get the offset of its neighbour.
        Harness.Scenario("RyzenSmu_Slot0AtZeroIsNotOff", _ =>
        {
            foreach (var (what, make) in new (string, Func<FakeSmu>)[]
            {
                ("field ignored", () => new FakeSmu(Slots7845HX)),
                ("field not ignored", () => new FakeSmu(Slots7845HX) { OffsetFieldStatus = 1 }),
                ("field rejected", () => new FakeSmu(Slots7845HX) { OffsetFieldStatus = 0xFF }),
                ("one lost reply", () => new FakeSmu(Slots7845HX) { LoseReplyTo = 1 }),
            })
            {
                WriteTopology(5, 6);
                Harness.AssertEqual("none", Map(new RyzenSmu(Raphael, make().Send)), what + ", one core hidden");
                WriteTopology(6, 6);
                Harness.AssertEqual(map7845HX, Map(new RyzenSmu(Raphael, make().Send)), what);
            }
            Harness.AssertEqual(map7845HX, Map(new RyzenSmu(Raphael, new FakeSmu(Slots7845HX, 1).Send)), "offset 1");
        });

        Harness.Scenario("RyzenSmu_Slot0Off", _ =>
        {
            const string map = "0=1 1=2 2=3 3=4 4=5 5=6";
            int[] slots = [1, 2, 3, 4, 5, 6];
            WriteTopology(6);
            foreach (short offset in new short[] { 0, -27 })
                Harness.AssertEqual(map, Map(new RyzenSmu(Raphael, new FakeSmu(slots, offset).Send)), $"offset {offset}");
            Harness.AssertEqual(map, Map(new RyzenSmu(Raphael, new FakeSmu(slots) { LoseReplyTo = 0x00300000 }.Send)), "one lost reply");
            foreach (uint status in new uint[] { 0, 1, 0xFF })
                Harness.AssertEqual("none", Map(new RyzenSmu(Raphael, new FakeSmu(slots) { OffsetFieldStatus = status }.Send)), $"it cannot be seen, status {status}");
            WriteTopology(6, 6);
            Harness.AssertEqual(map + " 6=8 7=9 8=10 9=11 10=14 11=15",
                Map(new RyzenSmu(Raphael, new FakeSmu([.. slots, 8, 9, 10, 11, 14, 15]).Send)), "two CCDs");
            WriteTopology(6);

            var fake = new FakeSmu(slots);
            var smu = new RyzenSmu(Raphael, fake.Send);
            Harness.Assert(smu.SetCoPerCore(slots.ToDictionary(s => s, s => -10 - s), out var _), "applied");
            Harness.Assert(slots.All(s => fake.Offsets[s] == -10 - s), "each core has its own offset");
            Harness.Assert(!fake.SlotsSet.Contains(0), "slot 0 is not written");
            Harness.Assert(smu.SetCoAll(0, out var _) && fake.Offsets.Values.All(o => o == 0), "reset");
        });

        Harness.Scenario("RyzenSmu_LostReplyIsAskedAgain", _ =>
        {
            WriteTopology(6, 6);
            Harness.AssertEqual(map7845HX, Map(new RyzenSmu(Raphael, new FakeSmu(Slots7845HX, -27) { LoseReplyTo = 0x10100000 }.Send)), "all cores found");
        });

        Harness.Scenario("RyzenSmu_NoCoresWhenOsAndSmuDiffer", _ =>
        {
            foreach (int[] os in new int[][] { [6, 5], [7, 5], [12], [] })
            {
                WriteTopology(os);
                var fake = new FakeSmu(Slots7845HX, -27);
                var smu = new RyzenSmu(Raphael, fake.Send);
                Harness.AssertEqual("none", Map(smu), $"OS cores per CCD: {string.Join(',', os)}");
                Harness.Assert(!smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var _) && fake.Writes == 0, "nothing written");
            }
        });

        Harness.Scenario("RyzenSmu_SilentMailboxIsAskedAgain", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX) { Silent = true };
            var smu = new RyzenSmu(Raphael, fake.Send);
            Harness.AssertEqual("none", Map(smu), "no answer");
            fake.Silent = false;
            Harness.AssertEqual(map7845HX, Map(smu), "answers later");
        });

        Harness.Scenario("RyzenSmu_PerCoreWritesEachCore", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX, -27);
            var smu = new RyzenSmu(Raphael, fake.Send);
            var offsets = Slots7845HX.ToDictionary(s => s, s => -10 - s);
            offsets[15] = -99;
            Harness.Assert(smu.SetCoPerCore(offsets, out var _), "applied");
            Harness.AssertEqual("0:-10,1:-11,2:-12,4:-14,6:-16,7:-17,8:-18,9:-19,10:-20,11:-21,14:-24,15:-40",
                RyzenSmu.FormatOffsets(fake.Offsets.ToDictionary(o => o.Key, o => (int)o.Value)), "offsets, the last one clamped");
        });

        Harness.Scenario("RyzenSmu_RefusedCoreSetsAllToZero", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX);
            fake.Refuses.Add(10);
            var smu = new RyzenSmu(Raphael, fake.Send);
            Harness.Assert(!smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var refused), "reported");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(8, 10), -30, ResetOk: true), refused, "which core");
            Harness.Assert(fake.Offsets.Values.All(o => o == 0), "all cores at 0");
            Harness.Assert(!fake.SlotsSet.Contains(11), "stopped at the core that failed");
        });

        // The core took its offset, only the answer to the read-back is missing.
        Harness.Scenario("RyzenSmu_LostReadBackIsTriedAgain", _ =>
        {
            WriteTopology(6, 6);
            foreach (int slot in Slots7845HX)
            {
                var fake = new FakeSmu(Slots7845HX);
                var smu = new RyzenSmu(Raphael, fake.Send);
                smu.FindCores(); // it reads every slot too, and would use up the lost reply
                fake.LoseReplyTo = (uint)(slot / 8) << 28 | (uint)(slot % 8) << 20;
                Harness.Assert(smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var refused), $"slot {slot}: applied");
                Harness.Assert(refused == null, $"slot {slot}: no core reported");
                Harness.Assert(fake.LoseReplyTo == null, $"slot {slot}: a reply was lost");
                Harness.Assert(fake.Offsets.Values.All(o => o == -30), $"slot {slot}: all cores at -30");
            }
        });

        // Here the write itself is lost: reading again is not enough.
        Harness.Scenario("RyzenSmu_LostWriteIsTriedAgain", _ =>
        {
            WriteTopology(6, 6);
            foreach (int slot in Slots7845HX)
            {
                var fake = new FakeSmu(Slots7845HX);
                int lost = 0;
                var smu = new RyzenSmu(Raphael, (command, arg) =>
                {
                    if (command != 0x06 || arg >> 20 != (uint)(slot / 8 << 8 | slot % 8) || lost > 0)
                        return fake.Send(command, arg);
                    lost++;
                    return (1, [arg, 0, 0, 0, 0, 0]);
                });
                smu.FindCores();
                Harness.Assert(smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var refused), $"slot {slot}: applied");
                Harness.Assert(refused == null, $"slot {slot}: no core reported");
                Harness.AssertEqual(1, lost, $"slot {slot}: lost writes");
                Harness.Assert(fake.Offsets.Values.All(o => o == -30), $"slot {slot}: all cores at -30");
            }
        });

        // A lost read-back during the reset core by core.
        Harness.Scenario("RyzenSmu_LostReadBackDuringResetIsTriedAgain", _ =>
        {
            const uint slot4 = 0x00400000;
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX) { SetAllStatus = 0xFF };
            fake.Refuses.Add(10);
            bool armed = false;
            var smu = new RyzenSmu(Raphael, (command, arg) =>
            {
                var reply = fake.Send(command, arg);
                // Not earlier: the reset also reads the slot before it writes it.
                if (command == 0x06 && arg == slot4 && !armed)
                {
                    armed = true;
                    fake.LoseReplyTo = slot4;
                }
                return reply;
            });
            Harness.Assert(!smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var refused), "reported");
            Harness.Assert(armed && fake.LoseReplyTo == null, "a reply was lost");
            Harness.Assert(fake.Offsets.Values.All(o => o == 0), "all cores at 0");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(8, 10), -30, ResetOk: true), refused, "which core");
        });

        Harness.Scenario("RyzenSmu_CappedOffsetSetsAllToZero", _ =>
        {
            WriteTopology(8);
            var fake = new FakeSmu([0, 1, 2, 3, 4, 5, 6, 7]) { Lowest = -30 };
            var smu = new RyzenSmu(Raphael, fake.Send);
            var offsets = fake.Offsets.Keys.ToDictionary(s => s, s => s == 5 ? -40 : -30);
            Harness.Assert(!smu.SetCoPerCore(offsets, out var refused), "reported");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(5, 5), -40, ResetOk: true), refused, "which core");
            Harness.Assert(fake.Offsets.Values.All(o => o == 0), "all cores at 0");
            Harness.Assert(!smu.SetCoAll(-40, out refused), "the same for one offset for all cores");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(0, 0), -40, ResetOk: true), refused, "which core of all");
            Harness.Assert(fake.Offsets.Values.All(o => o == 0), "all cores at 0 again");
        });

        // The reads come back unchanged then: that must not count as "offset 0".
        Harness.Scenario("RyzenSmu_DeadSmuIsNotAReset", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX) { DiesAfterWrites = 3 };
            var smu = new RyzenSmu(Raphael, fake.Send);
            Harness.Assert(!smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var refused), "apply reported");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(3, 4), -30, ResetOk: false), refused, "which core");
            Harness.AssertEqual(3, fake.Offsets.Values.Count(o => o == -30), "cores that keep the new offset");
            Harness.Assert(!smu.SetCoAll(0, out refused), "reset to 0 reported as failed");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(0, 0), 0, ResetOk: false), refused, "a core that is not at 0");
        });

        // The same for slot 0 alone: its argument is 0, so no answer looks like an offset of 0.
        Harness.Scenario("RyzenSmu_Slot0WithoutAnswerIsNotZero", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX, -27);
            bool slot0Dead = false;
            var smu = new RyzenSmu(Raphael, (command, arg) =>
                slot0Dead && (command == 0x07 || arg <= 0xFFFF) ? (1, [arg, 0, 0, 0, 0, 0]) : fake.Send(command, arg));
            Harness.AssertEqual(map7845HX, Map(smu), "cores");
            slot0Dead = true;
            Harness.Assert(!smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => 0), out var refused), "apply reported");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(0, 0), 0, ResetOk: false), refused, "slot 0");
            Harness.Assert(!smu.SetCoAll(0, out refused), "reset reported");
            Harness.AssertEqual(new RyzenSmu.RefusedOffset(new(0, 0), 0, ResetOk: false), refused, "slot 0 after the reset");
            Harness.AssertEqual(-27, (int)fake.Offsets[0], "slot 0 keeps its offset");
            slot0Dead = false;
            Harness.Assert(smu.SetCoAll(0, out refused) && refused == null && fake.Offsets.Values.All(o => o == 0), "reset works again");
        });

        Harness.Scenario("RyzenSmu_ResetWithoutSetAll", _ =>
        {
            foreach (uint status in new uint[] { 0, 0xFC, 0xFF })
            {
                WriteTopology(6, 6);
                var fake = new FakeSmu(Slots7845HX, -27) { SetAllStatus = status };
                var smu = new RyzenSmu(Raphael, fake.Send);
                Harness.Assert(!smu.SetCoAll(0, out var _), $"status {status}, cores not known");
                smu.FindCores();
                fake.LoseReplyTo = 0; // reads as 0, but slot 0 is still at -27
                Harness.Assert(smu.SetCoAll(0, out var _) && fake.Offsets.Values.All(o => o == 0), $"status {status}, core by core");
            }
        });

        // Same SMU, other command numbers.
        Harness.Scenario("RyzenSmu_CommandsOfOtherCpus", _ =>
        {
            foreach (var (codename, all, one, read) in new (int, uint, uint, uint)[] { (Vermeer, 0x0B, 0x0A, 0x7C), (GraniteRidge, 0x07, 0x06, 0xD5) })
            {
                WriteTopology(6, 6);
                var fake = new FakeSmu(Slots7845HX);
                var smu = new RyzenSmu(codename, (command, arg) => fake.Send(command == all ? 0x07 : command == one ? 0x06 : command == read ? 0xD5u : 0, arg));
                Harness.Assert(smu.SetCoAll(-5, out var _) && fake.Offsets.Values.All(o => o == -5), $"{codename}: all cores");
                Harness.Assert(smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, s => -10 - s), out var _), $"{codename}: per core");
                Harness.Assert(Slots7845HX.All(s => fake.Offsets[s] == -10 - s), $"{codename}: each core has its own offset");
            }
        });

        // 0 means no undervolt, so it must always be possible to go there.
        Harness.Scenario("RyzenSmu_RangeAlwaysHasZero", _ =>
        {
            WriteTopology(6, 6);
            foreach (var (min, max) in new[] { (-40, -5), (-10, -30), (10, 0) })
            {
                AppConfig.Set("min_uv", min);
                AppConfig.Set("max_uv", max);
                var fake = new FakeSmu(Slots7845HX, -27);
                Harness.Assert(new RyzenSmu(Raphael, fake.Send).SetCoAll(0, out var _) && fake.Offsets.Values.All(o => o == 0), $"min_uv {min}, max_uv {max}");
            }
            AppConfig.Remove("min_uv");
            AppConfig.Remove("max_uv");
        });

        Harness.Scenario("RyzenSmu_WrongSlotsWriteNothing", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX);
            var smu = new RyzenSmu(Raphael, fake.Send);
            Harness.Assert(!smu.SetCoPerCore(new Dictionary<int, int> { [0] = -5 }, out var _) && fake.Writes == 0, "one core only");
        });

        Harness.Scenario("RyzenSmu_AllCoreAfterPerCoreLeavesNoCoreBehind", _ =>
        {
            WriteTopology(6, 6);
            var fake = new FakeSmu(Slots7845HX);
            var smu = new RyzenSmu(Raphael, (command, arg) =>
            {
                // A set-all that misses a core.
                if (command == 0x07)
                    fake.Refuses.Add(10);
                var reply = fake.Send(command, arg);
                fake.Refuses.Clear();
                return reply;
            });
            Harness.Assert(smu.SetCoPerCore(Slots7845HX.ToDictionary(s => s, _ => -30), out var _), "per core");
            Harness.Assert(smu.SetCoAll(-5, out var _) && fake.Offsets.Values.All(o => o == -5), "all at -5");
            Harness.Assert(smu.SetCoAll(0, out var _) && fake.Offsets.Values.All(o => o == 0), "all at 0");
        });

        Harness.Scenario("RyzenSmu_SavedOffsets", _ =>
        {
            RyzenSmu.CpuCore[] cores = [new(0, 0), new(1, 1), new(2, 4)];
            Harness.AssertEqual("0:-27,1:-5,4:0", RyzenSmu.FormatOffsets(RyzenSmu.ParseOffsets("0:-27,1:-5,4:0", cores, -20)!), "round trip");
            Harness.AssertEqual("0:-40,1:0,4:-27", RyzenSmu.FormatOffsets(RyzenSmu.ParseOffsets("0:-60,1:15,4:-27", cores, -20)!), "in the range");
            Harness.AssertEqual("0:-40,1:-40,4:-40", RyzenSmu.FormatOffsets(RyzenSmu.ParseOffsets("", cores, -60)!), "no list, in the range");
            foreach (string? none in new[] { null, "" })
                Harness.AssertEqual("0:-20,1:-20,4:-20", RyzenSmu.FormatOffsets(RyzenSmu.ParseOffsets(none, cores, -20)!), "no list");
            foreach (string bad in new[] { "-27,-27,-27", "0:-27,1:-27", "0:-27,1:-27,5:-27", "0:-27,1:-27,4:-27,5:0", "0:-27,1:-27,1:-27,4:0", "0:-27,1:x,4:0" })
                Harness.Assert(RyzenSmu.ParseOffsets(bad, cores, -20) == null, "refused: " + bad);
        });

        // The MP1 mailbox of APUs has no read command.
        Harness.Scenario("RyzenSmu_ApuHasNoPerCore", _ =>
        {
            WriteTopology(8);
            var fake = new FakeSmu([0, 1, 2, 3, 4, 5, 6, 7]);
            (uint Command, uint Arg) sent = default;
            var smu = new RyzenSmu(Phoenix, (command, arg) => fake.Send((sent = (command, arg)).Command, arg));
            Harness.Assert(!smu.IsPerCoreSupported && smu.FindCores() == null && !smu.SetCoPerCore(new Dictionary<int, int> { [0] = -5 }, out var _), "off");
            Harness.Assert(smu.SetCoAll(-5, out var _), "all cores still works");
            Harness.AssertEqual((0x4Cu, 0xFFFFBu), sent, "MP1 command with a 20-bit offset");
        });
    }
}
