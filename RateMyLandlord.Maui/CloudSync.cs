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
        ProofType, Tags, WouldRentAgain, Id,
        IsMine: IsMine == true,
        Synced: true,
        IsWaiting: IsWaiting == true,
        IsHidden: IsHidden == true,
        Reply: Reply);
}

/// <summary>A dispute this person filed, or (from notices) a decision about one of their own reviews.</summary>
public record Dispute(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("review_id")] string ReviewId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("decision_note")] string? Note,
    [property: JsonPropertyName("appeal")] string? Appeal)
{
    /// <summary>Only the person who filed can appeal, once, when the review was kept.</summary>
    public bool CanAppeal => Status == "kept" && Appeal is null;

    public string Summary => Status switch
    {
        "received" => "Received. A moderator will look at it.",
        "removed" => "The review was removed.",
        "kept" => "The review was kept.",
        "appealed" => "Your appeal is waiting for a moderator.",
        "appeal_removed" => "After the appeal, the review was removed.",
        "appeal_kept" => "After the appeal, the review was kept.",
        _ => Status
    };
}

public record ReviewNotice(
    [property: JsonPropertyName("dispute_id")] long DisputeId,
    [property: JsonPropertyName("review_id")] string ReviewId,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("note")] string? Note);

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

            var properties = await GetAllAsync<CloudProperty>(session, "public_properties", "select=address_key,address,landlord&order=address_key.asc");
            var reviews = await GetAllAsync<CloudReview>(session, "public_reviews",
                "select=id,property_key,maintenance,communication,habitability,lease_fairness,pros,cons," +
                "tenancy_status,tags,would_rent_again,verification,proof_type,created_month,is_mine,is_waiting,is_hidden,reply&order=id.asc");

            MainThread.BeginInvokeOnMainThread(() =>
            {
                Merge(PropertyStore.Properties, properties, reviews);
                PropertyStore.NotifyChanged();
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"Sync failed: {ex.Message}");
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Upload a new or edited review right away (falls back to the next sync if offline).</summary>
    public static async Task UploadAsync(LandlordProperty property, TenantReview review)
    {
        if (!IsEnabled) return;
        try
        {
            var session = await EnsureSessionAsync();
            await RecordAcceptanceAsync(session);
            await UpsertAsync(session, property, review);
            MarkSynced(property, review);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"Upload failed, will retry on next sync: {ex.Message}");
        }
    }

    public static async Task DeleteAsync(TenantReview review)
    {
        if (!IsEnabled || review.Id is null || !review.Synced) return;
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Delete, $"reviews?id=eq.{Uri.EscapeDataString(review.Id)}", session);
        (await Http.SendAsync(request)).EnsureSuccessStatusCode();
    }

    /// <summary>Flag someone else's review for a moderator.</summary>
    public static async Task ReportAsync(TenantReview review, string reason)
    {
        if (!IsEnabled || review.Id is null)
            throw new InvalidOperationException("Reporting needs shared reviews to be switched on.");
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, "review_reports", session);
        request.Content = JsonContent.Create(new { review_id = review.Id, reason });
        (await Http.SendAsync(request)).EnsureSuccessStatusCode();
    }

    public static async Task DisputeAsync(TenantReview review, string role, string reason)
    {
        if (!IsEnabled || review.Id is null)
            throw new InvalidOperationException("Disputes need shared reviews to be switched on.");
        var session = await EnsureSessionAsync();
        using var request = Request(HttpMethod.Post, "disputes", session);
        request.Content = JsonContent.Create(new { review_id = review.Id, role, reason });
        (await Http.SendAsync(request)).EnsureSuccessStatusCode();
    }

    public static async Task<List<Dispute>> MyDisputesAsync()
    {
        if (!IsEnabled) return [];
        var session = await EnsureSessionAsync();
        return await GetAllAsync<Dispute>(session, "disputes", "select=id,review_id,status,decision_note,appeal&order=id.desc");
    }

    /// <summary>Moderator decisions about this person's own reviews.</summary>
    public static async Task<List<ReviewNotice>> MyNoticesAsync()
    {
        if (!IsEnabled) return [];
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

    /// <summary>
    /// Deletes the anonymous account and everything it posted from the shared database. Throws if that can't be
    /// confirmed, so the app never says "deleted" while the reviews are still up.
    /// </summary>
    public static async Task DeleteAccountAsync(Action clearDevice)
    {
        if (!IsEnabled)
        {
            clearDevice();
            return;
        }
        // Hold the gate until the device is cleared too, so a sync can't upload the reviews again in between.
        await Gate.WaitAsync();
        try
        {
            if (await SecureStorage.Default.GetAsync(RefreshTokenKey) is null)
            {
                clearDevice(); // never signed in, so nothing was ever shared
                return;
            }

            // Never fall back to a new anonymous identity here: deleting that one would leave the old reviews.
            var session = await EnsureSessionAsync(allowNewIdentity: false);
            using var request = Request(HttpMethod.Post, "rpc/delete_my_account", session);
            request.Content = JsonContent.Create(new { });
            (await Http.SendAsync(request)).EnsureSuccessStatusCode();

            foreach (var key in new[] { AccessTokenKey, RefreshTokenKey, UserIdKey, ExpiresKey })
                SecureStorage.Default.Remove(key);
            clearDevice();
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

        foreach (var rp in remoteProperties)
        {
            if (!byKey.ContainsKey(rp.AddressKey))
            {
                var added = new LandlordProperty(rp.Landlord, rp.Address);
                local.Add(added);
                byKey[rp.AddressKey] = added;
            }
        }

        var remoteByProperty = remoteReviews.GroupBy(r => r.PropertyKey).ToDictionary(g => g.Key, g => g.ToList());
        var remoteIds = remoteByProperty.Values.SelectMany(l => l).Select(r => r.Id).ToHashSet();

        foreach (var (key, property) in byKey)
        {
            // Drop synced copies that no longer exist on the server; keep anything not uploaded yet.
            property.Reviews.RemoveAll(r => r.Synced && r.Id is not null && !remoteIds.Contains(r.Id));

            if (!remoteByProperty.TryGetValue(key, out var incoming))
                continue;
            foreach (var cr in incoming)
            {
                var index = property.Reviews.FindIndex(r => r.Id == cr.Id);
                var review = cr.ToReview();
                if (index >= 0)
                    property.Reviews[index] = review;
                else
                    property.Reviews.Add(review);
            }
        }
    }

    // ---------- REST plumbing ----------

    private record Session(string AccessToken, string UserId);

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
                try
                {
                    await UpsertAsync(session, property, review);
                    MarkSynced(property, review);
                }
                catch (HttpRequestException ex) when (ex.StatusCode is not null)
                {
                    // The server refused this one review; it must not stop the others or the download.
                    System.Diagnostics.Debug.WriteLine($"Review {review.Id} was refused: {ex.StatusCode}");
                }
            }
    }

    private static async Task UpsertAsync(Session session, LandlordProperty property, TenantReview review)
    {
        var key = PropertyStore.AddressKey(property.PropertyAddress);

        using (var req = Request(HttpMethod.Post, "properties?on_conflict=address_key", session))
        {
            req.Headers.Add("Prefer", "resolution=ignore-duplicates,return=minimal");
            req.Content = JsonContent.Create(new CloudProperty(key, PropertyStore.BuildingAddress(property.PropertyAddress), property.LandlordOrManager), options: Json);
            (await Http.SendAsync(req)).EnsureSuccessStatusCode();
        }

        using (var req = Request(HttpMethod.Post, "reviews?on_conflict=id", session))
        {
            req.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");
            req.Content = JsonContent.Create(CloudReview.From(key, review), options: Json);
            (await Http.SendAsync(req)).EnsureSuccessStatusCode();
        }
    }

    private static void MarkSynced(LandlordProperty property, TenantReview review) =>
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var index = property.Reviews.FindIndex(r => r.Id == review.Id);
            if (index >= 0)
            {
                property.Reviews[index] = property.Reviews[index] with { Synced = true };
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
        var access = await SecureStorage.Default.GetAsync(AccessTokenKey);
        var refresh = await SecureStorage.Default.GetAsync(RefreshTokenKey);
        var userId = await SecureStorage.Default.GetAsync(UserIdKey);
        var expires = long.TryParse(await SecureStorage.Default.GetAsync(ExpiresKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out var e) ? e : 0;

        if (access is not null && userId is not null && DateTimeOffset.UtcNow.ToUnixTimeSeconds() < expires - 60)
            return new Session(access, userId);

        var auth = $"{CloudConfig.SupabaseUrl.TrimEnd('/')}/auth/v1";
        using var req = refresh is not null
            ? new HttpRequestMessage(HttpMethod.Post, $"{auth}/token?grant_type=refresh_token") { Content = JsonContent.Create(new { refresh_token = refresh }) }
            : new HttpRequestMessage(HttpMethod.Post, $"{auth}/signup") { Content = JsonContent.Create(new { }) };
        req.Headers.Add("apikey", CloudConfig.SupabaseAnonKey);

        using var res = await Http.SendAsync(req);
        if (!res.IsSuccessStatusCode && refresh is not null && allowNewIdentity)
        {
            // Refresh token expired or revoked: start a new anonymous identity.
            SecureStorage.Default.Remove(RefreshTokenKey);
            return await EnsureSessionAsync();
        }
        res.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync());
        var root = doc.RootElement;
        access = root.GetProperty("access_token").GetString()!;
        refresh = root.GetProperty("refresh_token").GetString()!;
        userId = root.GetProperty("user").GetProperty("id").GetString()!;
        var expiresIn = root.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 3600;

        await SecureStorage.Default.SetAsync(AccessTokenKey, access);
        await SecureStorage.Default.SetAsync(RefreshTokenKey, refresh);
        await SecureStorage.Default.SetAsync(UserIdKey, userId);
        await SecureStorage.Default.SetAsync(ExpiresKey, (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + expiresIn).ToString(CultureInfo.InvariantCulture));
        return new Session(access, userId);
    }
}
