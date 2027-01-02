using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno „Prompt AI”.</summary>
public partial class AiPromptWindow : Window
{
    private readonly AiPromptViewModel _prompt;

    public AiPromptWindow(AiPromptViewModel prompt)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _prompt = prompt;
        Loaded += (_, _) => ModelBox.Focus();
        Closed += (_, _) => _prompt.Stop();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = !_prompt.CanClose();
    }

    private void OnSkillKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _prompt.AddSkillCommand.Execute(null);
        }
    }

    /// <summary>Podgląd zajmuje resztę okna, a gdy miejsca jest mało, przewija się całe okno.</summary>
    private void OnScrollSizeChanged(object sender, SizeChangedEventArgs e) =>
        PreviewText.MaxHeight = Math.Max(PreviewText.MinHeight, Scroll.ActualHeight - Fields.ActualHeight - 32);
}
