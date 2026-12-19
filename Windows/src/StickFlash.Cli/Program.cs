// stickflash-cli scan [--json] [--library DIR]
// stickflash-cli disks
// stickflash-cli template NY1-IMAGE
// stickflash-cli format --device N [--boot none|freedos|shell|FILE] [--fs fat32|exfat|ntfs] [--gpt] [--name NAME] [--allow-disk-image]
// stickflash-cli iso --out FOLDER BOARD[@VERSION]...
// stickflash-cli plan  [--mode menu|single|auto] [--show FILE] BOARD[@VERSION]...
// stickflash-cli write --device N [--mode menu|single|auto] [--allow-disk-image] [--no-eject] BOARD[@VERSION]...
// scan, disks, plan are read-only. template writes only its own copy. write and format ERASE the device.

using System.Text;
using StickFlash.Core;

Console.OutputEncoding = Encoding.UTF8;

const string Usage = """
usage:
  stickflash-cli scan [--json] [--library DIR]
  stickflash-cli disks
  stickflash-cli template NY1-IMAGE
  stickflash-cli format --device N [--boot none|freedos|shell|FILE.iso] [--fs fat32|exfat|ntfs] [--gpt] [--name NAME]
  stickflash-cli iso --out FOLDER BOARD[@VERSION]...      (one iKVM ISO per board)
  stickflash-cli plan  [--mode menu|single|auto|iso] [--show FILE] BOARD[@VERSION]...
  stickflash-cli write --device N [--mode menu|single|auto] [--allow-disk-image] [--no-eject] BOARD[@VERSION]...
  (N is the disk number from `stickflash-cli disks`, e.g. 4 or PhysicalDrive4)
""";

// The elevated copy started through UAC only writes the boot template.
if (args.Contains(RawWriter.HelperFlag)) return RawWriter.RunHelper(args);

var rest = args.ToList();
if (rest.Count == 0) { Console.WriteLine(Usage); return 2; }
var command = rest[0];
rest.RemoveAt(0);

string? Option(string name)
{
    var i = rest.IndexOf(name);
    if (i < 0 || i + 1 >= rest.Count) return null;
    var v = rest[i + 1];
    rest.RemoveRange(i, 2);
    return v;
}
bool Flag(string name) => rest.Remove(name);
int Fail(string message) { Console.Error.WriteLine(message); return 1; }

string ExpandHome(string p) => p.StartsWith("~") ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p[1..] : p;

var libraryPath = Option("--library") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Work", "Firmware");
var root = Path.GetFullPath(ExpandHome(libraryPath));

List<StickSelection> Selections(List<string> names)
{
    var results = new LibraryScanner(root).Scan();
    return names.Select(spec =>
    {
        var parts = spec.Split('@', 2);
        var want = parts[0].ToLowerInvariant();
        // A board can have several folders, one per BIOS version.
        var boards = results.Where(x => new[] { x.Catalog.Board }.Concat(x.Catalog.Aliases).Any(n => n.ToLowerInvariant() == want)).ToList();
        if (boards.Count == 0) throw new StickError(StickErrorKind.Disk, $"No board named {parts[0]} in {root}");
        var version = parts.Length > 1 ? parts[1].ToLowerInvariant() : null;
        var (r, e) = boards.SelectMany(x => x.Catalog.Bios.Select(b => (x, b)))
            .FirstOrDefault(t => version is null || t.b.Version.ToLowerInvariant() == version);
        if (r is null || e is null) throw new StickError(StickErrorKind.Disk, $"{parts[0]} has no BIOS {version}");
        return new StickSelection(r.Folder, r.Catalog, e);
    }).ToList();
}

void PrintPlan(StickPlan plan)
{
    Console.WriteLine($"Mode: {plan.Mode.Raw()} · {plan.Copies.Count} files · {Fs.FormatBytes(plan.TotalBytes)}");
    plan.Boards.ForEach(b => Console.WriteLine($"  board: {b}"));
    plan.Copies.ForEach(c => Console.WriteLine($"  copy  {c.Dest}{(c.FromStick ? "  (from template)" : "")}"));
    foreach (var g in plan.Generated)
    {
        Console.WriteLine($"  make  {g.Dest}");
        if (g.Dest.EndsWith("MENU.TXT"))
            foreach (var line in g.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Console.WriteLine($"          {line}");
    }
    plan.Warnings.ForEach(w => Console.WriteLine($"  ! {w}"));
    plan.Blockers.ForEach(b => Console.WriteLine($"  ✖ {b}"));
}

try
{
    switch (command)
    {
        case "scan":
        {
            bool json = Flag("--json");
            var results = new LibraryScanner(root).Scan();
            foreach (var r in results)
            {
                if (json)
                {
                    Console.WriteLine($"== {Path.GetFileName(r.Folder)}");
                    Console.WriteLine(Encoding.UTF8.GetString(CatalogStore.Encode(r.Catalog)));
                    continue;
                }
                Console.WriteLine($"\n{r.Catalog.Vendor.Raw()} · {r.Catalog.DisplayName}  [{(r.IsSaved ? "saved" : "draft")}]");
                foreach (var b in r.Catalog.Bios)
                {
                    var line = $"  BIOS {b.Version}  {b.Recipe.DisplayName()}  boot={b.Boot.Raw()}  {b.Path}/{b.Image}";
                    if (b.ExtraImages is { } extra) line += $" +{string.Join(",", extra)}";
                    Console.WriteLine(line);
                    if (b.Command is { } cmd) Console.WriteLine($"    cmd: {cmd}");
                    if (b.ImageMissing(r.Folder)) Console.WriteLine("    the BIOS image isn't in the folder");
                }
                foreach (var w in r.Warnings) Console.WriteLine($"  ! {w}");
            }
            if (!json) Console.WriteLine($"\n{results.Count} boards");
            break;
        }
        case "disks":
        {
            var disks = Disks.ListExternal();
            if (disks.Count == 0) Console.WriteLine("No external USB disks found.");
            foreach (var d in disks)
                Console.WriteLine($"{d.Number}  {d.Title}  bus={d.BusProtocol}  {d.ContentsText}");
            break;
        }
        case "template":
        {
            if (rest.Count == 0) return Fail(Usage);
            StickTemplate.Build(Path.GetFullPath(ExpandHome(rest[0])), log: Console.WriteLine);
            break;
        }
        case "format":
        {
            if (Option("--device") is not { } n) return Fail("format needs --device N (see: stickflash-cli disks)");
            var boot = Option("--boot") ?? "none";
            var options = new FormatOptions(
                boot switch { "none" => FormatBoot.Nothing, "freedos" => FormatBoot.FreeDos, "shell" => FormatBoot.UefiShell, _ => FormatBoot.Image },
                Flag("--gpt") ? FormatScheme.Gpt : FormatScheme.Mbr, Enum.Parse<FormatFileSystem>(Option("--fs") ?? "fat32", ignoreCase: true),
                Option("--name") ?? "USB STICK", boot is "none" or "freedos" or "shell" ? null : Path.GetFullPath(ExpandHome(boot)));
            if (options != options.Checked()) return Fail("These choices don't go together, or the name isn't 1-11 capitals and digits.");
            var target = Disks.Info(Disks.ParseIdentifier(n));
            Console.WriteLine($"Erasing Disk {target.Number}: {target.DisplayName}, {target.SizeText}. {target.ContentsText}");
            var done = new StickFormatter(Flag("--allow-disk-image")).Format(target.Identifier, options, e => Console.WriteLine($"» {e.Message}"), target);
            Console.WriteLine($"Done: {done.Drive ?? "written"}");
            break;
        }
        case "iso":
        {
            var template = Option("--template") ?? StickTemplate.DefaultPath;
            if (Option("--out") is not { } folder || rest.Count == 0) return Fail(Usage);
            var failed = 0;
            foreach (var pick in Selections(rest))
            {
                var iso = StickPlanner.Plan(new[] { pick }, StickMode.Iso);
                Console.WriteLine(iso.Boards[0]);
                iso.Warnings.ForEach(w => Console.WriteLine($"  ! {w}"));
                try
                {
                    var file = Path.Combine(Path.GetFullPath(ExpandHome(folder)), IsoWriter.FileName(pick));
                    if (File.Exists(file)) throw new StickError(StickErrorKind.Disk, $"{file} already exists.");
                    var made = new IsoWriter { Template = template }.Write(iso, file, _ => { });
                    Console.WriteLine($"  ✔ {made.Path}: {made.FilesVerified} files verified");
                }
                catch (Exception e) { failed++; Console.WriteLine($"  ✖ {e.Message}"); }
            }
            if (failed > 0) return 1;
            break;
        }
        case "plan":
        case "write":
        {
            var modeName = Option("--mode") ?? "menu";
            var mode = modeName == "auto" ? StickMode.Auto : modeName == "iso" && command == "plan" ? StickMode.Iso : modeName is "single" or "files" ? StickMode.Single : StickMode.Menu;
            var device = Option("--device");
            var show = command == "plan" ? Option("--show") : null;
            bool allowImage = Flag("--allow-disk-image"), noEject = Flag("--no-eject");
            var plan = StickPlanner.Plan(Selections(rest), mode);
            if (show != null)
            {
                // Print generated files in full, to review exactly what a stick would run.
                foreach (var g in plan.Generated.Where(g => g.Dest.EndsWith(show, StringComparison.OrdinalIgnoreCase))) Console.WriteLine($"=== {g.Dest}\n{g.Text}");
                break;
            }
            PrintPlan(plan);
            if (command != "write") break;
            if (device == null) return Fail("write needs --device N (see: stickflash-cli disks)");
            var id = Disks.ParseIdentifier(device);
            var target = Disks.Info(id);
            Console.WriteLine($"Erasing Disk {target.Number}: {target.DisplayName}, {target.SizeText}. {target.ContentsText}");
            var report = new StickWriter(allowImage, eject: !noEject).WriteWithLog(plan, id, line => Console.WriteLine($"» {line}"), target);
            Console.WriteLine($"Done: {report.FilesVerified} files verified on Disk {report.Disk.Number}.");
            break;
        }
        default:
            Console.WriteLine(Usage);
            return 2;
    }
}
catch (Exception e)
{
    return Fail($"✖ {e.Message}");
}
return 0;
