namespace LockHunter.Mobile.Services;

/// <summary>Подтверждение личности отпечатком пальца (Android BiometricPrompt).</summary>
public interface IBiometricAuth
{
    Task<(bool Success, string Message)> AuthenticateAsync(Android.App.Activity activity, string title, string subtitle);
}
