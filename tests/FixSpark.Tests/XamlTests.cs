using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FixSpark.Core;

namespace FixSpark.Tests;

/// <summary>
/// Okna jako tekst, bo WPF nie działa na Linuksie. Literówka w nazwie wiązania, zasobu albo obsługi zdarzenia
/// nie jest błędem budowania, więc ma być błędem testu. Nowe okno jest sprawdzane samo.
/// </summary>
public sealed partial class XamlTests
{
    private static readonly XNamespace Ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Design = "http://schemas.microsoft.com/expression/blend/2008";

    private static readonly string[] TwoWayProperties = ["Text", "IsChecked", "SelectedItem", "SelectedIndex", "SelectedValue"];

    public static TheoryData<string> Windows =>
        [.. WindowNames()];

    [Fact]
    public void All_windows_are_checked() =>
        Assert.Superset(new HashSet<string> { "AddRepositoriesWindow", "AiPromptWindow", "EditIssueWindow", "MainWindow", "MessageWindow", "NotificationWindow", "PreviewWindow", "ReportWindow", "RestoreWindow", "SettingsWindow", "UpdatingWindow" }, WindowNames().ToHashSet());

    [Theory]
    [MemberData(nameof(Windows))]
    public void Bindings_point_to_existing_properties(string name)
    {
        var window = Load(name);
        Assert.Empty(FindBindingMistakes(window, ViewModel(window)));
    }

    [Theory]
    [InlineData("""<TextBlock Text="{Binding Titel}" />""", "Titel")]
    [InlineData("""<TextBlock Text="{Binding Sending.Problm}" />""", "Sending.Problm")]
    [InlineData("""<TextBox Text="{Binding Message}" />""", "Message")]
    [InlineData("""<ItemsControl ItemsSource="{Binding Attachments}"><ItemsControl.ItemTemplate><DataTemplate><TextBlock Text="{Binding Name}" /></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>""", "Name")]
    [InlineData("""<Button Command="{Binding DataContext.RemovCommand, RelativeSource={RelativeSource AncestorType=Window}}" />""", "RemovCommand")]
    [InlineData("""<TextBlock><TextBlock.Style><Style><Style.Triggers><DataTrigger Binding="{Binding IsEror}" /></Style.Triggers></Style></TextBlock.Style></TextBlock>""", "IsEror")]
    [InlineData("""<Style xmlns:d="http://schemas.microsoft.com/expression/blend/2008" d:DataContext="{d:DesignInstance core:FilterChoice}"><Setter Property="Header" Value="{Binding Titel}" /></Style>""", "Titel")]
    [InlineData("""<ComboBox ItemsSource="{Binding Programs}" DisplayMemberPath="Nme" />""", "Nme")]
    [InlineData("""<TextBlock Text="{Binding Text, ElementName=Brak}" />""", "Brak")]
    [InlineData("""<Button Click="{Binding Title}" Content="{Binding Title" />""", "{Binding Title")]
    public void Binding_check_catches_a_typo(string xaml, string typo)
    {
        var window = XElement.Parse($"""<Window xmlns="{Ui}" xmlns:x="{X}">{xaml}</Window>""");
        Assert.Contains(FindBindingMistakes(window, typeof(ReportViewModel)), mistake => mistake.Contains(typo));
    }

    [Theory]
    [MemberData(nameof(Windows))]
    [InlineData("Theme")]
    public void Resources_and_handlers_exist(string name)
    {
        var root = Load(name);
        var keys = Load("Theme").Descendants().Concat(root.Descendants())
            .Select(element => (string?)element.Attribute(X + "Key"))
            .OfType<string>()
            .ToHashSet();
        foreach (var attribute in root.DescendantsAndSelf().Attributes())
        {
            foreach (Match match in Resource().Matches(attribute.Value))
            {
                Assert.True(keys.Contains(match.Groups[1].Value), $"Nie ma zasobu {match.Groups[1].Value}");
            }
        }

        if (name == "Theme")
        {
            return;
        }

        var code = File.ReadAllText(Folder(name + ".xaml.cs"));
        foreach (var attribute in root.DescendantsAndSelf().Attributes().Where(attribute => Handler().IsMatch(attribute.Value)))
        {
            Assert.True(Regex.IsMatch(code, $@"void {attribute.Value}\("), $"{name}: brak metody {attribute.Value}");
        }

        foreach (Match used in Regex.Matches(code, @"\b(\w+(?:Box|Button|Scroll|Text))\."))
        {
            var field = used.Groups[1].Value;
            Assert.True(char.IsLower(field[0]) || field is "MessageBox" or "PasswordBox" or "MouseButton" || Named(root).ContainsKey(field), $"{name}: brak elementu {field}");
        }
    }

    /// <summary>StaticResource widzi tylko to, co jest wyżej w pliku; inaczej okno nie otworzy się w ogóle.</summary>
    [Fact]
    public void Theme_defines_resources_before_their_use()
    {
        var known = new HashSet<string>();
        foreach (var resource in Load("Theme").Elements())
        {
            foreach (var match in resource.DescendantsAndSelf().Attributes().SelectMany(attribute => Resource().Matches(attribute.Value)))
            {
                Assert.True(known.Contains(match.Groups[1].Value), $"{match.Groups[1].Value} jest użyty przed definicją");
            }

            known.Add((string?)resource.Attribute(X + "Key") ?? "");
        }
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void Every_field_has_a_name_and_every_label_leads_to_a_field(string name)
    {
        var root = Load(name);
        var named = Named(root);
        var targets = new HashSet<string>();
        foreach (var label in root.Descendants(Ui + "Label"))
        {
            var target = ElementName().Match((string?)label.Attribute("Target") ?? "").Groups[1].Value;
            Assert.True(named.ContainsKey(target), $"{name}: etykieta „{(string?)label.Attribute("Content")}” bez pola");
            Assert.Contains("_", (string?)label.Attribute("Content"));
            targets.Add(target);
        }

        foreach (var field in root.Descendants().Where(e => e.Name.LocalName is "TextBox" or "ComboBox" or "PasswordBox" or "ListBox" or "RichTextBox" or "IssueListView"))
        {
            Assert.True(
                targets.Contains((string?)field.Attribute(X + "Name") ?? "") || field.Attribute("AutomationProperties.Name") is not null,
                $"{name}: pole bez nazwy: {field}");
        }

        foreach (var button in root.Descendants(Ui + "Button"))
        {
            Assert.True(
                Regex.IsMatch((string?)button.Attribute("Content") ?? "", @"\p{L}{2}") || button.Attribute("AutomationProperties.Name") is not null,
                $"{name}: przycisk bez nazwy: {button}");
        }
    }

    /// <summary>
    /// Sam „Target” daje tylko skrót z Alt, a czytnik ekranu nie zna wtedy nazwy pola. Wspólny styl etykiety podaje ją polu,
    /// a lista z wpisywaniem przekazuje ją dalej, bo kursor stoi w polu w jej środku.
    /// </summary>
    [Fact]
    public void Label_gives_its_name_to_the_field()
    {
        var theme = Load("Theme");
        var style = Assert.Single(theme.Elements(Ui + "Style"), e => (string?)e.Attribute("TargetType") == "Label");
        Assert.Null(style.Attribute(X + "Key"));
        Assert.Contains(style.Elements(Ui + "Setter"), e => (string?)e.Attribute("Property") == "local:FieldNames.Field"
            && (string?)e.Attribute("Value") == "{Binding Target, RelativeSource={RelativeSource Self}}");
        Assert.All(WindowNames().SelectMany(name => Load(name).Descendants(Ui + "Label")), label => Assert.Null(label.Attribute("Style")));
        Assert.Contains("AutomationProperties.SetLabeledBy(", File.ReadAllText(Folder("FieldNames.cs")));

        var inner = Assert.Single(theme.Descendants(Ui + "TextBox"), e => (string?)e.Attribute(X + "Name") == "PART_EditableTextBox");
        Assert.Equal("{TemplateBinding AutomationProperties.LabeledBy}", (string?)inner.Attribute("AutomationProperties.LabeledBy"));
        Assert.Equal("{TemplateBinding AutomationProperties.Name}", (string?)inner.Attribute("AutomationProperties.Name"));
    }

    /// <summary>Oba pola na token są z jednego szablonu, a czytnik ekranu musi powiedzieć, który to token.</summary>
    [Fact]
    public void Token_fields_have_different_names()
    {
        var root = Load("SettingsWindow");
        Assert.StartsWith("{Binding Tag, RelativeSource=", (string?)root.Descendants(Ui + "PasswordBox").Single().Attribute("AutomationProperties.Name"));

        var fields = root.Descendants(Ui + "ContentControl").Where(control => (string?)control.Attribute("ContentTemplate") == "{StaticResource TokenTemplate}").ToList();

        Assert.Equal(2, fields.Count);
        Assert.All(fields, field => Assert.Equal((string?)((XElement)field.PreviousNode!).Attribute("Text"), (string?)field.Attribute("Tag")));
        Assert.Equal(2, fields.Select(field => (string?)field.Attribute("Tag")).Distinct().Count());
    }

    /// <summary>Pozycję listy czytnik ekranu nazywa przez ToString, a bez własnego mówi nazwę klasy.</summary>
    [Fact]
    public void Items_of_lists_have_readable_names()
    {
        var sources = WindowNames().SelectMany(name => Load(name).Descendants()).Attributes("ItemsSource")
            .Select(source => BindingPath().Match(source.Value).Groups[1].Value.Split('.')[^1]).ToHashSet();
        var items = typeof(AppConfig).Assembly.GetExportedTypes().Where(type => type != typeof(Report)).SelectMany(type => type.GetProperties())
            .Where(property => sources.Contains(property.Name)).Select(property => Item(property.PropertyType))
            .OfType<Type>().Where(type => type.Assembly == typeof(AppConfig).Assembly).Distinct().ToList();

        Assert.True(items.Count > 8);
        var unnamed = items.Where(type => type.GetMethod("ToString", Type.EmptyTypes) is not { } method
            || method.DeclaringType == typeof(object) || method.IsDefined(typeof(CompilerGeneratedAttribute)));
        Assert.Equal("", string.Join(", ", unnamed.Select(type => type.Name)));
    }

    /// <summary>Po tej nazwie WPF znajduje treść zakładki dla czytnika ekranu. Bez niej całe Ustawienia są dla niego puste.</summary>
    [Fact]
    public void Tab_content_is_visible_to_a_screen_reader()
    {
        var content = Assert.Single(Load("Theme").Descendants(Ui + "ContentPresenter"), e => (string?)e.Attribute("ContentSource") == "SelectedContent");
        Assert.Equal("PART_SelectedContentHost", (string?)content.Attribute(X + "Name"));
    }

    /// <summary>WPF naciska przycisk także samą literą, bez Alt, więc „w” wysłałoby zgłoszenie. Zachowanie sprawdza próba na ekranie.</summary>
    [Fact]
    public void Letter_without_alt_does_not_press_buttons()
    {
        var code = File.ReadAllText(Folder("PlainLetters.cs"));
        Assert.Contains("RegisterClassHandler(typeof(Window), UIElement.TextInputEvent", code);
        Assert.Contains("PlainLetters.Register();", File.ReadAllText(Folder("App.xaml.cs")));
    }

    /// <summary>Wynik wysłania jest poza przewijaną częścią, więc widać go w każdym rozmiarze okna.</summary>
    [Fact]
    public void Newest_result_does_not_scroll_away()
    {
        var window = Load("ReportWindow");
        var status = Assert.Single(window.Descendants(Ui + "TextBlock"), e => ((string?)e.Attribute("Text"))?.Contains("LastSent.Status") == true);
        Assert.DoesNotContain(status.Ancestors(), e => e.Name.LocalName == "ScrollViewer");
        Assert.Contains("Scroll.ScrollToTop()", File.ReadAllText(Folder("ReportWindow.xaml.cs")));
    }

    [Theory]
    [InlineData("SettingsWindow", "HasWaitingData")]
    [InlineData("SettingsWindow", "MinimizeToTray")]
    [InlineData("SettingsWindow", "CloseToTray")]
    [InlineData("SettingsWindow", "Notify")]
    [InlineData("SettingsWindow", "RefreshEvery")]
    [InlineData("MainWindow", "HiddenText")]
    [InlineData("ReportWindow", "PublicNote")]
    [InlineData("MainWindow", "CanStop")]
    public void Window_shows(string name, string property) =>
        Assert.Contains(Load(name).Descendants().Attributes(), attribute => attribute.Value.Contains("{Binding " + property));

    /// <summary>Alt z literą nie może oznaczać dwóch rzeczy naraz widocznych.</summary>
    [Theory]
    [MemberData(nameof(Windows))]
    public void Access_keys_do_not_repeat(string name)
    {
        var root = Load(name);
        var tabs = root.Descendants(Ui + "TabItem").ToList();
        var common = Keys(root.DescendantsAndSelf().Where(e => e.Name == Ui + "TabItem" || !e.Ancestors(Ui + "TabItem").Any())).ToList();
        foreach (var tab in tabs.Count == 0 ? [root] : tabs)
        {
            var keys = tabs.Count == 0 ? common : [.. common, .. Keys(tab.Descendants())];
            Assert.Empty(keys.GroupBy(key => key.Key).Where(group => group.Count() > 1).Select(group => string.Join(" / ", group.Select(key => key.Text))));
        }

        static IEnumerable<(char Key, string Text)> Keys(IEnumerable<XElement> elements) =>
            from element in elements
            let text = (string?)element.Attribute("Content") ?? (string?)element.Attribute("Header") ?? ""
            where text.Contains('_')
            select (char.ToLowerInvariant(text[text.IndexOf('_') + 1]), text);
    }

    /// <summary>Przy 1366×768 i powiększeniu 150% zostaje około 910×480.</summary>
    [Theory]
    [MemberData(nameof(Windows))]
    public void Windows_fit_a_small_screen_and_do_not_cut_text(string name)
    {
        var root = Load(name);
        Assert.Equal("{StaticResource AppWindow}", (string?)root.Attribute("Style"));
        Assert.InRange((double?)root.Attribute("MinWidth") ?? 0, 0, 900);
        Assert.InRange((double?)root.Attribute("MinHeight") ?? 0, 0, 460);
        if (root.Attribute("SizeToContent") is null)
        {
            Assert.Contains("FitToScreen()", File.ReadAllText(Folder(name + ".xaml.cs")));
        }

        if (name is not ("NotificationWindow" or "UpdatingWindow")) // Mają kilka krótkich wierszy i rosną z nimi.
        {
            Assert.NotEmpty(root.Descendants(Ui + "ScrollViewer"));
        }

        Assert.All(
            root.Descendants().Where(e => e.Name.LocalName is "TextBox" or "ComboBox" or "Button" or "TextBlock" or "Label" or "CheckBox" or "RadioButton"),
            element => Assert.Null(element.Attribute("Height")));

        // Skrócony tekst musi dać się przeczytać w całości.
        Assert.All(
            root.Descendants().Where(e => e.Attribute("TextTrimming") is not null && ((string?)e.Attribute("Text"))!.StartsWith('{')),
            element => Assert.Contains(element.AncestorsAndSelf(), e => e.Attribute("ToolTip") is not null));
    }

    [Theory]
    [InlineData("TextBrush", "PageBrush")]
    [InlineData("TextBrush", "AccentSoftBrush")]
    [InlineData("MutedBrush", "PageBrush")]
    [InlineData("MutedBrush", "SurfaceBrush")]
    [InlineData("AccentBrush", "PageBrush")]
    [InlineData("AccentDarkBrush", "AccentSoftBrush")]
    [InlineData("OnAccentBrush", "AccentBrush")]
    [InlineData("DisabledTextBrush", "DisabledBrush")]
    [InlineData("DangerBrush", "DangerSoftBrush")]
    [InlineData("DangerBrush", "SurfaceBrush")]
    [InlineData("WarningBrush", "WarningSoftBrush")]
    [InlineData("WarningBrush", "PageBrush")]
    [InlineData("GoodBrush", "SurfaceBrush")]
    [InlineData("GoodBrush", "PageBrush")]
    [InlineData("TextBrush", "BarBrush")]
    [InlineData("MutedBrush", "BarBrush")]
    [InlineData("AccentDarkBrush", "BarBrush")]
    [InlineData("DisabledTextBrush", "BarBrush")]
    [InlineData("DangerBrush", "BarBrush")]
    [InlineData("GoodBrush", "BarBrush")]
    [InlineData("WarningBrush", "BarBrush")]
    [InlineData("AccentDarkBrush", "SurfaceBrush")]
    [InlineData("AccentDarkBrush", "PageBrush")]
    [InlineData("MutedBrush", "AccentSoftBrush")]
    [InlineData("TextBrush", "TopBarBrush")]
    [InlineData("AccentDarkBrush", "TopBarBrush")]
    [InlineData("NewTextBrush", "NewBrush")]
    [InlineData("InProgressTextBrush", "InProgressBrush")]
    [InlineData("ToVerifyTextBrush", "ToVerifyBrush")]
    [InlineData("ClosedTextBrush", "ClosedBrush")]
    public void Text_is_readable_on_its_background(string text, string background) => AssertContrast(text, background, 4.5);

    [Theory]
    [InlineData("SurfaceBrush")]
    [InlineData("PageBrush")]
    [InlineData("BarBrush")]
    [InlineData("AccentSoftBrush")]
    public void Field_borders_are_visible(string background) => AssertContrast("InputLineBrush", background, 3);

    /// <summary>Kolory makiety, którą wybrał właściciel.</summary>
    [Theory]
    [InlineData("PageBrush", "#F5F5F6")]
    [InlineData("LineBrush", "#D9DBDE")]
    [InlineData("TextBrush", "#1F2328")]
    [InlineData("MutedBrush", "#5A6068")]
    [InlineData("AccentBrush", "#2F6DA8")]
    [InlineData("AccentDarkBrush", "#2B3036")]
    [InlineData("AccentSoftBrush", "#E3E8ED")]
    [InlineData("ButtonLineBrush", "#BCC0C5")]
    [InlineData("BarBrush", "#EDEEEF")]
    [InlineData("RowLineBrush", "#EEEFF0")]
    [InlineData("NewBrush", "#E4E7EA")]
    [InlineData("InProgressBrush", "#FBEFD9")]
    [InlineData("ToVerifyBrush", "#E3F1E6")]
    [InlineData("TopBarBrush", "#EDEEEF")]
    [InlineData("TopBarLineBrush", "#D5D7DA")]
    public void Theme_is_the_chosen_one(string name, string colour) => Assert.Equal([colour], Colours(name));

    [Fact]
    public void All_colours_are_in_the_theme()
    {
        Assert.All(
            Directory.GetFiles(Folder(""), "*.xaml").Where(path => Path.GetFileName(path) != "Theme.xaml"),
            path => Assert.DoesNotMatch("\"#[0-9A-Fa-f]{6,8}\"", File.ReadAllText(path)));
    }

    /// <summary>Każdy status ma swoją pigułkę, a słowo zostaje, więc kolor nie jest jedyną wskazówką.</summary>
    [Fact]
    public void Statuses_are_pills()
    {
        var pill = Load("Theme").Elements(Ui + "DataTemplate").Single(e => (string?)e.Attribute(X + "Key") == "StatusPill");
        Assert.Equal(
            IssueStatuses.All.Where(status => status != IssueStatus.New).Select(IssueStatuses.Name).Order(),
            pill.Descendants(Ui + "DataTrigger").Select(e => (string)e.Attribute("Value")!).Order());
        Assert.Contains(pill.Descendants(Ui + "TextBlock"), e => (string?)e.Attribute("Text") == "{Binding}");
        Assert.Contains(Load("MainWindow").Descendants(Ui + "ContentPresenter"), e =>
            (string?)e.Attribute("Content") == "{Binding Status}" && (string?)e.Attribute("ContentTemplate") == "{StaticResource StatusPill}");
    }

    /// <summary>Szara pigułka na szarym, zaznaczonym wierszu znikała.</summary>
    [Fact]
    public void Grey_status_pills_have_an_outline()
    {
        var pill = Load("Theme").Elements(Ui + "DataTemplate").Single(e => (string?)e.Attribute(X + "Key") == "StatusPill");
        var frame = pill.Element(Ui + "Border")!;
        Assert.Equal(("{StaticResource ButtonLineBrush}", "1"), ((string?)frame.Attribute("BorderBrush"), (string?)frame.Attribute("BorderThickness")));
        Assert.Equal(
            ["Do sprawdzenia", "W trakcie"],
            pill.Descendants(Ui + "DataTrigger").Where(e => e.Elements(Ui + "Setter").Any(s => (string?)s.Attribute("Property") == "BorderBrush")).Select(e => (string)e.Attribute("Value")!).Order());
    }

    /// <summary>Pod myszą główny przycisk jest ciemniejszy, ale nadal niebieski.</summary>
    [Fact]
    public void Main_button_stays_blue_under_the_mouse()
    {
        var button = Load("Theme").Elements(Ui + "Style").Single(e => (string?)e.Attribute(X + "Key") == "PrimaryButton");
        var hover = button.Descendants(Ui + "Trigger").Single(e => (string?)e.Attribute("Property") == "IsMouseOver");
        Assert.Equal("{StaticResource AccentHoverBrush}", (string?)Assert.Single(hover.Elements(Ui + "Setter")).Attribute("Value"));
        AssertContrast("OnAccentBrush", "AccentHoverBrush", 4.5);
    }

    private static string[] Colours(string name)
    {
        var brush = Load("Theme").Elements().Single(e => (string?)e.Attribute(X + "Key") == name);
        return [.. brush.DescendantsAndSelf().Select(e => (string?)e.Attribute("Color")).OfType<string>()];
    }

    private static void AssertContrast(string text, string background, double least)
    {
        var a = Luminance(Assert.Single(Colours(text)));
        Assert.All(Colours(background).Select(Luminance), b =>
            Assert.True((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= least, $"{text} na {background} jest za mało widoczny"));

        static double Luminance(string colour)
        {
            var parts = new[] { 1, 3, 5 }
                .Select(start => Convert.ToInt32(colour.Substring(start, 2), 16) / 255.0)
                .Select(part => part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4))
                .ToArray();
            return (0.2126 * parts[0]) + (0.7152 * parts[1]) + (0.0722 * parts[2]);
        }
    }

    [Fact]
    public void Icon_is_in_the_program_and_in_every_window()
    {
        var project = File.ReadAllText(Folder("FixSpark.csproj"));
        Assert.Contains(@"<ApplicationIcon>Assets\FixSpark.ico</ApplicationIcon>", project);
        Assert.Contains(@"<Resource Include=""Assets\FixSpark.ico"" />", project);
        Assert.Contains("Assets/FixSpark.ico", File.ReadAllText(Folder("Theme.xaml")));
    }

    /// <summary>Token idzie tylko z pola hasła do ViewModelu; w XAML nie ma niczego, co by go pokazało.</summary>
    [Fact]
    public void Token_fields_are_password_boxes()
    {
        var root = Load("SettingsWindow");
        Assert.Single(root.Descendants(Ui + "PasswordBox"));
        Assert.Single(Load("AddRepositoriesWindow").Descendants(Ui + "PasswordBox"));
        Assert.Contains("TokenBox.Clear()", File.ReadAllText(Folder("AddRepositoriesWindow.xaml.cs")));
        Assert.Equal(2, root.Descendants(Ui + "ContentControl").Count(e => ((string?)e.Attribute("ContentTemplate"))!.Contains("TokenTemplate")));
        Assert.DoesNotContain(root.Descendants(Ui + "TextBox"), e => ((string?)e.Attribute("Text"))!.Contains("Token"));
    }

    /// <summary>Kółko nad zamkniętą listą zmieniłoby program, więc zgłoszenie poszłoby do innego repozytorium.</summary>
    [Fact]
    public void Wheel_over_a_closed_list_scrolls_the_window()
    {
        var style = Assert.Single(Load("Theme").Elements(Ui + "Style"), e => (string?)e.Attribute("TargetType") == "ComboBox");
        Assert.Null(style.Attribute(X + "Key"));
        Assert.Contains(
            style.Elements(Ui + "Setter"),
            e => (string?)e.Attribute("Property") == "local:WheelForwarding.SkipsClosedList" && (string?)e.Attribute("Value") == "True");
        Assert.All(WindowNames().SelectMany(name => Load(name).Descendants(Ui + "ComboBox")), box => Assert.Null(box.Attribute("Style")));
        Assert.Contains("PreviewMouseWheel +=", File.ReadAllText(Folder("WheelForwarding.cs")));
    }

    /// <summary>Samo LiveSetting nic nie mówi: WPF nie zgłasza czytnikowi ekranu, że tekst się zmienił.</summary>
    [Fact]
    public void Changing_messages_are_announced()
    {
        foreach (var element in WindowNames().Append("Theme").SelectMany(name => Load(name).DescendantsAndSelf()))
        {
            Assert.DoesNotContain(element.Attributes(), attribute => attribute.Name.LocalName == "AutomationProperties.LiveSetting");
        }

        XNamespace local = "clr-namespace:FixSpark";
        var announced = WindowNames().SelectMany(name => Load(name).Descendants().Where(e => e.Attribute(local + "LiveRegion.Setting") is not null)).ToList();
        Assert.True(announced.Count >= 11, $"Tylko {announced.Count}");
        Assert.All(announced, element => Assert.Equal(Ui + "TextBlock", element.Name));
        Assert.Contains("RaiseAutomationEvent(AutomationEvents.LiveRegionChanged)", File.ReadAllText(Folder("LiveRegion.cs")));
    }

    /// <summary>Kilka tysięcy wierszy bez tego otwierałoby się kilkanaście sekund.</summary>
    [Fact]
    public void Issue_list_makes_only_the_visible_rows()
    {
        var list = Assert.Single(Load("MainWindow").Descendants(), e => e.Name.LocalName == "IssueListView");
        Assert.Equal("True", (string?)list.Attribute("VirtualizingPanel.IsVirtualizing"));
        Assert.Equal("Recycling", (string?)list.Attribute("VirtualizingPanel.VirtualizationMode"));
        Assert.Equal("True", (string?)list.Attribute("ScrollViewer.CanContentScroll"));

        // W przewijanym albo rosnącym miejscu lista miałaby pełną wysokość i zrobiłaby wszystkie wiersze.
        Assert.DoesNotContain(list.Ancestors(), e => e.Name.LocalName is "ScrollViewer" or "StackPanel");
        Assert.DoesNotContain(list.Descendants(), e => e.Name.LocalName == "ListView.ItemsPanel" || e.Name.LocalName == "GroupStyle");
    }

    /// <summary>GridSplitter szuka rzędów w swoim rodzicu, więc w innym panelu nie robi nic i nie zgłasza błędu.</summary>
    [Fact]
    public void Splitter_can_move_the_rows()
    {
        var splitters = WindowNames().SelectMany(name => Load(name).Descendants(Ui + "GridSplitter")).ToList();
        Assert.NotEmpty(splitters);
        Assert.All(splitters, splitter =>
        {
            Assert.Equal(Ui + "Grid", splitter.Parent!.Name);
            Assert.NotNull(splitter.Attribute("AutomationProperties.Name"));

            // Napisy w tym samym rzędzie zabierałyby mysz, więc pasek działałby tylko obok nich.
            var others = splitter.Parent!.Elements().Where(e => e != splitter && (string?)e.Attribute("Grid.Row") == (string?)splitter.Attribute("Grid.Row"));
            Assert.All(others, other => Assert.Equal("False", (string?)other.Attribute("IsHitTestVisible")));
        });
        Assert.Contains(Load("Theme").Elements(Ui + "Style"), style => (string?)style.Attribute("TargetType") == "GridSplitter");
    }

    /// <summary>O zgodę FixSpark pyta przy wysyłaniu. Stały czerwony napis tylko drażni, więc jest jeden szary wiersz, a całość w dymku.</summary>
    [Theory]
    [InlineData("ReportWindow")]
    [InlineData("PreviewWindow")]
    [InlineData("SettingsWindow")]
    public void Public_repository_is_mentioned_calmly(string name)
    {
        var note = Assert.Single(Load(name).Descendants(), e => (string?)e.Attribute("Text") == "{Binding PublicNote}");
        Assert.Equal("{StaticResource Hint}", (string?)note.Attribute("Style"));
        Assert.Equal("{Binding PublicWarning}", (string?)note.Attribute("ToolTip"));
        Assert.Equal("{Binding PublicWarning}", (string?)note.Attribute("AutomationProperties.HelpText"));
        Assert.DoesNotContain(Load(name).Descendants(), e => (string?)e.Attribute("Text") == "{Binding PublicWarning}");
    }

    /// <summary>Osoba zgłaszająca nie wie, jaki model wybrać; ustawia go programista na liście zgłoszeń.</summary>
    [Fact]
    public void New_report_does_not_ask_for_the_model()
    {
        Assert.DoesNotContain("Model AI", File.ReadAllText(Folder("ReportWindow.xaml")));
        Assert.DoesNotContain("AiModel", File.ReadAllText(Folder("ReportWindow.xaml")));
    }

    /// <summary>Ta sama rzecz ma wszędzie jedną nazwę: „prompt AI”.</summary>
    [Fact]
    public void Ai_prompt_has_one_name()
    {
        var files = Directory.GetFiles(Folder(".."), "*.*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path) is ".cs" or ".xaml" && !Regex.IsMatch(path, @"[\\/](?:obj|bin)[\\/]")).Append(Folder("../../CZYTAJ.md"));
        Assert.DoesNotContain(files, path => Regex.IsMatch(File.ReadAllText(path), @"polece\w+ (dla AI|przy (_?błędzie|p_?omyśle))|Kopiuj polecenie", RegexOptions.IgnoreCase));
        Assert.Equal(2, Load("MainWindow").Descendants().Count(e => ((string?)e.Attribute("Content") ?? (string?)e.Attribute("Header"))?.Replace("_", "") == "Generuj prompt AI…"));
    }

    /// <summary>
    /// Przycisk, który otworzył inne okno, był w tym czasie wyłączony, więc po powrocie kursor nie stoi nigdzie i skróty z Alt nie działają.
    /// Samo zachowanie sprawdza próba na ekranie.
    /// </summary>
    [Fact]
    public void Main_window_takes_the_keyboard_back()
    {
        var code = Regex.Replace(File.ReadAllText(Folder("MainWindow.xaml.cs")), @"//.*|\s+", " ");
        Assert.Matches(@"Activated \+= [^;]*Keyboard\.FocusedElement is null or MainWindow\W+FocusSelected\(\);", code);
        Assert.Matches(@"void FocusSelected\(\).*line\.Focus\(\).*IssueList\.Focus\(\);", code);
    }

    /// <summary>Karta nie może zabrać kursora komuś, kto pisze w innym programie.</summary>
    [Fact]
    public void Notification_card_does_not_take_the_focus()
    {
        var root = Load("NotificationWindow");
        Assert.Equal(("False", "False", "True"), ((string?)root.Attribute("ShowActivated"), (string?)root.Attribute("ShowInTaskbar"), (string?)root.Attribute("Topmost")));
        var code = File.ReadAllText(Folder("NotificationWindow.xaml.cs"));
        Assert.Contains("NoActivate | ToolWindow", code);
        Assert.Contains("SystemParameters.ClientAreaAnimation", code);
        Assert.Contains("SHQueryUserNotificationState", File.ReadAllText(Folder("ScreenState.cs")));

        // Nie jest też oknem, które przywołuje „Zgłoś”, ani właścicielem pytań.
        Assert.Single(Regex.Matches(File.ReadAllText(Folder("App.xaml.cs")), @"Windows\.OfType<Window>\(\)"));
        Assert.DoesNotContain("Current.Windows", File.ReadAllText(Folder("WpfDialogs.cs")));
    }

    /// <summary>Schowane okno żyje dalej, a „Zakończ” i zamykanie Windows idą zwykłą drogą.</summary>
    [Fact]
    public void Edit_window_takes_the_keyboard_back()
    {
        var code = File.ReadAllText(Folder("EditIssueWindow.xaml.cs"));
        Assert.Contains("nameof(EditIssueViewModel.IsReady)", code);
        Assert.Contains("_lastField", code);
    }

    /// <summary>Tekst drugiej osoby z pytania o konflikt trzeba czasem dokleić do swojego.</summary>
    [Fact]
    public void Text_of_a_question_can_be_copied()
    {
        var body = Named(Load("MessageWindow"))["Body"];
        Assert.Equal("TextBox", body.Name.LocalName);
        Assert.Equal("True", body.Attribute("IsReadOnly")?.Value);
    }

    [Theory]
    [InlineData("EditIssueWindow", "{Binding Problem}")]
    [InlineData("MainWindow", "{Binding Message}")]
    public void Long_message_scrolls_from_the_keyboard(string name, string text)
    {
        var message = Load(name).Descendants(Ui + "TextBlock").Single(block => block.Attribute("Text")?.Value == text);
        Assert.NotEqual("False", message.Ancestors(Ui + "ScrollViewer").First().Attribute("Focusable")?.Value);
    }

    [Theory]
    [InlineData("MainWindow", "{Binding Notice}")]
    [InlineData("MainWindow", "{Binding Sending.Problem}")]
    [InlineData("AiPromptWindow", "{Binding ChatProblem}")]
    [InlineData("EditIssueWindow", "{Binding SavingText}")]
    public void Late_messages_are_read_out(string name, string text) =>
        Assert.Contains(Load(name).Descendants(Ui + "TextBlock"), block => block.Attribute("Text")?.Value == text && block.Attributes().Any(attribute => attribute.Name.LocalName == "LiveRegion.Setting"));

    /// <summary>„Anuluj” jest wszędzie po lewej stronie głównego przycisku.</summary>
    [Fact]
    public void Main_button_is_the_last_one()
    {
        var bars = WindowNames().SelectMany(name => Load(name).Descendants(Ui + "Button"))
            .Where(button => button.Attribute("IsCancel") is not null && button.Attribute("Content")?.Value.Replace("_", "", StringComparison.Ordinal) == "Anuluj")
            .Select(button => button.Parent!.Elements(Ui + "Button").Select(other => other.Attribute("Style")?.Value == "{StaticResource PrimaryButton}").ToList())
            .Where(bar => bar.Contains(true)).ToList();
        Assert.True(bars.Count >= 4, $"Tylko {bars.Count}");
        Assert.All(bars, bar => Assert.True(bar[^1]));
    }

    /// <summary>Szablon Windows sam podmienia ramkę kursora, gdy pole ma opis. Mocniejszy jest od niego tylko wyzwalacz stylu.</summary>
    [Theory]
    [InlineData("CheckBox")]
    [InlineData("RadioButton")]
    public void Boxes_have_the_same_focus_frame_as_the_rest(string type)
    {
        var style = Load("Theme").Elements(Ui + "Style").Single(style => style.Attribute("TargetType")?.Value == type && style.Attribute(X + "Key") is null);
        var trigger = style.Descendants(Ui + "Trigger").Single(trigger => trigger.Attribute("Property")?.Value == "HasContent");
        Assert.Equal(("FocusVisualStyle", "{StaticResource FocusFrame}"), (trigger.Elements().Single().Attribute("Property")?.Value, trigger.Elements().Single().Attribute("Value")?.Value));
    }

    /// <summary>Czytnik ekranu mówi to samo, co widać na przycisku.</summary>
    [Fact]
    public void Reply_button_is_called_as_it_looks() =>
        Assert.Equal("Odpowiedz", Load("MainWindow").Descendants(Ui + "Button").Single(button => button.Attribute("Content")?.Value == "Odpowie_dz…").Attributes().Single(attribute => attribute.Name.LocalName == "AutomationProperties.Name").Value);

    [Fact]
    public void Card_does_not_cover_the_window_the_person_works_in()
    {
        var code = File.ReadAllText(Folder("App.xaml.cs"));
        Assert.Contains("EnterThreadModal += (_, _) => _notifications?.Pause(true)", code);
        Assert.Contains("_report.Activated += (_, _) => PauseNotifications()", code);
        Assert.Contains("_report.Deactivated += (_, _) => PauseNotifications()", code);
    }

    [Fact]
    public void Main_window_asks_the_tray_before_closing()
    {
        var code = File.ReadAllText(Folder("MainWindow.xaml.cs"));
        var closing = code[code.IndexOf("void OnClosing(", StringComparison.Ordinal)..];
        Assert.InRange(closing.IndexOf("_tray.HoldsClosing()", StringComparison.Ordinal), closing.IndexOf("if (_canClose)", StringComparison.Ordinal), closing.IndexOf("_list.CloseAsync()", StringComparison.Ordinal));
        Assert.Contains("_tray.OnMinimized()", code);
        Assert.Contains("RegisterWindowMessage(\"TaskbarCreated\")", File.ReadAllText(Folder("TrayIcon.cs")));
        Assert.Contains("_trayIcon?.Dispose()", File.ReadAllText(Folder("App.xaml.cs")));
    }

    [Fact]
    public void Every_bar_action_is_in_the_right_click_menu()
    {
        var names = Named(Load("MainWindow"));
        var (bar, menu) = (Actions(names["ActionBar"]), Actions(names["RowMenu"]));
        Assert.True(bar.Count >= 9);
        Assert.Empty(bar.Except(menu));
        Assert.Contains("{Binding RowLinks}", menu);

        static HashSet<string> Actions(XElement root) =>
            [.. root.Descendants().Where(e => e.Name.LocalName is "Button" or "MenuItem").Select(e => (string?)e.Attribute("Command") ?? (string?)e.Attribute("ItemsSource")).OfType<string>()];
    }

    [Theory]
    [InlineData("F5", null, "{Binding RefreshCommand}")]
    [InlineData("F5", "Ctrl", "{Binding RefreshCommand}")]
    [InlineData("N", "Ctrl", "{Binding NewReportCommand}")]
    [InlineData("F2", null, "{Binding EditCommand}")]
    [InlineData("Return", null, "{Binding OpenCommand}")]
    public void Main_window_works_from_the_keyboard(string key, string? modifiers, string command)
    {
        var binding = Assert.Single(
            Load("MainWindow").Descendants(Ui + "KeyBinding"), e => (string?)e.Attribute("Key") == key && (string?)e.Attribute("Modifiers") == modifiers);
        Assert.Equal(command, (string?)binding.Attribute("Command"));

        // Enter tylko na liście, bo w polu odpowiedzi to nowy wiersz.
        Assert.Equal(key == "Return" ? "IssueListView" : "Window", binding.Parent!.Parent!.Name.LocalName);
    }

    /// <summary>Przy pisaniu odpowiedzi jej pole i przyciski widać zawsze, bez przewijania szczegółów.</summary>
    [Fact]
    public void Reply_buttons_do_not_scroll_away()
    {
        var send = Load("MainWindow").Descendants().Single(element => ((string?)element.Attribute("Command"))?.Contains("SendReplyCommand") == true);
        Assert.DoesNotContain(send.Ancestors(), element => element.Name.LocalName == "ScrollViewer");
    }

    [Fact]
    public void Address_that_did_not_open_can_be_copied()
    {
        var box = Named(Load("MessageWindow"))["AddressBox"];
        Assert.Equal("True", (string?)box.Attribute("IsReadOnly"));
    }

    /// <summary>Własny stopień myślenia można wpisać w obu oknach.</summary>
    [Theory]
    [InlineData("SettingsWindow")]
    [InlineData("AiPromptWindow")]
    public void Thinking_level_can_be_typed(string name)
    {
        var box = Named(Load(name))["ThinkingBox"];
        Assert.Equal("True", (string?)box.Attribute("IsEditable"));
        Assert.StartsWith("{Binding Thinking,", (string?)box.Attribute("Text"));
    }

    [Theory]
    [InlineData("AiPromptWindow", "_prompt.CanClose()")]
    [InlineData("MainWindow", "_list.HoldsWindows()")]
    public void Unsaved_text_holds_the_window(string name, string check) => Assert.Contains(check, File.ReadAllText(Folder(name + ".xaml.cs")));

    [Fact]
    public void Removing_a_token_also_clears_the_password_box()
    {
        var button = Assert.Single(Load("SettingsWindow").Descendants(Ui + "Button"), e => (string?)e.Attribute("Content") == "Usuń token");
        Assert.Equal("OnTokenRemoved", (string?)button.Attribute("Click"));
    }

    private static IEnumerable<string> WindowNames() =>
        Directory.GetFiles(Folder(), "*Window.xaml").Select(path => Path.GetFileNameWithoutExtension(path)!).Order(StringComparer.Ordinal);

    private static string Folder(string file = "", [CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "FixSpark", file));

    private static XElement Load(string name) => XDocument.Load(Folder(name + ".xaml")).Root!;

    private static Dictionary<string, XElement> Named(XElement root) =>
        root.DescendantsAndSelf().Where(e => e.Attribute(X + "Name") is not null && !e.Ancestors(Ui + "ControlTemplate").Any()).ToDictionary(e => (string)e.Attribute(X + "Name")!);

    /// <summary>Typ danych okna z „d:DataContext”; okno bez danych nie ma wiązań.</summary>
    private static Type? ViewModel(XElement window) =>
        DesignType().Match((string?)window.Attribute(Design + "DataContext") ?? "") is { Success: true } match ? CoreType(match.Groups[1].Value) : null;

    private static Type CoreType(string name) =>
        typeof(ReportViewModel).Assembly.GetType("FixSpark.Core." + name) ?? throw new InvalidOperationException($"Nie ma typu {name}");

    private static List<string> FindBindingMistakes(XElement window, Type? viewModel)
    {
        var mistakes = new List<string>();
        var names = Named(window);
        Walk(window, viewModel);
        return mistakes;

        void Walk(XElement element, Type? context)
        {
            if ((string?)element.Attribute("DataContext") is { } changed && !changed.StartsWith("{d:", StringComparison.Ordinal))
            {
                context = Check(element, "DataContext", changed, context);
            }

            // Wspólny styl nie wie, przy jakich danych zostanie użyty, więc mówi to sam.
            if (element.Name == Ui + "Style" && element.Attribute(Design + "DataContext") is { } design)
            {
                context = CoreType(DesignType().Match(design.Value).Groups[1].Value);
            }

            // Szablon pozycji widzi jedną pozycję listy, a szablon z DataType swój typ.
            if (element.Name == Ui + "DataTemplate")
            {
                var owner = element.Parent?.Parent;
                context = TypeName().Match((string?)element.Attribute("DataType") ?? "") is { Success: true } type ? CoreType(type.Groups[1].Value)
                    : element.Parent?.Name.LocalName.EndsWith(".ItemTemplate", StringComparison.Ordinal) == true
                        && (string?)owner?.Attribute("ItemsSource") is { } source ? Item(Resolve(source, context).Type)
                    : throw new InvalidOperationException($"Nie wiadomo, jakie dane ma szablon: {element}");
            }

            foreach (var attribute in element.Attributes().Where(attribute => attribute.Name != "DataContext" && attribute.Name.Namespace != Design))
            {
                Check(element, attribute.Name.LocalName, attribute.Value, context);
            }

            if ((string?)element.Attribute("DisplayMemberPath") is { } member
                && Item(Resolve((string)element.Attribute("ItemsSource")!, context).Type) is { } item && item.GetProperty(member) is null)
            {
                mistakes.Add($"{item.Name}.{member}");
            }

            foreach (var child in element.Elements())
            {
                Walk(child, context);
            }
        }

        Type? Check(XElement element, string property, string value, Type? context)
        {
            if (!value.StartsWith("{Binding", StringComparison.Ordinal))
            {
                return context;
            }

            if (!value.EndsWith('}') || value.Count(c => c == '{') != value.Count(c => c == '}'))
            {
                mistakes.Add($"Niezamknięte wiązanie {value}");
                return null;
            }

            // Tag elementu, w którym jest szablon, a nie danych; zobacz Token_fields_have_different_names.
            if (value == "{Binding Tag, RelativeSource={RelativeSource AncestorType=ContentControl}}")
            {
                return typeof(string);
            }

            if (ElementName().Match(value) is { Success: true } other)
            {
                if (!names.ContainsKey(other.Groups[1].Value))
                {
                    mistakes.Add($"Nie ma elementu {other.Groups[1].Value}");
                }

                return null;
            }

            var (type, last) = Resolve(value, context);
            if (type is null)
            {
                mistakes.Add($"{context?.Name}: {element.Name.LocalName}.{property} = {value}");
            }

            // Wiązanie w obie strony do właściwości bez zapisu wywraca okno przy otwarciu.
            if (TwoWayProperties.Contains(property) && element.Name.LocalName is not ("TextBlock" or "Run")
                && !value.Contains("Mode=OneWay", StringComparison.Ordinal) && last?.SetMethod is not { IsPublic: true })
            {
                mistakes.Add($"{context?.Name}: nie można zapisać {value}");
            }

            return type;
        }

        (Type? Type, PropertyInfo? Last) Resolve(string value, Type? context)
        {
            var path = BindingPath().Match(value).Groups[1].Value;
            if (value.Contains("AncestorType=Window", StringComparison.Ordinal))
            {
                Assert.StartsWith("DataContext.", path);
                (path, context) = (path["DataContext.".Length..], viewModel);
            }

            PropertyInfo? last = null;
            foreach (var part in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                last = context?.GetInterfaces().Prepend(context).Select(type => type.GetProperty(part)).FirstOrDefault(found => found is not null);
                context = last?.PropertyType;
            }

            return (context, last);
        }
    }

    private static Type? Item(Type? list) =>
        list?.GetInterfaces().Prepend(list)
            .FirstOrDefault(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];

    [GeneratedRegex(@"^\{Binding\s*(?:Path=)?([\w.]*)(?=[,}])")]
    private static partial Regex BindingPath();

    [GeneratedRegex(@"ElementName=(\w+)")]
    private static partial Regex ElementName();

    [GeneratedRegex(@"\{StaticResource (\w+)\}")]
    private static partial Regex Resource();

    [GeneratedRegex(@"^On[A-Z]\w+$")]
    private static partial Regex Handler();

    [GeneratedRegex(@"\{d:DesignInstance core:(\w+)\}")]
    private static partial Regex DesignType();

    [GeneratedRegex(@"\{x:Type core:(\w+)\}")]
    private static partial Regex TypeName();
}
