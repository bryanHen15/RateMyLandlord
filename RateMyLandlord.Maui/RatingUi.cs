using System.Globalization;

namespace RateMyLandlord.Maui;

/// <summary>Shared look-and-feel helpers for showing ratings consistently across pages.</summary>
public static class RatingUi
{
    public static readonly Color Good = Color.FromArgb("#2E7D32");
    public static readonly Color Okay = Color.FromArgb("#C77700");
    public static readonly Color Poor = Color.FromArgb("#C62828");
    public static readonly Color None = Colors.Gray;

    public static Color ColorFor(double score) => score switch
    {
        <= 0 => None,
        >= 4 => Good,
        >= 3 => Okay,
        _ => Poor
    };

    public static string Format(double score) => score.ToString("0.0", CultureInfo.InvariantCulture);

    public static string Stars(double score)
    {
        var filled = (int)Math.Round(score, MidpointRounding.AwayFromZero);
        return new string('★', filled) + new string('☆', 5 - filled);
    }

    /// <summary>A small colored pill showing the score, e.g. "3.5".</summary>
    public static View Badge(double score, double fontSize = 18) => new Border
    {
        BackgroundColor = ColorFor(score),
        StrokeThickness = 0,
        Padding = new Thickness(12, 6),
        StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
        VerticalOptions = LayoutOptions.Center,
        Content = new Label
        {
            Text = score <= 0 ? "—" : Format(score),
            TextColor = Colors.White,
            FontSize = fontSize,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center
        }
    };

    /// <summary>"Maintenance  [=====    ]  3.5" row used in the detail page breakdown.</summary>
    public static View CategoryBar(string name, double score)
    {
        var grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(new GridLength(130)),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(new GridLength(40))
            ],
            ColumnSpacing = 10
        };
        grid.Add(new Label { Text = name, FontSize = 15, VerticalOptions = LayoutOptions.Center }, 0);
        grid.Add(new ProgressBar
        {
            Progress = score / 5.0,
            ProgressColor = ColorFor(score),
            VerticalOptions = LayoutOptions.Center
        }, 1);
        grid.Add(new Label
        {
            Text = Format(score),
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.End,
            VerticalOptions = LayoutOptions.Center
        }, 2);
        return grid;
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

    private static readonly string[] Descriptions = ["Tap to rate", "Terrible", "Poor", "Okay", "Good", "Excellent"];

    private readonly Label _caption = new() { FontSize = 15, VerticalOptions = LayoutOptions.Center };
    private readonly Label _description = new() { FontSize = 14, Opacity = 0.7, VerticalOptions = LayoutOptions.Center };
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

    public StarRatingView()
    {
        var starRow = new HorizontalStackLayout { Spacing = 4 };
        for (int i = 0; i < 5; i++)
        {
            var star = new Label { FontSize = 30, TextColor = Color.FromArgb("#F5A623"), Padding = new Thickness(2, 0) };
            var rating = i + 1;
            var tap = new TapGestureRecognizer();
            tap.Tapped += (_, _) => Value = Value == rating ? 0 : rating; // tap same star again to clear
            star.GestureRecognizers.Add(tap);
            SemanticProperties.SetDescription(star, $"{rating} star{(rating == 1 ? "" : "s")}");
            _stars[i] = star;
            starRow.Add(star);
        }

        var grid = new Grid
        {
            ColumnDefinitions =
            [
                new ColumnDefinition(new GridLength(140)),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star)
            ],
            ColumnSpacing = 12
        };
        grid.Add(_caption, 0);
        grid.Add(starRow, 1);
        grid.Add(_description, 2);
        Content = grid;
        UpdateStars();
    }

    private void UpdateStars()
    {
        for (int i = 0; i < 5; i++)
            _stars[i].Text = i < Value ? "★" : "☆";
        _description.Text = Descriptions[Value];
    }
}
