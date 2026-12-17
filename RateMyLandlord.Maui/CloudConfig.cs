namespace RateMyLandlord.Maui;

/// <summary>
/// Shared reviews (Supabase). Leave both values empty and the app works exactly as before:
/// reviews stay on this device. To switch sharing on, create a Supabase project, run
/// <c>supabase/schema.sql</c> in its SQL editor, turn on Anonymous sign-ins
/// (Authentication → Providers), then paste the project URL and the anon public key here.
/// The anon key is meant to ship inside apps; row-level security in schema.sql is what protects the data.
/// Never put the service_role key in the app.
/// </summary>
public static class CloudConfig
{
    public const string SupabaseUrl = "";      // e.g. "https://abcdefghijkl.supabase.co"
    public const string SupabaseAnonKey = "";  // Project Settings → API → anon public

    public static bool IsEnabled => SupabaseUrl.Length > 0 && SupabaseAnonKey.Length > 0;
}
