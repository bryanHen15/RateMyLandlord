namespace RateMyLandlord.Maui;

/// <summary>
/// Reports, disputes and appeals, oldest first. Every decision needs a reason and is logged by the database.
/// Only people in the moderators table get anything back from the server.
/// </summary>
public class ModerationPage : ContentPage
{
    private readonly VerticalStackLayout _items = new() { Padding = 24, Spacing = 16, MaximumWidthRequest = 948 };

    public ModerationPage()
    {
        Title = "Moderation";
        Content = new ScrollView { Content = _items };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _items.Clear();
        List<ModerationItem> queue;
        List<RemovedReview> removed;
        try
        {
            queue = await CloudSync.ModerationQueueAsync();
            removed = await CloudSync.RemovedReviewsAsync();
        }
        catch (Exception)
        {
            _items.Add(RatingUi.Muted("Couldn't load the queue. Check your connection and that this ID is a moderator."));
            return;
        }

        _items.Add(new Label
        {
            Text = queue.Count == 0 ? "Nothing is waiting." : $"{RatingUi.Plural(queue.Count, "review")} waiting",
            Style = RatingUi.Style("SectionTitle")
        });
        foreach (var item in queue)
            _items.Add(Card(item));

        if (removed.Count == 0) return;
        _items.Add(new Label { Text = "Removed", Style = RatingUi.Style("SectionTitle") });
        foreach (var review in removed)
        {
            var stack = new VerticalStackLayout { Spacing = 8 };
            stack.Add(RatingUi.Muted(review.Building, 12));
            stack.Add(new Label
            {
                Text = review.DeletedByWriter ? "Its writer has since deleted it." : $"{review.Pros}\n{review.Cons}".Trim(),
                FontSize = 15
            });
            stack.Add(RatingUi.Muted($"Removed because: {review.Reason}", 13));
            var restore = Decision("↩  Restore", "Why does it go back up? Kept in the log.",
                note => CloudSync.ModerateAsync(review.ReviewId, "restore", note));
            restore.IsVisible = !review.DeletedByWriter;
            stack.Add(Row(restore, StopWriter(review.ReviewId)));
            _items.Add(RatingUi.Card(stack));
        }
    }

    private View Card(ModerationItem item)
    {
        var stack = new VerticalStackLayout { Spacing = 8 };
        void Add(string heading, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            stack.Add(RatingUi.Muted(heading, 12));
            stack.Add(new Label { Text = text, FontSize = 15 });
        }

        Add("BUILDING", item.Building);
        Add("GOOD", item.Pros);
        Add("WATCH OUT FOR", item.Cons);
        if (item.Status == "hidden") stack.Add(RatingUi.Muted("Hidden at the moment."));
        if (item.Reports > 0) Add(RatingUi.Plural((int)item.Reports, "report").ToUpperInvariant(), string.Join(", ", item.ReportReasons ?? []));
        Add("DISPUTE", item.DisputeReason);
        Add("APPEAL FROM THE PERSON WHO DISPUTED", item.FilerAppeal);
        Add("APPEAL FROM THE WRITER", item.AuthorAppeal);

        var audience = item.DisputeId is null ? "Kept in the log." : "The writer and whoever disputed it can read this.";
        var keep = Decision("✓  Keep", $"Why does it stay up? {audience}", note => item.DisputeId is { } id
            ? CloudSync.DecideDisputeAsync(id, remove: false, note)
            : CloudSync.ModerateAsync(item.ReviewId, "restore", note));
        var remove = Decision("✕  Remove", $"Which rule does it break? {audience}", note => item.DisputeId is { } id
            ? CloudSync.DecideDisputeAsync(id, remove: true, note)
            : CloudSync.ModerateAsync(item.ReviewId, "hide", note));
        var reply = new Button { Text = "🏢  Reply", Style = RatingUi.Style("Chip") };
        reply.Clicked += async (_, _) => await ModeratorActions.PostReplyAsync(this, item.ReviewId);
        stack.Add(Row(keep, remove, reply, StopWriter(item.ReviewId)));
        return RatingUi.Card(stack);
    }

    private Button StopWriter(string reviewId)
    {
        var button = new Button { Text = "⛔  Stop writer", Style = RatingUi.Style("Chip") };
        SemanticProperties.SetDescription(button, "Stop this writer posting");
        button.Clicked += async (_, _) => await ModeratorActions.BlockWriterAsync(this, reviewId);
        return button;
    }

    /// <summary>Buttons side by side, wrapping onto a second line on a phone.</summary>
    private static FlexLayout Row(params Button[] buttons)
    {
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, 8, 8);
            row.Add(button);
        }
        return row;
    }

    private Button Decision(string label, string question, Func<string, Task> decide)
    {
        var button = new Button { Text = label, Style = RatingUi.Style("Chip") };
        button.Clicked += async (_, _) =>
        {
            var note = await DisplayPromptAsync(label.Trim('✓', '✕', '↩', ' '), question,
                "Save", "Cancel", maxLength: 500);
            if (string.IsNullOrWhiteSpace(note)) return;
            button.IsEnabled = false;
            try
            {
                await decide(note.Trim());
                await LoadAsync();
            }
            catch (Exception)
            {
                button.IsEnabled = true;
                await DisplayAlertAsync("Not saved", "Check your connection and try again.", "OK");
            }
        };
        return button;
    }
}

/// <summary>Actions a moderator can take from the queue or from a building page.</summary>
public static class ModeratorActions
{
    public static async Task BlockWriterAsync(Page page, string reviewId)
    {
        var reason = await page.DisplayPromptAsync("Stop this writer posting",
            "For abuse or spam. Their other reviews stay until removed one by one. Why? Kept in the log.", "Stop", "Cancel", maxLength: 500);
        if (string.IsNullOrWhiteSpace(reason)) return;
        try
        {
            await CloudSync.BlockWriterAsync(reviewId, reason.Trim());
            await page.DisplayAlertAsync("Done", "That account can't post, report or dispute. To undo it, use the database dashboard.", "OK");
        }
        catch (Exception)
        {
            await page.DisplayAlertAsync("Not done", "Check your connection, and that the database has the latest setup.", "OK");
        }
    }

    public static async Task FixLandlordAsync(Page page, string reviewId)
    {
        var name = await page.DisplayPromptAsync("Fix company name", "The company or building name for this address. Never a person's name.",
            "Next", "Cancel", maxLength: 200);
        if (string.IsNullOrWhiteSpace(name)) return;
        var check = await page.DisplayPromptAsync("How do you know?", "Kept in the log.", "Save", "Cancel", maxLength: 500);
        if (string.IsNullOrWhiteSpace(check)) return;
        try
        {
            await CloudSync.SetLandlordAsync(reviewId, name.Trim(), check.Trim());
            await CloudSync.SyncAsync();
            await page.DisplayAlertAsync("Name changed", "Everyone sees the new name after their app next updates.", "OK");
        }
        catch (Exception)
        {
            await page.DisplayAlertAsync("Not changed", "Check your connection, and that the database has the latest setup.", "OK");
        }
    }

    public static async Task PostReplyAsync(Page page, string reviewId)
    {
        var body = await page.DisplayPromptAsync("Company reply", "The company's words, shown under the review.", "Next", "Cancel", maxLength: 2000);
        if (string.IsNullOrWhiteSpace(body)) return;
        var check = await page.DisplayPromptAsync("Who sent it?", "How did you check it came from the company? Kept in the log.", "Post", "Cancel", maxLength: 500);
        if (string.IsNullOrWhiteSpace(check)) return;
        try
        {
            await CloudSync.PostReplyAsync(reviewId, body.Trim(), check.Trim());
            await page.DisplayAlertAsync("Reply posted", "Readers see it under the review.", "OK");
        }
        catch (Exception)
        {
            await page.DisplayAlertAsync("Not posted", "A reply can't contain contact details, links or threats. Check your connection too.", "OK");
        }
    }
}
