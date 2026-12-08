using System.Net;
using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Markdig;
using MarkView.Avalonia.Extensions;
using MarkView.Avalonia.Rendering;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    static readonly MarkdownPipeline MarkdownPreviewPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions().DisableHtml().Build();
    bool preferRenderedMarkdown, preferRenderedHtml, htmlPreview;
    NativeWebView? htmlView;
    string? htmlShown;

    void InitializeMarkdownPreview()
    {
        MarkdownView.Pipeline = MarkdownPreviewPipeline;
        MarkdownView.Extensions.Add(new TextOnlyMarkdown());
        MarkdownView.LinkClicked += (_, e) =>
            e.Handled = !Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https");
    }

    static bool IsRenderable(string extension, out bool html)
    {
        html = extension.ToLowerInvariant() is ".html" or ".htm" or ".xhtml";
        return html || extension.ToLowerInvariant() is ".md" or ".markdown";
    }

    void ShowRenderablePreview(string extension, bool searchHit)
    {
        IsRenderable(extension, out htmlPreview);
        RenderToggle.IsVisible = true;
        AutomationProperties.SetName(RenderToggle, htmlPreview ? "Render HTML" : "Render Markdown");
        ShowRenderedPreview((htmlPreview ? preferRenderedHtml : preferRenderedMarkdown) && !searchHit);
    }

    void ToggleRenderedPreview(object? sender, RoutedEventArgs e)
    {
        bool rendered = RenderToggle.IsChecked == true;
        if (htmlPreview) preferRenderedHtml = rendered; else preferRenderedMarkdown = rendered;
        ShowRenderedPreview(rendered);
        if (CodeView.IsVisible && Files.SelectedItem is Entry { Line: int line })
        {
            CodeView.UpdateLayout();
            CodeView.ScrollTo(line, CodeView.Document.GetLocation(CodeView.SelectionStart).Column);
        }
    }

    void ShowRenderedPreview(bool rendered)
    {
        string kind = htmlPreview ? "HTML" : "Markdown";
        try
        {
            if (rendered && htmlPreview) ShowHtml(CodeView.Document.Text);
            else if (rendered && MarkdownView.Markdown != CodeView.Document.Text)
                MarkdownView.Markdown = CodeView.Document.Text;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            rendered = false;
            Status.Text = ex is PlatformNotSupportedException ? ex.Message + " Showing source." : $"Could not render {kind}. Showing source.";
        }
        RenderToggle.IsChecked = rendered;
        ToolTip.SetTip(RenderToggle, rendered ? $"Show {kind} source" : $"Show rendered {kind}");
        MarkdownView.IsVisible = rendered && !htmlPreview;
        HtmlHost.IsVisible = rendered && htmlPreview;
        CodeView.IsVisible = WrapToggle.IsVisible = !rendered;
    }

    void ShowHtml(string text)
    {
        if (htmlView == null)
        {
            // A missing engine fails later inside the control, outside any handler, and ends the app.
            if (OperatingSystem.IsLinux() && !System.Runtime.InteropServices.NativeLibrary.TryLoad("libwebkit2gtk-4.1.so.0", out _))
                throw new PlatformNotSupportedException("HTML rendering needs WebKitGTK 4.1.");
            var view = htmlView = new NativeWebView();
            view.EnvironmentRequested += (_, args) =>
            {
                args.EnableDevTools = false;
                // Offscreen rendering keeps the page inside the Avalonia tree, so drawers and overlays can cover it.
                if (args is WindowsWebView2EnvironmentRequestedEventArgs windows)
                {
                    windows.ExperimentalOffscreen = true;
                    windows.IsInPrivateModeEnabled = true;
                    windows.AllowSingleSignOnUsingOSPrimaryAccount = false;
                }
                if (args is GtkWebViewEnvironmentRequestedEventArgs gtk) { gtk.ExperimentalOffscreen = true; gtk.EphemeralDataManager = true; }
                if (args is AppleWKWebViewEnvironmentRequestedEventArgs apple) apple.NonPersistentDataStore = true;
            };
            view.NewWindowRequested += (_, args) => args.Handled = true;
            view.NavigationStarted += (_, args) =>
                args.Cancel = args.Request is { IsAbsoluteUri: true, Scheme: not ("about" or "data") };
            // The wrapper script reports clicked links. Like Markdown, only web links open, in the default browser.
            view.WebMessageReceived += (_, args) =>
            {
                if (Uri.TryCreate(args.Body, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    _ = Launcher.LaunchUriAsync(uri);
            };
            HtmlHost.Children.Add(view);
        }
        if (htmlShown == text) return;
        htmlShown = text;
        htmlView.NavigateToString(SandboxedHtml(text), new Uri("about:blank"));
    }

    // The page runs in a sandboxed frame without scripts, forms, or network access. Like the
    // Markdown preview, it shows the document itself and fetches nothing it references. Same-origin
    // access lets only the wrapper's script see link clicks; the page's own scripts still never run.
    static string SandboxedHtml(string html)
    {
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        return "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"referrer\" content=\"no-referrer\">" +
            $"<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'unsafe-inline' data:; img-src data:; font-src data:; base-uri 'none'; form-action 'none'\">" +
            "<style>html,body{margin:0;height:100%;overflow:hidden;background:#fff}iframe{display:block;border:0;width:100%;height:100%}</style></head>" +
            "<body><iframe id=\"page\" sandbox=\"allow-same-origin\" title=\"Rendered HTML\" srcdoc=\"" + WebUtility.HtmlEncode(html) + "\"></iframe>" +
            $"<script nonce=\"{nonce}\">const page=document.getElementById('page');page.addEventListener('load',()=>{{" +
            "const open=e=>{const link=e.target.closest?.('a[href]');if(!link||link.getAttribute('href').startsWith('#'))return;e.preventDefault();" +
            "if((e.type==='click'&&e.button===0)||(e.type==='auxclick'&&e.button===1))window.invokeCSharpAction?.(link.href);};" +
            "page.contentDocument.addEventListener('click',open,true);page.contentDocument.addEventListener('auxclick',open,true);});</script></body></html>";
    }

    sealed class TextOnlyMarkdown : IMarkViewExtension
    {
        // A preview should not fetch URLs or open files referenced by the document.
        public void Register(AvaloniaRenderer renderer) => renderer.ImageLoaders.Clear();
    }
}
