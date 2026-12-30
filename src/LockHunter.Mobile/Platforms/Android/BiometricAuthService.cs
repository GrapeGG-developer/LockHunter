using Android.Content;
using Android.Hardware.Biometrics;
using LockHunter.Mobile.Services;
using Application = Android.App.Application;

namespace LockHunter.Mobile.Platforms.Android;

/// <summary>
/// Android BiometricPrompt (framework API, Android 10 / API 29+).
/// Отпечаток подтверждает именно на телефоне: ПК получит ответ только после
/// успешного OnAuthenticationSucceeded здесь.
/// </summary>
public sealed class BiometricAuthService : IBiometricAuth
{
    public Task<(bool Success, string Message)> AuthenticateAsync(string title, string subtitle)
    {
        var tcs = new TaskCompletionSource<(bool, string)>();

        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity
                    ?? Application.Context;
                var manager = (BiometricManager?)activity.GetSystemService(Context.BiometricService);
                // Биндинги Android 36: CanAuthenticate() возвращает nullable enum BiometricCode.
                BiometricCode? can = manager?.CanAuthenticate();
                if (can == null || (int)can.Value != 0)
                {
                    int code = can == null ? -1 : (int)can.Value;
                    tcs.TrySetResult((false,
                        $"Биометрия недоступна на этом устройстве (код {code}). Настройте отпечаток в настройках Android."));
                    return;
                }

                var executor = new MainExecutor();
                var callback = new AuthCallback(
                    onSuccess: () => tcs.TrySetResult((true, "OK")),
                    onError: msg => tcs.TrySetResult((false, msg)));

                var prompt = new BiometricPrompt.Builder(activity)
                    .SetTitle(title)
                    .SetSubtitle(subtitle)
                    .SetNegativeButton("Отмена", executor, new CancelListener(
                        () => tcs.TrySetResult((false, "Отменено пользователем."))))
                    .Build();

                prompt.Authenticate(new global::Android.OS.CancellationSignal(), executor, callback);
            }
            catch (Exception ex)
            {
                tcs.TrySetResult((false, $"Ошибка биометрии: {ex.Message}"));
            }
        });

        return tcs.Task;
    }

    private sealed class MainExecutor : Java.Lang.Object, Java.Util.Concurrent.IExecutor
    {
        public void Execute(Java.Lang.IRunnable? command) => command?.Run();
    }

    private sealed class CancelListener(Action onCancel)
        : Java.Lang.Object, IDialogInterfaceOnClickListener
    {
        public void OnClick(IDialogInterface? dialog, int which) => onCancel();
    }

    private sealed class AuthCallback(Action onSuccess, Action<string> onError)
        : BiometricPrompt.AuthenticationCallback
    {
        // Биндинги Android 36: первый параметр — enum BiometricErrorCode (не int!).
        public override void OnAuthenticationError(BiometricErrorCode errorCode, Java.Lang.ICharSequence errMsg) =>
            onError(errMsg?.ToString() ?? $"Ошибка биометрии {(int)errorCode}");

        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result) =>
            onSuccess();

        public override void OnAuthenticationFailed()
        {
            // Не завершаем TCS: система может показать повторный ввод.
        }
    }
}
