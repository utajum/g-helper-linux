using System.Globalization;

namespace GHelper.Linux.Platform.Linux;

/// <summary>
/// Interface to the ryzen_smu kernel driver for Curve Optimizer (CO) undervolting.
///
/// Public API mirrors the Windows g-helper PawnIO.RyzenSmuService: SetCoAll / ResetCoAll,
/// plus IsAvailable (analogous to CanSetCoAll / IsInitialized). The backend is different
/// (ryzen_smu sysfs vs. PawnIO), but the SMU protocol and CO semantics are the same.
///
/// CO works via SMU mailbox commands (NOT x86 MSRs):
///   Userspace → ryzen_smu sysfs → PCI config → SMN bus → SMU mailbox → SMU firmware
///
/// The ryzen_smu driver exposes:
///   /sys/kernel/ryzen_smu_drv/rsmu_cmd   - write: trigger RSMU command (blocks until done)
///                                           read: response status (0x01 = OK)
///   /sys/kernel/ryzen_smu_drv/mp1_smu_cmd - same for the MP1 mailbox (APUs)
///   /sys/kernel/ryzen_smu_drv/smu_args   - write: set 6x uint32 LE arguments (24 bytes)
///                                           read: response arguments after command
///   /sys/kernel/ryzen_smu_drv/codename   - CPU codename ID from driver
///
/// Protocol (from ryzen_smu drv.c, mutex-serialized in kernel):
///   1. Write 24 bytes to smu_args
///   2. Write 4 bytes to rsmu_cmd - triggers command, blocks until SMU responds
///   3. Read 4 bytes from rsmu_cmd - response status
///   4. Read 24 bytes from smu_args - response data
///
/// Command IDs verified from ZenStates-Core (irusanov/ZenStates-Core):
///   Zen4Settings.cs + DragonRangeSettings.cs (identical RSMU CO commands)
///   APU MP1 IDs from Windows G-Helper (app/Pawn/RyzenSmu.cs) and ryzenadj
///
/// CO values are NOT persistent - they reset on every reboot.
///
/// SAFETY:
///   - Startup validation (RSMU only): sends a read-only GetDldoPsmMargin before allowing writes
///   - Range clamped to [MinCPUUV, MaxCPUUV] (matches Windows CpuInfo.MinCPUUV/MaxCPUUV)
///   - Read-back verification after every write (RSMU only)
///   - Per core: a core that does not read back its offset sets all cores to 0
///   - All SMU interactions logged
///   - Application-level lock, shared with ryzenadj (RyzenPower.SmuLock)
/// </summary>
public sealed class RyzenSmu
{
    private const string DriverPath = "/sys/kernel/ryzen_smu_drv";
    private const string RsmuCmdPath = DriverPath + "/rsmu_cmd";
    private const string Mp1CmdPath = DriverPath + "/mp1_smu_cmd";
    private const string SmuArgsPath = DriverPath + "/smu_args";
    private const string CodenamePath = DriverPath + "/codename";
    private const string VersionPath = DriverPath + "/version";

    // SMU response codes (from ryzen_smu smu.h)
    private const uint SMU_RETURN_OK = 0x01;
    private const uint SMU_RETURN_FAILED = 0xFF;
    private const uint SMU_RETURN_UNKNOWN_CMD = 0xFE;
    private const uint SMU_RETURN_CMD_REJECTED_PREREQ = 0xFD;
    private const uint SMU_RETURN_CMD_REJECTED_BUSY = 0xFC;

    // UV bounds matching Windows PawnIO.CpuInfo.MinCPUUV / MaxCPUUV (config min_uv / max_uv).
    // BIOS Curve Optimizer range is [-30, +30] but Windows uses [-40, 0]; SMU firmware
    // will reject or clamp values beyond what the silicon accepts.
    // 0 is always in the range: a reset goes there.
    public static int MinCPUUV => Math.Min(0, Helpers.AppConfig.Get("min_uv", -40));
    public static int MaxCPUUV => Math.Max(0, Helpers.AppConfig.Get("max_uv", 0));

    /// <summary>
    /// Curve Optimizer command IDs, per CPU generation. RSMU IDs from ZenStates-Core
    /// (Zen3Settings.cs, Zen4Settings.cs, DragonRangeSettings.cs), MP1 IDs from Windows G-Helper and ryzenadj.
    /// </summary>
    private record SmuCommandSet(
        uint SetAllCoreCO,    // SetAllDldoPsmMargin
        uint SetPerCoreCO,    // SetDldoPsmMargin
        uint GetPerCoreCO,    // GetDldoPsmMargin (read-only, used for validation)
        bool Mp1 = false      // MP1 mailbox, no read command
    );

    // ryzen_smu codename IDs (from amkillam/ryzen_smu smu.h enum smu_processor_codename)
    // RSMU command IDs verified from ZenStates-Core source. Startup validation probe
    // (GetDldoPsmMargin) catches wrong RSMU command IDs before any writes happen.
    private const int CODENAME_REMBRANDT = 11;     // Zen 3+ APU (Ryzen 6000 mobile)
    private const int CODENAME_VERMEER = 12;       // Zen 3 desktop (Ryzen 5000)
    private const int CODENAME_CEZANNE = 14;       // Zen 3 APU (Ryzen 5000G)
    private const int CODENAME_RAPHAEL = 20;       // Zen 4 desktop + Dragon Range mobile - TESTED
    private const int CODENAME_PHOENIX = 21;       // Zen 4 APU (Ryzen 7040)
    private const int CODENAME_STRIX_POINT = 22;   // Zen 5 mobile (Ryzen AI 300)
    private const int CODENAME_GRANITE_RIDGE = 23; // Zen 5 desktop (Ryzen 9000)
    private const int CODENAME_HAWK_POINT = 24;    // Zen 4 refresh (Ryzen 8000 mobile)
    private const int CODENAME_STRIX_HALO = 26;    // Zen 5 (Ryzen AI 300 HX)

    // Enabled codenames. On RSMU the startup validation probe ensures safety - if the SMU rejects
    // the GetDldoPsmMargin read, CO disables itself before any writes happen.
    private static readonly Dictionary<int, SmuCommandSet> CommandSets = new()
    {
        // Zen 3 RSMU - ZenStates-Core/SMUSettings/Zen3Settings.cs
        [CODENAME_VERMEER] = new(SetAllCoreCO: 0x0B, SetPerCoreCO: 0x0A, GetPerCoreCO: 0x7C),

        // Zen 4 RSMU - ZenStates-Core/SMUSettings/Zen4Settings.cs + DragonRangeSettings.cs (identical)
        [CODENAME_RAPHAEL] = new(SetAllCoreCO: 0x07, SetPerCoreCO: 0x06, GetPerCoreCO: 0xD5),

        // Zen 5 RSMU - ZenStates-Core/SMUSettings/Zen5Settings.cs
        [CODENAME_GRANITE_RIDGE] = new(SetAllCoreCO: 0x07, SetPerCoreCO: 0x06, GetPerCoreCO: 0xD5),

        // APUs: MP1 like Windows G-Helper and ryzenadj; RSMU 0x07 returns OK but does nothing (#200)
        [CODENAME_CEZANNE] = new(SetAllCoreCO: 0x55, SetPerCoreCO: 0x54, GetPerCoreCO: 0, Mp1: true),
        [CODENAME_REMBRANDT] = new(SetAllCoreCO: 0x4C, SetPerCoreCO: 0x4B, GetPerCoreCO: 0, Mp1: true),
        [CODENAME_PHOENIX] = new(SetAllCoreCO: 0x4C, SetPerCoreCO: 0x4B, GetPerCoreCO: 0, Mp1: true),
        [CODENAME_HAWK_POINT] = new(SetAllCoreCO: 0x4C, SetPerCoreCO: 0x4B, GetPerCoreCO: 0, Mp1: true),
        [CODENAME_STRIX_POINT] = new(SetAllCoreCO: 0x4C, SetPerCoreCO: 0x4B, GetPerCoreCO: 0, Mp1: true),
        [CODENAME_STRIX_HALO] = new(SetAllCoreCO: 0x4C, SetPerCoreCO: 0x4B, GetPerCoreCO: 0, Mp1: true),
    };

    public const int SlotsPerCcd = 8;

    /// <summary>A core as the OS and the SMU see it. The OS skips the slots AMD turned off, the SMU does not.</summary>
    /// <param name="Cpu">OS number of the core's first thread.</param>
    /// <param name="Slot">Physical slot: CCD * 8 + position in the CCD.</param>
    public readonly record struct CpuCore(int Cpu, int Slot)
    {
        public int Ccd => Slot / SlotsPerCcd;
    }

    /// <summary>A core that did not take its offset.</summary>
    /// <param name="Core">The first one, if there is more than one.</param>
    /// <param name="Offset">The offset that it did not take.</param>
    /// <param name="ResetOk">All cores then went to 0. False: the offsets are not certain.</param>
    public readonly record struct RefusedOffset(CpuCore Core, int Offset, bool ResetOk);

    private readonly Func<uint, uint, (uint status, uint[]? results)>? _testMailbox;
    private IReadOnlyList<CpuCore>? _cores;
    private bool _canCheckSlot0; // see ReadSlot

    private SmuCommandSet? _commands;
    private string CmdPath => _commands?.Mp1 == true ? Mp1CmdPath : RsmuCmdPath;
    private int _codename = -1;

    /// <summary>Whether the driver is present, the CPU is supported, and validation passed.</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>Human-readable reason if IsAvailable is false.</summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>Only write access was missing; the udev rule can still give it.</summary>
    public bool NoWriteAccess { get; private set; }

    /// <summary>ryzen_smu codename ID.</summary>
    public int Codename => _codename;

    /// <summary>Per-core offsets need the read command: it finds the active cores and checks each write.</summary>
    public bool IsPerCoreSupported => IsAvailable && _commands is { Mp1: false };

    /// <summary>Tests: a mailbox without the driver.</summary>
    internal RyzenSmu(int codename, Func<uint, uint, (uint status, uint[]? results)> mailbox)
    {
        _codename = codename;
        _commands = CommandSets[codename];
        _testMailbox = mailbox;
        IsAvailable = true;
    }

    public RyzenSmu()
    {
        try
        {
            if (!Directory.Exists(DriverPath))
            {
                UnavailableReason = "ryzen_smu driver not loaded";
                Helpers.Logger.WriteLine("RyzenSmu: " + UnavailableReason);
                return;
            }

            var codenameStr = SysfsHelper.ReadAttribute(CodenamePath);
            if (codenameStr == null || !int.TryParse(codenameStr, out _codename))
            {
                UnavailableReason = "could not read CPU codename from driver";
                Helpers.Logger.WriteLine("RyzenSmu: " + UnavailableReason);
                return;
            }

            if (!CommandSets.TryGetValue(_codename, out _commands))
            {
                UnavailableReason = $"unsupported CPU codename {_codename}";
                Helpers.Logger.WriteLine("RyzenSmu: " + UnavailableReason);
                return;
            }

            // Check write permissions on command files
            if (!IsWritable(CmdPath) || !IsWritable(SmuArgsPath))
            {
                UnavailableReason = "no write permission on ryzen_smu files (need root or udev rule)";
                Helpers.Logger.WriteLine("RyzenSmu: " + UnavailableReason);
                NoWriteAccess = true;
                return;
            }

            var version = SysfsHelper.ReadAttribute(VersionPath);
            string codenameLabel = _codename switch
            {
                CODENAME_REMBRANDT => "Rembrandt (Zen 3+ APU)",
                CODENAME_VERMEER => "Vermeer (Zen 3)",
                CODENAME_CEZANNE => "Cezanne (Zen 3 APU)",
                CODENAME_RAPHAEL => "Raphael/DragonRange (Zen 4)",
                CODENAME_PHOENIX => "Phoenix (Zen 4 APU)",
                CODENAME_STRIX_POINT => "Strix Point (Zen 5 mobile)",
                CODENAME_GRANITE_RIDGE => "Granite Ridge (Zen 5)",
                CODENAME_HAWK_POINT => "Hawk Point (Zen 4 refresh)",
                CODENAME_STRIX_HALO => "Strix Halo (Zen 5)",
                _ => $"unknown ({_codename})"
            };
            Helpers.Logger.WriteLine($"RyzenSmu: codename={_codename} ({codenameLabel}), SMU firmware={version}");

            // Validate: send a read-only GetDldoPsmMargin for CCD0/core0.
            // If the SMU rejects this with "unknown command", the command set is wrong
            // and we must NOT attempt any writes.
            if (!ValidateCommandSet())
            {
                UnavailableReason = "SMU command validation failed - CO commands not accepted by firmware";
                Helpers.Logger.WriteLine("RyzenSmu: " + UnavailableReason);
                _commands = null; // Prevent any further use
                return;
            }

            Helpers.Logger.WriteLine("RyzenSmu: validation passed, Curve Optimizer available");
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            UnavailableReason = $"initialization error: {ex.Message}";
            Helpers.Logger.WriteLine("RyzenSmu: init failed", ex);
        }
    }

    /// <summary>
    /// Validate the command set by sending a read-only GetDldoPsmMargin.
    /// This is non-destructive - it only reads the current CO value for CCD0/core0.
    /// Returns true if the SMU accepted the command (status = OK).
    /// </summary>
    private bool ValidateCommandSet()
    {
        if (_commands == null)
            return false;

        if (_commands.Mp1)
        {
            Helpers.Logger.WriteLine("RyzenSmu: MP1 has no read-only probe, the driver checks MP1 at load");
            return true;
        }

        Helpers.Logger.WriteLine("RyzenSmu: validating with GetDldoPsmMargin (read-only) for CCD0/core0...");

        // CCD0, core0 mask
        uint coreMask = 0; // (0 << 28) | (0 << 20) = 0

        var (status, _) = SendRsmuCommandRaw(_commands.GetPerCoreCO, coreMask);

        if (status == SMU_RETURN_OK)
        {
            Helpers.Logger.WriteLine("RyzenSmu: validation OK - GetDldoPsmMargin accepted");
            return true;
        }
        else if (status == SMU_RETURN_UNKNOWN_CMD)
        {
            Helpers.Logger.WriteLine($"RyzenSmu: VALIDATION FAILED - SMU returned 'unknown command' (0x{status:X2}). " +
                "Command IDs may not match this firmware version. Disabling CO to prevent damage.");
            return false;
        }
        else
        {
            Helpers.Logger.WriteLine($"RyzenSmu: validation returned unexpected status 0x{status:X2}. " +
                "Disabling CO as a safety precaution.");
            return false;
        }
    }

    /// <summary>
    /// Set Curve Optimizer offset for ALL cores. Mirrors Windows RyzenSmuService.SetCoAll.
    /// </summary>
    /// <param name="offset">CO offset, clamped to [MinCPUUV, MaxCPUUV]. Negative = undervolt.</param>
    /// <param name="refused">A core that did not take the offset. Only known after <see cref="FindCores"/>.</param>
    /// <returns>True if the SMU accepted the command. Read-back (RSMU only) is logged; a mismatch
    /// does NOT flip the return to false (the write itself still succeeded), except after
    /// <see cref="FindCores"/>: then every core must read back the offset, as in <see cref="SetCoPerCore"/>.</returns>
    public bool SetCoAll(int offset, out RefusedOffset? refused)
    {
        refused = null;
        lock (RyzenPower.Shared.SmuLock)
        {
            offset = Math.Clamp(offset, MinCPUUV, MaxCPUUV);
            if (_cores != null && offset != 0)
                return SetCoPerCore(_cores.ToDictionary(c => c.Slot, _ => offset), out refused);
            if (WriteCoAll(offset))
                return true;
            foreach (var core in _cores ?? [])
                if (refused == null && ReadSlot(core.Slot) != 0)
                    refused = new RefusedOffset(core, 0, ResetOk: false);
            return false;
        }
    }

    private bool WriteCoAll(int offset)
    {
        if (!IsAvailable || _commands == null)
            return false;

        // MP1 all-core takes a 20-bit value (ryzenadj: 0x100000 - N)
        uint encoded = _commands.Mp1 ? (uint)offset & 0xFFFFF : EncodeCOMargin(offset);

        Helpers.Logger.WriteLine($"RyzenSmu: SetCoAll offset={offset} encoded=0x{encoded:X4}");

        bool ok = SendRsmuCommand(_commands.SetAllCoreCO, encoded);
        if (!ok)
            Helpers.Logger.WriteLine("RyzenSmu: SetCoAll FAILED");

        // Per-core offsets may be set: none of them may stay behind, also if the command failed.
        if (_cores != null)
            return _cores.Count(c => ReadSlot(c.Slot) != offset && !WriteSlot(c.Slot, offset)) == 0;

        if (!ok || _commands.Mp1)
            return ok;

        // Read-back verification: check core 0 to confirm the value took effect
        int? readback = ReadSlot(0);
        if (readback != null)
        {
            Helpers.Logger.WriteLine($"RyzenSmu: SetCoAll readback CCD0/core0 = {readback}");
            if (readback != offset)
                Helpers.Logger.WriteLine($"RyzenSmu: WARNING - readback ({readback}) differs from requested ({offset})");
        }
        else
        {
            Helpers.Logger.WriteLine("RyzenSmu: SetCoAll readback failed (write may still have succeeded)");
        }

        return true;
    }

    /// <summary>
    /// Set one Curve Optimizer offset per core. If a core does not take its offset, all cores
    /// go to 0: a mix of old and new values must not stay.
    /// </summary>
    /// <param name="offsets">Offset by slot, for every core of <see cref="FindCores"/>. Clamped to [MinCPUUV, MaxCPUUV].</param>
    /// <param name="refused">The core that stopped the apply, null if there was none.</param>
    public bool SetCoPerCore(IReadOnlyDictionary<int, int> offsets, out RefusedOffset? refused)
    {
        refused = null;
        lock (RyzenPower.Shared.SmuLock)
        {
            if (FindCores() is not { } cores || !cores.Select(c => c.Slot).ToHashSet().SetEquals(offsets.Keys))
                return false;

            var clamped = offsets.ToDictionary(o => o.Key, o => Math.Clamp(o.Value, MinCPUUV, MaxCPUUV));
            Helpers.Logger.WriteLine($"RyzenSmu: SetCoPerCore {FormatOffsets(clamped)}");
            foreach (var core in cores)
            {
                if (WriteSlot(core.Slot, clamped[core.Slot]))
                    continue;
                bool resetOk = WriteCoAll(0);
                Helpers.Logger.WriteLine(resetOk
                    ? "RyzenSmu: SetCoPerCore FAILED, all cores set to 0"
                    : "RyzenSmu: SetCoPerCore FAILED and the reset to 0 too. Offsets are unknown until a reboot");
                refused = new RefusedOffset(core, clamped[core.Slot], resetOk);
                return false;
            }
            return true;
        }
    }

    /// <summary>Write one core and read it back. Only the value read back counts, see <see cref="Answers"/>.
    /// There is a second try: one lost reply looks like a core that did not take its offset.</summary>
    private bool WriteSlot(int slot, int offset)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            SendRsmuCommand(_commands!.SetPerCoreCO, CoreMask(slot) | EncodeCOMargin(offset));
            int? readback = ReadSlot(slot);
            if (readback == offset)
                return true;
            Helpers.Logger.WriteLine($"RyzenSmu: slot {slot} reads {readback?.ToString() ?? "nothing"}, not {offset}");
        }
        return false;
    }

    /// <summary>
    /// The active cores with their physical slot, in OS order. Null if the SMU and the OS do not
    /// agree on them. The first call asks the SMU; the result is kept.
    /// </summary>
    public IReadOnlyList<CpuCore>? FindCores()
    {
        if (!IsPerCoreSupported)
            return null;
        lock (RyzenPower.Shared.SmuLock)
        {
            if (_cores != null)
                return _cores;
            // A core that is offline still has a slot, and Linux does not show which one.
            if (ReadCpuList("online") != ReadCpuList("present"))
            {
                Helpers.Logger.WriteLine("RyzenSmu: no per-core offsets while a CPU is offline");
                return null;
            }
            var os = ReadOsCores();
            // Two passes in a row must agree: a lost reply looks like a slot that is off.
            List<int>? active = null;
            for (int attempt = 0; attempt < 4 && _cores == null; attempt++)
            {
                var pass = ProbeSlots(os.Count);
                if (pass != null && active != null && pass.SequenceEqual(active))
                    _cores = MatchCores(os, pass);
                active = pass;
            }
            if (_cores?.FirstOrDefault(c => c.Slot != 0) is { Slot: > 0 } other)
                _canCheckSlot0 = Answers(other.Slot, 1) == true || Answers(other.Slot, 1) == true;
            Helpers.Logger.WriteLine(_cores != null
                ? "RyzenSmu: cores (CPU=slot) " + string.Join(' ', _cores.Select(c => $"{c.Cpu}={c.Slot}"))
                : $"RyzenSmu: no per-core offsets, SMU slots [{string.Join(',', active ?? [])}], OS cores [{string.Join(" | ", os.Select(c => string.Join(',', c)))}]");
            return _cores;
        }
    }

    /// <summary>
    /// The slots that answer a read, in the CCDs that Linux shows. A slot that is turned off does not.
    /// Null if the mailbox did not work.
    /// </summary>
    private List<int>? ProbeSlots(int ccds)
    {
        var active = new List<int>();
        for (int slot = 0; slot < ccds * SlotsPerCcd; slot++)
        {
            if (Answers(slot, 0) is not { } answers)
                return null;
            if (answers)
                active.Add(slot);
        }

        // The argument of slot 0 is 0, so no answer looks like an offset of 0. Ask again with 1 in the
        // offset field: an active slot ignores it, a slot that is off returns it (seen on a 7845HX at -27).
        // If an active slot returns it too, this CPU does not ignore it, and slot 0 counts as active.
        if (active.Count > 0 && active[0] != 0)
        {
            if (Answers(0, 1) is not { } slot0 || Answers(active[0], 1) is not { } other)
                return null;
            if (slot0 || !other)
                active.Insert(0, 0);
        }
        return active;
    }

    /// <summary>
    /// Whether the SMU answers a read of this slot. Null if the mailbox did not work. The driver reports OK for
    /// a rejected command too (ryzen_smu smu.c checks the response only when its retry counter is exactly 0).
    /// Nothing wrote the argument register then, so the argument comes back unchanged (seen on Phoenix, issue #200).
    /// </summary>
    private bool? Answers(int slot, uint offsetField)
    {
        uint arg = CoreMask(slot) | offsetField;
        var (status, results) = SendRsmuCommandRaw(_commands!.GetPerCoreCO, arg);
        return status == 0 ? null : status == SMU_RETURN_OK && results != null && results[0] != arg;
    }

    /// <summary>Pair OS cores with active slots, both in ascending order. Each CCD must have the same
    /// number of cores on both sides.</summary>
    private static IReadOnlyList<CpuCore>? MatchCores(List<List<int>> osCcds, List<int> slots)
    {
        var smuCcds = slots.GroupBy(s => s / SlotsPerCcd).Select(g => g.ToList()).ToList();
        if (osCcds.Count == 0 || !osCcds.Select(c => c.Count).SequenceEqual(smuCcds.Select(c => c.Count)))
            return null;
        return osCcds.SelectMany(c => c).Zip(slots, (cpu, slot) => new CpuCore(cpu, slot)).ToList();
    }

    private static string? ReadCpuList(string name) =>
        SysfsHelper.ReadAttribute(SysfsHelper.HostPath("/sys/devices/system/cpu/" + name));

    /// <summary>First thread of each core, one list per CCD (= per L3 cache), in ascending order.</summary>
    private static List<List<int>> ReadOsCores()
    {
        var cores = new Dictionary<(int L3, int Core), int>();
        try
        {
            foreach (var dir in Directory.GetDirectories(SysfsHelper.HostPath("/sys/devices/system/cpu"), "cpu*"))
            {
                if (!int.TryParse(Path.GetFileName(dir)[3..], out int cpu))
                    continue;
                int l3 = SysfsHelper.ReadInt(Path.Combine(dir, "cache/index3/id"), -1);
                int core = SysfsHelper.ReadInt(Path.Combine(dir, "topology/core_id"), -1);
                if (l3 < 0 || core < 0)
                    return [];
                cores[(l3, core)] = Math.Min(cpu, cores.GetValueOrDefault((l3, core), int.MaxValue));
            }
        }
        catch (Exception ex)
        {
            Helpers.Logger.WriteLine("RyzenSmu: could not read the CPU topology", ex);
        }
        return cores.OrderBy(c => c.Key).GroupBy(c => c.Key.L3, c => c.Value).Select(g => g.ToList()).ToList();
    }

    /// <summary>Offsets as saved in the config: "slot:offset,...", for example "0:-27,1:-30".</summary>
    public static string FormatOffsets(IReadOnlyDictionary<int, int> offsets) =>
        string.Join(',', offsets.OrderBy(o => o.Key).Select(o => string.Create(CultureInfo.InvariantCulture, $"{o.Key}:{o.Value}")));

    /// <summary>The offset of each core by slot, in the range [MinCPUUV, MaxCPUUV]. Without a saved list, all
    /// cores are at the all-core offset. Null if the list is not for exactly these cores.</summary>
    public static Dictionary<int, int>? ParseOffsets(string? saved, IReadOnlyList<CpuCore> cores, int allCore)
    {
        if (string.IsNullOrEmpty(saved))
            return cores.ToDictionary(c => c.Slot, _ => Math.Clamp(allCore, MinCPUUV, MaxCPUUV));
        var offsets = new Dictionary<int, int>();
        foreach (var part in saved.Split(','))
        {
            var pair = part.Split(':');
            if (pair.Length != 2
                || !int.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out int slot)
                || !int.TryParse(pair[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int offset)
                || !offsets.TryAdd(slot, Math.Clamp(offset, MinCPUUV, MaxCPUUV)))
                return null;
        }
        return cores.Select(c => c.Slot).ToHashSet().SetEquals(offsets.Keys) ? offsets : null;
    }

    /// <summary>
    /// SMU argument for one core (verified from ZenStates-Core Cpu.cs MakeCoreMask for Family > 17h):
    ///   [31:28] = CCD index
    ///   [23:20] = core index within CCD
    ///   [15:0]  = CO margin (16-bit two's complement), for a write
    /// </summary>
    private static uint CoreMask(int slot) => ((uint)(slot / SlotsPerCcd) << 28) | ((uint)(slot % SlotsPerCcd) << 20);

    /// <summary>Read the current CO offset of one core (non-destructive). Null without an answer.</summary>
    private int? ReadSlot(int slot)
    {
        uint arg = CoreMask(slot);
        var (status, results) = SendRsmuCommandRaw(_commands!.GetPerCoreCO, arg);
        // The argument of slot 0 is 0, so there no answer looks like an offset of 0. Ask again with 1 in
        // the offset field, if this CPU ignores it.
        if (slot == 0 && _canCheckSlot0 && status == SMU_RETURN_OK && results is [0, ..])
            (status, results) = SendRsmuCommandRaw(_commands!.GetPerCoreCO, arg = 1);
        // No answer: see Answers.
        if (status != SMU_RETURN_OK || results == null || (results[0] == arg && (slot != 0 || _canCheckSlot0)))
            return null;

        // Decode args[0] as a 16-bit two's complement value (matches write encoding).
        // SMU firmware fills only the low 16 bits with the CO margin; upper bits are
        // not guaranteed to be sign-extended, so a raw cast to int32 would turn -22
        // (0xFFEA) into 65514. Sign-extend via a short cast.
        short margin = (short)(results[0] & 0xFFFF);
        return margin;
    }

    /// <summary>
    /// Reset CO for all cores to 0 (no offset). Mirrors Windows convention of calling
    /// SetCoAll(0) through ModeControl.ResetRyzen.
    /// </summary>
    public bool ResetCoAll()
    {
        Helpers.Logger.WriteLine("RyzenSmu: resetting all-core CO to 0");
        return SetCoAll(0, out _);
    }

    public bool IsIGpuSupported => false;

    public bool SetIGpuCoAll(int offset)
    {
        if (!IsIGpuSupported)
            return false;
        return false;
    }

    /// <summary>
    /// Encode a CO margin for the SMU.
    /// Verified from ZenStates-Core Utils.cs MakePsmMarginArg:
    ///   Negative: 16-bit two's complement (e.g., -22 → 0xFFEA)
    ///   Positive: raw value (e.g., +5 → 0x0005)
    /// </summary>
    private static uint EncodeCOMargin(int margin)
    {
        if (margin < 0)
            return (uint)((0x10000 + margin) & 0xFFFF);
        return (uint)(margin & 0xFFFF);
    }

    /// <summary>
    /// Send an RSMU command, returning only success/failure.
    /// </summary>
    private bool SendRsmuCommand(uint command, uint arg0)
    {
        var (status, _) = SendRsmuCommandRaw(command, arg0);
        return status == SMU_RETURN_OK;
    }

    /// <summary>
    /// Send an RSMU command and return the raw status + response arguments.
    /// Thread-safe via application-level lock (kernel also serializes internally).
    ///
    /// Protocol (verified from ryzen_smu drv.c):
    ///   1. Write 24 bytes to smu_args (6x uint32 LE)
    ///   2. Write 4 bytes to rsmu_cmd (triggers command, blocks until SMU responds)
    ///   3. Read 4 bytes from rsmu_cmd (response status)
    ///   4. Read 24 bytes from smu_args (response data)
    /// </summary>
    private (uint status, uint[]? results) SendRsmuCommandRaw(uint command, uint arg0)
    {
        lock (RyzenPower.Shared.SmuLock)
        {
            if (RyzenPower.Shared.TimedOut)
                return (0, null);
            if (_testMailbox != null)
                return _testMailbox(command, arg0);
            try
            {
                // Step 1: Write arguments (6x uint32 = 24 bytes, little-endian)
                var argsBytes = new byte[24];
                BitConverter.TryWriteBytes(argsBytes.AsSpan(0, 4), arg0);
                // args[1..5] remain 0

                File.WriteAllBytes(SmuArgsPath, argsBytes);

                // Step 2: Write command (triggers SMU execution, blocks)
                var cmdBytes = new byte[4];
                BitConverter.TryWriteBytes(cmdBytes.AsSpan(0, 4), command);
                File.WriteAllBytes(CmdPath, cmdBytes);

                // Step 3: Read response status.
                // sysfs files report st_size=4096 but only yield 4 actual bytes,
                // so File.ReadAllBytes (which trusts stream length) throws
                // "Unable to read beyond the end of the stream". Use fixed-size
                // buffer reads instead.
                var respBytes = ReadSysfsBytes(CmdPath, 4);
                if (respBytes.Length < 4)
                {
                    Helpers.Logger.WriteLine($"RyzenSmu: short response from {CmdPath} ({respBytes.Length} bytes)");
                    return (0, null);
                }

                uint status = BitConverter.ToUInt32(respBytes, 0);

                if (status != SMU_RETURN_OK)
                {
                    string statusName = status switch
                    {
                        SMU_RETURN_FAILED => "FAILED",
                        SMU_RETURN_UNKNOWN_CMD => "UNKNOWN_CMD",
                        SMU_RETURN_CMD_REJECTED_PREREQ => "REJECTED_PREREQ",
                        SMU_RETURN_CMD_REJECTED_BUSY => "REJECTED_BUSY",
                        _ => $"0x{status:X2}"
                    };
                    Helpers.Logger.WriteLine($"RyzenSmu: command 0x{command:X2} returned {statusName}");
                    return (status, null);
                }

                // Step 4: Read response arguments
                var resultBytes = ReadSysfsBytes(SmuArgsPath, 24);
                uint[]? results = null;
                if (resultBytes.Length >= 24)
                {
                    results = new uint[6];
                    for (int i = 0; i < 6; i++)
                        results[i] = BitConverter.ToUInt32(resultBytes, i * 4);
                }

                return (status, results);
            }
            catch (UnauthorizedAccessException ex)
            {
                Helpers.Logger.WriteLine($"RyzenSmu: permission denied for command 0x{command:X2} - need root or udev rule", ex);
                return (0, null);
            }
            catch (Exception ex)
            {
                Helpers.Logger.WriteLine($"RyzenSmu: command 0x{command:X2} exception", ex);
                return (0, null);
            }
        }
    }

    /// <summary>
    /// Read exactly <paramref name="count"/> bytes from a sysfs pseudo-file.
    /// sysfs files report st_size=4096 but contain far fewer bytes, so
    /// File.ReadAllBytes (which pre-allocates based on stream length) fails with
    /// "Unable to read beyond the end of the stream". This method opens the file
    /// and reads up to <paramref name="count"/> bytes without trusting the reported size.
    /// </summary>
    private static byte[] ReadSysfsBytes(string path, int count)
    {
        var buf = new byte[count];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        int total = 0;
        while (total < count)
        {
            int n = fs.Read(buf, total, count - total);
            if (n == 0)
                break;
            total += n;
        }
        if (total == count)
            return buf;
        var trimmed = new byte[total];
        Array.Copy(buf, trimmed, total);
        return trimmed;
    }

    /// <summary>Wait for write access to the command files, up to <paramref name="timeout"/>.
    /// <c>udevadm trigger</c> returns before the udev rule has run.</summary>
    public bool WaitForWriteAccess(TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (!IsWritable(CmdPath) || !IsWritable(SmuArgsPath))
        {
            if (DateTime.UtcNow >= end)
                return false;
            Thread.Sleep(250);
        }
        return true;
    }

    /// <summary>Check if a sysfs file is writable by the current user.</summary>
    private static bool IsWritable(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            using var fs = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Format an SMU status code for display.</summary>
    public static string FormatStatus(uint status) => status switch
    {
        SMU_RETURN_OK => "OK",
        SMU_RETURN_FAILED => "Failed",
        SMU_RETURN_UNKNOWN_CMD => "Unknown command",
        SMU_RETURN_CMD_REJECTED_PREREQ => "Rejected (prerequisite)",
        SMU_RETURN_CMD_REJECTED_BUSY => "Rejected (busy)",
        _ => $"Unknown (0x{status:X2})"
    };

}
