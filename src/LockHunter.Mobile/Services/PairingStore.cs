namespace LockHunter.Mobile.Services;

/// <summary>
/// Хранение привязки телефона. С v1217 — чистый Android без MAUI:
/// SharedPreferences вместо MAUI Preferences (ключи и API сохранены,
/// существующие привязки пользователей переживают переход).
/// </summary>
public static class PairingStore
{
    private static Android.Content.ISharedPreferences Prefs =>
        global::Android.App.Application.Context.GetSharedPreferences("lockhunter", Android.Content.FileCreationMode.Private);

    private static string GetStr(string key, string def) => Prefs.GetString(key, def) ?? def;
    private static void SetStr(string key, string value) => Prefs.Edit().PutString(key, value).Apply();

    public static string RelayUrl
    {
        get => GetStr("lh_relayUrl", "http://localhost:8080");
        set => SetStr("lh_relayUrl", value);
    }

    public static string PairingId
    {
        get => GetStr("lh_pairingId", string.Empty);
        set => SetStr("lh_pairingId", value);
    }

    public static string PairingCode
    {
        get => GetStr("lh_pairingCode", string.Empty);
        set => SetStr("lh_pairingCode", value);
    }

    public static string SecretBase64
    {
        get => GetStr("lh_secret", string.Empty);
        set => SetStr("lh_secret", value);
    }

    public static string PhoneDeviceId
    {
        get
        {
            string id = GetStr("lh_phoneId", string.Empty);
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString("N");
                SetStr("lh_phoneId", id);
            }
            return id;
        }
    }

    /// <summary>Тики UTC последней проверки обновлений (тихая автопроверка — не чаще раза в сутки).</summary>
    public static long LastUpdateCheckTicks
    {
        get => Prefs.GetLong("lh_lastupd", 0L);
        set => Prefs.Edit().PutLong("lh_lastupd", value).Apply();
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
