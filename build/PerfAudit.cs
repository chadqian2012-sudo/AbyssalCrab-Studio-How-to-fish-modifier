using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HowToFishTrainer.App;
using HowToFishTrainer.App.Licensing;
using HowToFishTrainer.Core;

// Compile once with verification/OverlayUiVerification.cs (/main:PerfAudit, .NET 8 WPF).
// Place the same runner beside each extracted release and use a new process per sample.
// Arguments: <empty result directory> --ui-preview [--images|--stress]. No game connection.
// Exclude iteration -1 from workload comparisons. Page iteration numbers are category indexes.
// The 2,000-entry catalog is a synthetic stress case and exceeds the game ID range.
internal static class PerfAudit
{
    private static readonly List<object> Samples = new();
    private static readonly Process Process = Process.GetCurrentProcess();
    private const int Width = 1460, Height = 900;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length < 2 || args[1] != "--ui-preview") throw new ArgumentException("output --ui-preview [--images|--stress]");
        var output = Directory.CreateDirectory(args[0]).FullName;
        bool pictures = args.Contains("--images"), stress = args.Contains("--stress");
        var watch = Stopwatch.StartNew();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        foreach (var name in new[] { "theme", "MaterialTinted" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(
                "/HowToFishTrainer;component/themes/" + name + ".xaml", UriKind.Relative) });
        using var license = new LicenseService(output, "test");
        var window = new MainWindow(license, new OverlayUiPreferenceStore());
        var constructed = watch.Elapsed.TotalMilliseconds;
        var vm = (MainViewModel)window.DataContext;
        var root = (FrameworkElement)window.Content;
        Layout(root);
        var ready = watch.Elapsed.TotalMilliseconds;
        var first = Render(root);
        var painted = watch.Elapsed.TotalMilliseconds;
        if (vm.Pages.Count != 11 || vm.Features.Count == 0) throw new InvalidOperationException("Empty initial page");
        var startup = new { constructMs = constructed, layoutMs = ready, bitmapMs = painted,
            allocatedBytes = GC.GetTotalAllocatedBytes(), visuals = Count(root) };
        first = null;
        Settle();
        var initial = Memory();
        if (pictures)
        {
            var runtime = new OverlayUiRuntime();
            vm.Connect(runtime, CapabilityMatrix.For(SessionMode.Host, false));
            for (int i = 0; i < vm.Pages.Count; i++)
            {
                vm.SelectedPage = vm.Pages[i];
                Layout(root); Settle(); Layout(root);
                Save(Render(root), Path.Combine(output, $"page-{i:D2}.png"));
            }
            vm.SelectedPage = vm.Pages[0];
            ((Button)window.FindName("GlobalSearchButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            vm.FeatureQuery = "倍率";
            Layout(root); Settle(); Layout(root);
            Save(Render(root), Path.Combine(output, "search.png"));
            window.Close();
            app.Shutdown();
            return;
        }
        var view = (TrainerContentView)window.FindName("TrainerContent");
        var tabs = (ListBox)view.FindName("TopCategories");
        for (int pass = 0; pass < (stress ? 30 : 4); pass++)
        {
            for (int step = 1; step <= vm.Pages.Count; step++)
            {
                int index = step % vm.Pages.Count;
                Measure(pass == 0 ? "first-page" : "repeat-page", index, () => {
                    tabs.SelectedIndex = index;
                    Layout(root);
                    if (vm.SelectedPage != vm.Pages[index]) throw new InvalidOperationException("Wrong page");
                    return vm.Features.Count;
                });
            }
            if (pass == 0 || stress && (pass+1) % 5 == 0) { Settle(); Samples.Add(new { name = "after-cycle", pass, memory = Memory() }); }
        }
        vm.WidgetVisible = true;
        Layout(root);
        vm.WidgetVisible = false;
        Settle();
        var exercised = Memory();
        window.Close();
        Pump();
        Workloads(output, stress);
        var report = new {
            os = Environment.OSVersion.VersionString, framework = Environment.Version.ToString(),
            culture = CultureInfo.CurrentCulture.Name, cores = Environment.ProcessorCount, tier = RenderCapability.Tier >> 16,
            width = Width, height = Height, appSha256 = Digest(typeof(MainWindow).Assembly), runnerSha256 = Digest(typeof(PerfAudit).Assembly),
            startup, initial, exercised, samples = Samples };
        File.WriteAllText(Path.Combine(output, "perf.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        app.Shutdown();
    }

    private static string Digest(Assembly assembly) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly.Location)));

    private static void Layout(FrameworkElement root)
    {
        root.Measure(new Size(Width, Height));
        root.Arrange(new Rect(0, 0, Width, Height));
        root.UpdateLayout();
        Pump(); root.UpdateLayout();
    }
    private static RenderTargetBitmap Render(FrameworkElement root)
    {
        var image = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        return image;
    }
    private static void Save(BitmapSource image, string file)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
    private static int Count(DependencyObject root)
    {
        int total = 1, children = VisualTreeHelper.GetChildrenCount(root);
        for (int i=0; i<children; i++) total += Count(VisualTreeHelper.GetChild(root,i));
        return total;
    }
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
    private static void Settle()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame); Pump();
    }
    private static object Memory()
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        Process.Refresh();
        return new { managed = GC.GetTotalMemory(false), privateBytes = Process.PrivateMemorySize64,
            workingSet = Process.WorkingSet64, handles = Process.HandleCount };
    }
    private static void Measure(string name, int iteration, Func<int> action)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread(), start = Stopwatch.GetTimestamp();
        int result = action();
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Samples.Add(new { name, iteration, ms, bytes, result });
    }

    private static void Workloads(string output, bool stress)
    {
        string Work(string suffix) => Path.Combine(output,"scratch",suffix,"experience.json");
        var model = new MainViewModel(experiencePath: Work("search"));
        string[] terms = { "生", "生命", "生命值", "移", "移速", "枪", "Rust", "投影", "世界", "武器 战斗", "空中", "名称不存在" };
        var catalog = Enumerable.Range(1, 2000).Select(i => new CatalogOption(i,
            (i % 5 == 0 ? "海洋鱼饵" : "普通材料") + i, false, "分类" + i%12)).ToArray();
        var generator = new FeatureItemViewModel(FeatureRegistry.Find("generation.item")!, new OverlayUiRuntime(),
            CapabilityMatrix.For(SessionMode.Host, false), catalog);
        string[] filters = { "鱼饵", "17", "海洋", "1999", "普通", "名称不存在", "", "  海  " };
        var data = JsonSerializer.Serialize(new {version = 1, points = Enumerable.Range(0, 1000)
            .Select(i => new { group = "点位" + i%10, name = "营地" + i, x=i, y=1, z=-i })});
        var testDir = Directory.CreateDirectory(Path.Combine(output,"scratch","world")).FullName;
        var file = Path.Combine(testDir, "test.txt");
        File.WriteAllText(file, "{\"Name\":\"test\",\"Players\":[],\"WorldItems\":[],\"data\":\"" + new string('a', 8 * 1024 * 1024) + "\"}");
        var backups = new SaveBackupService(Path.Combine(output,"scratch","copies"), () => false);
        for (int pass = -1; pass < (stress ? 7 : 3); pass++)
        {
            Measure("search-600", pass, () => {
                int result = 0;
                for (int i=0; i<600; i++) { model.FeatureQuery = terms[i % terms.Length]; result += model.SearchResults.Count; }
                return result;
            });
            Measure("catalog-80", pass, () => {
                int result = 0;
                for (int i=0; i<80; i++)
                {
                    generator.SearchText = filters[i % filters.Length];
                    result += generator.FilteredOptions.Count + generator.FilteredOptions.Count + (generator.CanGenerate ? 1 : 0);
                }
                return result;
            });
            var points = new MainViewModel(experiencePath: Work("points" + pass));
            foreach (var choice in points.OverlayFeatureChoices.Take(20)) points.AddFeatureToOverlayCommand.Execute(choice);
            if (points.SelectedOverlayPanel!.Items.Count != 20 || points.TeleportPoints.Count != 0) throw new InvalidOperationException("Expected fresh fixtures");
            Measure("import-1000", pass, () => points.ImportTeleportPoints(data));
            Measure("duplicate-1000", pass, () => points.ImportTeleportPoints(data));
            if (points.TeleportPoints.Count != 1000 || points.SelectedOverlayPanel.Items.Count != 20) throw new InvalidOperationException("Import changed shortcuts");
            points.CloseExperience(); points.ClosePreferences();
            Measure("backup-8MiB", pass, () => {
                var entry = backups.Create(testDir);
                return checked((int)entry.Manifest.Files.Single().Length);
            });
        }
        model.CloseExperience(); model.ClosePreferences();
        var store = new OverlayUiPreferenceStore();
        var live = new MainViewModel(preferencesStore: store, experiencePath: Work("proof"));
        live.Connect(new ProofRuntime(), CapabilityMatrix.For(SessionMode.Host, false));
        live.SoundEnabled = false;
        var health = live.AllFeatures.Single(f => f.Descriptor.Id == "player.health.lock");
        health.Enabled = true; Pump(); live.FlushPreferences();
        if (!health.Enabled) throw new InvalidOperationException("Mock did not apply toggle");
        Measure("proof-50", 0, () => {
            int start = store.SaveCount;
            for (int i=0; i<50; i++) { live.RefreshRuntimeProofsAsync().GetAwaiter().GetResult(); live.FlushPreferences(); }
            return store.SaveCount - start;
        });
        if (health.StateLabel != "已验证") throw new InvalidOperationException("Missing proof");
        var magic = live.AllFeatures.Single(f => f.IsMagicBullet);
        magic.MagicSplash = true; live.FlushPreferences();
        int saves = store.SaveCount;
        magic.MagicWide = true; live.FlushPreferences();
        magic.MagicLethal = true; live.FlushPreferences();
        magic.MagicSplash = false; live.FlushPreferences();
        Samples.Add(new { name = "independent-edits", result = store.SaveCount - saves });
        if (stress)
        {
            for (int i=0; i<100; i++)
            {
                live.Disconnect(); live.Connect(new ProofRuntime(), CapabilityMatrix.For(SessionMode.Host,false));
                live.SelectedPage = live.Pages[i % live.Pages.Count]; Pump();
                if ((i+1)%20==0) Samples.Add(new {name="reconnect", count=i+1, memory=Memory()});
            }
        }
        live.CloseExperience(); live.ClosePreferences(); live.Disconnect();
    }

    private sealed class ProofRuntime : IGameRuntimeClient
    {
        private readonly OverlayUiRuntime fallback = new();
        private readonly JsonElement proof = JsonSerializer.SerializeToElement(new[] { new { featureId="player.health.lock", state="applied", reason="ok" } });
        public ValueTask<RuntimeCommandResult> ExecuteAsync(FeatureCommand command, CancellationToken token) =>
            command.FeatureId == "features.proofs" ? ValueTask.FromResult(new RuntimeCommandResult(true,"ok",proof,proof,false)) :
            fallback.ExecuteAsync(command, token);
    }
}
