namespace RateMyLandlord.Maui;

/// <summary>How scores work, where the data comes from, the review rules and privacy. Needed for store review.</summary>
public class AboutPage : ContentPage
{
    // Public copies of the documents in /docs. Point these at your own site if you move them.
    private const string PrivacyUrl = "https://github.com/bryanHen15/RateMyLandlord/blob/main/docs/privacy-policy.md";
    private const string GuidelinesUrl = "https://github.com/bryanHen15/RateMyLandlord/blob/main/docs/community-guidelines.md";

    public AboutPage()
    {
        Title = "About";
        Shell.SetNavBarIsVisible(this, false);
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container); // keep the header out from under the status bar

        var hero = new Border { Style = RatingUi.Style("Hero") };
        var heroStack = new VerticalStackLayout { Spacing = 8, MaximumWidthRequest = 900 };
        heroStack.Add(new Label { Text = "ABOUT", Style = RatingUi.Style("HeroEyebrow") });
        heroStack.Add(new Label { Text = "Rate My Landlord", Style = RatingUi.Style("HeroTitle") });
        heroStack.Add(new Label
        {
            Text = "Honest reviews from renters, next to public records for New York City and New Jersey.",
            Style = RatingUi.Style("HeroSubtitle")
        });
        hero.Content = heroStack;

        var body = new VerticalStackLayout { Padding = new Thickness(24, 24, 24, 32), Spacing = 16, MaximumWidthRequest = 948 };
        body.Add(AppearanceSection());
        body.Add(Section("⭐  How scores work",
            "Each review rates maintenance, communication, habitability and lease fairness from 1 to 5. " +
            "A building gets a score once it has 3 reviews: their average. Any review already marked verified counts double. " +
            "\"Would rent again\" shows the share of reviewers who said yes."));
        body.Add(Section("🏛️  Where the public records come from",
            "New York City: the Department of Housing Preservation and Development (violations, registrations, housing court cases, bedbug filings), " +
            "311 service requests, and marshal evictions from the Department of Investigation, all through NYC Open Data. " +
            "Records show what was reported or filed, not whether a landlord is at fault.\n\n" +
            "New Jersey: addresses statewide, plus property type, year built and number of homes where the state has them, from the " +
            "NJ Office of Information Technology, Office of GIS. The state removes owner names from this data, and it doesn't include violations."));
        body.Add(Section("🤝  Review rules",
            "Review only places you've rented, describe your own experience, and leave out names, phone numbers and other personal details. " +
            "One review per building. Reviews that break the rules can be reported and removed.",
            ("Read the community guidelines", GuidelinesUrl)));
        body.Add(Section("🔒  Privacy",
            CloudSync.IsEnabled
                ? "Reviews are published without your name. The app uses an anonymous ID so you can edit or delete your own reviews, " +
                  "and never asks for your email or phone number. Addresses you look up are sent to New York City's and New Jersey's public data services."
                : "Reviews are saved only on this device and published without your name. " +
                  "Addresses you look up are sent to New York City's and New Jersey's public data services.",
            ("Read the privacy policy", PrivacyUrl)));
        body.Add(RatingUi.Muted($"Version {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})", 12));

        var page = new VerticalStackLayout { Spacing = 0 };
        page.Add(hero);
        page.Add(body);
        Content = new ScrollView { Content = page };
    }

    /// <summary>System / Light / Dark. Text size follows the device's own accessibility setting.</summary>
    private static View AppearanceSection()
    {
        var stack = new VerticalStackLayout { Spacing = 10 };
        stack.Add(new Label { Text = "🎨  Appearance", Style = RatingUi.Style("SectionTitle") });

        var current = App.SavedTheme;
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var (theme, text) in new[]
                 {
                     (AppTheme.Light, "☀️  Light"),
                     (AppTheme.Dark, "🌙  Dark"),
                     (AppTheme.Unspecified, "🖥️  Match system")
                 })
        {
            var selected = theme == current;
            var chip = new Button
            {
                Text = text,
                Style = RatingUi.Style(selected ? "ChipSelected" : "Chip"),
                Margin = new Thickness(0, 0, 8, 8)
            };
            SemanticProperties.SetDescription(chip, $"{RatingUi.StripEmoji(text)} theme{(selected ? ", selected" : "")}");
            chip.Clicked += async (_, _) =>
            {
                if (theme != App.SavedTheme)
                    await App.ApplyThemeAsync(theme, "//AboutPage");
            };
            row.Add(chip);
        }
        stack.Add(row);
        stack.Add(RatingUi.Muted(
            "Text size follows your device's accessibility settings. Colors are chosen to meet WCAG AA contrast in both themes.", 13));
        return RatingUi.Card(stack);
    }

    private static View Section(string title, string text, (string Label, string Url)? link = null)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(new Label { Text = title, Style = RatingUi.Style("SectionTitle") });
        stack.Add(new Label { Text = text, FontSize = 15 });
        if (link is { } l)
        {
            var button = new Button { Text = $"{l.Label}  ›", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            button.Clicked += async (_, _) =>
            {
                try { await Browser.Default.OpenAsync(l.Url, BrowserLaunchMode.SystemPreferred); }
                catch (Exception) { /* no browser available; nothing else to do */ }
            };
            stack.Add(button);
        }
        return RatingUi.Card(stack);
    }
}
