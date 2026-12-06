using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls.Primitives;

namespace SpotiFetch;

public sealed class VideoResultPickerWindow : Window
{
    private static readonly Brush BackgroundColor = new SolidColorBrush(Color.FromRgb(11, 17, 24));
    private static readonly Brush SurfaceColor = new SolidColorBrush(Color.FromRgb(19, 29, 40));
    private static readonly Brush BorderColor = new SolidColorBrush(Color.FromRgb(38, 56, 72));
    private static readonly Brush AccentColor = new SolidColorBrush(Color.FromRgb(31, 205, 130));
    private readonly DataGrid _resultsGrid;

    public DownloadTrack? SelectedTrack => (_resultsGrid.SelectedItem as VideoSearchCandidate)?.Track;

    public VideoResultPickerWindow(string query, IReadOnlyList<VideoSearchCandidate> candidates)
    {
        Title = "Escolha uma versão · SpotiFetch";
        Width = 820;
        Height = 540;
        MinWidth = 680;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = BackgroundColor;
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        ResizeMode = ResizeMode.CanResize;

        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock
        {
            Text = "Qual versão você quer baixar?", FontSize = 21, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        };
        root.Children.Add(title);

        var subtitle = new TextBlock
        {
            Text = $"Resultados para “{query}”. Confira título, canal e duração antes de selecionar.",
            Foreground = new SolidColorBrush(Color.FromRgb(155, 179, 199)),
            Margin = new Thickness(0, 7, 0, 16), TextWrapping = TextWrapping.Wrap
        };
        Grid.SetRow(subtitle, 1);
        root.Children.Add(subtitle);

        _resultsGrid = new DataGrid
        {
            ItemsSource = candidates,
            AutoGenerateColumns = false,
            IsReadOnly = true,
            SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            CanUserReorderColumns = false,
            CanUserResizeRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            RowHeaderWidth = 0,
            Background = SurfaceColor,
            Foreground = Brushes.White,
            BorderBrush = BorderColor,
            HorizontalGridLinesBrush = BorderColor,
            VerticalGridLinesBrush = Brushes.Transparent,
            RowHeight = 46,
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 16)
        };
        _resultsGrid.Columns.Add(new DataGridTextColumn { Header = "TÍTULO", Binding = new Binding("Track.Title"), Width = new DataGridLength(3, DataGridLengthUnitType.Star) });
        _resultsGrid.Columns.Add(new DataGridTextColumn { Header = "CANAL / ARTISTA", Binding = new Binding("Track.Artist"), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        _resultsGrid.Columns.Add(new DataGridTextColumn { Header = "DURAÇÃO", Binding = new Binding("Track.DurationDisplay"), Width = 90 });
        _resultsGrid.Columns.Add(new DataGridTextColumn { Header = "VERSÃO", Binding = new Binding("VersionDisplay"), Width = 145 });
        _resultsGrid.Columns.Add(new DataGridTextColumn { Header = "CORRESPONDÊNCIA", Binding = new Binding("MatchDisplay"), Width = 135 });
        _resultsGrid.RowStyle = new Style(typeof(DataGridRow));
        _resultsGrid.RowStyle.Setters.Add(new Setter(BackgroundProperty, SurfaceColor));
        _resultsGrid.RowStyle.Setters.Add(new Setter(ForegroundProperty, Brushes.White));
        _resultsGrid.RowStyle.Setters.Add(new Setter(BorderBrushProperty, BorderColor));
        _resultsGrid.RowStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        var selectedRow = new Trigger { Property = DataGridRow.IsSelectedProperty, Value = true };
        selectedRow.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(21, 65, 53))));
        _resultsGrid.RowStyle.Triggers.Add(selectedRow);
        var headerStyle = new Style(typeof(DataGridColumnHeader));
        headerStyle.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromRgb(25, 38, 51))));
        headerStyle.Setters.Add(new Setter(ForegroundProperty, new SolidColorBrush(Color.FromRgb(155, 179, 199))));
        headerStyle.Setters.Add(new Setter(BorderBrushProperty, BorderColor));
        headerStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(9, 10, 9, 10)));
        headerStyle.Setters.Add(new Setter(FontWeightProperty, FontWeights.SemiBold));
        _resultsGrid.ColumnHeaderStyle = headerStyle;
        var cellStyle = new Style(typeof(DataGridCell));
        cellStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(9, 5, 9, 5)));
        cellStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
        cellStyle.Setters.Add(new Setter(ForegroundProperty, Brushes.White));
        _resultsGrid.CellStyle = cellStyle;
        _resultsGrid.SelectedIndex = candidates.Count > 0 ? 0 : -1;
        Grid.SetRow(_resultsGrid, 2);
        root.Children.Add(_resultsGrid);

        var footer = new DockPanel { LastChildFill = false };
        var note = new TextBlock
        {
            Text = "A lista respeita a opção de filtrar versões ao vivo nas Configurações.",
            Foreground = new SolidColorBrush(Color.FromRgb(155, 179, 199)),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(note, Dock.Left);
        footer.Children.Add(note);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = MakeButton("Cancelar", false);
        cancel.Click += (_, _) => DialogResult = false;
        var accept = MakeButton("Baixar versão selecionada", true);
        accept.Margin = new Thickness(10, 0, 0, 0);
        accept.Click += (_, _) => AcceptSelection();
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);

        Content = root;
        _resultsGrid.MouseDoubleClick += (_, _) => AcceptSelection();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { AcceptSelection(); e.Handled = true; }
            else if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
        };
    }

    private Button MakeButton(string text, bool primary)
    {
        var button = new Button
        {
            Content = text,
            Padding = new Thickness(15, 9, 15, 9),
            MinWidth = primary ? 190 : 90,
            Background = primary ? AccentColor : SurfaceColor,
            Foreground = primary ? new SolidColorBrush(Color.FromRgb(6, 22, 23)) : Brushes.White,
            BorderBrush = primary ? AccentColor : BorderColor,
            BorderThickness = new Thickness(1),
            FontWeight = FontWeights.SemiBold,
            Cursor = Cursors.Hand
        };
        return button;
    }

    private void AcceptSelection()
    {
        if (SelectedTrack is null) return;
        DialogResult = true;
    }
}
