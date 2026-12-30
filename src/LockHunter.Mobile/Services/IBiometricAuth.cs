namespace LockHunter.Mobile.Services;

/// <summary>Подтверждение личности отпечатком пальца (Android BiometricPrompt).</summary>
public interface IBiometricAuth
{
    Task<(bool Success, string Message)> AuthenticateAsync(string title, string subtitle);
}
