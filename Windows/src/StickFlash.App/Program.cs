using System.Text.Json;
using System.Windows;
using StickFlash.Core;

namespace StickFlash.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // The elevated copy started through UAC only writes the boot template, then exits. No window.
        if (args.Contains(RawWriter.HelperFlag)) return RawWriter.RunHelper(args);

        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/StickFlash;component/Theme.xaml", UriKind.Relative),
        });
        var model = new LibraryModel();
        var window = new MainWindow(model);
        return app.Run(window);
    }
}

/// <summary>What the Mac app keeps in UserDefaults: %APPDATA%\StickFlash\settings.json.</summary>
sealed class AppSettings
{
    public string? LibraryPath { get; set; }
    public bool AllowDiskImages { get; set; }

    static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StickFlash", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings(); }
        catch { return new AppSettings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static string DefaultLibrary =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Work", "Firmware");

    public static string DefaultNY1Image =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Work", "NY1", "NY1-BIOS-USB-v2", "NY1-BIOS-USB.img");
}
