using System.Net;
using System.Runtime.InteropServices;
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
    Uri? pdfShown;
    (string, long, DateTime) pdfKey;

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
            if (rendered && htmlPreview) { ReleasePdf(); ShowHtml(CodeView.Document.Text); }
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
        var view = EnsureWebView();
        ShowLinkTarget("");
        if (htmlShown == text) return;
        htmlShown = text;
        view.NavigateToString(SandboxedHtml(text), new Uri("about:blank"));
    }

    // WebKitGTK has no PDF viewer, so Linux keeps the binary-file message.
    static bool CanPreviewPdf(Entry entry) => !OperatingSystem.IsLinux() && !entry.IsArchiveMember &&
        Path.GetExtension(entry.Name).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    void ShowPdf(Entry entry)
    {
        var view = EnsureWebView();
        // A rewritten file reloads; reselecting the same version keeps the page and zoom.
        var key = (entry.FullPath, entry.Bytes, entry.WriteTime);
        if (pdfShown == null || pdfKey != key)
        {
            htmlShown = null;
            pdfKey = key;
            ShowLinkTarget("");
            view.Navigate(pdfShown = new Uri(entry.FullPath));
        }
        HtmlHost.IsVisible = true;
        PreviewText.IsVisible = false;
        PreviewStatus.Text = "PDF  ·  read-only";
    }

    // Unload the PDF when the preview moves on, so the viewer holds no handle to a file the user may delete or move.
    void ReleasePdf()
    {
        if (pdfShown == null || htmlView == null) return;
        pdfShown = null;
        htmlView.NavigateToString("", new Uri("about:blank"));
    }

    static string WithoutFragment(Uri uri) => uri.GetComponents(UriComponents.AbsoluteUri & ~UriComponents.Fragment, UriFormat.UriEscaped);

    NativeWebView EnsureWebView()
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
            // Offscreen WebView2 draws its link-URL status bubble at the window's corner instead of the view's.
            view.AdapterCreated += (_, args) =>
            {
                if (args.TryGetPlatformHandle() is IWindowsWebView2PlatformHandle { CoreWebView2: var core } && core != IntPtr.Zero)
                    DisableWebView2StatusBar(core);
            };
            view.NewWindowRequested += (_, args) => args.Handled = true;
            // Only the wrapper document and the previewed PDF load. Links inside a PDF stay inert: the viewer
            // can navigate without a click, and a preview should not open a browser on its own.
            view.NavigationStarted += (_, args) =>
                args.Cancel = args.Request is { IsAbsoluteUri: true, Scheme: not ("about" or "data") } request &&
                    (pdfShown == null || WithoutFragment(request) != WithoutFragment(pdfShown));
            // The wrapper script reports clicked links. Like Markdown, only web links open, in the default browser.
            view.WebMessageReceived += (_, args) =>
            {
                if (args.Body is not { } body) return;
                if (body.StartsWith("hover:", StringComparison.Ordinal)) ShowLinkTarget(body[6..]);
                else if (body.StartsWith("open:", StringComparison.Ordinal) && WebLink(body[5..]) is { } uri) _ = Launcher.LaunchUriAsync(uri);
            };
            // The page sits below the link-target bubble.
            HtmlHost.Children.Insert(0, view);
        }
        return htmlView;
    }

    static Uri? WebLink(string href) =>
        Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    // Like a browser's status bubble: where a hovered link goes, or that it goes nowhere.
    void ShowLinkTarget(string href)
    {
        LinkTargetText.Text = href.Length == 0 || href.StartsWith('#') || WebLink(href) != null ? href : $"Link does not open: {href}";
        LinkTarget.IsVisible = href.Length > 0;
        if (LinkTarget.IsVisible) LinkTarget.MaxWidth = Math.Max(120, HtmlHost.Bounds.Width * 0.8);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ComGetPointer(IntPtr self, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ComPutBool(IntPtr self, int value);

    // ICoreWebView2::get_Settings is vtable slot 3 and ICoreWebView2Settings::put_IsStatusBarEnabled slot 10.
    static void DisableWebView2StatusBar(IntPtr coreWebView2)
    {
        static T Method<T>(IntPtr com, int slot) => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size));
        if (Method<ComGetPointer>(coreWebView2, 3)(coreWebView2, out var settings) < 0 || settings == IntPtr.Zero) return;
        try { Method<ComPutBool>(settings, 10)(settings, 0); }
        finally { Marshal.Release(settings); }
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
            // A '#section' link would resolve against the wrapper's about:blank, so the script scrolls to its target.
            "const doc=page.contentDocument;const open=e=>{const link=e.target.closest?.('a[href]');if(!link)return;e.preventDefault();" +
            "const href=link.getAttribute('href');if(href.startsWith('#')){if(e.type!=='click'||e.button!==0)return;let id=href.slice(1);try{id=decodeURIComponent(id)}catch{}" +
            "const target=id?doc.getElementById(id)||doc.getElementsByName(id)[0]:null;if(target)target.scrollIntoView();else if(!id||id==='top')doc.scrollingElement?.scrollTo(0,0);return;}" +
            "if((e.type==='click'&&e.button===0)||(e.type==='auxclick'&&e.button===1))window.invokeCSharpAction?.('open:'+link.href);};" +
            "let shown='';const hover=e=>{const link=e.target.closest?.('a[href]');if(e.type==='mouseout'&&link&&link.contains(e.relatedTarget))return;" +
            "const href=!link||e.type==='mouseout'?'':link.getAttribute('href').startsWith('#')?link.getAttribute('href'):link.href;" +
            "if(href!==shown){shown=href;window.invokeCSharpAction?.('hover:'+href);}};" +
            "doc.addEventListener('click',open,true);doc.addEventListener('auxclick',open,true);" +
            "doc.addEventListener('mouseover',hover);doc.addEventListener('mouseout',hover);});</script></body></html>";
    }

    sealed class TextOnlyMarkdown : IMarkViewExtension
    {
        // A preview should not fetch URLs or open files referenced by the document.
        public void Register(AvaloniaRenderer renderer) => renderer.ImageLoaders.Clear();
    }
}
