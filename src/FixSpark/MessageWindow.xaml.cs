using System.Windows;
using System.Windows.Controls;

namespace FixSpark;

/// <summary>Pytanie z przyciskami, które mówią, co zrobią. Enter wybiera ostatni, bezpieczny przycisk, a Esc zamyka.</summary>
public partial class MessageWindow : Window
{
    /// <param name="address">Adres w polu, z którego można go skopiować; null, gdy go nie ma.</param>
    public MessageWindow(string title, string text, IReadOnlyList<string> buttons, string? address = null)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Title = $"FixSpark – {title}";
        Heading.Text = title;
        Body.Text = text;
        if (address is not null)
        {
            AddressBox.Text = address;
            AddressBox.Visibility = Visibility.Visible;
            Loaded += (_, _) =>
            {
                AddressBox.Focus();
                AddressBox.SelectAll();
            };
        }

        for (var i = 0; i < buttons.Count; i++)
        {
            var answer = i;
            var isLast = i == buttons.Count - 1;
            var button = new Button { Content = buttons[i], Margin = new Thickness(8, 4, 0, 4), IsDefault = isLast, IsCancel = isLast };
            button.Click += (_, _) =>
            {
                Answer = answer;
                Close();
            };
            Buttons.Children.Add(button);
            if (isLast && address is null)
            {
                Loaded += (_, _) => button.Focus();
            }
        }
    }

    /// <summary>Numer przycisku albo -1, gdy okno zamknięto bez odpowiedzi.</summary>
    public int Answer { get; private set; } = -1;
}
