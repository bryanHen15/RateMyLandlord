namespace RateMyLandlord.Maui;

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        InitializeComponent();
        SortPicker.SelectedIndex = 0;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RenderProperties();
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e) => RenderProperties();

    private void OnSortChanged(object? sender, EventArgs e) => RenderProperties();

    private void OnClearSearchClicked(object? sender, EventArgs e) => SearchEntry.Text = string.Empty;

    private IEnumerable<LandlordProperty> ApplySort(IEnumerable<LandlordProperty> items) => SortPicker.SelectedIndex switch
    {
        // Unreviewed properties always sink to the bottom when sorting by rating.
        1 => items.OrderBy(p => p.Reviews.Count == 0).ThenBy(p => p.GetSummary().OverallAverage),
        2 => items.OrderByDescending(p => p.Reviews.Count),
        3 => items.OrderBy(p => p.PropertyAddress, StringComparer.OrdinalIgnoreCase),
        _ => items.OrderByDescending(p => p.GetSummary().OverallAverage).ThenByDescending(p => p.Reviews.Count)
    };

    private void RenderProperties()
    {
        if (ResultsContainer is null || SortPicker is null)
            return;

        ResultsContainer.Children.Clear();
        var matches = ApplySort(PropertyStore.Search(SearchEntry.Text)).ToList();

        ResultCountLabel.Text = matches.Count == 1 ? "1 property" : $"{matches.Count} properties";

        if (matches.Count == 0)
        {
            ResultsContainer.Children.Add(new Border
            {
                Padding = 18,
                StrokeThickness = 1,
                Stroke = Colors.Gray,
                Content = new Label
                {
                    Text = "No matching properties found. Switch to the 'Add / Review' tab to add this address.",
                    FontSize = 16
                }
            });
            return;
        }

        foreach (var prop in matches)
            ResultsContainer.Children.Add(BuildCard(prop));
    }

    private View BuildCard(LandlordProperty prop)
    {
        var summary = prop.GetSummary();
        var scoreText = summary.ReviewCount == 0
            ? "No reviews yet"
            : $"{RatingUi.Stars(summary.OverallAverage)}  {summary.ReviewCount} review{(summary.ReviewCount == 1 ? "" : "s")}";

        var infoStack = new VerticalStackLayout { Spacing = 6 };
        infoStack.Add(new Label { Text = prop.PropertyAddress, FontSize = 21, FontAttributes = FontAttributes.Bold });
        infoStack.Add(new Label { Text = $"Managed by: {prop.LandlordOrManager}", FontSize = 15 });
        infoStack.Add(new Label { Text = scoreText, FontSize = 16, TextColor = RatingUi.ColorFor(summary.OverallAverage) });

        var openButton = new Button
        {
            Text = "View Reviews >",
            VerticalOptions = LayoutOptions.Center,
            Padding = new Thickness(16, 10)
        };
        openButton.Clicked += async (_, _) => await Navigation.PushAsync(new PropertyDetailPage(prop));

        var cardGrid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto)
            ],
            ColumnSpacing = 16
        };
        cardGrid.Add(RatingUi.Badge(summary.OverallAverage, 22), 0);
        cardGrid.Add(infoStack, 1);
        cardGrid.Add(openButton, 2);

        var border = new Border
        {
            Padding = 18,
            StrokeThickness = 1.5,
            Stroke = Colors.Gray,
            Content = cardGrid
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await Navigation.PushAsync(new PropertyDetailPage(prop));
        border.GestureRecognizers.Add(tap);
        return border;
    }
}
