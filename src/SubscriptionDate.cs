using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class SubscriptionDate
{
    internal readonly DateTimeOffset EffectiveUntil;
    internal readonly DateTimeOffset? CheckedAt;

    private SubscriptionDate(DateTimeOffset effectiveUntil, DateTimeOffset? checkedAt)
    {
        EffectiveUntil = effectiveUntil;
        CheckedAt = checkedAt;
    }

    internal string DisplayDate
    {
        get { return EffectiveUntil.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
    }

    internal static SubscriptionDate Read(AccountProfile profile, string verifiedEmail)
    {
        if (string.IsNullOrWhiteSpace(verifiedEmail))
            return null;

        try
        {
            string path = Path.Combine(NativeAccountSwitch.LoginHome(profile), "auth.json");
            if (!File.Exists(path))
                return null;

            var json = new JavaScriptSerializer();
            var login = json.Deserialize<LocalLogin>(File.ReadAllText(path));
            if (login == null || login.tokens == null)
                return null;

            return FromIdentityToken(login.tokens.id_token, verifiedEmail, json);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (FormatException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static SubscriptionDate FromIdentityToken(string token, string verifiedEmail, JavaScriptSerializer json)
    {
        string[] pieces = (token ?? "").Split('.');
        if (pieces.Length != 3 || pieces[1].Length > 32768)
            return null;
        string payload = pieces[1].Replace('-', '+').Replace('_', '/');
        payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
        var claims = json.Deserialize<Dictionary<string, object>>(
            Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        object issuer, email, metadata;
        if (claims == null || !claims.TryGetValue("iss", out issuer)
            || !string.Equals(issuer as string, "https://auth.openai.com", StringComparison.Ordinal)
            || !claims.TryGetValue("email", out email)
            || !string.Equals(email as string, verifiedEmail, StringComparison.OrdinalIgnoreCase)
            || !claims.TryGetValue("https://api.openai.com/auth", out metadata))
            return null;

        var subscription = metadata as Dictionary<string, object>;
        DateTimeOffset? until = ReadDate(subscription, "chatgpt_subscription_active_until");
        return until.HasValue
            ? new SubscriptionDate(until.Value, ReadDate(subscription, "chatgpt_subscription_last_checked"))
            : null;
    }

    private static DateTimeOffset? ReadDate(Dictionary<string, object> fields, string key)
    {
        object value;
        if (fields == null || !fields.TryGetValue(key, out value) || value == null)
            return null;

        string text = Convert.ToString(value, CultureInfo.InvariantCulture);
        long seconds;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
            return seconds >= 1577836800L && seconds < 4133980800L ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;

        DateTimeOffset date;
        return text.Length >= 10 && text[4] == '-' && text[7] == '-'
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date)
            && date.Year >= 2020 && date.Year <= 2100 ? date : (DateTimeOffset?)null;
    }

    // Display-only claims from Codex's local identity cache. App Server determines the active identity.
    public sealed class LocalLogin
    {
        public LocalIdentity tokens { get; set; }
    }

    public sealed class LocalIdentity
    {
        public string id_token { get; set; }
    }
}
