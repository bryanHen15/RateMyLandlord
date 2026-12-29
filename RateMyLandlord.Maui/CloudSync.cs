using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RateMyLandlord.Maui;

/// <summary>A building as stored in the shared database.</summary>
public record CloudProperty(
    [property: JsonPropertyName("address_key")] string AddressKey,
    [property: JsonPropertyName("address")] string Address,
    [property: JsonPropertyName("landlord")] string Landlord);

/// <summary>
/// A review as the shared database shows it (snake_case columns, see supabase/schema.sql). The server never
/// sends an author id: one id across several buildings would let anyone link a renter's reviews together.
/// It only says whether a review is yours.
/// </summary>
public record CloudReview(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("property_key")] string PropertyKey,
    [property: JsonPropertyName("maintenance")] int Maintenance,
    [property: JsonPropertyName("communication")] int Communication,
    [property: JsonPropertyName("habitability")] int Habitability,
    [property: JsonPropertyName("lease_fairness")] int LeaseFairness,
    [property: JsonPropertyName("pros")] string Pros,
    [property: JsonPropertyName("cons")] string Cons,
    [property: JsonPropertyName("tenancy_status")] string TenancyStatus,
    [property: JsonPropertyName("tags")] string[]? Tags,
    [property: JsonPropertyName("would_rent_again")] bool? WouldRentAgain,
    [property: JsonPropertyName("verification")] string? Verification,
    [property: JsonPropertyName("proof_type")] string? ProofType,
    [property: JsonPropertyName("created_month")] DateTime? CreatedMonth,
    [property: JsonPropertyName("is_mine")] bool? IsMine,
    [property: JsonPropertyName("is_waiting")] bool? IsWaiting = null,
    [property: JsonPropertyName("is_hidden")] bool? IsHidden = null,
    [property: JsonPropertyName("reply")] string? Reply = null)
{
    public static CloudReview From(string propertyKey, TenantReview r) => new(
        r.Id ?? throw new InvalidOperationException("Review has no id."),
        propertyKey,
        r.Maintenance, r.Communication, r.Habitability, r.LeaseFairness,
        r.Pros, r.Cons, r.TenancyStatus, r.Tags?.ToArray(), r.WouldRentAgain,
        null, r.ProofType, null, null); // author, verification and dates are set by the server

    public TenantReview ToReview() => new(
        Maintenance, Communication, Habitability, LeaseFairness, Pros, Cons, TenancyStatus,
        CreatedMonth,
        Enum.TryParse<VerificationStatus>(Verification, out var v) ? v : VerificationStatus.None,
        ProofType, Tags?.Where(t => t is not null).ToArray(), WouldRentAgain, Id,
        IsMine: IsMine == true,
        Synced: true,
        IsWaiting: IsWaiting == true,
        IsHidden: IsHidden == true,
        Reply: Reply);
}

/// <summary>The server said no and said why, in words the person can read.</summary>
public sealed class ServerRefusal(string message) : Exception(message);

/// <summary>A dispute this person filed, or (from notices) a decision about one of their own reviews.</summary>
public record Dispute(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("review_id")] string ReviewId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("decision_note")] string? Note,
    [property: JsonPropertyName("filer_appealed")] bool FilerAppealed)
{
    /// <summary>The person who filed can appeal once, while the review is still up.</summary>
    public bool CanAppeal => Status is "kept" or "appeal_kept" && !FilerAppealed;

    public string Summary => Status switch
    {
        "received" => "Received. A moderator will look at it.",
        "removed" => "The review was removed.",
        "kept" => "The review was kept.",
        "appealed" => "An appeal is waiting for a moderator.",
        "appeal_removed" => "After an appeal, the review was removed.",
        "appeal_kept" => "After an appeal, the review was kept.",
        _ => Status
    };
}

public record ReviewNotice(
    [property: JsonPropertyName("dispute_id")] long DisputeId,
    [property: JsonPropertyName("review_id")] string ReviewId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("note")] string? Note,
    [property: JsonPropertyName("can_appeal")] bool CanAppeal);

/// <summary>A review waiting for a moderator. It never says who wrote it, reported it or disputed it.</summary>
public record ModerationItem(
    [property: JsonPropertyName("review_id")] string ReviewId,
    [property: JsonPropertyName("property_key")] string Building,
    [property: JsonPropertyName("pros")] string Pros,
    [property: JsonPropertyName("cons")] string Cons,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("reports")] long Reports,
    [property: JsonPropertyName("report_reasons")] string[]? ReportReasons,
    [property: JsonPropertyName("open_dispute")] long? DisputeId,
    [property: JsonPropertyName("dispute_reason")] string? DisputeReason,
    [property: JsonPropertyName("filer_appeal")] string? FilerAppeal,
    [property: JsonPropertyName("author_appeal")] string? AuthorAppeal);

public record RemovedReview(
    [property: JsonPropertyName("review_id")] string ReviewId,
    [property: JsonPropertyName("property_key")] string Building,
    [property: JsonPropertyName("pros")] string Pros,
    [property: JsonPropertyName("cons")] string Cons,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("deleted")] bool DeletedByWriter = false);

/// <summary>
/// Shares reviews between users through Supabase (PostgREST + anonymous auth). Every install signs in
/// anonymously once; row-level security lets people edit and delete only their own reviews.
/// All calls are best-effort: when sharing is off or the network fails, the app keeps working locally,
/// and reviews that didn't upload are retried on the next sync.
/// </summary>
public static class CloudSync
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private const string AccessTokenKey = "sb_access_token";
    private const string RefreshTokenKey = "sb_refresh_token";
    private const string UserIdKey = "sb_user_id";
    private const string ExpiresKey = "sb_expires_at";

    public static bool IsEnabled => CloudConfig.IsEnabled;

    /// <summary>The last attempt to fetch everyone's reviews didn't work, so what's shown may be old.</summary>
    public static bool LastSyncFailed { get; private set; }

    /// <summary>Raised when that changes.</summary>
    public static event Action? SyncStateChanged;

    private static void SetSyncFailed(bool failed)
    {
        if (LastSyncFailed == failed) return;
        LastSyncFailed = failed;
        MainThread.BeginInvokeOnMainThread(() => SyncStateChanged?.Invoke());
    }

    private static DateTime _lastSync = DateTime.MinValue;

    /// <summary>Sync unless one ran in the last couple of minutes (called whenever the search page shows).</summary>
    public static Task SyncIfStaleAsync() =>
        DateTime.UtcNow - _lastSync < TimeSpan.FromMinutes(2) ? Task.CompletedTask : SyncAsync();

    /// <summary>Upload unsent reviews, then download everyone's. Safe to call often.</summary>
    public static async Task SyncAsync()
    {
        if (!IsEnabled) return;
        await Gate.WaitAsync();
        _lastSync = DateTime.UtcNow;
        try
        {
            var session = await EnsureSessionAsync();
            await UploadPendingAsync(session);
            IsModerator = await RpcAsync<bool>("is_moderator", new { });

            var properties = Readable<CloudProperty>(await GetAllAsync<JsonElement>(session, "public_properties",
                "select=address_key,address,landlord&order=address_key.asc"));
            var reviews = Readable<CloudReview>(await GetAllAsync<JsonElement>(session, "public_reviews",
                "select=id,property_key,maintenance,communication,habitability,lease_fairness,pros,cons," +
                "tenancy_status,tags,would_rent_again,verification,proof_type,created_month,is_mine,is_waiting,is_hidden,reply&order=id.asc"));

            MainThread.BeginInvokeOnMainThread(() =>
            {
                Merge(PropertyStore.Properties, properties, reviews);
                PropertyStore.NotifyChanged();
            });
            SetSyncFailed(false);
        }
        catch (Exception ex) // best-effort: nothing here may take the app down
        {
            SetSyncFailed(true);
            System.Diagnostics.Debug.WriteLine($"Sync failed: {ex.Message}");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Upload a new or edited review right away. Returns null when it was taken or will be retried later
    /// (offline), and the reason when the server refused it.
    /// </summary>
    public static async Task<string?> UploadAsync(LandlordProperty property, TenantReview review)
    {
        if (!IsEnabled) return null;
        await Gate.WaitAsync();
        try
        {
            if (!StillThere(property, review)) return null; // deleted while waiting
            var session = await EnsureSessionAsync();
            await RecordAcceptanceAsync(session);
            await SaveReviewAsync(session, property, review);

            // Ask how the server holds it, so "public within 2 days" shows straight away.
            CloudReview? stored = null;
            try
            {
                stored = (await GetAllAsync<CloudReview>(session, "public_reviews",
                    $"select=id,is_waiting,is_hidden,verification,reply&id=eq.{Uri.EscapeDataString(review.Id!)}&order=id.asc")).FirstOrDefault();
            }
            catch (Exception ex) // it is saved either way; the next sync fills this in
            {
                System.Diagnostics.Debug.WriteLine($"Couldn't read the review back: {ex.Message}");
            }
            MarkSynced(property, review, stored);
        }
        catch (RefusedException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"Upload failed, will retry on next sync: {ex.Message}");
        }
        catch (Exception ex) // for example, the device refused to store the sign-in
        {
            System.Diagnostics.Debug.WriteLine($"Upload failed: {ex}");
            return "It couldn't be shared from this device. The app will try again later.";
        }
        finally
        {
            Gate.Release();
        }
        return null;
    }

    /// <summary>Deletes from the server, then from the device. Throws, keeping both, if the server can't be reached.</summary>
    public static async Task DeleteAsync(TenantReview review, Action removeFromDevice)
    {
        if (!IsEnabled)
        {
            removeFromDevice();
            return;
        }
        // Hold the gate until the device copy is gone, so a sync can't upload the review again in between.
        await Gate.WaitAsync();
        try
        {
            // An edit that hasn't uploaded yet still has an older copy on the server, so ask whenever there is an account.
            if (review.Id is not null && await HasAccountAsync())
            {
                var session = await EnsureSessionAsync(allowNewIdentity: false);
                using var request = Request(HttpMethod.Delete, $"reviews?id=eq.{Uri.EscapeDataString(review.Id)}", session);
                (await Http.SendAsync(request)).EnsureSuccessStatusCode();
            }
            removeFromDevice();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Flag someone else's review for a moderator.</summary>
    public static async Task ReportAsync(TenantReview review, string reason)
    {
        if (!IsEnabled || review.Id is null)
            throw new InvalidOperationException("Reporting needs shared reviews to be switched on.");
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, "review_reports", session);
        request.Content = JsonContent.Create(new { review_id = review.Id, reason });
        await EnsureTakenAsync(await Http.SendAsync(request));
    }

    /// <summary>A rule broken (a daily limit, say) comes back as 400 with the reason; anything else is a failure.</summary>
    private static async Task EnsureTakenAsync(HttpResponseMessage response)
    {
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new ServerRefusal(await RefusalAsync(response));
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Rows the app can read. One bad row must not stop everyone else's from arriving.</summary>
    internal static List<T> Readable<T>(IEnumerable<JsonElement> rows)
    {
        var readable = new List<T>();
        foreach (var row in rows)
        {
            try
            {
                if (row.Deserialize<T>() is { } item)
                    readable.Add(item);
            }
            catch (JsonException ex)
            {
                System.Diagnostics.Debug.WriteLine($"Skipped a row that couldn't be read: {ex.Message}");
            }
        }
        return readable;
    }

    public static async Task DisputeAsync(TenantReview review, string role, string reason)
    {
        if (!IsEnabled || review.Id is null)
            throw new InvalidOperationException("Disputes need shared reviews to be switched on.");
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, "disputes", session);
        request.Content = JsonContent.Create(new { review_id = review.Id, role, reason });
        await EnsureTakenAsync(await Http.SendAsync(request));
    }

    public static async Task<List<Dispute>> MyDisputesAsync()
    {
        if (!IsEnabled || !await HasAccountAsync()) return []; // looking must not create an account
        var session = await EnsureSessionAsync();
        return await GetAllAsync<Dispute>(session, "disputes", "select=id,review_id,status,decision_note,filer_appealed&order=id.desc");
    }

    /// <summary>Moderator decisions about this person's own reviews.</summary>
    public static async Task<List<ReviewNotice>> MyNoticesAsync()
    {
        if (!IsEnabled || !await HasAccountAsync()) return [];
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, "rpc/my_review_notices", session);
        request.Content = JsonContent.Create(new { });
        using var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ReviewNotice>>() ?? [];
    }

    public static async Task AppealAsync(long disputeId, string text)
    {
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, "rpc/appeal_dispute", session);
        request.Content = JsonContent.Create(new { p_dispute = disputeId, p_text = text });
        (await Http.SendAsync(request)).EnsureSuccessStatusCode();
    }

    // ---------- moderation (the server refuses all of this to anyone who isn't a moderator) ----------

    public static bool IsModerator { get; private set; }

    public static async Task<bool> RefreshModeratorAsync()
    {
        if (!IsEnabled || !await HasAccountAsync()) return IsModerator = false;
        return IsModerator = await RpcAsync<bool>("is_moderator", new { });
    }

    /// <summary>This install's anonymous ID, which the database owner adds to the moderators table.</summary>
    public static Task<string?> MyIdAsync() => Vault.GetAsync(UserIdKey);

    public static Task<List<ModerationItem>> ModerationQueueAsync() =>
        RpcAsync<List<ModerationItem>>("moderation_queue", new { });

    public static Task<List<RemovedReview>> RemovedReviewsAsync() =>
        RpcAsync<List<RemovedReview>>("removed_by_moderators", new { });

    /// <param name="action">hide or restore ("restore" on a visible review keeps it and closes its reports).</param>
    public static Task ModerateAsync(string reviewId, string action, string reason) =>
        CallAsync("moderate_review", new { p_review = reviewId, p_action = action, p_reason = reason });

    public static Task DecideDisputeAsync(long disputeId, bool remove, string note) =>
        CallAsync("decide_dispute", new { p_dispute = disputeId, p_remove = remove, p_note = note });

    public static Task PostReplyAsync(string reviewId, string body, string howChecked) =>
        CallAsync("post_reply", new { p_review = reviewId, p_body = body, p_reason = howChecked });

    /// <summary>Stops the account that wrote this review from posting. The moderator never learns who it is.</summary>
    public static Task BlockWriterAsync(string reviewId, string reason) =>
        CallAsync("set_author_block", new { p_review = reviewId, p_block = true, p_reason = reason });

    /// <summary>Corrects the company name the first review gave a building.</summary>
    public static Task SetLandlordAsync(string reviewId, string landlord, string reason) =>
        CallAsync("set_landlord", new { p_review = reviewId, p_landlord = landlord, p_reason = reason });

    private static async Task<HttpResponseMessage> SendRpcAsync(string function, object arguments)
    {
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, $"rpc/{function}", session);
        request.Content = JsonContent.Create(arguments);
        var response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return response;
    }

    private static async Task CallAsync(string function, object arguments) =>
        (await SendRpcAsync(function, arguments)).Dispose();

    private static async Task<T> RpcAsync<T>(string function, object arguments)
    {
        using var response = await SendRpcAsync(function, arguments);
        return await response.Content.ReadFromJsonAsync<T>() ?? throw new InvalidOperationException("Empty answer.");
    }

    /// <summary>
    /// Deletes the anonymous account and everything it posted from the shared database. Throws if that can't be
    /// confirmed, so the app never says "deleted" while the reviews are still up.
    /// </summary>
    /// <returns>False if reviews posted under an earlier, expired sign-in may still be public.</returns>
    public static async Task<bool> DeleteAccountAsync(Action clearDevice)
    {
        if (!IsEnabled)
        {
            clearDevice();
            return true;
        }
        // Hold the gate until the device is cleared too, so a sync can't upload the reviews again in between.
        await Gate.WaitAsync();
        try
        {
            if (!await HasAccountAsync())
            {
                clearDevice(); // never signed in, so nothing was ever shared
                return true;
            }

            // Never fall back to a new anonymous identity here: deleting that one would leave the old reviews.
            var session = await EnsureSessionAsync(allowNewIdentity: false);
            using var request = Request(HttpMethod.Post, "rpc/delete_my_account", session);
            request.Content = JsonContent.Create(new { });
            (await Http.SendAsync(request)).EnsureSuccessStatusCode();

            foreach (var key in new[] { AccessTokenKey, RefreshTokenKey, UserIdKey, ExpiresKey })
                Vault.Remove(key);
            clearDevice();
            IsModerator = false;
            return !Preferences.Default.Get(LostAccountKey, false);
        }
        finally
        {
            Gate.Release();
        }
    }

    // ---------- merge (pure, unit-tested) ----------

    /// <summary>
    /// Folds the shared database into the local list. Remote reviews replace local copies with the same id;
    /// local reviews that haven't uploaded yet are kept. Synced reviews that vanished remotely (deleted or
    /// hidden by a moderator) are removed.
    /// </summary>
    public static void Merge(List<LandlordProperty> local, IEnumerable<CloudProperty> remoteProperties,
        IEnumerable<CloudReview> remoteReviews)
    {
        var byKey = new Dictionary<string, LandlordProperty>();
        foreach (var p in local)
            byKey.TryAdd(PropertyStore.AddressKey(p.PropertyAddress), p);

        // The server's key for a building is its own; match on the address so the two never need to agree.
        var serverKeys = new Dictionary<string, LandlordProperty>();
        foreach (var rp in remoteProperties)
        {
            var key = PropertyStore.AddressKey(rp.Address);
            if (!byKey.TryGetValue(key, out var listing))
            {
                listing = new LandlordProperty(rp.Landlord, rp.Address);
                local.Add(listing);
                byKey[key] = listing;
            }
            else if (!PropertyStore.IsPlaceholderLandlord(rp.Landlord))
                listing.LandlordOrManager = rp.Landlord; // the shared name, which a moderator may have corrected
            serverKeys[rp.AddressKey] = listing;
        }

        var incoming = remoteReviews.ToList();
        var remoteIds = incoming.Select(r => r.Id).ToHashSet();

        // Drop synced copies that no longer exist on the server; keep anything not uploaded yet.
        foreach (var property in local)
            property.Reviews.RemoveAll(r => r.Synced && r.Id is not null && !remoteIds.Contains(r.Id));

        // Where each review already sits, looked up once: searching every building for every review froze the app.
        var holders = new Dictionary<string, LandlordProperty>();
        foreach (var p in local)
            foreach (var r in p.Reviews)
                if (r.Id is not null)
                    holders.TryAdd(r.Id, p);

        foreach (var cr in incoming)
        {
            var property = holders.GetValueOrDefault(cr.Id)
                           ?? serverKeys.GetValueOrDefault(cr.PropertyKey)
                           ?? byKey.GetValueOrDefault(cr.PropertyKey);
            if (property is null)
                continue;
            var index = property.Reviews.FindIndex(r => r.Id == cr.Id);
            var review = cr.ToReview();
            holders.TryAdd(cr.Id, property);
            if (index < 0)
                property.Reviews.Add(review);
            else if (property.Reviews[index].Synced)
                property.Reviews[index] = review;
            else // an edit that hasn't uploaded: keep the words, take what only the server knows
                property.Reviews[index] = property.Reviews[index] with
                {
                    Verification = review.Verification, IsWaiting = review.IsWaiting,
                    IsHidden = review.IsHidden, Reply = review.Reply
                };
        }
    }

    // ---------- REST plumbing ----------

    private record Session(string AccessToken, string UserId);

    /// <summary>The server looked at a review and said no; sending it again won't help.</summary>
    private sealed class RefusedException(string message, System.Net.HttpStatusCode status)
        : HttpRequestException(message, null, status);

    private static bool StillThere(LandlordProperty property, TenantReview review) =>
        property.Reviews.Any(r => r.Id == review.Id);

    /// <summary>Set when a sign-in was rejected for good: what that account posted can no longer be deleted from here.</summary>
    private const string LostAccountKey = "sb_lost_account";

    /// <summary>
    /// The sign-in, kept in the device's secure storage. A development build that isn't signed (on a Mac) has no
    /// keychain to use, so debug builds only fall back to ordinary preferences. Release builds never do.
    /// </summary>
    private static class Vault
    {
#if DEBUG
        private const string Fallback = "dev_unsigned_";
#endif

        public static async Task<string?> GetAsync(string key)
        {
#if DEBUG
            try
            {
                if (await SecureStorage.Default.GetAsync(key) is { } value) return value;
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Secure storage unavailable: {ex.Message}"); }
            var plain = Preferences.Default.Get(Fallback + key, "");
            return plain.Length == 0 ? null : plain;
#else
            return await SecureStorage.Default.GetAsync(key);
#endif
        }

        public static async Task SetAsync(string key, string value)
        {
#if DEBUG
            try
            {
                await SecureStorage.Default.SetAsync(key, value);
                Preferences.Default.Remove(Fallback + key);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Secure storage unavailable: {ex.Message}");
                Preferences.Default.Set(Fallback + key, value);
            }
#else
            await SecureStorage.Default.SetAsync(key, value);
#endif
        }

        public static void Remove(string key)
        {
#if DEBUG
            Preferences.Default.Remove(Fallback + key);
            try { SecureStorage.Default.Remove(key); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Secure storage unavailable: {ex.Message}"); }
#else
            SecureStorage.Default.Remove(key);
#endif
        }
    }

    private static async Task<bool> HasAccountAsync() =>
        await Vault.GetAsync(RefreshTokenKey) is not null
        || await Vault.GetAsync(UserIdKey) is not null;

    /// <summary>The server takes a review only from someone who has accepted the rules.</summary>
    private static async Task RecordAcceptanceAsync(Session session)
    {
        if (UserLists.AcceptedRules < 1) return;
        using var req = Request(HttpMethod.Post, "rule_acceptances?on_conflict=user_id,version", session);
        req.Headers.Add("Prefer", "resolution=ignore-duplicates,return=minimal");
        req.Content = JsonContent.Create(new { version = UserLists.AcceptedRules });
        (await Http.SendAsync(req)).EnsureSuccessStatusCode();
    }

    private static async Task UploadPendingAsync(Session session)
    {
        await RecordAcceptanceAsync(session);
        foreach (var property in PropertyStore.Properties.ToList())
            foreach (var review in property.Reviews.Where(r => r.IsMine && !r.Synced).ToList())
            {
                if (!StillThere(property, review)) continue;
                try
                {
                    await SaveReviewAsync(session, property, review);
                    MarkSynced(property, review);
                }
                catch (HttpRequestException ex) when (ex.StatusCode is not null)
                {
                    // The server refused this one review; it must not stop the others or the download.
                    System.Diagnostics.Debug.WriteLine($"Review {review.Id} was refused: {ex.StatusCode}");
                }
            }
    }

    private static async Task SaveReviewAsync(Session session, LandlordProperty property, TenantReview review)
    {
        using var req = Request(HttpMethod.Post, "rpc/save_review", session);
        req.Content = JsonContent.Create(new
        {
            p_address = PropertyStore.BuildingAddress(property.PropertyAddress),
            p_landlord = property.LandlordOrManager,
            p_review = CloudReview.From(PropertyStore.AddressKey(property.PropertyAddress), review)
        }, options: Json);
        using var res = await Http.SendAsync(req);
        if (res.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden
            or System.Net.HttpStatusCode.Conflict)
            throw new RefusedException(await RefusalAsync(res), res.StatusCode);
        res.EnsureSuccessStatusCode();
    }

    private static async Task<string> RefusalAsync(HttpResponseMessage res)
    {
        if (res.StatusCode == System.Net.HttpStatusCode.Conflict)
            return "You already have a review of this building.";
        try
        {
            using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync());
            return doc.RootElement.GetProperty("message").GetString() ?? "The server refused it.";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "The server refused it.";
        }
    }

    private static void MarkSynced(LandlordProperty property, TenantReview review, CloudReview? stored = null) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            // Only the copy that was sent: a newer edit still has to go.
            var index = property.Reviews.FindIndex(r => r.Id == review.Id);
            if (index >= 0 && property.Reviews[index] with { IsWaiting = false, IsHidden = false, Reply = null, Verification = review.Verification }
                    == review with { IsWaiting = false, IsHidden = false, Reply = null })
            {
                var sent = property.Reviews[index] with { Synced = true };
                property.Reviews[index] = stored is null ? sent : sent with
                {
                    IsWaiting = stored.IsWaiting == true, IsHidden = stored.IsHidden == true, Reply = stored.Reply,
                    Verification = stored.ToReview().Verification
                };
                PropertyStore.NotifyChanged();
            }
        });

    private static async Task<List<T>> GetAllAsync<T>(Session session, string table, string query)
    {
        const int pageSize = 1000;
        var all = new List<T>();
        for (var offset = 0; ; offset += pageSize)
        {
            using var req = Request(HttpMethod.Get, $"{table}?{query}&limit={pageSize}&offset={offset}", session);
            using var res = await Http.SendAsync(req);
            res.EnsureSuccessStatusCode();
            var page = await res.Content.ReadFromJsonAsync<List<T>>() ?? [];
            all.AddRange(page);
            if (page.Count < pageSize)
                return all;
        }
    }

    private static HttpRequestMessage Request(HttpMethod method, string pathAndQuery, Session session)
    {
        var req = new HttpRequestMessage(method, $"{CloudConfig.SupabaseUrl.TrimEnd('/')}/rest/v1/{pathAndQuery}");
        req.Headers.Add("apikey", CloudConfig.SupabaseAnonKey);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        return req;
    }

    /// <summary>Anonymous sign-in once per install; tokens live in the platform's secure storage.</summary>
    private static async Task<Session> EnsureSessionAsync(bool allowNewIdentity = true)
    {
        var access = await Vault.GetAsync(AccessTokenKey);
        var refresh = await Vault.GetAsync(RefreshTokenKey);
        var userId = await Vault.GetAsync(UserIdKey);
        var expires = long.TryParse(await Vault.GetAsync(ExpiresKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var e) ? e : 0;

        if (access is not null && userId is not null && DateTimeOffset.UtcNow.ToUnixTimeSeconds() < expires - 60)
            return new Session(access, userId);

        var auth = $"{CloudConfig.SupabaseUrl.TrimEnd('/')}/auth/v1";
        if (refresh is null && !allowNewIdentity)
            throw new InvalidOperationException("The sign-in for this account is gone.");
        using var req = refresh is not null
            ? new HttpRequestMessage(HttpMethod.Post, $"{auth}/token?grant_type=refresh_token") { Content = JsonContent.Create(new { refresh_token = refresh }) }
            : new HttpRequestMessage(HttpMethod.Post, $"{auth}/signup") { Content = JsonContent.Create(new { }) };
        req.Headers.Add("apikey", CloudConfig.SupabaseAnonKey);

        using var res = await Http.SendAsync(req);
        // Only a clear "that token is no good" counts: a busy or broken server must not cost the person their account.
        if (res.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized
                or System.Net.HttpStatusCode.Forbidden && refresh is not null && allowNewIdentity)
        {
            // Refresh token expired or revoked: start a new anonymous identity.
            Vault.Remove(RefreshTokenKey);
            Preferences.Default.Set(LostAccountKey, true);
            return await EnsureSessionAsync();
        }
        res.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync());
        var root = doc.RootElement;
        access = root.GetProperty("access_token").GetString()!;
        refresh = root.GetProperty("refresh_token").GetString()!;
        userId = root.GetProperty("user").GetProperty("id").GetString()!;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 3600;

        await Vault.SetAsync(AccessTokenKey, access);
        await Vault.SetAsync(RefreshTokenKey, refresh);
        await Vault.SetAsync(UserIdKey, userId);
        await Vault.SetAsync(ExpiresKey, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn).ToString(CultureInfo.InvariantCulture));
        return new Session(access, userId);
    }
}
