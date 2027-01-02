using System.Globalization;
using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

/// <summary>Shared look-and-feel helpers so ratings and cards look the same on every page.</summary>
public static class RatingUi
{
    public static Color Res(string key) =>
        Application.Current!.Resources.TryGetValue(key, out var value) && value is Color c ? c : Colors.Magenta;

    public static Style Style(string key) => (Style)Application.Current!.Resources[key];

    /// <summary>Phone widths below this get stacked layouts instead of side-by-side columns.</summary>
    public const double NarrowWidth = 600;

    /// <summary>
    /// In a two-column hero grid (text | side card), moves the side card under the text on narrow
    /// screens so the title keeps the full width, and back beside it on wide ones.
    /// </summary>
    public static void StackWhenNarrow(Grid grid, View side, double width)
    {
        if (width <= 0) return;
        bool narrow = width < NarrowWidth;
        Grid.SetRow(side, narrow ? 1 : 0);
        Grid.SetColumn(side, narrow ? 0 : 1);
        Grid.SetColumnSpan(side, narrow ? 2 : 1);
        side.HorizontalOptions = narrow ? LayoutOptions.Start : LayoutOptions.Fill;
        side.Margin = narrow ? new Thickness(0, 16, 0, 0) : new Thickness(0);
    }

    /// <summary>True when the app is currently drawn in dark mode (system setting or the Appearance choice).</summary>
    public static bool IsDark => Application.Current?.RequestedTheme == AppTheme.Dark;

    // Text colors: readable (>= 4.5:1) on cards, pages and tinted pills in the current theme.
    // Pages are rebuilt when the theme changes, so picking the color at render time is enough.
    public static Color Good => Res(IsDark ? "GoodTextDark" : "GoodTextLight");
    public static Color Okay => Res(IsDark ? "OkayTextDark" : "OkayTextLight");
    public static Color Poor => Res(IsDark ? "PoorTextDark" : "PoorTextLight");
    public static Color Star => Res("Accent");
    /// <summary>Brand indigo that stays readable in both themes (text, spinners, links).</summary>
    public static Color Brand => Res(IsDark ? "PrimaryDark" : "Primary");
    /// <summary>Secondary text color for the current theme.</summary>
    public static Color MutedText => Res(IsDark ? "MutedDark" : "MutedLight");

    /// <summary>Text color for a score (verdicts, numbers).</summary>
    public static Color ColorFor(double score) => score switch
    {
        <= 0 => Res(IsDark ? "MutedDark" : "MutedLight"),
        >= 4 => Good,
        >= 3 => Okay,
        _ => Poor
    };

    /// <summary>Solid fill for a score (badges, bars). White text on these is >= 4.8:1.</summary>
    public static Color FillFor(double score) => score switch
    {
        <= 0 => Res("RatingNone"),
        >= 4 => Res("RatingGood"),
        >= 3 => Res("RatingOkay"),
        _ => Res("RatingPoor")
    };

    /// <summary>"4.3 out of 5, great" for screen readers.</summary>
    public static string Spoken(double score, int reviews = -1) =>
        score <= 0
            ? "Not rated yet" + (reviews > 0 ? $", {Plural(reviews, "review")}" : "")
            : $"Rated {Format(score)} out of 5, {Verdict(score).ToLowerInvariant()}" +
              (reviews >= 0 ? $", {Plural(reviews, "review")}" : "");

    public static string Verdict(double score) => score switch
    {
        <= 0 => "Not rated",
        >= 4.5 => "Excellent",
        >= 4 => "Great",
        >= 3 => "Mixed",
        >= 2 => "Poor",
        _ => "Avoid"
    };

    public static string Format(double score) => score.ToString("0.0", CultureInfo.InvariantCulture);

    public static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    // ---------- small building blocks ----------

    public static T Themed<T>(this T view, BindableProperty property, string lightKey, string darkKey) where T : BindableObject
    {
        view.SetAppThemeColor(property, Res(lightKey), Res(darkKey));
        return view;
    }

    public static T ThemedBrush<T>(this T view, BindableProperty property, string lightKey, string darkKey) where T : BindableObject
    {
        view.SetAppTheme<Brush>(property, new SolidColorBrush(Res(lightKey)), new SolidColorBrush(Res(darkKey)));
        return view;
    }

    public static Label Muted(string text, double size = 14) => new() { Text = text, FontSize = size, Style = Style("Muted") };

    public static Border Card(View content, Thickness? padding = null)
    {
        var card = new Border { Style = Style("Card"), Content = content };
        if (padding is { } p) card.Padding = p;
        return card;
    }

    /// <summary>Row of five stars, filled in amber up to the (rounded) score.</summary>
    public static Label StarsLabel(double score, double size = 16)
    {
        var filled = (int)Math.Round(score, MidpointRounding.AwayFromZero);
        var text = new FormattedString();
        text.Spans.Add(new Span { Text = new string('★', filled), TextColor = Star });
        text.Spans.Add(new Span { Text = new string('★', 5 - filled) }
            .Themed(Span.TextColorProperty, "StarEmptyLight", "StarEmptyDark"));
        var label = new Label { FormattedText = text, FontSize = size, VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetDescription(label, $"{filled} out of 5 stars");
        return label;
    }

    /// <summary>Colored rounded square with the score in it, e.g. "3.5".</summary>
    public static View Badge(double score, double size = 52)
    {
        var badge = new Border
        {
            BackgroundColor = FillFor(score),
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = size * 0.28 },
            WidthRequest = size,
            HeightRequest = size,
            VerticalOptions = LayoutOptions.Center,
            Content = new Label
            {
                Text = score <= 0 ? "—" : Format(score),
                TextColor = Colors.White,
                FontFamily = "OpenSansSemibold",
                FontSize = size * 0.36,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center
            }
        };
        SemanticProperties.SetDescription(badge, Spoken(score));
        return badge;
    }

    /// <summary>Small rounded tag such as "Current tenant".</summary>
    public static View Pill(string text, Color textColor, string bgLightKey, string bgDarkKey) =>
        new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 3),
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Center,
            Content = new Label { Text = text, FontSize = 12, FontFamily = "OpenSansSemibold", TextColor = textColor }
        }.Themed(VisualElement.BackgroundColorProperty, bgLightKey, bgDarkKey);

    /// <summary>"Maintenance  [■■■■■■□□□]  3.5" breakdown row with a rounded bar.</summary>
    public static View CategoryBar(string name, double score)
    {
        var fraction = Math.Clamp(score / 5.0, 0, 1);
        var track = new Grid
        {
            HeightRequest = 10,
            VerticalOptions = LayoutOptions.Center,
            ColumnDefinitions =
            [
                new ColumnDefinition(new GridLength(Math.Max(fraction, 0.001), GridUnitType.Star)),
                new ColumnDefinition(new GridLength(Math.Max(1 - fraction, 0.001), GridUnitType.Star))
            ]
        };
        var background = new Border { StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 5 } }
            .Themed(VisualElement.BackgroundColorProperty, "InputLight", "InputDark");
        Grid.SetColumnSpan(background, 2);
        track.Add(background);
        track.Add(new Border
        {
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 5 },
            BackgroundColor = FillFor(score)
        }, 0);

        var grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(new GridLength(170)),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(44))
            ],
            ColumnSpacing = 14
        };
        grid.Add(new Label { Text = name, FontSize = 14, VerticalOptions = LayoutOptions.Center }, 0);
        grid.Add(track, 1);
        grid.Add(new Label
        {
            Text = Format(score),
            FontSize = 14,
            FontFamily = "OpenSansSemibold",
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center
        }, 2);
        // Read as one sentence ("Maintenance: 3.5 out of 5") instead of three fragments.
        SemanticProperties.SetDescription(grid, $"{StripEmoji(name)}: {Format(score)} out of 5");
        return grid;
    }

    /// <summary>
    /// Equal-width tiles that reflow to fit: as many columns as fit at <paramref name="minTileWidth"/>
    /// (4 across on desktop, 2 on phones), without the negative margins that clip FlexLayout tiles.
    /// </summary>
    public static Grid TileGrid(IReadOnlyList<View> tiles, double minTileWidth = 150)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        foreach (var tile in tiles)
            grid.Add(tile);

        void Arrange(int columns)
        {
            columns = Math.Clamp(columns, 1, Math.Max(1, tiles.Count));
            if (tiles.Count == 4 && columns == 3) columns = 2;   // two and two rather than three and one
            if (columns == grid.ColumnDefinitions.Count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int c = 0; c < columns; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            for (int r = 0; r < (tiles.Count + columns - 1) / columns; r++)
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int i = 0; i < tiles.Count; i++)
            {
                Grid.SetColumn(tiles[i], i % columns);
                Grid.SetRow(tiles[i], i / columns);
            }
        }

        Arrange(tiles.Count);
        grid.SizeChanged += (_, _) =>
        {
            if (grid.Width > 0)
                Arrange((int)((grid.Width + grid.ColumnSpacing) / (minTileWidth + grid.ColumnSpacing)));
        };
        return grid;
    }

    /// <summary>A chip that is on looks different; screen readers have to be told as well.</summary>
    public static Button SetChip(this Button chip, bool selected)
    {
        chip.Style = Style(selected ? "ChipSelected" : "Chip");
        SemanticProperties.SetDescription(chip, StripEmoji(chip.Text ?? "") + (selected ? ", selected" : ""));
        return chip;
    }

    /// <summary>Drops leading emoji/icons from a caption so screen readers don't announce them.</summary>
    public static string StripEmoji(string text) =>
        new string(text.SkipWhile(c => !char.IsLetterOrDigit(c)).ToArray()).Trim();

    /// <summary>Friendly empty-state block with an emoji, title, message and optional action.</summary>
    public static View EmptyState(string emoji, string title, string message, string? actionText = null, Func<Task>? action = null)
    {
        var stack = new VerticalStackLayout { Spacing = 10, Padding = new Thickness(10, 24) };
        stack.Add(new Label { Text = emoji, FontSize = 44, HorizontalOptions = LayoutOptions.Center });
        stack.Add(new Label { Text = title, FontSize = 18, FontFamily = "OpenSansSemibold", HorizontalOptions = LayoutOptions.Center });
        stack.Add(new Label { Text = message, Style = Style("Muted"), HorizontalTextAlignment = TextAlignment.Center, HorizontalOptions = LayoutOptions.Center });
        if (actionText is not null && action is not null)
        {
            var button = new Button { Text = actionText, Style = Style("PrimaryButton"), HorizontalOptions = LayoutOptions.Center, Margin = new Thickness(0, 8, 0, 0) };
            button.Clicked += async (_, _) => await action();
            stack.Add(button);
        }
        return Card(stack);
    }
}

/// <summary>Tap-to-rate 1–5 star control. Value is 0 until the user picks a rating.</summary>
public class StarRatingView : ContentView
{
    public static readonly BindableProperty ValueProperty = BindableProperty.Create(
        nameof(Value), typeof(int), typeof(StarRatingView), 0,
        coerceValue: (_, v) => Math.Clamp((int)v, 0, 5),
        propertyChanged: (b, _, _) => ((StarRatingView)b).UpdateStars());

    public static readonly BindableProperty CaptionProperty = BindableProperty.Create(
        nameof(Caption), typeof(string), typeof(StarRatingView), "",
        propertyChanged: (b, _, n) =>
        {
            var view = (StarRatingView)b;
            view._caption.Text = (string)n;
            view.UpdateStars(); // star descriptions include the caption
        });

    public static readonly BindableProperty HintProperty = BindableProperty.Create(
        nameof(Hint), typeof(string), typeof(StarRatingView), "",
        propertyChanged: (b, _, n) =>
        {
            var view = (StarRatingView)b;
            view._hint.Text = (string)n;
            view._hint.IsVisible = !string.IsNullOrEmpty((string)n);
        });

    private static readonly string[] Descriptions = ["Tap to rate", "Terrible", "Poor", "Okay", "Good", "Excellent"];

    private readonly Label _caption = new() { FontSize = 15, FontFamily = "OpenSansSemibold" };
    private readonly Label _hint = new() { FontSize = 12, IsVisible = false };
    private readonly Label _description = new() { FontSize = 13, VerticalOptions = LayoutOptions.Center, MinimumWidthRequest = 80 };
    private readonly Button[] _stars = new Button[5];

    public int Value
    {
        get => (int)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Caption
    {
        get => (string)GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public StarRatingView()
    {
        _hint.Style = RatingUi.Style("Muted");
        _hint.FontSize = 12;

        var starRow = new HorizontalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        for (int i = 0; i < 5; i++)
        {
            // Real buttons (not tappable text) so Tab reaches each star and Enter/Space picks it,
            // and screen readers announce them as buttons.
            var star = new Button
            {
                Text = "★",
                FontSize = 30,
                Padding = new Thickness(4, 0),
                BackgroundColor = Colors.Transparent,
                BorderWidth = 0,
                CornerRadius = 8,
                MinimumWidthRequest = 44,
                MinimumHeightRequest = 44
            };
            var rating = i + 1;
            star.Clicked += (_, _) =>
            {
                Value = Value == rating ? 0 : rating; // pick the same star again to clear
                SemanticScreenReader.Announce($"{RatingUi.StripEmoji(Caption)}: {(Value == 0 ? "rating cleared" : $"{Value} of 5, {Descriptions[Value]}")}");
            };
            _stars[i] = star;
            starRow.Add(star);
        }

        var captionStack = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center };
        captionStack.Add(_caption);
        captionStack.Add(_hint);

        _captionStack = captionStack;
        _starRow = starRow;
        _grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(90))
            ],
            RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)],
            ColumnSpacing = 12,
            Padding = new Thickness(0, 4)
        };
        _grid.Add(captionStack, 0);
        _grid.Add(starRow, 1);
        _grid.Add(_description, 2);
        Content = _grid;
        UpdateStars();
    }

    private readonly Grid _grid;
    private readonly View _captionStack;
    private readonly View _starRow;
    private bool? _stacked;

    // Below this width the caption gets squeezed to a few letters per line, so the
    // caption and hint go on their own row with the stars and description underneath.
    private const double StackBelow = 480;

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width > 0)
            ApplyLayout(width < StackBelow);
    }

    private void ApplyLayout(bool stacked)
    {
        if (_stacked == stacked) return;
        _stacked = stacked;

        if (stacked)
        {
            _grid.ColumnDefinitions[0].Width = GridLength.Auto;
            _grid.ColumnDefinitions[1].Width = GridLength.Star;
            Grid.SetColumnSpan(_captionStack, 3);
            Grid.SetRow(_starRow, 1);
            Grid.SetColumn(_starRow, 0);
            Grid.SetRow(_description, 1);
            Grid.SetColumn(_description, 1);
            Grid.SetColumnSpan(_description, 2);
            _grid.RowSpacing = 2;
        }
        else
        {
            _grid.ColumnDefinitions[0].Width = GridLength.Star;
            _grid.ColumnDefinitions[1].Width = GridLength.Auto;
            Grid.SetColumnSpan(_captionStack, 1);
            Grid.SetRow(_starRow, 0);
            Grid.SetColumn(_starRow, 1);
            Grid.SetRow(_description, 0);
            Grid.SetColumn(_description, 2);
            Grid.SetColumnSpan(_description, 1);
            _grid.RowSpacing = 0;
        }
    }

    private void UpdateStars()
    {
        var caption = RatingUi.StripEmoji(Caption);
        for (int i = 0; i < 5; i++)
        {
            if (i < Value)
                _stars[i].TextColor = RatingUi.Star;
            else
                _stars[i].Themed(Button.TextColorProperty, "StarEmptyLight", "StarEmptyDark");

            var n = i + 1;
            SemanticProperties.SetDescription(_stars[i],
                $"{caption}: {n} of 5 star{(n == 1 ? "" : "s")}{(n == Value ? ", selected" : "")}");
        }

        _description.Text = Descriptions[Value];
        if (Value == 0)
            _description.Themed(Label.TextColorProperty, "MutedLight", "MutedDark");
        else
            _description.TextColor = RatingUi.ColorFor(Value);
    }
}
