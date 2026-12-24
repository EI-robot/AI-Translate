using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace AITranslate.UI.Controls;

public sealed class BobMarkdownView : UserControl
{
    private static readonly FontFamily MonospaceFontFamily = new("Cascadia Code, Consolas, Menlo, Monaco, monospace");

    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<BobMarkdownView, string?>(nameof(Markdown));

    private readonly StackPanel _blocksPanel;

    public BobMarkdownView()
    {
        _blocksPanel = new StackPanel
        {
            Spacing = 6
        };
        Content = _blocksPanel;
    }

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == MarkdownProperty)
        {
            RenderMarkdown(change.GetNewValue<string?>());
        }
    }

    private void RenderMarkdown(string? markdown)
    {
        _blocksPanel.Children.Clear();

        var blocks = BobMarkdownParser.Parse(markdown);
        foreach (var block in blocks)
        {
            _blocksPanel.Children.Add(BuildBlockControl(block));
        }
    }

    private Control BuildBlockControl(MarkdownBlock block) => block switch
    {
        HeadingBlock heading => BuildHeadingControl(heading),
        CodeBlock code => BuildCodeBlockControl(code),
        ListItemBlock listItem => BuildListItemControl(listItem),
        ParagraphBlock paragraph => BuildParagraphControl(paragraph),
        _ => new SelectableTextBlock()
    };

    private Control BuildHeadingControl(HeadingBlock heading)
    {
        var textBlock = CreateSelectableTextBlock(heading.Inlines);
        textBlock.FontWeight = FontWeight.SemiBold;
        textBlock.FontSize = heading.Level switch
        {
            1 => 16.5,
            2 => 15.0,
            _ => 14.0
        };
        textBlock.LineHeight = heading.Level switch
        {
            1 => 23.0,
            2 => 21.0,
            _ => 20.0
        };
        textBlock.Margin = new Thickness(0, 3, 0, 1);
        return textBlock;
    }

    private Control BuildParagraphControl(ParagraphBlock paragraph)
    {
        var textBlock = CreateSelectableTextBlock(paragraph.Inlines);
        textBlock.FontSize = 13.5;
        textBlock.LineHeight = 20.0;
        return textBlock;
    }

    private Control BuildListItemControl(ListItemBlock listItem)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*")
        };

        var markerBlock = new TextBlock
        {
            Text = listItem.Marker,
            FontSize = 13.5,
            LineHeight = 20.0,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(4, 0, 7, 0),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };
        markerBlock.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BobAccentBrush"));

        var contentBlock = CreateSelectableTextBlock(listItem.Inlines);
        contentBlock.FontSize = 13.5;
        contentBlock.LineHeight = 20.0;

        Grid.SetColumn(markerBlock, 0);
        Grid.SetColumn(contentBlock, 1);
        grid.Children.Add(markerBlock);
        grid.Children.Add(contentBlock);
        return grid;
    }

    private Control BuildCodeBlockControl(CodeBlock codeBlock)
    {
        var stack = new StackPanel
        {
            Spacing = 4
        };

        if (!string.IsNullOrWhiteSpace(codeBlock.Language))
        {
            var langHeader = new TextBlock
            {
                Text = codeBlock.Language,
                FontSize = 11.0,
                FontWeight = FontWeight.Medium
            };
            langHeader.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BobTextSecondary"));
            stack.Children.Add(langHeader);
        }

        var codeText = new SelectableTextBlock
        {
            Text = codeBlock.Code,
            FontFamily = MonospaceFontFamily,
            FontSize = 12.5,
            LineHeight = 18.0,
            TextWrapping = TextWrapping.Wrap
        };
        codeText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BobTextPrimary"));
        stack.Children.Add(codeText);

        var border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Margin = new Thickness(0, 2),
            Child = stack
        };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("BobSubtleBg"));
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BobBorderBrush"));
        return border;
    }

    private SelectableTextBlock CreateSelectableTextBlock(IReadOnlyList<MarkdownInline> inlines)
    {
        var textBlock = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap
        };
        textBlock.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("BobTextPrimary"));

        textBlock.Inlines ??= new InlineCollection();
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case PlainRun plain:
                    textBlock.Inlines.Add(new Run(plain.Text));
                    break;
                case BoldRun bold:
                    textBlock.Inlines.Add(new Run(bold.Text)
                    {
                        FontWeight = FontWeight.SemiBold
                    });
                    break;
                case ItalicRun italic:
                    textBlock.Inlines.Add(new Run(italic.Text)
                    {
                        FontStyle = FontStyle.Italic
                    });
                    break;
                case InlineCodeRun code:
                    var codeRun = new Run($" {code.Text} ")
                    {
                        FontFamily = MonospaceFontFamily,
                        FontSize = 12.5
                    };
                    codeRun.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("BobAccentBrush"));
                    codeRun.Bind(Inline.BackgroundProperty, this.GetResourceObservable("BobSubtleBg"));
                    textBlock.Inlines.Add(codeRun);
                    break;
            }
        }

        return textBlock;
    }
}
