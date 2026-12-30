namespace LockHunter.Mobile.Services;

/// <summary>Хранение привязки телефона (Preferences). Секрет пары — base64.</summary>
public static class PairingStore
{
    public static string RelayUrl
    {
        get => Preferences.Get("lh_relayUrl", "http://localhost:8080");
        set => Preferences.Set("lh_relayUrl", value);
    }

    public static string PairingId
    {
        get => Preferences.Get("lh_pairingId", string.Empty);
        set => Preferences.Set("lh_pairingId", value);
    }

    public static string PairingCode
    {
        get => Preferences.Get("lh_pairingCode", string.Empty);
        set => Preferences.Set("lh_pairingCode", value);
    }

    public static string SecretBase64
    {
        get => Preferences.Get("lh_secret", string.Empty);
        set => Preferences.Set("lh_secret", value);
    }

    public static string PhoneDeviceId
    {
        get
        {
            string id = Preferences.Get("lh_phoneId", string.Empty);
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString("N");
                Preferences.Set("lh_phoneId", id);
            }
            return id;
        }
    }

    public static void Save(string relayUrl, string pairingId, string code, string secretBase64)
    {
        RelayUrl = relayUrl;
        PairingId = pairingId;
        PairingCode = code;
        SecretBase64 = secretBase64;
    }

    /// <summary>Разбор строки привязки lockhunter://pair?pairingId=..&amp;code=..&amp;secret=..&amp;relay=..</summary>
    public static bool TryParsePairingString(string? text, out string pairingId, out string code, out string secret, out string relayUrl)
    {
        pairingId = code = secret = relayUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Trim();
        if (!t.StartsWith("lockhunter://", StringComparison.OrdinalIgnoreCase)) return false;

        int q = t.IndexOf('?');
        if (q < 0 || q + 1 >= t.Length) return false;
        foreach (string part in t[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part[..eq].Trim().ToLowerInvariant();
            string val = Uri.UnescapeDataString(part[(eq + 1)..].Trim());
            switch (key)
            {
                case "pairingid": pairingId = val; break;
                case "code": code = val; break;
                case "secret": secret = val; break;
                case "relay": relayUrl = val; break;
            }
        }
        return !string.IsNullOrEmpty(pairingId) && !string.IsNullOrEmpty(secret);
    }
}
