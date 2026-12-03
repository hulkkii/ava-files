using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;

namespace AvaFiles.Desktop;

// Window materials on Windows 11. Mica draws a wallpaper-tinted backdrop behind the chrome; Acrylic
// blurs whatever is behind the window, through the chrome and faintly through the panes. When the
// system doesn't grant the requested backdrop, the window keeps the solid River brushes.
public partial class MainWindow
{
    static readonly bool materialsSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    readonly Dictionary<WindowTransparencyLevel, ResourceDictionary> materialResources = [];
    WindowTransparencyLevel requestedMaterial = WindowTransparencyLevel.None;
    string MaterialFile => Path.Combine(Path.GetDirectoryName(settings)!, "material.txt");

    // The material currently drawn, or None while the window uses solid brushes.
    internal WindowTransparencyLevel AppliedMaterial { get; private set; } = WindowTransparencyLevel.None;

    void LoadMaterial()
    {
        MaterialSeparator.IsVisible = MaterialSolid.IsVisible = MaterialMica.IsVisible = MaterialAcrylic.IsVisible = materialsSupported;
        string saved = "solid";
        try { if (File.Exists(MaterialFile)) saved = File.ReadAllText(MaterialFile).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty) ApplyMaterialBrushes();
            else if (e.Property == ActualThemeVariantProperty) UseDarkBackdrop();
        };
        // The window handle that carries the dark mode attribute exists only once the window opens.
        Opened += (_, _) => UseDarkBackdrop();
        SetMaterial(saved switch { "mica" => WindowTransparencyLevel.Mica, "acrylic" => WindowTransparencyLevel.AcrylicBlur, _ => WindowTransparencyLevel.None });
    }

    void ChooseMaterial(object? sender, RoutedEventArgs e)
    {
        var material = sender == MaterialMica ? WindowTransparencyLevel.Mica
            : sender == MaterialAcrylic ? WindowTransparencyLevel.AcrylicBlur : WindowTransparencyLevel.None;
        SetMaterial(material);
        string name = material == WindowTransparencyLevel.Mica ? "mica" : material == WindowTransparencyLevel.AcrylicBlur ? "acrylic" : "solid";
        try { Directory.CreateDirectory(Path.GetDirectoryName(settings)!); File.WriteAllText(MaterialFile, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void SetMaterial(WindowTransparencyLevel material)
    {
        if (!materialsSupported) material = WindowTransparencyLevel.None;
        requestedMaterial = material;
        MaterialSolid.IsChecked = material == WindowTransparencyLevel.None;
        MaterialMica.IsChecked = material == WindowTransparencyLevel.Mica;
        MaterialAcrylic.IsChecked = material == WindowTransparencyLevel.AcrylicBlur;
        TransparencyLevelHint = material == WindowTransparencyLevel.None ? [WindowTransparencyLevel.None] : [material, WindowTransparencyLevel.None];
        UseDarkBackdrop();
        ApplyMaterialBrushes();
    }

    // Swap in the see-through brushes only once the system reports the requested backdrop, so an
    // unsupported or refused material never leaves the window transparent.
    void ApplyMaterialBrushes()
    {
        var material = requestedMaterial != WindowTransparencyLevel.None && ActualTransparencyLevel == requestedMaterial
            ? requestedMaterial : WindowTransparencyLevel.None;
        if (material == AppliedMaterial) return;
        if (materialResources.TryGetValue(AppliedMaterial, out var previous)) Resources.MergedDictionaries.Remove(previous);
        AppliedMaterial = material;
        // Subpixel text needs an opaque surface; over a see-through one it smears into colour fringes.
        if (material == WindowTransparencyLevel.None) { ClearValue(BackgroundProperty); RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Unspecified); }
        else
        {
            if (!materialResources.TryGetValue(material, out var brushes))
            {
                string file = material == WindowTransparencyLevel.Mica ? "MicaMaterial" : "AcrylicMaterial";
                materialResources[material] = brushes = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri($"avares://AvaFiles.Desktop/{file}.axaml"));
            }
            Background = Brushes.Transparent;
            RenderOptions.SetTextRenderingMode(this, TextRenderingMode.Antialias);
            Resources.MergedDictionaries.Add(brushes);
        }
        UpdateViewSummary();
    }

    // DWM tints the backdrop light or dark from the window's immersive dark mode attribute, which has
    // to follow the River theme rather than the system app mode.
    void UseDarkBackdrop()
    {
        if (!materialsSupported || TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == 0) return;
        int dark = ActualThemeVariant == ThemeVariant.Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    const int DwmUseImmersiveDarkMode = 20;
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
