using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using FixSpark.Core;

namespace FixSpark;

/// <summary>
/// Pokazuje tekst zgłoszenia w polu, z którego można kopiować. Linki są zwykłym tekstem do kliknięcia, a HTML nie jest wykonywany.
/// </summary>
public static class IssueTextView
{
    public static readonly DependencyProperty RunsProperty = DependencyProperty.RegisterAttached(
        "Runs", typeof(IReadOnlyList<IssueRun>), typeof(IssueTextView), new PropertyMetadata(null, OnChanged));

    /// <summary>Dostaje adres klikniętego linku.</summary>
    public static readonly DependencyProperty LinkCommandProperty = DependencyProperty.RegisterAttached(
        "LinkCommand", typeof(ICommand), typeof(IssueTextView), new PropertyMetadata(null));

    public static IReadOnlyList<IssueRun>? GetRuns(DependencyObject element) => (IReadOnlyList<IssueRun>?)element.GetValue(RunsProperty);

    public static void SetRuns(DependencyObject element, IReadOnlyList<IssueRun>? value) => element.SetValue(RunsProperty, value);

    public static ICommand? GetLinkCommand(DependencyObject element) => (ICommand?)element.GetValue(LinkCommandProperty);

    public static void SetLinkCommand(DependencyObject element, ICommand? value) => element.SetValue(LinkCommandProperty, value);

    private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var box = (RichTextBox)element;
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        foreach (var part in (IReadOnlyList<IssueRun>?)e.NewValue ?? [])
        {
            var run = new Run(part.Text);
            if (part.IsBold)
            {
                run.FontWeight = FontWeights.SemiBold;
            }

            if (part.Address is not { } address)
            {
                paragraph.Inlines.Add(run);
                continue;
            }

            // Adres jest w dymku, bo nazwa linku może udawać inną stronę.
            var link = new Hyperlink(run) { ToolTip = address };
            link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush"); // Domyślny kolor bywa za jasny.
            link.Click += (_, _) => GetLinkCommand(box)?.Execute(address);
            paragraph.Inlines.Add(link);
        }

        box.Document = new FlowDocument(paragraph) { PagePadding = new Thickness(0), FontFamily = box.FontFamily, FontSize = box.FontSize };
    }
}
