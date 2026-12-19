using StickFlash.Core;

namespace StickFlash.App;

/// <summary>State for one run of the Make Stick wizard.</summary>
sealed class StickSession
{
    public enum Step { Type, Boards, Stick }
    public static readonly string[] StepTitles = { "Stick type", "Boards", "USB stick" };

    public abstract record RunState;
    public sealed record Idle : RunState;
    public sealed record Writing : RunState;
    public sealed record Done(WriteReport Report, string Instructions) : RunState;
    public sealed record IsoDone(IsoReport Report, string Instructions) : RunState;
    public sealed record Formatted(FormatReport Report) : RunState;
    public sealed record Failed(string Message) : RunState;

    public event Action? Changed;
    void Notify() => Changed?.Invoke();

    public Step CurrentStep { get; private set; } = Step.Type;
    StickMode _mode = StickMode.Menu;
    public StickMode Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            if (_mode.HoldsOneBoard() && Picked.Count > 1)
            {
                var keep = Picked.First();
                Picked.Clear();
                Picked.Add(keep);
            }
            Notify();
        }
    }
    public HashSet<string> Picked { get; } = new();
    public string Query { get; private set; } = "";

    public List<DiskInfo> DiskList { get; private set; } = new();
    public string? DiskID { get; private set; }
    public bool TemplateReady { get; private set; } = StickTemplate.Exists;
    public bool TemplateBuilding { get; private set; }
    public string? TemplateMessage { get; private set; }

    public RunState Run { get; private set; } = new Idle();
    public WritePhase Phase { get; private set; } = WritePhase.Checking;
    public double? PhaseFraction { get; private set; }
    public string Message { get; private set; } = "";
    public DateTime StartedAt { get; private set; } = DateTime.Now;

    /// <summary>Why a board can't go on an auto-flash stick or an ISO (computed once per window).</summary>
    readonly Dictionary<(StickMode, string), string> _modeBlockers = new();
    public string? ModeBlocker(string id) => _modeBlockers.GetValueOrDefault((Mode, id));

    CancellationTokenSource? _poll;

    public bool IsWriting => Run is Writing;

    public void GoTo(Step step) { CurrentStep = step; Notify(); }
    public void SetQuery(string q) { Query = q; Notify(); }
    public void SelectDisk(string id) { DiskID = id; Notify(); }

    // MARK: Plan

    public List<StickSelection> Selections(IEnumerable<ScanResult> results) =>
        results.Where(r => Picked.Contains(r.Id) && r.Catalog.Bios.Count > 0)
               .Select(r => new StickSelection(r.Folder, r.Catalog, r.Catalog.Bios[0])).ToList();

    public StickPlan Preview(IEnumerable<ScanResult> results) => StickPlanner.Plan(Selections(results), Mode);

    public void ComputeModeBlockers(IEnumerable<ScanResult> results)
    {
        foreach (var r in results)
            foreach (var mode in new[] { StickMode.Auto, StickMode.Iso })
            {
                var reason = r.Catalog.Bios.Count == 0 ? "No BIOS image."
                    : StickPlanner.Plan(new[] { new StickSelection(r.Folder, r.Catalog, r.Catalog.Bios[0]) }, mode).Blockers.FirstOrDefault();
                if (reason != null) _modeBlockers[(mode, r.Id)] = reason;
            }
    }

    public void Toggle(string id)
    {
        if (Picked.Contains(id)) Picked.Remove(id);
        else if (Mode.HoldsOneBoard()) { Picked.Clear(); Picked.Add(id); }
        else Picked.Add(id);
        Notify();
    }

    public void SetPicked(IEnumerable<string> ids)
    {
        Picked.Clear();
        foreach (var id in ids) Picked.Add(id);
        Notify();
    }

    // MARK: Disks

    public void StartPolling(bool includeDiskImages)
    {
        _poll?.Cancel();
        var cts = new CancellationTokenSource();
        _poll = cts;
        Poll(includeDiskImages, cts.Token);
    }

    async void Poll(bool includeDiskImages, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            List<DiskInfo> found;
            try { found = await Task.Run(() => Disks.ListExternal(includeDiskImages)); }
            catch { found = new List<DiskInfo>(); }
            if (token.IsCancellationRequested) return;
            if (!IsWriting)
            {
                var changed = false;
                if (!found.SequenceEqual(DiskList)) { DiskList = found; changed = true; }
                if (DiskID is { } id && !found.Any(d => d.Identifier == id)) { DiskID = null; changed = true; }
                if (DiskID == null && found.Count == 1) { DiskID = found[0].Identifier; changed = true; }
                if (changed) Notify();
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), token); } catch (TaskCanceledException) { return; }
        }
    }

    public void StopPolling() { _poll?.Cancel(); _poll = null; }

    // MARK: Template

    public async void BuildTemplate(string image)
    {
        TemplateBuilding = true;
        TemplateMessage = $"Copying {Path.GetFileName(image)}…";
        Notify();
        var ui = SynchronizationContext.Current;
        try
        {
            await Task.Run(() => StickTemplate.Build(image, log: line => ui?.Post(_ => { TemplateMessage = line; Notify(); }, null)));
            TemplateReady = true;
            TemplateMessage = null;
        }
        catch (Exception e)
        {
            TemplateMessage = e.Message;
        }
        TemplateBuilding = false;
        Notify();
    }

    // MARK: Write

    public async void Write(IReadOnlyList<ScanResult> results, bool allowDiskImages)
    {
        if (DiskID is not { } id || DiskList.FirstOrDefault(d => d.Identifier == id) is not { } picked) return;
        var sels = Selections(results);
        var mode = Mode;
        Run = new Writing();
        Phase = WritePhase.Checking;
        PhaseFraction = 0;
        Message = "Starting…";
        StartedAt = DateTime.Now;
        Notify();
        var ui = SynchronizationContext.Current;
        try
        {
            var (report, instructions) = await Task.Run(() =>
            {
                var plan = StickPlanner.Plan(sels, mode);
                var report = new StickWriter(allowDiskImages).Write(plan, id, (WriteEvent e) => ui?.Post(_ => Apply(e), null), picked);
                var readme = plan.Generated.FirstOrDefault(g => g.Dest == "README.TXT")?.Text;
                return (report, readme ?? MenuInstructions(sels));
            });
            Run = new Done(report, instructions);
        }
        catch (Exception e)
        {
            Run = new Failed(e.Message);
        }
        Notify();
    }

    void Begin()
    {
        Run = new Writing();
        Phase = WritePhase.Checking;
        PhaseFraction = 0;
        Message = "Starting…";
        StartedAt = DateTime.Now;
        Notify();
    }

    public async void SaveIso(IReadOnlyList<ScanResult> results, string path)
    {
        if (IsWriting || Selections(results).FirstOrDefault() is not { } pick) return;
        Begin();
        var ui = SynchronizationContext.Current;
        try
        {
            var (report, steps) = await Task.Run(() =>
            {
                var plan = StickPlanner.Plan(new[] { pick }, StickMode.Iso);
                var made = new IsoWriter().Write(plan, path, e => ui?.Post(_ => Apply(e), null));
                return (made, plan.Generated.First(g => g.Dest == "README.TXT").Text);
            });
            Run = new IsoDone(report, steps);
        }
        catch (Exception e) { Run = new Failed(e.Message); }
        Notify();
    }

    /// <summary>Erases `target`, the disk shown in the question, and sets it up as chosen.</summary>
    public async void Format(FormatOptions options, DiskInfo target, bool allowDiskImages)
    {
        if (IsWriting) return;
        Begin();
        var ui = SynchronizationContext.Current;
        try
        {
            var report = await Task.Run(() => new StickFormatter(allowDiskImages).Format(target.Identifier, options, e => ui?.Post(_ => Apply(e), null), target));
            Run = new Formatted(report);
        }
        catch (Exception e) { Run = new Failed(e.Message); }
        Notify();
    }

    void Apply(WriteEvent e)
    {
        if (!IsWriting || e.Phase < Phase) return;
        Phase = e.Phase;
        PhaseFraction = e.Fraction;
        Message = e.Message;
        Notify();
    }

    public static string MenuInstructions(List<StickSelection> sels)
    {
        var lines = new List<string> { "StickFlash menu stick", "" };
        lines.AddRange(sels.Select(s => $"• {s.Catalog.Vendor.Raw()} {s.Catalog.DisplayName}  BIOS {s.Entry.Version}  ({(s.Entry.Boot == BootMode.Legacy ? "Legacy" : "UEFI")} boot)"));
        lines.AddRange(new[]
        {
            "", "1. Plug the stick into a rear USB port and power on.",
            "2. Press the boot menu key (F11 on Supermicro and ASRock Rack, F12 on Gigabyte).",
            "   Legacy boards: pick the entry WITHOUT \"UEFI\". UEFI boards: pick \"UEFI:\" (Secure Boot off).",
            "3. Pick the board (\"<< this board\" marks the match), the version, Back up, then Flash.",
            "4. When it finishes: pull both power cords for 30 s, then load optimized defaults in setup.",
        });
        return string.Join("\n", lines);
    }

    public void BackToStick() { Run = new Idle(); CurrentStep = Step.Stick; Notify(); }

    public void Reset() { Run = new Idle(); CurrentStep = Step.Boards; Notify(); }
}
