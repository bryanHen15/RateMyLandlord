namespace RateMyLandlord.Maui;

/// <summary>How scores work, where the data comes from, the review rules and privacy. Needed for store review.</summary>
public class AboutPage : ContentPage
{
    // Public copies of the documents in /docs. Point these at your own site if you move them.
    private const string PrivacyUrl = "https://github.com/bryanHen15/RateMyLandlord/blob/main/docs/privacy-policy.md";
    private const string GuidelinesUrl = "https://github.com/bryanHen15/RateMyLandlord/blob/main/docs/community-guidelines.md";

    private const string SupportEmail = "buildingrater.support@gmail.com";

    private readonly VerticalStackLayout _disputes = [];
    private readonly VerticalStackLayout _moderator = [];

    public AboutPage()
    {
        Title = "About";
        Shell.SetNavBarIsVisible(this, false);
        SafeAreaEdges = new SafeAreaEdges(SafeAreaRegions.Container); // keep the header out from under the status bar

        var hero = new Border { Style = RatingUi.Style("Hero") };
        var heroStack = new VerticalStackLayout { Spacing = 8, MaximumWidthRequest = 900 };
        heroStack.Add(new Label { Text = "ABOUT", Style = RatingUi.Style("HeroEyebrow") });
        heroStack.Add(new Label { Text = "Building Rater", Style = RatingUi.Style("HeroTitle") });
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
            "New York City: the Department of Housing Preservation and Development (violations, vacate orders, registrations, " +
            "housing court cases, bedbug filings), the Department of Buildings (violations), the Health Department (rat " +
            "inspections), 311 service requests, and marshal evictions from the Department of Investigation, all through " +
            "NYC Open Data. " +
            "Records show what was reported or filed, not whether a landlord is at fault.\n\n" +
            "New Jersey: addresses statewide, plus property type, year built and number of homes where the state has them, from the " +
            "NJ Office of Information Technology, Office of GIS. The state removes owner names from this data, and it doesn't include violations. A New Jersey building's page links to the state's inspection search."));
        body.Add(Section("🤝  Review rules", ReviewRules.Summary, ("Read the community guidelines", GuidelinesUrl)));
        if (CloudSync.IsEnabled)
        {
            body.Add(_disputes);
        }
        body.Add(Section("🔒  Privacy",
            CloudSync.IsEnabled
                ? "Reviews are published without your name. The app uses an anonymous ID so you can edit or delete your own reviews, " +
                  "and never asks for your email or phone number. Addresses you look up are sent to New York City's and New Jersey's public data services."
                : "Reviews are saved only on this device and published without your name. " +
                  "Addresses you look up are sent to New York City's and New Jersey's public data services.",
            ("Read the privacy policy", PrivacyUrl)));
        body.Add(DeleteSection());
        body.Add(ContactSection());
        if (CloudSync.IsEnabled)
            body.Add(_moderator);
        body.Add(RatingUi.Muted($"Version {AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})", 12));

        var page = new VerticalStackLayout { Spacing = 0 };
        page.Add(hero);
        page.Add(body);
        Content = new ScrollView { Content = page };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await ShowDisputesAsync();
        await ShowModeratorAsync();
    }

    /// <summary>A way into the queue for moderators, and the ID needed to make someone one.</summary>
    private async Task ShowModeratorAsync()
    {
        if (!CloudSync.IsEnabled) return;
        var moderator = false;
        try { moderator = await CloudSync.RefreshModeratorAsync(); }
        catch (Exception) { /* offline: leave the button out */ }
        string? id = null;
        try { id = await CloudSync.MyIdAsync(); }
        catch (Exception) { /* no secure storage: leave the ID out */ }

        _moderator.Clear();
        if (moderator)
        {
            var open = new Button { Text = "🛡  Moderation", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            open.Clicked += async (_, _) => await Navigation.PushAsync(new ModerationPage());
            _moderator.Add(open);
        }
        if (id is not null)
        {
            var stack = new VerticalStackLayout { Spacing = 8 };
            stack.Add(RatingUi.Muted("Your anonymous ID is only needed to make this device a moderator. Don't share it otherwise: it is tied to your reviews.", 13));
            var copy = new Button { Text = "Copy my anonymous ID", Style = RatingUi.Style("Chip"), HorizontalOptions = LayoutOptions.Start };
            copy.Clicked += async (_, _) =>
            {
                await Clipboard.Default.SetTextAsync(id);
                copy.Text = "Copied";
            };
            stack.Add(copy);
            _moderator.Add(RatingUi.Card(stack));
        }
    }

    /// <summary>Disputes this person filed, with the decision and the one appeal.</summary>
    private async Task ShowDisputesAsync()
    {
        if (!CloudSync.IsEnabled) return;
        List<Dispute> disputes;
        try { disputes = await CloudSync.MyDisputesAsync(); }
        catch (Exception) { return; } // offline: show nothing rather than an old answer

        _disputes.Clear();
        if (disputes.Count == 0) return;
        var stack = new VerticalStackLayout { Spacing = 10 };
        stack.Add(new Label { Text = "⚖️  Your disputes", Style = RatingUi.Style("SectionTitle") });
        foreach (var dispute in disputes)
        {
            stack.Add(new Label { Text = dispute.Summary, FontSize = 15 });
            if (!string.IsNullOrWhiteSpace(dispute.Note))
                stack.Add(RatingUi.Muted($"Moderator: {dispute.Note}", 13));
            if (!dispute.CanAppeal) continue;
            var appeal = new Button { Text = "Appeal", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
            appeal.Clicked += async (_, _) =>
            {
                var text = await DisplayPromptAsync("Appeal the decision", "Why should the review be removed? You can appeal once.",
                    "Send", "Cancel", maxLength: 2000);
                if (string.IsNullOrWhiteSpace(text)) return;
                try
                {
                    await CloudSync.AppealAsync(dispute.Id, text);
                    await ShowDisputesAsync();
                }
                catch (Exception)
                {
                    await DisplayAlertAsync("Couldn't send your appeal", "Write at least a sentence, check your connection and try again.", "OK");
                }
            };
            stack.Add(appeal);
        }
        _disputes.Add(RatingUi.Card(stack));
    }

    private static View ContactSection()
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(new Label { Text = "✉️  Contact us", Style = RatingUi.Style("SectionTitle") });
        stack.Add(new Label
        {
            Text = "Questions, a problem with a review, or you manage a building and want to reply to one: " + SupportEmail,
            FontSize = 15
        });
        var copy = new Button { Text = "Copy the address", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
        copy.Clicked += async (_, _) =>
        {
            await Clipboard.Default.SetTextAsync(SupportEmail);
            copy.Text = "Copied";
        };
        stack.Add(copy);
        return RatingUi.Card(stack);
    }

    private View DeleteSection()
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        stack.Add(new Label { Text = "🗑  Delete my data", Style = RatingUi.Style("SectionTitle") });
        stack.Add(new Label
        {
            Text = CloudSync.IsEnabled
                ? "Deletes your reviews for everyone, your anonymous account, and what the app keeps about you on this device."
                : "Deletes your reviews, saved buildings and history from this device.",
            FontSize = 15
        });
        var delete = new Button { Text = "Delete my data", Style = RatingUi.Style("SecondaryButton"), HorizontalOptions = LayoutOptions.Start };
        delete.Clicked += async (_, _) =>
        {
            if (!await DisplayAlertAsync("Delete your data?", "Your reviews and saved buildings will be gone. This can't be undone.", "Delete", "Cancel"))
                return;
            delete.IsEnabled = false;
            try
            {
                var complete = await CloudSync.DeleteAccountAsync(() =>
                {
                    PropertyStore.DeleteMyData();
                    UserLists.ClearAll();
                });
                await DisplayAlertAsync("Deleted", complete
                    ? "Your data has been deleted."
                    : "Your data has been deleted, except that reviews you posted before an old sign-in expired may still be public. Use Report on them to ask for removal.", "OK");
                await ShowDisputesAsync();
            }
            catch (Exception)
            {
                await DisplayAlertAsync("Nothing was deleted", "The server couldn't confirm it. Check your internet connection and try again.", "OK");
            }
            finally
            {
                delete.IsEnabled = true;
            }
        };
        stack.Add(delete);
        return RatingUi.Card(stack);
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
                Margin = new Thickness(0, 0, 8, 8)
            }.SetChip(selected);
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
