using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Flow.Launcher.Plugin.LiquidGlass;

internal static class Program
{
    private static string _flowDir;

    [STAThread]
    private static int Main(string[] args)
    {
        // pack://application:,,,/Themes/Base.xaml is a loose content file next to Flow.Launcher.exe:
        // copy the install's Themes folder next to this exe before running.
        _flowDir = args.Length > 0 ? Path.GetFullPath(args[0]) : AppContext.BaseDirectory;
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var file = Path.Combine(_flowDir, new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        };
        return Run();
    }

    private static int Run()
    {
        // pack://application:,,,/Themes/Base.xaml lives in Flow.Launcher.dll
        // (ResourceAssembly is already initialised to this exe, so swap the backing field.)
        var flowAsm = Assembly.LoadFrom(Path.Combine(_flowDir, "Flow.Launcher.dll"));
        typeof(Application).GetField("_resourceAssembly", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, flowAsm);
        // Content-file lookup (AssemblyAssociatedContentFile) goes through BaseUriHelper.ResourceAssembly
        typeof(UIElement).Assembly.GetType("System.Windows.Navigation.BaseUriHelper")!
            .GetProperty("ResourceAssembly", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, flowAsm);
        // XAML only maps xmlns URIs of assemblies that are already loaded
        foreach (var dll in Directory.GetFiles(_flowDir, "*.dll"))
        {
            try { Assembly.LoadFrom(dll); } catch { /* native or unmanaged */ }
        }
        var app = new Application();
        // Same host resources Flow's App.xaml provides before a theme is merged
        // Flow 2.1+ uses iNKORE.UI.WPF.Modern, Flow 2.0 used ModernWpf
        var uiNs = File.Exists(Path.Combine(_flowDir, "iNKORE.UI.WPF.Modern.dll"))
            ? "http://schemas.inkore.net/lib/ui/wpf/modern"
            : "http://schemas.modernwpf.com/2019";
        app.Resources = (ResourceDictionary)XamlReader.Parse(@"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:ui='" + uiNs + @"'>
  <ResourceDictionary.MergedDictionaries>
    <ui:ThemeResources />
    <ui:XamlControlsResources />
  </ResourceDictionary.MergedDictionaries>
</ResourceDictionary>");

        int failures = 0;
        var outDir = Path.Combine(Path.GetTempPath(), "LiquidGlassThemeTest");
        Directory.CreateDirectory(outDir);

        // Control: a built-in theme must load with this harness.
        failures += Check("built-in Win11Light", Path.Combine(_flowDir, "Themes", "Win11Light.xaml"), app);

        foreach (GlassMode mode in Enum.GetValues(typeof(GlassMode)))
        foreach (bool dark in new[] { false, true })
        {
            var s = new Settings { Mode = mode };
            var dir = Path.Combine(outDir, $"{mode}-{(dark ? "dark" : "light")}");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, ThemeWriter.ThemeFileName + ".xaml");
            File.WriteAllText(path, ThemeWriter.Build(s, dark), new System.Text.UTF8Encoding(true));
            failures += Check($"Liquid Glass mode={mode} dark={dark}", path, app);
        }

        Console.WriteLine(failures == 0 ? "ALL OK" : $"{failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static int Check(string name, string path, Application app)
    {
        ResourceDictionary dict = null;
        try
        {
            // Exactly what Theme.GetThemeResourceDictionary does
            dict = new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) };
            foreach (var key in dict.Keys.Cast<object>().ToList())
                _ = dict[key];

            app.Resources.MergedDictionaries.Add(dict);
            var window = new Window { Width = 600, Height = 400 };
            window.SetResourceReference(FrameworkElement.StyleProperty, "WindowStyle");
            var panel = new StackPanel();
            foreach (var key in dict.Keys.OfType<string>())
            {
                if (dict[key] is not Style style || style.TargetType == null || style.TargetType == typeof(Window)) continue;
                if (style.TargetType.IsAbstract || style.TargetType.GetConstructor(Type.EmptyTypes) == null) continue;
                var el = (FrameworkElement)Activator.CreateInstance(style.TargetType);
                el.SetResourceReference(FrameworkElement.StyleProperty, key);
                if (el is Panel || el is Border || el is TextBlock || el is Control || el is System.Windows.Shapes.Shape)
                    panel.Children.Add(el);
            }
            window.Content = panel;
            window.Measure(new Size(600, 400));
            window.Arrange(new Rect(0, 0, 600, 400));
            window.UpdateLayout();
            Console.WriteLine($"OK   {name}");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL {name}");
            for (var ex = e; ex != null; ex = ex.InnerException)
                Console.WriteLine($"  {ex.GetType().FullName}: {ex.Message}");
            Console.WriteLine(e);
            return 1;
        }
        finally
        {
            if (dict != null) app.Resources.MergedDictionaries.Remove(dict);
        }
    }
}
