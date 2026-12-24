namespace AITranslate.Core.Platform;

public interface IPlatformHotkeyService
{
    bool Register(string id, string gesture, Action callback);
    bool Unregister(string id);
    void UnregisterAll();
}

public interface IPlatformSelectionService
{
    Task<string?> CaptureSelectedTextAsync(CancellationToken cancellationToken = default);
}

public interface IPlatformScreenCaptureService
{
    Task<byte[]?> CaptureRegionPngAsync(CancellationToken cancellationToken = default);
}

public interface IPlatformTrayService
{
    event EventHandler? Activated;
    void Show(string tooltip);
    void Hide();
    void UpdateTooltip(string tooltip);
}

public interface IPlatformClipboardService
{
    Task<string?> GetTextAsync(CancellationToken cancellationToken = default);
    Task SetTextAsync(string text, CancellationToken cancellationToken = default);
    Task<byte[]?> GetImagePngAsync(CancellationToken cancellationToken = default);
}

public interface IPlatformSecureStorage
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);
    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

public interface IPlatformTtsService
{
    Task SpeakAsync(string text, string? languageCode = null, CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}
