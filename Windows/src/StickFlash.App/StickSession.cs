using StickFlash.Core;

namespace StickFlash.App;

/// <summary>The stick being put together: what's on it, where it goes, and the write in progress (Mac: StickSession.swift).
/// The Format window keeps one of its own for its disk list and run.</summary>
sealed class StickSession
{
    public abstract record RunState;
    public sealed record Idle : RunState;
    public sealed record Writing : RunState;
    public sealed record Done(WriteReport Report, string Instructions) : RunState;
    public sealed record IsoDone(IsoReport Report, string Instructions) : RunState;
    public sealed record Formatted(FormatReport Report) : RunState;
    public sealed record Failed(string Message) : RunState;

    public event Action? Changed;
    void Notify() => Changed?.Invoke();

    public StickMode Mode { get; private set; } = StickMode.Menu;
    /// <summary>Picked boards and the BIOS version picked for each, in the order they were added.</summary>
    readonly List<(string Id, string Version)> _picks = new();
    public IReadOnlyList<(string Id, string Version)> Picks => _picks;
    public StickPlan Plan { get; private set; } = new(StickMode.Menu);
    /// <summary>Why the picked board can't go on an auto-flash stick.</summary>
    public string? AutoBlocker { get; private set; }
    /// <summary>Why the picked board can't go on an iKVM ISO.</summary>
    public string? IsoBlocker { get; private set; }

    public List<DiskInfo> DiskList { get; private set; } = new();
    public string? DiskID { get; private set; }
    /// <summary>Why a listed disk can't be used, by the same rules the writer enforces.</summary>
    public Dictionary<string, string> DiskProblems { get; private set; } = new();
    public bool TemplateReady { get; private set; } = StickTemplate.Exists;
    public bool TemplateBuilding { get; private set; }
    public string? TemplateMessage { get; private set; }

    public RunState Run { get; private set; } = new Idle();
    /// <summary>The Format button started this run, so the screens talk about that and not about boards.</summary>
    public bool IsFormat { get; private set; }
    /// <summary>The erase question is open: the target disk must not change under it.</summary>
    public bool Confirming { get; set; }
    public WritePhase Phase { get; private set; } = WritePhase.Checking;
    public double? PhaseFraction { get; private set; }
    public string Message { get; private set; } = "";
    public DateTime StartedAt { get; private set; } = DateTime.Now;

    CancellationTokenSource? _poll;

    public bool IsWriting => Run is Writing;
    public bool IsBusy => IsWriting;
    public bool IsIdle => Run is Idle;
    public DiskInfo? Disk => DiskList.FirstOrDefault(d => d.Identifier == DiskID);

    /// <summary>How full the stick drawing is: finished phases plus the part of the current one.</summary>
    public double Progress => Run switch
    {
        Writing => ((int)Phase + (PhaseFraction ?? 0)) / WritePhaseText.All.Length,
        Done or IsoDone or Formatted => 1,
        _ => 0,
    };

    public void SelectDisk(string id) { DiskID = id; Notify(); }

    // MARK: What goes on the stick

    public bool Contains(string id) => _picks.Any(p => p.Id == id);
    public string? VersionOf(string id) => _picks.FirstOrDefault(p => p.Id == id).Version;

    public void Add(ScanResult r, string? version = null)
    {
        var v = version ?? r.Catalog.Bios.FirstOrDefault()?.Version;
        if (IsBusy || v == null) return;
        // A second board only fits on a menu stick.
        if (Mode.HoldsOneBoard() && _picks.Count > 0 && !Contains(r.Id)) Mode = StickMode.Menu;
        var i = _picks.FindIndex(p => p.Id == r.Id);
        if (i >= 0) _picks[i] = (r.Id, v); else _picks.Add((r.Id, v));
        BackToBoards();
    }

    public void Remove(string id)
    {
        if (IsBusy) return;
        _picks.RemoveAll(p => p.Id == id);
        BackToBoards();
    }

    public void Clear()
    {
        if (IsBusy) return;
        _picks.Clear();
        BackToBoards();
    }

    public void Choose(StickMode mode)
    {
        if (IsBusy || (mode.HoldsOneBoard() && _picks.Count > 1)) return;
        Mode = mode;
        BackToBoards();
    }

    /// <summary>Leaves a finished result behind, since it was about a different stick.</summary>
    void BackToBoards() { if (!IsBusy) { Run = new Idle(); IsFormat = false; } Notify(); }

    public void ToIdle() { if (!IsBusy) { Run = new Idle(); IsFormat = false; Notify(); } }

    public List<StickSelection> Selections(IReadOnlyList<ScanResult> results) =>
        _picks.Select(p => (Pick: p, R: results.FirstOrDefault(r => r.Id == p.Id)))
              .Where(x => x.R != null && x.R.Catalog.Bios.Any(b => b.Version == x.Pick.Version))
              .Select(x => new StickSelection(x.R!.Folder, x.R.Catalog, x.R.Catalog.Bios.First(b => b.Version == x.Pick.Version)))
              .ToList();

    /// <summary>Works the plan out again after any change to the picks, the mode or the library.</summary>
    public void Replan(LibraryModel model)
    {
        if (model.Results.Count > 0 && !IsBusy)
            // Drop picks whose board or version is gone after a rescan or an edit.
            _picks.RemoveAll(p => !model.Results.Any(r => r.Id == p.Id && r.Catalog.Bios.Any(b => b.Version == p.Version)));
        var sels = Selections(model.Results);
        if (sels.Count == 0) { Plan = new StickPlan(Mode); AutoBlocker = null; IsoBlocker = null; return; }
        Plan = StickPlanner.Plan(sels, Mode);
        AutoBlocker = sels.Count == 1 ? StickPlanner.Plan(sels, StickMode.Auto).Blockers.FirstOrDefault() : null;
        IsoBlocker = sels.Count == 1 ? StickPlanner.Plan(sels, StickMode.Iso).Blockers.FirstOrDefault() : null;
    }

    /// <summary>Everything that stops this stick from being made, files first.</summary>
    public List<string> Problems(LibraryModel model)
    {
        var files = new List<string>();
        foreach (var (id, v) in _picks)
            if (model.Results.FirstOrDefault(r => r.Id == id) is { } r && r.Catalog.Bios.FirstOrDefault(b => b.Version == v) is { } e && model.IsMissing(r, e))
                files.Add($"{r.Catalog.DisplayName}: the BIOS image isn't in the folder.");
        return files.Count > 0 ? files : Plan.Blockers.ToList();
    }

    public bool CanBuild(LibraryModel model) => _picks.Count > 0 && TemplateReady && !TemplateBuilding && !IsBusy && Problems(model).Count == 0;
    public bool CanWrite(LibraryModel model) => CanBuild(model) && (Mode == StickMode.Iso || Disk != null);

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
            var problems = new Dictionary<string, string>();
            try
            {
                found = await Task.Run(() =>
                {
                    var disks = Disks.ListExternal(includeDiskImages);
                    foreach (var d in disks)
                    {
                        try { Disks.CheckWritable(d, TemplateSize, includeDiskImages); }
                        catch (Exception e) { problems[d.Identifier] = e.Message; }
                    }
                    return disks;
                });
            }
            catch { found = new List<DiskInfo>(); }
            if (token.IsCancellationRequested) return;
            if (!IsWriting)
            {
                var changed = false;
                if (!found.SequenceEqual(DiskList)) { DiskList = found; changed = true; }
                if (!problems.OrderBy(p => p.Key).SequenceEqual(DiskProblems.OrderBy(p => p.Key))) { DiskProblems = problems; changed = true; }
                // Never swap the target while the erase question is open.
                if (!Confirming)
                {
                    var usable = found.Where(d => !problems.ContainsKey(d.Identifier)).ToList();
                    if (DiskID is { } id && !usable.Any(d => d.Identifier == id)) { DiskID = null; changed = true; }
                    if (DiskID == null && usable.Count == 1) { DiskID = usable[0].Identifier; changed = true; }
                }
                if (changed) Notify();
            }
            try { await Task.Delay(TimeSpan.FromSeconds(2), token); } catch (TaskCanceledException) { return; }
        }
    }

    /// <summary>The smallest stick the writer accepts: the template must fit.</summary>
    static long TemplateSize
    {
        get { try { return StickTemplate.Exists ? new FileInfo(StickTemplate.DefaultPath).Length : 0; } catch { return 0; } }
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

    /// <summary>Settings → Rebuild: removes the template, so it is built again from the NY1 image.</summary>
    public void ForgetTemplate()
    {
        if (IsBusy) return;
        try { File.Delete(StickTemplate.DefaultPath); } catch { }
        TemplateReady = StickTemplate.Exists;
        Notify();
    }

    // MARK: Write

    void Begin(bool format)
    {
        IsFormat = format;
        Run = new Writing();
        Phase = WritePhase.Checking;
        PhaseFraction = 0;
        Message = "Starting…";
        StartedAt = DateTime.Now;
        Notify();
    }

    /// <summary>`target` is the disk the user was shown in the erase question.</summary>
    public async void Write(LibraryModel model, DiskInfo target)
    {
        if (!CanBuild(model)) return;
        var sels = Selections(model.Results);
        var mode = Mode;
        var allowDiskImages = model.AllowDiskImages;
        Begin(false);
        var ui = SynchronizationContext.Current;
        try
        {
            var (report, instructions) = await Task.Run(() =>
            {
                var plan = StickPlanner.Plan(sels, mode);
                var report = new StickWriter(allowDiskImages).Write(plan, target.Identifier, (WriteEvent e) => ui?.Post(_ => Apply(e), null), target);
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

    public async void SaveIso(LibraryModel model, string path)
    {
        if (!CanBuild(model) || Selections(model.Results).FirstOrDefault() is not { } pick) return;
        Begin(false);
        var ui = SynchronizationContext.Current;
        try
        {
            var (report, steps) = await Task.Run(() =>
            {
                var plan = StickPlanner.Plan(new[] { pick }, StickMode.Iso);
                var made = new IsoWriter().Write(plan, path, e => ui?.Post(_ => Apply(e), null));
                return (made, plan.Generated.FirstOrDefault(g => g.Dest == "README.TXT")?.Text ?? "");
            });
            Run = new IsoDone(report, steps);
        }
        catch (Exception e) { Run = new Failed(e.Message); }
        Notify();
    }

    /// <summary>Erases `target`, the disk shown in the question, and sets it up as chosen. Picked boards stay picked.</summary>
    public async void Format(FormatOptions options, DiskInfo target, bool allowDiskImages)
    {
        if (IsBusy) return;
        Begin(true);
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
        var keys = sels.GroupBy(s => s.Catalog.BootKey).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var press = keys.Count == 1 ? keys[0].Key
            : string.Join(" or ", keys.Select(k => $"{k.Key} ({string.Join(", ", k.Select(s => s.Catalog.DisplayName))})"));
        var boots = sels.Select(s => s.Entry.Boot == BootMode.Legacy).Distinct().ToList();
        var pick = boots.Count == 2 ? "Legacy boards: the entry WITHOUT \"UEFI\". UEFI boards: the \"UEFI:\" entry (Secure Boot off)."
            : boots.Contains(true) ? "Pick the stick: the entry WITHOUT \"UEFI\" (legacy boot)."
            : "Pick the stick: the \"UEFI:\" entry (Secure Boot off).";
        var lines = new List<string> { "StickFlash menu stick" };
        lines.AddRange(sels.Select(s => $"{s.Catalog.Vendor.Raw()} {s.Catalog.DisplayName}  BIOS {s.Entry.Version}  ({(s.Entry.Boot == BootMode.Legacy ? "Legacy" : "UEFI")} boot)"));
        lines.AddRange(new[]
        {
            "", "1. Plug the stick into a rear USB port and power on.",
            $"2. Press {press} for the boot menu. {pick}",
            "3. Pick the board (\"<< this board\" marks the match), then the version.",
            "4. Read the notes, back up, then flash. Do not power off while it runs.",
            "5. When it finishes, pull both power cords for 30 seconds, then load optimized defaults in setup.",
        });
        return string.Join("\n", lines);
    }

    /// <summary>The Format window's "Back" after a failure.</summary>
    public void BackToStick() => ToIdle();
}
