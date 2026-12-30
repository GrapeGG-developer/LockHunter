namespace LockHunter.Desktop.Services;

using Timer = System.Threading.Timer;

/// <summary>
/// Поллинг съёмных носителей (1 сек): ищет LHFS-ключи среди removable drives,
/// диффит по VolumeGuid и поднимает KeyInserted/KeyRemoved.
/// Поллинг выбран вместо WM_DEVICECHANGE ради простоты и надёжности на v1;
/// события обрабатывает координатор (MainWindow) с grace-задержкой.
/// </summary>
public sealed class UsbWatcherService : IDisposable
{
    private readonly Func<string?> _expectedFingerprint;
    private System.Threading.Timer? _timer;
    private readonly Dictionary<Guid, KeyDetectedInfo> _known = new();
    private int _scanning;

    public event Action<KeyDetectedInfo>? KeyInserted;
    public event Action<KeyDetectedInfo>? KeyRemoved;

    public bool AnyKeyPresent => _known.Count > 0;
    public IReadOnlyCollection<KeyDetectedInfo> KnownKeys => _known.Values;

    /// <param name="expectedFingerprintProvider">Возвращает fingerprint из конфига (или null).</param>
    public UsbWatcherService(Func<string?> expectedFingerprintProvider)
    {
        _expectedFingerprint = expectedFingerprintProvider;
    }

    public void Start()
    {
        _timer ??= new Timer(_ => Scan(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    public void Stop() => _timer?.Dispose();

    public void ScanNow() => Scan();

    private void Scan()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var found = new Dictionary<Guid, KeyDetectedInfo>();
            foreach (var drive in ProvisioningService.GetRemovableDrives())
            {
                string letter = drive.Name.TrimEnd('\\').TrimEnd(':');
                var info = ProvisioningService.TryReadKeyInfo(letter, _expectedFingerprint());
                if (info != null) found[info.VolumeGuid] = info;
            }

            foreach (var (guid, info) in found)
            {
                if (!_known.ContainsKey(guid))
                    KeyInserted?.Invoke(info);
            }
            foreach (var (guid, info) in _known)
            {
                if (!found.ContainsKey(guid))
                    KeyRemoved?.Invoke(info);
            }
            _known.Clear();
            foreach (var (guid, info) in found) _known[guid] = info;
        }
        catch
        {
            // Вотчер не должен падать из-за одного проблемного носителя.
        }
        finally
        {
            Interlocked.Exchange(ref _scanning, 0);
        }
    }

    public void Dispose() => _timer?.Dispose();
}
