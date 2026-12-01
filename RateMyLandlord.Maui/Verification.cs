using System.Text.Json.Serialization;

namespace RateMyLandlord.Maui;

[JsonConverter(typeof(JsonStringEnumConverter<VerificationStatus>))]
public enum VerificationStatus
{
    /// <summary>Reviewer didn't submit proof of residence.</summary>
    None,
    /// <summary>Proof submitted, waiting for a moderator to check it.</summary>
    Pending,
    /// <summary>A moderator confirmed the document matches this address.</summary>
    Verified,
    /// <summary>The document didn't check out. The review stays up, but without a badge.</summary>
    Rejected
}

/// <summary>Rules for proof-of-residence documents and how much verified reviews count.</summary>
public static class VerificationPolicy
{
    /// <summary>A verified review counts this many times in the averages.</summary>
    public const double VerifiedWeight = 2.0;

    public const long MaxFileBytes = 10 * 1024 * 1024; // 10 MB

    /// <summary>Documents we accept, with a hint shown to the user.</summary>
    public static readonly (string Name, string Emoji, string Hint)[] ProofTypes =
    [
        ("Lease", "📄", "First page with your name and the address"),
        ("Utility bill", "💡", "Electric, gas, water or internet bill"),
        ("Renter's insurance", "🛡️", "Policy page showing the address"),
        ("Rent receipt", "🧾", "Receipt or portal statement from the landlord"),
    ];

    private static readonly string[] AllowedExtensions = [".pdf", ".jpg", ".jpeg", ".png", ".heic"];

    public static FilePickerFileType PickerFileTypes { get; } = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.WinUI] = AllowedExtensions,
        [DevicePlatform.Android] = ["application/pdf", "image/jpeg", "image/png", "image/heic"],
        [DevicePlatform.iOS] = ["com.adobe.pdf", "public.jpeg", "public.png", "public.heic"],
        [DevicePlatform.MacCatalyst] = ["com.adobe.pdf", "public.jpeg", "public.png", "public.heic"],
    });

    /// <summary>Returns an error message, or null if the file is acceptable.</summary>
    public static string? Validate(string fileName, long sizeBytes)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(ext))
            return "Please choose a PDF or a photo (JPG, PNG, HEIC).";
        if (sizeBytes <= 0)
            return "That file appears to be empty.";
        if (sizeBytes > MaxFileBytes)
            return $"That file is {sizeBytes / 1024.0 / 1024.0:0.#} MB. The limit is 10 MB.";
        return null;
    }
}

/// <summary>
/// Where proof-of-residence documents go to be checked.
///
/// PROTOTYPE: there is no server yet, so this only validates the file and marks the review
/// as Pending. Nothing is uploaded and the file is never copied or stored. The app keeps only
/// the proof *type* (e.g. "Lease"), never the file name or contents.
///
/// When the online version exists, SubmitAsync should upload the stream over HTTPS to the
/// backend, where a moderator compares the name/address, records the result, and deletes
/// the document. The app then pulls the updated status.
/// </summary>
public static class VerificationService
{
    public static async Task<VerificationStatus> SubmitAsync(FileResult document, string proofType)
    {
        await using var stream = await document.OpenReadAsync();
        var error = VerificationPolicy.Validate(document.FileName, stream.Length);
        if (error is not null)
            throw new InvalidOperationException(error);

        // TODO(backend): upload `stream` + proofType + review id to the verification endpoint.
        return VerificationStatus.Pending;
    }
}
