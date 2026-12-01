using System.Globalization;
using Microsoft.Maui.Controls.Shapes;

namespace RateMyLandlord.Maui;

/// <summary>Shared look-and-feel helpers so ratings and cards look the same on every page.</summary>
public static class RatingUi
{
    public static Color Res(string key) =>
        Application.Current!.Resources.TryGetValue(key, out var value) && value is Color c ? c : Colors.Magenta;

    public static Style Style(string key) => (Style)Application.Current!.Resources[key];

    public static Color Good => Res("RatingGood");
    public static Color Okay => Res("RatingOkay");
    public static Color Poor => Res("RatingPoor");
    public static Color Star => Res("Accent");

    public static Color ColorFor(double score) => score switch
    {
        <= 0 => Colors.Gray,
        >= 4 => Good,
        >= 3 => Okay,
        _ => Poor
    };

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

    public static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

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
            .Themed(Span.TextColorProperty, "BorderLight", "BorderDark"));
        return new Label { FormattedText = text, FontSize = size, VerticalOptions = LayoutOptions.Center };
    }

    /// <summary>Colored rounded square with the score in it, e.g. "3.5".</summary>
    public static View Badge(double score, double size = 52)
    {
        return new Border
        {
            BackgroundColor = ColorFor(score),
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
            BackgroundColor = ColorFor(score)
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
        return grid;
    }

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
        propertyChanged: (b, _, n) => ((StarRatingView)b)._caption.Text = (string)n);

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
    private readonly Label[] _stars = new Label[5];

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
            var star = new Label { Text = "★", FontSize = 30, Padding = new Thickness(2, 0) };
            var rating = i + 1;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => Value = Value == rating ? 0 : rating; // tap the same star again to clear
            star.GestureRecognizers.Add(tap);
            SemanticProperties.SetDescription(star, $"{rating} star{(rating == 1 ? "" : "s")}");
            _stars[i] = star;
            starRow.Add(star);
        }

        var captionStack = new VerticalStackLayout { Spacing = 0, VerticalOptions = LayoutOptions.Center };
        captionStack.Add(_caption);
        captionStack.Add(_hint);

        var grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(new GridLength(90))
            ],
            ColumnSpacing = 12,
            Padding = new Thickness(0, 4)
        };
        grid.Add(captionStack, 0);
        grid.Add(starRow, 1);
        grid.Add(_description, 2);
        Content = grid;
        UpdateStars();
    }

    private void UpdateStars()
    {
        for (int i = 0; i < 5; i++)
        {
            if (i < Value)
                _stars[i].TextColor = RatingUi.Star;
            else
                _stars[i].Themed(Label.TextColorProperty, "BorderLight", "BorderDark");
        }

        _description.Text = Descriptions[Value];
        if (Value == 0)
            _description.Themed(Label.TextColorProperty, "MutedLight", "MutedDark");
        else
            _description.TextColor = RatingUi.ColorFor(Value);
    }
}
