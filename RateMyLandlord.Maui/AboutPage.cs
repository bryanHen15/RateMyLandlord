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
        heroStack.Add(new Label { Text = "ℹ️  About Rate My Landlord", Style = RatingUi.Style("PageTitle"), TextColor = Colors.White });
        heroStack.Add(new Label
        {
            Text = "Honest reviews from renters, next to the city's own records.",
            FontSize = 15, TextColor = Colors.White, Opacity = 0.88
        });
        hero.Content = heroStack;

        var body = new VerticalStackLayout { Padding = new Thickness(24, 24, 24, 32), Spacing = 16, MaximumWidthRequest = 948 };
        body.Add(Section("⭐  How scores work",
            "Each review rates maintenance, communication, habitability and lease fairness from 1 to 5. " +
            "A building's score is the average, and reviews from verified tenants count double. " +
            "\"Would rent again\" shows the share of reviewers who said yes."));
        body.Add(Section("🏛️  Where the public records come from",
            "NYC Department of Housing Preservation and Development (violations, registrations, housing court cases, bedbug filings), " +
            "311 service requests, and marshal evictions from the Department of Investigation, all through NYC Open Data. " +
            "Records show what was reported or filed, not whether a landlord is at fault. They're available for New York City addresses only."));
        body.Add(Section("🤝  Review rules",
            "Review only places you've rented, describe your own experience, and leave out names, phone numbers and other personal details. " +
            "One review per building. Reviews that break the rules can be reported and removed.",
            ("Read the community guidelines", GuidelinesUrl)));
        body.Add(Section("🔒  Privacy",
            CloudSync.IsEnabled
                ? "Reviews are published without your name. The app uses an anonymous ID so you can edit or delete your own reviews, " +
                  "and never asks for your email or phone number. Addresses you search are sent to NYC's public data services."
                : "Reviews are saved only on this device and published without your name. " +
                  "Addresses you search are sent to NYC's public data services to look up records.",
            ("Read the privacy policy", PrivacyUrl)));
        body.Add(RatingUi.Muted($"Version {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})", 12));

        var page = new VerticalStackLayout { Spacing = 0 };
        page.Add(hero);
        page.Add(body);
        Content = new ScrollView { Content = page };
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
