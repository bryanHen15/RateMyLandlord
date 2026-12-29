using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RateMyLandlord.Maui;

var database = Environment.GetEnvironmentVariable("E2E_DB") ?? throw new InvalidOperationException("Run this through run.sh.");
var secret = Environment.GetEnvironmentVariable("E2E_JWT_SECRET")!;

var listener = new HttpListener();
listener.Prefixes.Add($"{CloudConfig.SupabaseUrl}/");
listener.Start();
_ = Task.Run(ServeAsync);

var alice = new Phone();
var bob = new Phone();
var moderator = new Phone();

// Alice writes a review.
Use(alice);
UserLists.AcceptedRules = ReviewRules.Version;
var building = PropertyStore.AddProperty("Example Mgmt LLC", "10 Test Street Apt 4B, Brooklyn, NY");
PropertyStore.AddReview(building, new TenantReview(2, 3, 2, 3, "Quiet block.", "Slow repairs.", "Former tenant",
    DateTime.Now, Id: Guid.NewGuid().ToString(), WouldRentAgain: false, Tags: ["Slow repairs"]));
await CloudSync.SyncAsync();
var mine = OnlyReview();
Check(mine is { Synced: true, IsWaiting: true, IsMine: true }, "the review uploads and waits for its publishing time");
Check(!Sql("select address from properties").Contains("4B"), "the apartment number never reaches the server");

// Bob sees nothing until it is published.
Use(bob);
await CloudSync.SyncAsync();
Check(PropertyStore.Properties.Count == 0, "nobody else sees the review or the new building yet");

Sql("update reviews set publish_at = now() - interval '1 minute'");
await CloudSync.SyncAsync();
var theirs = OnlyReview();
Check(theirs is { IsMine: false, Reply: null }, "once published, others see it");

// Bob reports and disputes it; a moderator keeps it; Bob appeals.
await CloudSync.ReportAsync(theirs, "Spam");
await CloudSync.DisputeAsync(theirs, "owner_or_manager", "The dates in this review are wrong.");
var again = await Fails(() => CloudSync.DisputeAsync(theirs, "other", "A second dispute of the same review."));
Check(again == HttpStatusCode.Conflict, "one dispute per person per review");
Check(!await CloudSync.RefreshModeratorAsync() && await Fails(() => CloudSync.ModerationQueueAsync()) == HttpStatusCode.Forbidden,
    "someone who isn't a moderator sees no queue");

// The database owner makes a third install a moderator, who works from the app.
Use(moderator);
await CloudSync.SyncAsync();
Sql($"insert into moderators values ('{await CloudSync.MyIdAsync()}')");
Check(await CloudSync.RefreshModeratorAsync(), "the new moderator is recognised");
var item = (await CloudSync.ModerationQueueAsync()).Single();
Check(item is { Reports: 1, DisputeReason: "The dates in this review are wrong." }, "the queue shows the report and the dispute");
await CloudSync.DecideDisputeAsync(item.DisputeId!.Value, remove: false, "First-hand account.");
Use(bob);
var dispute = (await CloudSync.MyDisputesAsync()).Single();
Check(dispute is { Status: "kept", CanAppeal: true, Note: "First-hand account." }, "the filer sees the decision");
await CloudSync.AppealAsync(dispute.Id, "The lease started a year later than stated.");
Check((await CloudSync.MyDisputesAsync()).Single().Status == "appealed", "the appeal is recorded");

// The appeal removes it; Alice is told, without learning who disputed.
Use(moderator);
item = (await CloudSync.ModerationQueueAsync()).Single();
Check(item.FilerAppeal == "The lease started a year later than stated.", "the moderator reads the appeal");
await CloudSync.DecideDisputeAsync(item.DisputeId!.Value, remove: true, "Dates checked.");
Use(bob);
await CloudSync.SyncAsync();
Check(PropertyStore.Properties.SelectMany(p => p.Reviews).Count() == 0, "a removed review disappears for readers");
Use(alice, building);
await CloudSync.SyncAsync();
Check(OnlyReview().IsHidden, "the author sees it was removed");
var notice = (await CloudSync.MyNoticesAsync()).Single();
Check(notice is { Status: "appeal_removed", Note: "Dates checked." }, "the author gets the moderator's reason");

// Restored, with a company reply.
var id = OnlyReview().Id!;
Use(moderator);
Check((await CloudSync.RemovedReviewsAsync()).Single().ReviewId == id, "the removed review can be found again");
await CloudSync.ModerateAsync(id, "restore", "Checked again.");
await CloudSync.PostReplyAsync(id, "We replaced the boiler.", "Sent from the company's address.");
Use(bob);
await CloudSync.SyncAsync();
Check(OnlyReview().Reply == "We replaced the boiler.", "readers see the reply");

// Alice edits; the server refuses text that breaks the rules even if the app's check were skipped.
Use(alice, building);
await CloudSync.SyncAsync();
var edited = PropertyStore.ReplaceReview(OnlyBuilding(), OnlyReview(), OnlyReview() with { Pros = "Quiet, friendly block." });
await CloudSync.UploadAsync(OnlyBuilding(), edited);
Check(Sql("select pros from reviews").Trim() == "Quiet, friendly block.", "an edit is saved");
var bad = PropertyStore.ReplaceReview(OnlyBuilding(), OnlyReview(), OnlyReview() with { Cons = "Call 718-555-0142", Synced = false });
var refusal = await CloudSync.UploadAsync(OnlyBuilding(), bad);
Check(refusal == "Reviews cannot include a phone number.", "the server refuses a phone number, and the app is told why");
Check(!Sql("select cons from reviews").Contains("555"), "nothing of it is stored");
await CloudSync.SyncAsync();
Check(OnlyReview() is { Synced: false, Cons: "Call 718-555-0142" }, "a sync doesn't overwrite words that haven't uploaded");

// Deleting a review with such an edit also removes the copy others can see.
await CloudSync.DeleteAsync(OnlyReview(), () => PropertyStore.DeleteReview(OnlyBuilding(), OnlyReview()));
Check(Sql("select count(*) from reviews").Trim() == "0", "the public copy is deleted too");

// A new review with a refused word says so.
Sql("insert into blocked_terms values ('zzslur')");
var refused = new TenantReview(1, 1, 1, 1, "zzslur", "", "Former tenant", DateTime.Now, Id: Guid.NewGuid().ToString());
PropertyStore.AddReview(OnlyBuilding(), refused);
Check(await CloudSync.UploadAsync(OnlyBuilding(), refused) is not null, "a refused new review is reported");
PropertyStore.DeleteReview(OnlyBuilding(), refused);
var second = refused with { Pros = "Good light." };
PropertyStore.AddReview(OnlyBuilding(), second);
Check(await CloudSync.UploadAsync(OnlyBuilding(), second) is null && OnlyReview().Synced, "a corrected one is accepted");

// Alice deletes her data.
await CloudSync.DeleteAccountAsync(() => { PropertyStore.DeleteMyData(); UserLists.ClearAll(); });
Check(Sql("select count(*) from reviews").Trim() == "0", "her reviews are gone from the server");
Check(Sql($"select count(*) from auth.users").Trim() == "2", "her account is gone; the others stay");
Check(PropertyStore.Properties.Count == 0 && alice.Secrets.Count == 0 && UserLists.AcceptedRules == 0, "her device is cleared");
Check((await CloudSync.MyDisputesAsync()).Count == 0 && alice.Secrets.Count == 0, "looking at disputes doesn't create a new account");
Use(bob);
await CloudSync.SyncAsync();
Check(PropertyStore.Properties.SelectMany(p => p.Reviews).Count() == 0, "and readers no longer see them");

// A debug build with no keychain still signs in once and shares.
var unsigned = new Phone { NoKeychain = true };
Use(unsigned);
UserLists.AcceptedRules = ReviewRules.Version;
var other = PropertyStore.AddProperty("Another LLC", "22 Other Road, Queens, NY");
var first = new TenantReview(3, 3, 3, 3, "Fine.", "", "Former tenant", DateTime.Now, Id: Guid.NewGuid().ToString());
PropertyStore.AddReview(other, first);
var users = Sql("select count(*) from auth.users");
Check(await CloudSync.UploadAsync(other, first) is null && OnlyReview().Synced, "a build without a keychain can still share");
Check(OnlyReview().IsWaiting, "a new review says it is waiting straight after posting");
await CloudSync.SyncAsync();
Check(int.Parse(Sql("select count(*) from auth.users")) == int.Parse(users) + 1, "and keeps the same sign-in");

Console.WriteLine("PASS: end-to-end sync checks");
return 0;

// ---------- helpers ----------

// Switch phones. The app keeps one list in memory, so start it afresh (or with what that phone had saved).
void Use(Phone phone, params LandlordProperty[] saved)
{
    Phone.Current = phone;
    PropertyStore.Properties.Clear();
    PropertyStore.Properties.AddRange(saved.Select(p => new LandlordProperty(p.LandlordOrManager, p.PropertyAddress)));
}

LandlordProperty OnlyBuilding() => PropertyStore.Properties.Single();
TenantReview OnlyReview() => PropertyStore.Properties.SelectMany(p => p.Reviews).Single();

static void Check(bool ok, string what)
{
    if (!ok) throw new InvalidOperationException($"FAILED: {what}");
    Console.WriteLine($"ok  {what}");
}

static async Task<HttpStatusCode?> Fails(Func<Task> action)
{
    try { await action(); return null; }
    catch (HttpRequestException ex) { return ex.StatusCode; }
}

// The database as the project owner (the Supabase dashboard).
string Sql(string sql)
{
    var start = new ProcessStartInfo("psql", ["-qtA", "-v", "ON_ERROR_STOP=1", "-d", database, "-c", sql])
        { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0) throw new InvalidOperationException(error);
    return output;
}

// ---------- stand-in for Supabase: anonymous sign-in, and /rest/v1 passed to PostgREST ----------

async Task ServeAsync()
{
    using var http = new HttpClient();
    while (listener.IsListening)
    {
        var context = await listener.GetContextAsync();
        var (request, response) = (context.Request, context.Response);
        try
        {
            var path = request.Url!.AbsolutePath;
            if (path.StartsWith("/auth/v1/"))
            {
                var body = await new StreamReader(request.InputStream).ReadToEndAsync();
                var user = path.EndsWith("/signup")
                    ? Guid.NewGuid().ToString()
                    : JsonDocument.Parse(body).RootElement.GetProperty("refresh_token").GetString()!;
                if (path.EndsWith("/signup")) Sql($"insert into auth.users values ('{user}')");
                var json = JsonSerializer.Serialize(new { access_token = Token(user), refresh_token = user, expires_in = 3600, user = new { id = user } });
                response.ContentType = "application/json";
                await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(json));
            }
            else
            {
                var forward = new HttpRequestMessage(new HttpMethod(request.HttpMethod),
                    "http://127.0.0.1:3998" + request.Url.PathAndQuery["/rest/v1".Length..]);
                if (request.HasEntityBody)
                {
                    var bytes = new MemoryStream();
                    await request.InputStream.CopyToAsync(bytes);
                    forward.Content = new ByteArrayContent(bytes.ToArray());
                    forward.Content.Headers.TryAddWithoutValidation("Content-Type", request.ContentType);
                }
                foreach (var name in new[] { "Authorization", "Prefer" })
                    if (request.Headers[name] is { } value) forward.Headers.TryAddWithoutValidation(name, value);
                using var answer = await http.SendAsync(forward);
                response.StatusCode = (int)answer.StatusCode;
                response.ContentType = answer.Content.Headers.ContentType?.ToString();
                var content = await answer.Content.ReadAsByteArrayAsync();
                if (!answer.IsSuccessStatusCode) Console.WriteLine($"    server said {(int)answer.StatusCode}: {Encoding.UTF8.GetString(content)}");
                await response.OutputStream.WriteAsync(content);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"stand-in server: {ex.Message}");
            response.StatusCode = 500;
        }
        response.Close();
    }
}

string Token(string user)
{
    static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    var head = Encode("""{"alg":"HS256","typ":"JWT"}"""u8.ToArray());
    var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new { sub = user, role = "authenticated", exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() }));
    var signature = Encode(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes($"{head}.{claims}")));
    return $"{head}.{claims}.{signature}";
}
