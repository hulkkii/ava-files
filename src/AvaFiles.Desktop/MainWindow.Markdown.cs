using Avalonia.Controls;
using Avalonia.Interactivity;
using Markdig;
using MarkView.Avalonia.Extensions;
using MarkView.Avalonia.Rendering;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    static readonly MarkdownPipeline MarkdownPreviewPipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions().DisableHtml().Build();
    bool preferRenderedMarkdown;

    void InitializeMarkdownPreview()
    {
        MarkdownView.Pipeline = MarkdownPreviewPipeline;
        MarkdownView.Extensions.Add(new TextOnlyMarkdown());
        MarkdownView.LinkClicked += (_, e) =>
            e.Handled = !Uri.TryCreate(e.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https");
    }

    void ToggleMarkdownPreview(object? sender, RoutedEventArgs e)
    {
        preferRenderedMarkdown = MarkdownToggle.IsChecked == true;
        ShowMarkdownPreview(preferRenderedMarkdown);
        if (CodeView.IsVisible && Files.SelectedItem is Entry { Line: int line })
        {
            CodeView.UpdateLayout();
            CodeView.ScrollTo(line, CodeView.Document.GetLocation(CodeView.SelectionStart).Column);
        }
    }

    void ShowMarkdownPreview(bool rendered)
    {
        try
        {
            if (rendered && MarkdownView.Markdown != CodeView.Document.Text)
                MarkdownView.Markdown = CodeView.Document.Text;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            rendered = false;
            Status.Text = "Could not render Markdown. Showing source.";
        }
        MarkdownToggle.IsChecked = rendered;
        ToolTip.SetTip(MarkdownToggle, rendered ? "Show Markdown source" : "Show rendered Markdown");
        MarkdownView.IsVisible = rendered;
        CodeView.IsVisible = WrapToggle.IsVisible = !rendered;
    }

    sealed class TextOnlyMarkdown : IMarkViewExtension
    {
        // A preview should not fetch URLs or open files referenced by the document.
        public void Register(AvaloniaRenderer renderer) => renderer.ImageLoaders.Clear();
    }
}
