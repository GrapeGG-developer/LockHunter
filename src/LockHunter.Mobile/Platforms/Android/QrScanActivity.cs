using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Hardware.Camera2;
using Android.Media;
using Android.OS;
using Android.Views;
using Android.Widget;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using AndroidColor = Android.Graphics.Color;
using AndroidImage = Android.Media.Image;

namespace LockHunter.Mobile.Platforms.Android;

/// <summary>
/// Экран сканирования QR привязки (v1208): чистый Android Camera2 + декодер ZXing core.
/// ZXing.Net.Maui убран из приложения полностью: его UseBarcodeReader() при регистрации
/// обработчиков в MauiProgram ронял старт на части устройств (чёрный экран до первого кадра).
/// Этот экран создаётся только по кнопке «Сканировать» и не участвует в запуске приложения.
/// Результат возвращается через статичный TaskCompletionSource.
/// </summary>
[Activity(
    Label = "LockHunter — сканирование QR",
    Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
    Exported = false,
    ScreenOrientation = global::Android.Content.PM.ScreenOrientation.Portrait)]
public sealed class QrScanActivity : Activity, TextureView.ISurfaceTextureListener
{
    private static TaskCompletionSource<string?>? _tcs;

    private TextureView? _texture;
    private Surface? _previewSurface;
    private CameraDevice? _camera;
    private CameraCaptureSession? _session;
    private ImageReader? _reader;
    private HandlerThread? _thread;
    private Handler? _handler;
    private int _decoded;

    /// <summary>Запустить экран сканирования; возвращает распознанный текст или null (отмена/ошибка).</summary>
    public static Task<string?> ScanAsync()
    {
        _tcs = new TaskCompletionSource<string?>();
        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
        if (activity == null)
        {
            _tcs.TrySetResult(null);
            return _tcs.Task;
        }

        var intent = new Intent(activity, typeof(QrScanActivity));
        activity.StartActivity(intent);
        return _tcs.Task;
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _thread = new HandlerThread("lh-qrscan");
        _thread.Start();
        _handler = new Handler(_thread.Looper!);

        var root = new FrameLayout(this) { LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) };
        root.SetBackgroundColor(AndroidColor.Black);

        _texture = new TextureView(this)
        {
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
        };
        _texture.SurfaceTextureListener = this;
        root.AddView(_texture);

        var hint = new TextView(this)
        {
            Text = "Наведите камеру на QR-код на экране ПК…",
            Gravity = GravityFlags.Center,
            LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom),
        };
        hint.SetTextColor(AndroidColor.White);
        hint.SetBackgroundColor(new AndroidColor(0xCC, 0x00, 0x00, 0x00));
        hint.SetPadding(24, 24, 24, 24);
        root.AddView(hint);

        SetContentView(root);

        if (_texture.IsAvailable && _texture.SurfaceTexture != null)
            OnSurfaceTextureAvailable(_texture.SurfaceTexture, _texture.Width, _texture.Height);
    }

    // ---------- TextureView.ISurfaceTextureListener ----------

    public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height)
    {
        try
        {
            surface.SetDefaultBufferSize(1280, 720);
            _previewSurface = new Surface(surface);
            OpenCamera();
        }
        catch { FinishWith(null); }
    }

    public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) { }

    public bool OnSurfaceTextureDestroyed(SurfaceTexture surface)
    {
        CloseCamera();
        return true;
    }

    public void OnSurfaceTextureUpdated(SurfaceTexture surface) { }

    // ---------- камера ----------

    private void OpenCamera()
    {
        try
        {
            var manager = (CameraManager)GetSystemService(CameraService)!;
            string[]? ids = manager.GetCameraIdList();
            if (ids == null || ids.Length == 0) { FinishWith(null); return; }

            string cameraId = ids[0];
            foreach (string id in ids)
            {
                var chars = manager.GetCameraCharacteristics(id);
                var facing = chars.Get(CameraCharacteristics.LensFacing) as Java.Lang.Integer;
                int value = facing?.IntValue() ?? -1;
                if (value == 1) { cameraId = id; break; } // 1 = LENS_FACING_BACK, 0 = FRONT
            }

            _reader = ImageReader.NewInstance(1280, 720, ImageFormatType.Yuv420888, 2);
            _reader.SetOnImageAvailableListener(new FrameListener(this), _handler);
            manager.OpenCamera(cameraId, new OpenCallback(this), _handler);
        }
        catch { FinishWith(null); }
    }

    private void OnCameraOpened(CameraDevice camera)
    {
        _camera = camera;
        try
        {
            var outputs = new List<Surface>();
            if (_previewSurface != null) outputs.Add(_previewSurface);
            if (_reader != null) outputs.Add(_reader.Surface);
            camera.CreateCaptureSession(outputs, new SessionCallback(this), _handler);
        }
        catch { FinishWith(null); }
    }

    private void OnSessionConfigured(CameraCaptureSession session)
    {
        _session = session;
        try
        {
            using var builder = _camera!.CreateCaptureRequest(CameraTemplate.Preview);
            if (_previewSurface != null) builder.AddTarget(_previewSurface);
            if (_reader != null) builder.AddTarget(_reader.Surface);
            session.SetRepeatingRequest(builder.Build(), null, _handler);
        }
        catch { FinishWith(null); }
    }

    private void FinishWith(string? text)
    {
        try { _tcs?.TrySetResult(text); } catch { }
        CloseCamera();
        try { Finish(); } catch { }
    }

    private void CloseCamera()
    {
        try { _session?.Close(); } catch { }
        _session = null;
        try { _camera?.Close(); } catch { }
        _camera = null;
        try { _reader?.Close(); } catch { }
        _reader = null;
        try { _previewSurface?.Dispose(); } catch { }
        _previewSurface = null;
    }

    protected override void OnDestroy()
    {
        try { _tcs?.TrySetResult(null); } catch { }
        CloseCamera();
        try { _thread?.QuitSafely(); } catch { }
        base.OnDestroy();
    }

    // ---------- слушатели ----------

    private sealed class OpenCallback(QrScanActivity activity) : CameraDevice.StateCallback
    {
        public override void OnOpened(CameraDevice camera) => activity.OnCameraOpened(camera);

        public override void OnDisconnected(CameraDevice camera)
        {
            try { camera.Close(); } catch { }
            activity.FinishWith(null);
        }

        public override void OnError(CameraDevice camera, CameraError error)
        {
            try { camera.Close(); } catch { }
            activity.FinishWith(null);
        }
    }

    private sealed class SessionCallback(QrScanActivity activity) : CameraCaptureSession.StateCallback
    {
        public override void OnConfigured(CameraCaptureSession session) => activity.OnSessionConfigured(session);
        public override void OnConfigureFailed(CameraCaptureSession session) => activity.FinishWith(null);
    }

    private sealed class FrameListener(QrScanActivity activity) : Java.Lang.Object, ImageReader.IOnImageAvailableListener
    {
        public void OnImageAvailable(ImageReader reader)
        {
            if (System.Threading.Volatile.Read(ref activity._decoded) != 0)
            {
                try { reader.AcquireLatestImage()?.Close(); } catch { }
                return;
            }

            AndroidImage? image = null;
            try
            {
                image = reader.AcquireLatestImage();
                if (image == null) return;

                int w = image.Width, h = image.Height;
                var plane = image.GetPlanes()[0];
                var buffer = plane.Buffer;
                int stride = plane.RowStride;
                var y = new byte[w * h];
                var row = new byte[w];
                for (int r = 0; r < h; r++)
                {
                    buffer.Position(r * stride);
                    buffer.Get(row, 0, w);
                    Array.Copy(row, 0, y, r * w, w);
                }

                var source = new PlanarYUVLuminanceSource(y, w, h, 0, 0, w, h, false);
                var hints = new Dictionary<DecodeHintType, object> { { DecodeHintType.TRY_HARDER, true } };
                var result = new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(source)), hints);
                string? text = result?.Text;
                if (!string.IsNullOrEmpty(text) &&
                    System.Threading.Interlocked.Exchange(ref activity._decoded, 1) == 0)
                {
                    string captured = text!;
                    activity.RunOnUiThread(() => activity.FinishWith(captured));
                }
            }
            catch { /* кадр нечитаем — пробуем следующий */ }
            finally
            {
                try { image?.Close(); } catch { }
            }
        }
    }
}
