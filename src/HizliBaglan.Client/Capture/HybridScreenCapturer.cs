using System.Drawing;
using HizliBaglan.Core.Protocol;

namespace HizliBaglan.Client.Capture;

/// <summary>
/// Uses DXGI Desktop Duplication for maximum performance & zero-CPU idle,
/// and seamlessly falls back to GDI DIB capture when DXGI is unavailable (UAC, RDP, older GPU).
/// </summary>
public sealed class HybridScreenCapturer : IScreenCapturer
{
    private IScreenCapturer _active;
    private bool _usingDxgi;
    private DateTime _lastDxgiRetry = DateTime.MinValue;

    public string EngineName => _active.EngineName;
    public int MonitorCount => _active.MonitorCount;

    public HybridScreenCapturer()
    {
        try
        {
            _active = new DxgiScreenCapturer();
            _usingDxgi = true;
        }
        catch
        {
            _active = new GdiScreenCapturer();
            _usingDxgi = false;
        }
    }

    public IReadOnlyList<MonitorInfo> GetMonitors() => _active.GetMonitors();

    public Rectangle GetMonitorBounds(int monitorIndex) => _active.GetMonitorBounds(monitorIndex);

    public CaptureResult Capture(int monitorIndex, ref byte[] bgraBuffer, int timeoutMs)
    {
        if (!_usingDxgi && (DateTime.UtcNow - _lastDxgiRetry).TotalSeconds > 10)
        {
            _lastDxgiRetry = DateTime.UtcNow;
            try
            {
                var dxgi = new DxgiScreenCapturer();
                _active.Dispose();
                _active = dxgi;
                _usingDxgi = true;
            }
            catch { }
        }

        var result = _active.Capture(monitorIndex, ref bgraBuffer, timeoutMs);
        if (result.RequiresFallback && _usingDxgi)
        {
            _active.Dispose();
            _active = new GdiScreenCapturer();
            _usingDxgi = false;
            _lastDxgiRetry = DateTime.UtcNow;
            return _active.Capture(monitorIndex, ref bgraBuffer, timeoutMs);
        }

        return result;
    }

    public void Dispose() => _active.Dispose();
}
