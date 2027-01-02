using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Widget;
using LockHunter.Mobile.Platforms.Android;
using LockHunter.Mobile.Services;
using Color = Android.Graphics.Color;

namespace LockHunter.Mobile;

/// <summary>
/// Главный экран приложения телефона (v1217: ПОЛНОСТЬЮ нативный Android, без MAUI).
/// MAUI-окно на части устройств (Xiaomi/HyperOS, Android 16) показывало вечный чёрный
/// экран уже ПОСЛЕ нативного сплэша, поэтому весь UI переписан программными Android-вьюхами:
/// набор экранов и все сценарии 1-в-1 как раньше (QR-привязка, вставка из буфера,
/// challenge+отпечаток, диагностика запуска, самообновление по APK).
/// Сервисы (релей, биометрия, уведомления, краш-лог) переиспользованы без изменений логики.
/// </summary>
[Activity(
    Label = "LockHunter",
    Theme = "@style/LockHunterTheme",
    MainLauncher = false,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Density,
    WindowSoftInputMode = SoftInput.AdjustResize,
    Exported = true)]
public class MainActivity : Activity
{
    private const int ReqCamera = 4101;
    private const int ReqNotifications = 4102;

    private static readonly Color ColBg = Color.ParseColor("#0B0E12");
    private static readonly Color ColPanel = Color.ParseColor("#11161D");
    private static readonly Color ColAmber = Color.ParseColor("#F5B301");
    private static readonly Color ColCyan = Color.ParseColor("#22D3EE");
    private static readonly Color ColText = Color.ParseColor("#E6EDF3");
    private static readonly Color ColMuted = Color.ParseColor("#8B98A5");
    private static readonly Color ColDarkOnAmber = Color.ParseColor("#14100A");

    private readonly RelayPhoneService _relay = new();
    private readonly BiometricAuthService _biometric = new();

    private EditText _relayUrl = null!;
    private TextView _status = null!;
    private TextView _challenge = null!;
    private TextView _diag = null!;
    private Button _unlockBtn = null!;
    private string? _crashTailCache;
    private bool _pendingScan;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try { CrashLog.NativeWrite("MainActivity(native) OnCreate"); } catch { }
        CrashLog.RegisterGlobalHandlers();

        try
        {
            BuildUi();

            // Локальное «push»: уведомление о challenge, даже если приложение свёрнуто.
            RelayPhoneService.ChallengeNotifier = () =>
            {
                try { LocalNotifier.ShowChallenge(); } catch { /* нет разрешения — не падаем */ }
            };

            _relay.Log += msg => RunOnUiThread(() => _status.Text = msg);
            _relay.ChallengeReceived += _ => RunOnUiThread(() =>
            {
                _challenge.Text = "ПК ждёт подтверждения! Нажмите кнопку ниже и приложите палец.";
                SetUnlockEnabled(true);
                _status.Text = "Challenge получен от релея.";
            });

            if (!string.IsNullOrEmpty(PairingStore.SecretBase64))
                _status.Text = "Есть сохранённая привязка — подключение выполнится автоматически.";
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            try { _status.Text = $"Ошибка инициализации: {ex.Message}"; } catch { }
        }

        _ = AutoConnectAsync();
    }

    // ---------- UI ----------

    private float Dp(float dp) => dp * Resources.DisplayMetrics.Density;

    private GradientDrawable RoundRect(Color color, float radiusDp)
    {
        var d = new GradientDrawable();
        d.SetColor(color);
        d.SetCornerRadius(Dp(radiusDp));
        return d;
    }

    private void BuildUi()
    {
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(ColBg);
        root.SetPadding((int)Dp(20), (int)Dp(20), (int)Dp(20), (int)Dp(28));

        var logo = new ImageView(this);
        logo.SetImageResource(Resources.GetIdentifier("logo", "drawable", PackageName));
        logo.SetScaleType(ImageView.ScaleType.FitCenter);
        logo.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)Dp(150));
        root.AddView(logo);

        root.AddView(MakeLabel("Аварийная разблокировка ПК", 22, ColAmber, bold: true, center: true, topDp: 6));
        root.AddView(MakeLabel("Привязка — ТОЛЬКО по QR-коду с экрана ПК (вкладка «Телефон и релей»).", 14, ColMuted, center: true));

        // v1218: статус и кнопка разблокировки — вверху, всегда на экране.
        // В v1217 статус был ниже области прокрутки, а у кнопок не было ripple-обратной
        // связи (плоский GradientDrawable) — нажатия выглядели как «кнопки не работают».
        _status = MakeLabel("", 14, ColText, bold: true, topDp: 14);
        root.AddView(_status);

        _challenge = MakeLabel("", 15, ColCyan, bold: true);
        root.AddView(_challenge);

        _unlockBtn = MakeButton("Разблокировать ПК по отпечатку пальца", primary: true);
        _unlockBtn.Click += (_, _) => OnUnlockClicked();
        SetUnlockEnabled(false);
        root.AddView(_unlockBtn);

        var scanBtn = MakeButton("📷 Сканировать QR привязки", primary: true);
        scanBtn.Click += (_, _) => OnScanClicked();
        root.AddView(scanBtn);

        var pasteBtn = MakeButton("📋 Вставить текст привязки из буфера обмена", primary: false);
        pasteBtn.Click += (_, _) => OnPasteClicked();
        root.AddView(pasteBtn);

        root.AddView(MakeLabel("Если камера не открывается: на экране ПК нажмите «Копировать строку привязки» и вставьте её этой кнопкой.", 12, ColMuted));

        root.AddView(MakeLabel("URL релея (подставляется из QR; можно поправить вручную)", 14, ColText, topDp: 10));

        _relayUrl = new EditText(this)
        {
            Hint = "http://192.168.1.10:8080",
        };
        _relayUrl.SetSingleLine(true);
        _relayUrl.InputType = InputTypes.ClassText | InputTypes.TextVariationUri;
        _relayUrl.SetTextColor(ColText);
        _relayUrl.SetHintTextColor(ColMuted);
        _relayUrl.Background = RoundRect(ColPanel, 8);
        _relayUrl.SetPadding((int)Dp(12), (int)Dp(10), (int)Dp(12), (int)Dp(10));
        _relayUrl.Text = PairingStore.RelayUrl;
        var urlParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        urlParams.TopMargin = (int)Dp(4);
        _relayUrl.LayoutParameters = urlParams;
        root.AddView(_relayUrl);

        var updBtn = MakeButton("Проверить обновления и установить", primary: false);
        updBtn.Click += (_, _) => OnCheckUpdatesClicked();
        root.AddView(updBtn);

        var reconBtn = MakeButton("Переподключиться к релею", primary: false);
        reconBtn.Click += (_, _) => OnManualReconnectClicked();
        root.AddView(reconBtn);

        root.AddView(MakeLabel("Диагностика запуска", 15, ColAmber, bold: true, topDp: 16));
        _diag = MakeLabel("", 12, ColMuted);
        root.AddView(_diag);

        var copyBtn = MakeButton("Скопировать отчёт об ошибке запуска", primary: false);
        copyBtn.Click += (_, _) => OnCopyReportClicked();
        root.AddView(copyBtn);

        var sendBtn = MakeButton("Отправить отчёт на GitHub", primary: false);
        sendBtn.Click += (_, _) => OnSendReportClicked();
        root.AddView(sendBtn);

        root.AddView(MakeLabel("Отпечаток подтверждает именно этот телефон: ПК разблокируется только после успешного сканирования и совпадения challenge. Когда ПК заблокируется, придёт уведомление — не отключайте уведомления для LockHunter и разрешите приложению работу в фоне (настройки батареи).", 12, ColMuted, topDp: 12));

        var scroll = new ScrollView(this);
        scroll.FillViewport = true;
        scroll.SetBackgroundColor(ColBg);
        scroll.AddView(root);
        SetContentView(scroll);
    }

    private TextView MakeLabel(string text, float sizeSp, Color color, bool bold = false, bool center = false, float topDp = 8)
    {
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = sizeSp,
        };
        tv.SetTextColor(color);
        tv.Gravity = center ? GravityFlags.CenterHorizontal : GravityFlags.Left;
        if (bold) tv.Typeface = Typeface.DefaultBold;
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.TopMargin = (int)Dp(topDp);
        tv.LayoutParameters = lp;
        return tv;
    }

    private Button MakeButton(string text, bool primary)
    {
        var b = new Button(this)
        {
            Text = text,
            TextSize = 16,
        };
        // RippleDrawable: видимая отдача при нажатии (плоский GradientDrawable её убивал).
        var content = RoundRect(primary ? ColAmber : ColPanel, 10);
        var mask = RoundRect(Color.White, 10);
        var rippleColor = primary ? Color.Argb(110, 0, 0, 0) : Color.Argb(70, 255, 255, 255);
        b.Background = new RippleDrawable(ColorStateList.ValueOf(rippleColor), content, mask);
        b.Enabled = true;
        b.SetTextColor(primary ? ColDarkOnAmber : ColText);
        if (primary) b.Typeface = Typeface.DefaultBold;
        b.SetPadding((int)Dp(14), (int)Dp(12), (int)Dp(14), (int)Dp(12));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.TopMargin = (int)Dp(8);
        b.LayoutParameters = lp;
        return b;
    }

    private void SetStatus(string text) => RunOnUiThread(() => _status.Text = text);

    /// <summary>Вкл/выкл кнопки отпечатка + визуальное затемнение неактивной кнопки.</summary>
    private void SetUnlockEnabled(bool enabled)
    {
        _unlockBtn.Enabled = enabled;
        _unlockBtn.Alpha = enabled ? 1f : 0.45f;
    }

    /// <summary>Всплывающее подтверждение действия (видно даже если статус вне экрана прокрутки).</summary>
    private void ShowToast(string text) =>
        RunOnUiThread(() =>
        {
            try { Toast.MakeText(this, new Java.Lang.String(text), ToastLength.Short)?.Show(); }
            catch { /* тост не критичен */ }
        });

    private string CurrentVersion()
    {
        try { return PackageManager.GetPackageInfo(PackageName, 0)?.VersionName ?? "?"; }
        catch { return "?"; }
    }

    private static string DeviceDescription() => $"{Build.Manufacturer} {Build.Model}, Android {Build.VERSION.Release}";

    // ---------- стартовая логика ----------

    private async Task AutoConnectAsync()
    {
        await Task.Yield(); // первый кадр — сразу; файловое IO диагностики не блокирует UI
        RefreshDiagLabel();
        try { CrashLog.WriteInfo("MainActivity(native) UI built, autostart"); } catch { }
        try
        {
            if (!_relay.IsConnected)
            {
                string pid = PairingStore.PairingId;
                string secret = PairingStore.SecretBase64;
                if (!string.IsNullOrEmpty(pid) && !string.IsNullOrEmpty(secret))
                {
                    try { await ConnectInternalAsync(PairingStore.RelayUrl, pid, secret); }
                    catch (Exception ex) { SetStatus($"Автоподключение не удалось: {ex.Message}"); }
                }
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            SetStatus($"Ошибка при старте: {ex.Message}");
        }

        // Тихая автопроверка обновлений не чаще раза в сутки.
        try
        {
            long lastTicks = PairingStore.LastUpdateCheckTicks;
            if (DateTime.UtcNow.Ticks - lastTicks > TimeSpan.FromDays(1).Ticks)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var (info, ok) = await UpdateService.CheckAsync(CurrentVersion());
                        if (!ok) return;
                        PairingStore.LastUpdateCheckTicks = DateTime.UtcNow.Ticks;
                        if (info != null)
                            SetStatus($"Доступно обновление {info.Version} — нажмите «Проверить обновления и установить».");
                    }
                    catch { /* тихо */ }
                });
            }
        }
        catch { /* автопроверка не критична */ }
    }

    private async Task ConnectInternalAsync(string relayUrl, string pairingId, string secretBase64)
    {
        byte[] secret = Convert.FromBase64String(secretBase64);

        // Разрешение на уведомления (Android 13+) — для локального push о challenge.
        try
        {
            if ((int)Build.VERSION.SdkInt >= 33 &&
                CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != Permission.Granted)
                RequestPermissions(new[] { "android.permission.POST_NOTIFICATIONS" }, ReqNotifications);
        }
        catch { /* не критично */ }

        await _relay.ConnectAsync(relayUrl, pairingId, secret);
    }

    // ---------- диагностика ----------

    private void RefreshDiagLabel()
    {
        try
        {
            _crashTailCache = CrashLog.ReadTail(1200);
            _diag.Text = $"Версия {CurrentVersion()} ({DeviceDescription()}).\n" +
                (_crashTailCache == null
                    ? "lockhunter-crash.txt не найден ни в одном каталоге — приложение не доходит до managed-кода. Пришлите скриншот этого экрана."
                    : "Последние маркеры запуска:\n" + _crashTailCache);
        }
        catch (Exception ex)
        {
            _diag.Text = $"Диагностика недоступна: {ex.Message}";
        }
    }

    /// <summary>Кладёт текст в буфер обмена. В биндинге Mono.Android (API 36) метод
    /// ClipboardManager.SetPrimaryClip недоступен компилятору — вызываем напрямую через JNI.</summary>
    private static void SetClipboardText(global::Android.Content.ClipboardManager cm, string label, string text)
    {
        using var clip = ClipData.NewPlainText(label, text);
        IntPtr mid = JNIEnv.GetMethodID(cm.Handle, "setPrimaryClip", "(Landroid/content/ClipData;)V");
        JNIEnv.CallVoidMethod(cm.Handle, mid, new JValue(clip.Handle));
    }

    private void OnCopyReportClicked()
    {
        try
        {
            string tail = _crashTailCache ?? CrashLog.ReadTail(1600) ?? "(lockhunter-crash.txt не найден)";
            string report = $"LockHunter Android {CurrentVersion()}\n{DeviceDescription()}\n\n{tail}";
            var cm = GetSystemService(ClipboardService) as global::Android.Content.ClipboardManager;
            if (cm != null) SetClipboardText(cm, "LockHunter report", report);
            SetStatus("Отчёт скопирован в буфер обмена — вставьте его в сообщение разработчику.");
            ShowToast("Отчёт скопирован в буфер обмена");
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось скопировать отчёт: {ex.Message}");
        }
    }

    private void OnSendReportClicked()
    {
        string tail = _crashTailCache ?? CrashLog.ReadTail(1600) ?? "(lockhunter-crash.txt не найден)";
        string body = $"LockHunter Android {CurrentVersion()}\n{DeviceDescription()}\n\n{tail}";
        if (body.Length > 1700) body = body[..1700] + "\n…(обрезано)";
        string url = "https://github.com/GrapeGG-developer/LockHunter/issues/new?title=" +
                     Uri.EscapeDataString("Android: проблема запуска (автоотчёт)") +
                     "&body=" + Uri.EscapeDataString(body);
        try
        {
            StartActivity(new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url)));
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось открыть браузер: {ex.Message}. Используйте «Скопировать отчёт».");
        }
    }

    // ---------- привязка ----------

    private void OnScanClicked()
    {
        if (CheckSelfPermission("android.permission.CAMERA") != Permission.Granted)
        {
            _pendingScan = true;
            RequestPermissions(new[] { "android.permission.CAMERA" }, ReqCamera);
            SetStatus("Нужен доступ к камере для сканирования QR. Можно также вставить текст привязки из буфера обмена (кнопка ниже).");
            return;
        }
        _ = ScanFlowAsync();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == ReqCamera && _pendingScan)
        {
            _pendingScan = false;
            if (grantResults.Length > 0 && grantResults[0] == Permission.Granted)
                _ = ScanFlowAsync();
            else
                SetStatus("Нужен доступ к камере для сканирования QR. Можно также вставить текст привязки из буфера обмена (кнопка ниже).");
        }
    }

    private async Task ScanFlowAsync()
    {
        try
        {
            // v1208: сканирование — отдельный нативный экран (Camera2 + ZXing core).
            SetStatus("Наведите камеру на QR-код на экране ПК…");
            string? text = await QrScanActivity.ScanAsync(this);
            if (string.IsNullOrEmpty(text))
            {
                SetStatus("Сканирование отменено или камера недоступна. Попробуйте ещё раз или вставьте текст привязки из буфера (кнопка ниже).");
                return;
            }
            await HandlePairingTextAsync(text);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            SetStatus($"Камера недоступна: {ex.Message}");
        }
    }

    /// <summary>Запасной путь привязки без камеры: текст lockhunter://… из буфера обмена (например, присланный с ПК).</summary>
    private async void OnPasteClicked()
    {
        try
        {
            var cm = GetSystemService(ClipboardService) as global::Android.Content.ClipboardManager;
            string? text = cm?.PrimaryClip?.GetItemAt(0)?.Text?.ToString();
            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("Буфер обмена пуст. Скопируйте строку привязки lockhunter://… и нажмите кнопку ещё раз.");
                ShowToast("Буфер обмена пуст — скопируйте строку привязки на ПК");
                return;
            }
            await HandlePairingTextAsync(text);
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось прочитать буфер обмена: {ex.Message}");
        }
    }

    private async Task HandlePairingTextAsync(string text)
    {
        if (!PairingStore.TryParsePairingString(text,
                out string pairingId, out string code, out string secret, out string relayUrl))
        {
            SetStatus("Это не QR привязки LockHunter. Отсканируйте код на экране ПК (вкладка «Телефон и релей»).");
            ShowToast("Это не QR привязки LockHunter");
            return;
        }

        string url = !string.IsNullOrEmpty(relayUrl) ? relayUrl : (_relayUrl.Text?.Trim() ?? string.Empty);
        RunOnUiThread(() => _relayUrl.Text = url);
        PairingStore.Save(url, pairingId, code, secret);
        SetStatus("QR принят, подключаюсь к релею…");
        try
        {
            await ConnectInternalAsync(url, pairingId, secret);
            SetStatus("Привязано и подключено. Если ПК заблокируется — придёт уведомление.");
            ShowToast("Привязано и подключено к релею");
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось подключиться: {ex.Message}");
        }
    }

    // ---------- обновления / переподключение / разблокировка ----------

    private async void OnCheckUpdatesClicked()
    {
        SetStatus("Проверка обновлений…");
        try
        {
            string current = CurrentVersion();
            var (info, ok) = await UpdateService.CheckAsync(current);
            PairingStore.LastUpdateCheckTicks = DateTime.UtcNow.Ticks;
            if (!ok)
            {
                SetStatus("Не удалось проверить обновления (нет сети или GitHub недоступен).");
                return;
            }
            if (info == null)
            {
                SetStatus($"Установлена последняя версия ({current}).");
                return;
            }

            string apkPath = UpdateInstaller.CacheApkPath(info.Version);
            if (!File.Exists(apkPath))
            {
                SetStatus($"Найдена версия {info.Version}. Скачиваю обновление…");
                var progress = new Progress<long>(done =>
                    RunOnUiThread(() => _status.Text = $"Скачиваю обновление {info.Version}… {done / 1048576} МБ"));
                await UpdateService.DownloadAsync(info.ApkUrl, apkPath, progress);
            }

            if (!UpdateInstaller.CanInstallPackages())
            {
                SetStatus($"Обновление {info.Version} скачано. Разрешите установку неизвестных приложений для LockHunter — и нажмите кнопку ещё раз.");
                UpdateInstaller.OpenInstallPermissionSettings();
                return;
            }

            SetStatus($"Устанавливаю версию {info.Version}…");
            UpdateInstaller.OpenApk(apkPath);
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
            SetStatus($"Ошибка обновления: {ex.Message}");
        }
    }

    private async void OnManualReconnectClicked()
    {
        string pid = PairingStore.PairingId;
        string secret = PairingStore.SecretBase64;
        if (string.IsNullOrEmpty(pid) || string.IsNullOrEmpty(secret))
        {
            SetStatus("Нет привязки. Сначала отсканируйте QR на экране ПК.");
            ShowToast("Нет привязки — отсканируйте QR на экране ПК");
            return;
        }
        string url = _relayUrl.Text?.Trim() ?? string.Empty;
        PairingStore.RelayUrl = url;
        try
        {
            await ConnectInternalAsync(url, pid, secret);
        }
        catch (Exception ex)
        {
            SetStatus($"Не удалось подключиться: {ex.Message}");
        }
    }

    private async void OnUnlockClicked()
    {
        if (_relay.PendingChallenge == null)
        {
            RunOnUiThread(() => _challenge.Text = "Нет активного challenge от ПК.");
            return;
        }

        var (ok, message) = await _biometric.AuthenticateAsync(
            this, "LockHunter", "Подтвердите отпечаток пальца для разблокировки ПК");
        if (!ok)
        {
            RunOnUiThread(() => _challenge.Text = $"Биометрия не пройдена: {message}");
            return;
        }

        try
        {
            await _relay.SendUnlockResponseAsync();
            RunOnUiThread(() =>
            {
                _challenge.Text = "Отпечаток подтверждён, ответ отправлен ПК.";
                SetUnlockEnabled(false);
            });
        }
        catch (Exception ex)
        {
            RunOnUiThread(() => _challenge.Text = $"Не удалось отправить ответ: {ex.Message}");
        }
    }
}
